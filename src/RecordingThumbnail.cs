using System.ComponentModel;
using System.Diagnostics;

namespace HomeApp;

internal static class RecordingThumbnail
{
    internal static Task<byte[]?> CreateAsync(FileInfo frame, ILogger logger, CancellationToken cancellation) =>
        DecodeAsync(frame, null, logger, cancellation);

    internal static async Task<byte[]> SampleAsync(VideoFrame[] frames, ILogger logger, CancellationToken cancellation)
    {
        var jpeg = await DecodeAsync(null, frames, logger, cancellation);
        return jpeg is { Length: <= 2_000_000 } ? jpeg : throw new InvalidDataException("Invalid RTSP sample.");
    }

    private static async Task<byte[]?> DecodeAsync(FileInfo? frame, VideoFrame[]? frames, ILogger logger, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var decoder = new Process
        {
            StartInfo = new("ffmpeg") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = frames != null }
        };
        var filter = frames == null ? "scale=320:180:force_original_aspect_ratio=decrease" :
            $"select=eq(n\\,{frames.Length - 1}),scale=960:540:force_original_aspect_ratio=decrease";
        foreach (var argument in new[] { "-nostdin", "-loglevel", "quiet", "-threads", "1", "-f", "h264", "-i", frame?.FullName ?? "pipe:0",
            "-map", "0:v:0", "-frames:v", "1", "-filter_threads", "1", "-vf",
            filter, "-f", "image2pipe", "-c:v", "mjpeg", "pipe:1" })
            decoder.StartInfo.ArgumentList.Add(argument);

        try
        {
            decoder.Start();
            try
            {
                using var image = new MemoryStream();
                if (frames != null)
                {
                    await using var input = decoder.StandardInput.BaseStream;
                    foreach (var item in frames) await input.WriteAsync(item.Data, timeout.Token);
                }
                await decoder.StandardOutput.BaseStream.CopyToAsync(image, timeout.Token);
                await decoder.WaitForExitAsync(timeout.Token);
                if (decoder.ExitCode == 0 && image.Length > 0) return image.ToArray();
                logger.LogWarning("FFmpeg could not extract a still from {Recording} (exit {Code})", frame?.Name ?? "RTSP", decoder.ExitCode);
            }
            finally
            {
                if (!decoder.HasExited)
                {
                    try { decoder.Kill(); }
                    catch (InvalidOperationException) when (decoder.HasExited) { }
                    await decoder.WaitForExitAsync();
                }
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            logger.LogWarning("Thumbnail extraction timed out for {Recording}", frame?.Name ?? "RTSP");
        }
        catch (Win32Exception ex)
        {
            throw new IOException("Could not run FFmpeg. Check that it is installed on HomeApp's PATH.", ex);
        }
        return null;
    }
}
