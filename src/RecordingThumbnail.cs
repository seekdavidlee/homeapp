using System.ComponentModel;
using System.Diagnostics;

namespace HomeApp;

internal static class RecordingThumbnail
{
    internal static async Task<byte[]?> CreateAsync(FileInfo frame, ILogger logger, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var decoder = new Process
        {
            StartInfo = new("ffmpeg") { UseShellExecute = false, RedirectStandardOutput = true }
        };
        foreach (var argument in new[] { "-nostdin", "-loglevel", "quiet", "-threads", "1", "-f", "h264", "-i", frame.FullName,
            "-map", "0:v:0", "-frames:v", "1", "-filter_threads", "1", "-vf",
            "scale=320:180:force_original_aspect_ratio=decrease", "-f", "image2pipe", "-c:v", "mjpeg", "pipe:1" })
            decoder.StartInfo.ArgumentList.Add(argument);

        try
        {
            decoder.Start();
            try
            {
                using var image = new MemoryStream();
                await decoder.StandardOutput.BaseStream.CopyToAsync(image, timeout.Token);
                await decoder.WaitForExitAsync(timeout.Token);
                if (decoder.ExitCode == 0 && image.Length > 0) return image.ToArray();
                logger.LogWarning("FFmpeg could not extract a still from {Recording} (exit {Code})", frame.Name, decoder.ExitCode);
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
            logger.LogWarning("Thumbnail extraction timed out for {Recording}", frame.Name);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            logger.LogWarning(ex, "Could not extract a still from {Recording}. Check that FFmpeg is installed.", frame.Name);
        }
        return null;
    }
}
