using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using HomeApp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class LiveMp4Tests
{
    private const string Headers = "000000016742C00AD9097E5C0440000003004000000503C489920000000168CB83CB20";
    internal const string Keyframe = Headers + "0000016588840FF118A00026FB1C000470638000AB949D75E0";
    internal const string DeltaFrame = "000001419A381DE580";

    [TestMethod]
    public void StartsAtAKeyframeAndEmitsAnInitializationSegmentOnlyOnce()
    {
        using var live = new LiveMp4();
        // A generated 32x24 baseline-profile stream with a keyframe every two pictures.
        string[] samples = [
            Keyframe, DeltaFrame,
            Headers + "000001658882010F118A000284B1C00047D638000B0849D75E", DeltaFrame,
            Headers + "000001658884043C4628000A12C700011F58E0002C21275D78", DeltaFrame,
            Headers + "000001658882010F118A000284B1C00047D638000B0849D75E", "000001419A381BE580"
        ];
        var tick = Stopwatch.Frequency / 10;

        Assert.IsNull(live.Push(new VideoFrame(false, []), 0));
        var segments = new List<byte[]>();
        for (var i = 0; i < samples.Length; i++)
            if (live.Push(new VideoFrame(i % 2 == 0, Convert.FromHexString(samples[i])), (i + 1) * tick) is { } segment)
                segments.Add(segment);

        Assert.AreEqual("avc1.42C00A", live.Codec);
        Assert.IsTrue(segments.Count >= 2, "Expected multiple fragments before the stream ends.");
        CollectionAssert.AreEqual(new[] { "ftyp", "moov", "moof", "mdat" }, BoxTypes(segments[0]));
        foreach (var segment in segments.Skip(1))
            CollectionAssert.AreEqual(new[] { "moof", "mdat" }, BoxTypes(segment));
    }

    [TestMethod]
    public void RejectsAKeyframeWithoutCodecConfiguration()
    {
        using var live = new LiveMp4();
        Assert.ThrowsExactly<InvalidDataException>(() => live.Push(new VideoFrame(true, [0, 0, 1, 0x65]), 0));
    }

    private static string[] BoxTypes(byte[] segment)
    {
        var types = new List<string>();
        for (var offset = 0; offset < segment.Length;)
        {
            var size = BinaryPrimitives.ReadInt32BigEndian(segment.AsSpan(offset));
            Assert.IsTrue(size >= 8 && size <= segment.Length - offset, "Expected a complete MP4 box.");
            types.Add(Encoding.ASCII.GetString(segment, offset + 4, 4));
            offset += size;
        }
        return [..types];
    }
}
