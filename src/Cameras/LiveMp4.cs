using System.Diagnostics;
using SharpMP4.Builders;
using SharpMP4.Tracks;

namespace HomeApp;

internal sealed class LiveMp4 : IDisposable
{
    private readonly MemoryStream output = new();
    private readonly H264Track track = new() { TimescaleOverride = 90000, FrameTickOverride = 3000 };
    private readonly FragmentedMp4Builder builder;
    private (VideoFrame Frame, long Timestamp)? pending;
    private int bufferedBytes;

    public LiveMp4()
    {
        builder = new FragmentedMp4Builder(new SingleStreamOutput(output), 0,
            appendMovieFragmentRandomAccessBox: false);
        builder.AddTrack(track);
    }

    public string Codec { get; private set; } = "";

    public byte[]? Push(VideoFrame frame, long timestamp)
    {
        if (pending is not { } previous)
        {
            if (!frame.Key) return null;
            Codec = ReadCodec(frame.Data);
        }
        else
        {
            var duration = (int)Math.Clamp(
                Stopwatch.GetElapsedTime(previous.Timestamp, timestamp).TotalSeconds * 90000, 1, 900000);
            builder.ProcessAnnexBTrackSample(track.TrackID, previous.Frame.Data, duration);
        }

        pending = (frame, timestamp);
        if (output.Length != 0)
        {
            var segment = output.ToArray();
            output.SetLength(0);
            bufferedBytes = 0;
            return segment;
        }

        bufferedBytes += frame.Data.Length;
        if (bufferedBytes > 16 * 1024 * 1024)
            throw new InvalidDataException("No MP4 fragment within the live video buffer limit.");
        return null;
    }

    private static string ReadCodec(byte[] bytes)
    {
        for (var i = 3; i + 3 < bytes.Length; i++)
            if ((bytes[i] & 31) == 7 && bytes[i - 1] == 1 && bytes[i - 2] == 0 && bytes[i - 3] == 0)
                return $"avc1.{Convert.ToHexString(bytes.AsSpan(i + 1, 3))}";
        throw new InvalidDataException("Missing H.264 sequence header.");
    }

    public void Dispose()
    {
        builder.Dispose();
        track.Dispose();
        output.Dispose();
    }
}
