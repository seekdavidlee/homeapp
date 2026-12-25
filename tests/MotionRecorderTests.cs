using System.Diagnostics;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class MotionRecorderTests
{
    [TestMethod]
    public async Task RtspSampleDecodesTheRequestedDeltaFrameAsJpeg()
    {
        var key = new VideoFrame(true, Convert.FromHexString(LiveMp4Tests.Keyframe));
        var delta = new VideoFrame(false, Convert.FromHexString(LiveMp4Tests.DeltaFrame));
        try
        {
            var jpeg = await RecordingThumbnail.SampleAsync([key, delta], NullLogger<MotionRecorder>.Instance, CancellationToken.None);
            Assert.IsTrue(jpeg is [0xff, 0xd8, 0xff, .., 0xff, 0xd9]);
        }
        catch (IOException ex) when (ex.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 2 })
        {
            Assert.Inconclusive("FFmpeg is not installed.");
        }
    }

    [TestMethod]
    public async Task RtspVisionRetainsPreRollAndPausesUntilAllMatchingClipsFinish()
    {
        var root = Directory.CreateTempSubdirectory("HomeAppRecorderTests-");
        try
        {
            var device = new Device(1, "Front", "RTSP", new Uri("rtsp://192.168.1.20/live"), "", "", 1);
            RecordingActionBinding[] bindings = [new(Guid.NewGuid(), RecordingActionBinding.VisionMotion, 3) { DetectPerson = true },
                new(Guid.NewGuid(), RecordingActionBinding.VisionMotion, 5) { DetectPerson = true }];
            var key = new VideoFrame(true, Convert.FromHexString(LiveMp4Tests.Keyframe));
            var delta = new VideoFrame(false, Convert.FromHexString(LiveMp4Tests.DeltaFrame));
            var delayed = new TaskCompletionSource<VisionDetection[]?>();
            var calls = 0;
            using var monitor = new RtspVisionMonitor(device, bindings, VideoFrame.Connection(device.Endpoint, null),
                NullLogger<MotionRecorder>.Instance,
                b => new(root.FullName, true, b.Topic, b.QuietSeconds, new(b.ActionId, device.Name)),
                (frames, _) =>
                {
                    if (++calls != 2) return Task.FromResult<VisionDetection[]?>([]);
                    CollectionAssert.AreEqual(new[] { key, delta }, frames);
                    return delayed.Task;
                }, _ => Assert.Fail(), Assert.Fail, (_, _) => { });
            var start = DateTimeOffset.UtcNow;
            ValueTask Feed(int ms, VideoFrame frame) => monitor.AcceptAsync(frame, start.AddMilliseconds(ms), CancellationToken.None);
            await Feed(0, key);
            await Feed(2000, delta);
            await Feed(2500, new VideoFrame(true, [.. key.Data, 0, 0]));
            Assert.IsFalse(Directory.Exists(MotionRecorder.RecordingFolder(root.FullName)));
            delayed.SetResult([new("person", .60, [0, 0, 1, 1])]);
            await Feed(4000, delta);
            Assert.IsTrue(monitor.Refresh(device with { PersonConfidence = 85 }, bindings));
            var folder = MotionRecorder.RecordingFolder(root.FullName);
            var thumbnails = MotionRecorder.EnumerateRecordings(folder, false, thumbnails: true).ToList();
            Assert.HasCount(2, thumbnails);
            foreach (var thumbnail in thumbnails)
                CollectionAssert.AreEqual(key.Data, File.ReadAllBytes(thumbnail.FullName));
            await Feed(5000, key);
            Assert.HasCount(1, MotionRecorder.EnumerateRecordings(folder, false).ToList());
            await Feed(6999, delta);
            Assert.AreEqual(2, calls);
            await Feed(7000, key);
            Assert.HasCount(2, MotionRecorder.EnumerateRecordings(folder, false).ToList());
            Assert.AreEqual(3, calls);
        }
        finally { root.Delete(recursive: true); }
    }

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
                History: new(action, "Front door")),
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
            PendingRecordingHistory.Retry(clip.Folder, store, action, default);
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
    public void MotionStagesOneDecodableFrameBeforeTheFirstVideoPartFinishes()
    {
        var root = Directory.CreateTempSubdirectory("HomeAppRecorderTests-");
        try
        {
            var protector = DataProtectionProvider.Create(root).CreateProtector("RecorderTest");
            var store = new DeviceStore(Path.Combine(root.FullName, "devices.db"), protector);
            store.Initialize();
            var action = Guid.NewGuid();
            var notifications = 0;
            var clip = new MotionRecorder.RecordingClip(new(root.FullName, true,
                History: new(action, "Front door", () => notifications++)), NullLogger<MotionRecorder>.Instance);
            var start = DateTimeOffset.UtcNow;
            var key = new VideoFrame(true, Convert.FromHexString(LiveMp4Tests.Keyframe));
            var delta = new VideoFrame(false, Convert.FromHexString(LiveMp4Tests.DeltaFrame));
            clip.Accept(key, start, firstFrame: true, fps: 10);
            clip.Trigger(start.AddMilliseconds(100));
            clip.Accept(delta, start.AddMilliseconds(100), firstFrame: false, fps: 10);

            var staged = MotionRecorder.EnumerateRecordings(clip.Folder, includePartial: false, thumbnails: true).Single();
            PendingRecordingHistory.Retry(clip.Folder, store, action, default);
            var session = store.RecordingHistory(action, 0).Single();
            Assert.AreEqual($"{session.Id}.h264", staged.Name);
            CollectionAssert.AreEqual(key.Data, File.ReadAllBytes(staged.FullName));
            Assert.HasCount(0, store.RecordingParts(session.Id));

            clip.Trigger(start.AddMilliseconds(200));
            clip.Accept(key, start.AddMilliseconds(200), firstFrame: false, fps: 10);
            Assert.AreEqual(1, notifications);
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

    [TestMethod]
    public void TriggerAfterQuietDeadlinePreservesPreRollForTheNextVisit()
    {
        var root = Directory.CreateTempSubdirectory("HomeAppRecorderTests-");
        try
        {
            var clip = new MotionRecorder.RecordingClip(new(root.FullName, true, QuietSeconds: 5),
                NullLogger<MotionRecorder>.Instance);
            var start = DateTimeOffset.UtcNow;
            var key = new VideoFrame(true, Convert.FromHexString(LiveMp4Tests.Keyframe));
            var delta = new VideoFrame(false, Convert.FromHexString(LiveMp4Tests.DeltaFrame));
            clip.Trigger(start);
            clip.Accept(key, start, firstFrame: true, fps: 10);
            clip.Accept(delta, start.AddSeconds(1), firstFrame: false, fps: 10);

            clip.Trigger(start.AddSeconds(5));
            clip.Accept(delta, start.AddSeconds(5), firstFrame: false, fps: 10);
            clip.StreamEnded(10);

            var parts = MotionRecorder.EnumerateRecordings(clip.Folder, includePartial: false).ToArray();
            Assert.HasCount(2, parts);
            Assert.IsTrue(parts.All(part => part.Name.EndsWith("-part001.mp4", StringComparison.Ordinal)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void ThumbnailStagingRetriesWhenStorageRecovers()
    {
        var root = Directory.CreateTempSubdirectory("HomeAppRecorderTests-");
        try
        {
            var notifications = 0;
            var clip = new MotionRecorder.RecordingClip(new(root.FullName, true,
                History: new(Guid.NewGuid(), "Front door", () => notifications++)), NullLogger<MotionRecorder>.Instance);
            var start = DateTimeOffset.UtcNow;
            var key = new VideoFrame(true, Convert.FromHexString(LiveMp4Tests.Keyframe));
            var delta = new VideoFrame(false, Convert.FromHexString(LiveMp4Tests.DeltaFrame));
            File.WriteAllText(clip.Folder, "Blocks creation of the recording directory");

            clip.Trigger(start);
            clip.Accept(key, start, firstFrame: true, fps: 10);
            Assert.AreEqual(0, notifications);
            File.Delete(clip.Folder);
            clip.Accept(delta, start.AddSeconds(1), firstFrame: false, fps: 10);
            clip.Accept(delta, start.AddSeconds(2), firstFrame: false, fps: 10);

            var staged = MotionRecorder.EnumerateRecordings(clip.Folder, includePartial: false, thumbnails: true).Single();
            CollectionAssert.AreEqual(key.Data, File.ReadAllBytes(staged.FullName));
            Assert.AreEqual(1, notifications);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void LockedDatabaseDoesNotStallRecordingHistoryStaging()
    {
        var root = Directory.CreateTempSubdirectory("HomeAppRecorderTests-");
        try
        {
            var protector = DataProtectionProvider.Create(root).CreateProtector("RecorderTest");
            var database = Path.Combine(root.FullName, "devices.db");
            var store = new DeviceStore(database, protector);
            store.Initialize();
            using var connection = new SqliteConnection($"Data Source={database}");
            connection.Open();
            using var writer = connection.BeginTransaction(deferred: false);
            var action = Guid.NewGuid();
            var clip = new MotionRecorder.RecordingClip(new(root.FullName, true,
                History: new(action, "Front door")), NullLogger<MotionRecorder>.Instance);
            var start = DateTimeOffset.UtcNow;
            var key = new VideoFrame(true, Convert.FromHexString(LiveMp4Tests.Keyframe));
            var elapsed = Stopwatch.StartNew();
            clip.Trigger(start);
            clip.Accept(key, start, firstFrame: true, fps: 10);
            clip.StreamEnded(10);
            Assert.IsLessThan(TimeSpan.FromSeconds(3.2), elapsed.Elapsed);
            Assert.IsNotNull(clip.LastSaved);
            writer.Rollback();
            Assert.HasCount(0, store.RecordingHistory(action, 0));
            PendingRecordingHistory.Retry(clip.Folder, store, action, default);
            var session = store.RecordingHistory(action, 0).Single();
            Assert.AreEqual(start, session.Triggered);
            Assert.HasCount(1, store.RecordingParts(session.Id));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task QueuedMediaRecreatesHistoryAfterRestoringAnOlderBackup()
    {
        var root = Directory.CreateTempSubdirectory("HomeAppRecorderTests-");
        try
        {
            var protector = DataProtectionProvider.Create(root).CreateProtector("RecorderTest");
            var store = new DeviceStore(Path.Combine(root.FullName, "devices.db"), protector);
            store.Initialize();
            var backup = Path.Combine(root.FullName, "backup.db");
            store.Snapshot(backup);
            var action = Guid.NewGuid();
            var clip = new MotionRecorder.RecordingClip(new(root.FullName, true, "Camera/Motion",
                History: new(action, "Front door")), NullLogger<MotionRecorder>.Instance);
            var start = DateTimeOffset.UtcNow;
            var key = new VideoFrame(true, Convert.FromHexString(LiveMp4Tests.Keyframe));
            clip.Trigger(start);
            clip.Accept(key, start, firstFrame: true, fps: 10);
            clip.StreamEnded(10);

            var frame = MotionRecorder.EnumerateRecordings(clip.Folder, includePartial: false, thumbnails: true).Single();
            var video = MotionRecorder.EnumerateRecordings(clip.Folder, includePartial: false).Single();
            PendingRecordingHistory.Retry(clip.Folder, store, action, default);
            var sessionId = store.RecordingHistory(action, 0).Single().Id;
            Assert.HasCount(1, store.RecordingParts(sessionId));
            Assert.HasCount(2, Directory.GetFiles(clip.Folder, "*.history.json"));

            store.Restore(backup);
            Assert.HasCount(0, store.RecordingHistory(action, 0));
            using var uploader = new BlobRecordingUploader(clip.Folder, NullLogger<BlobRecordingUploader>.Instance,
                new SuccessfulUpload(), onUploaded: (file, blob, _) =>
                {
                    PendingRecordingHistory.ReplayMedia(file, store, action);
                    store.CompleteRecordingUpload(action, file.Name, "container", blob);
                    return Task.CompletedTask;
                });
            await uploader.UploadPendingAsync(default);
            Assert.IsFalse(File.Exists(video.FullName));
            Assert.HasCount(1, Directory.GetFiles(clip.Folder, "*.history.json"));
            Assert.AreEqual(video.Name, store.RecordingParts(sessionId).Single().BlobName);

            // Verify the queued thumbnail can restore the session independently of the video.
            store.Restore(backup);
            PendingRecordingHistory.ReplayMedia(frame, store, action);
            store.CompleteThumbnailUpload(action, sessionId, "container", "still.jpg");
            PendingRecordingHistory.DeleteUploadedMedia(frame);
            var session = store.RecordingHistory(action, 0).Single();
            Assert.AreEqual(start, session.Triggered);
            Assert.AreEqual("Front door", session.Camera);
            Assert.AreEqual("Camera/Motion", session.Topic);
            Assert.IsTrue(session.HasThumbnail);
            Assert.IsFalse(File.Exists(frame.FullName));
            Assert.HasCount(0, Directory.GetFiles(clip.Folder, "*.history.json"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class SuccessfulUpload : IRecordingUploadClient
    {
        public Task UploadAsync(string name, Stream content, CancellationToken cancellation) => Task.CompletedTask;
    }
}
