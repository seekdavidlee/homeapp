using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class MotionRecorderTests
{
    [TestMethod]
    [DataRow(300)]
    [DataRow(301)]
    public void GivenContinuousRecording_WhenFiveMinutesPass_StartsNextVideoAtKeyframe(int rolloverSecond)
    {
        var root = Directory.CreateTempSubdirectory("HomeAppRecorderTests-");
        try
        {
            var protector = DataProtectionProvider.Create(root).CreateProtector("RecorderTest");
            var store = new DeviceStore(Path.Combine(root.FullName, "devices.db"), protector);
            store.Initialize();
            var action = Guid.NewGuid();
            var clip = new MotionRecorder.RecordingClip(new(root.FullName, true, "Camera/Motion", QuietSeconds: 350,
                History: new(store, action, "Front door")),
                NullLogger<MotionRecorder>.Instance);
            var start = DateTimeOffset.UtcNow;
            var key = new VideoFrame(true, Convert.FromHexString(LiveMp4Tests.Keyframe));
            var delta = new VideoFrame(false, Convert.FromHexString(LiveMp4Tests.DeltaFrame));

            clip.Trigger(start);
            clip.Trigger(start.AddSeconds(1));
            clip.Accept(key, start, firstFrame: true, fps: 1);
            for (var second = 1; second < rolloverSecond; second++)
            {
                if (second == 10) clip.Trigger(start.AddSeconds(second));
                clip.Accept(second % 2 == 1 ? key : delta, start.AddSeconds(second), firstFrame: false, fps: 1);
            }
            Assert.IsNull(clip.LastSaved);

            clip.Accept(key, start.AddSeconds(rolloverSecond), firstFrame: false, fps: 1);
            Assert.AreEqual("Recording ONVIF event", clip.Status);
            Assert.IsNotNull(clip.LastSaved);
            StringAssert.EndsWith(clip.LastSaved, "-part001.mp4");
            var secondPart = clip.LastSaved[..^"-part001.mp4".Length] + "-part002.mp4";

            clip.Accept(delta, start.AddSeconds(rolloverSecond + 1), firstFrame: false, fps: 1);
            clip.Accept(key, start.AddSeconds(360), firstFrame: false, fps: 1);
            Assert.AreEqual("Ready for ONVIF event", clip.Status);
            Assert.AreEqual(secondPart, clip.LastSaved);
            Assert.HasCount(2, Directory.GetFiles(clip.Folder, "*.mp4"));
            var session = store.RecordingHistory(action, 0).Single();
            Assert.AreEqual(start, session.Triggered);
            Assert.AreEqual("Front door", session.Camera);
            CollectionAssert.AreEqual(new[] { 1, 2 }, store.RecordingParts(session.Id).Select(part => part.Number).ToArray());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void GivenCustomQuietTime_WhenRetriggered_FinalizesAtNewDeadline()
    {
        var root = Directory.CreateTempSubdirectory("HomeAppRecorderTests-");
        try
        {
            var clip = new MotionRecorder.RecordingClip(new(root.FullName, true, "Camera/Motion", QuietSeconds: 5),
                NullLogger<MotionRecorder>.Instance);
            var start = DateTimeOffset.UtcNow;
            var key = new VideoFrame(true, Convert.FromHexString(LiveMp4Tests.Keyframe));
            var delta = new VideoFrame(false, Convert.FromHexString(LiveMp4Tests.DeltaFrame));

            clip.Trigger(start);
            clip.Accept(key, start.AddSeconds(3), firstFrame: true, fps: 10);
            clip.Accept(delta, start.AddSeconds(7), firstFrame: false, fps: 10);
            Assert.AreEqual("Recording ONVIF event", clip.Status);

            clip.Trigger(start.AddSeconds(7));
            clip.Accept(delta, start.AddMilliseconds(11999), firstFrame: false, fps: 10);
            Assert.IsNull(clip.LastSaved);

            clip.Accept(delta, start.AddSeconds(12), firstFrame: false, fps: 10);
            Assert.AreEqual("Ready for ONVIF event", clip.Status);
            Assert.IsNotNull(clip.LastSaved);
            Assert.IsTrue(File.Exists(Path.Combine(clip.Folder, clip.LastSaved)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
