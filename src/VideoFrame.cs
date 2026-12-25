using System.Runtime.CompilerServices;
using System.Threading.Channels;
using RtspClientSharp;
using RtspClientSharp.RawFrames.Video;

namespace HomeApp;

internal readonly record struct VideoFrame(bool Key, byte[] Data)
{
    internal static ConnectionParameters Connection(Uri uri, System.Net.NetworkCredential? credential)
    {
        var connection = credential == null ? new ConnectionParameters(uri) : new ConnectionParameters(uri, credential);
        connection.RequiredTracks = RequiredTracks.Video;
        connection.ConnectTimeout = TimeSpan.FromSeconds(10);
        return connection;
    }

    public static async IAsyncEnumerable<VideoFrame> ReadAsync(ConnectionParameters connection,
        [EnumeratorCancellation] CancellationToken cancellation)
    {
        using var client = new RtspClient(connection);
        var queue = Channel.CreateBounded<VideoFrame>(32);
        client.FrameReceived += (_, frame) =>
        {
            if (frame is not RawH264Frame video) return;
            // RTSP buffers are reused. Keyframes also need the Annex B SPS/PPS headers.
            var key = video as RawH264IFrame;
            byte[] bytes = key == null ? video.FrameSegment.ToArray()
                : [.. key.SpsPpsSegment, .. video.FrameSegment];
            if (!queue.Writer.TryWrite(new VideoFrame(key != null, bytes)))
                queue.Writer.TryComplete(new InvalidDataException("Video consumer fell behind."));
        };
        await client.ConnectAsync(cancellation);
        using var receive = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var incoming = client.ReceiveAsync(receive.Token);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            var started = false;
            while (true)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(started ? 6 : 12));
                var read = queue.Reader.ReadAsync(timeout.Token).AsTask();
                if (await Task.WhenAny(read, incoming) == incoming)
                {
                    await incoming;
                    throw new InvalidDataException("Stream ended.");
                }
                var frame = await read;
                started |= frame.Key;
                yield return frame;
            }
        }
        finally
        {
            receive.Cancel();
            try { await incoming; }
            catch (OperationCanceledException) when (receive.IsCancellationRequested) { }
        }
    }
}
