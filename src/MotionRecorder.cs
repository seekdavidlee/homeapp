using System.Security.Authentication;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using System.Xml;
using RtspClientSharp.Rtsp;
using SharpMP4.Builders;
using SharpMP4.Tracks;

namespace HomeApp;

internal sealed class MotionRecorder(OnvifClient camera, DoorbellMonitor monitor,
    ILogger<MotionRecorder> logger, string videos, bool uploadEnabled) : BackgroundService
{
    private readonly List<(DateTimeOffset Received, byte[] Data)> frames = [];
    private long motionTicks;
    private int bytes, part, fps, lastKey;
    private string? visit;
    private DateTimeOffset quietUntil, segmentStart;
    public string Folder { get; } = Path.IsPathFullyQualified(videos) ? Path.Combine(videos, "HomeApp") : "";
    public string Status { get; private set; } = "Connecting to recording stream";
    public string? LastSaved { get; private set; }
    public string? StorageError { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (Folder.Length == 0)
        {
            Status = "Recording disabled: configure an absolute recordings root or make the Videos folder available.";
            logger.LogError("{Status}", Status);
            return;
        }
        monitor.MotionDetected += OnMotion;
        try
        {
            await Task.WhenAll(RecordAsync(stoppingToken), CleanupAsync(stoppingToken));
        }
        finally
        {
            monitor.MotionDetected -= OnMotion;
        }
    }

    private void OnMotion(DateTimeOffset time) => Interlocked.Exchange(ref motionTicks, time.UtcTicks);

    private async Task RecordAsync(CancellationToken cancellation)
    {
        var schema = OnvifClient.Schema;
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                var services = await camera.GetCapabilitiesAsync();
                var profiles = await camera.GetProfilesAsync(services);
                var profile = profiles.Where(p => p.Element(schema + "VideoEncoderConfiguration")?
                    .Element(schema + "Encoding")?.Value == "H264")
                    .OrderByDescending(p => p.Element(schema + "Name")?.Value == "mainStream").FirstOrDefault();
                var token = profile?.Attribute("token")?.Value;
                if (string.IsNullOrWhiteSpace(token)) throw new InvalidDataException("No H.264 recording profile.");
                var rate = profile?.Element(schema + "VideoEncoderConfiguration")?.Element(schema + "RateControl");
                if (!int.TryParse(rate?.Element(schema + "FrameRateLimit")?.Value, out fps) || fps <= 0)
                    throw new InvalidDataException("No recording frame rate.");
                var connection = await camera.GetVideoConnectionAsync(services, token);
                var waitingForKey = true;
                await foreach (var frame in VideoFrame.ReadAsync(connection, cancellation))
                {
                    if (waitingForKey && !frame.Key) continue;
                    Accept(frame, DateTimeOffset.UtcNow, waitingForKey);
                    waitingForKey = false;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or XmlException
                or OperationCanceledException or RtspClientException or InvalidCredentialException
                or ChannelClosedException or TimeoutException or IOException)
            {
                if (!cancellation.IsCancellationRequested)
                    logger.LogWarning("Recording stream interrupted ({Reason}); retrying in 5 seconds", ex.GetType().Name);
            }
            finally
            {
                // Motion can arrive just after the final frame when a button press cuts power.
                ApplyMotion();
                FinishPart();
                Status = visit == null ? "Recording stream offline. Retrying." : "Visit paused. Waiting for video.";
            }
            await Task.Delay(TimeSpan.FromSeconds(5), cancellation);
        }
    }

    private void ApplyMotion()
    {
        var ticks = Interlocked.Exchange(ref motionTicks, 0);
        if (ticks == 0) return;
        var motion = new DateTimeOffset(ticks, TimeSpan.Zero);
        if (visit == null)
        {
            visit = $"HomeApp-{motion.ToLocalTime():yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
            part = 0;
        }
        quietUntil = motion.AddSeconds(30);
    }

    private void Accept(VideoFrame frame, DateTimeOffset now, bool firstFrame)
    {
        ApplyMotion();
        if (firstFrame && visit != null) quietUntil = now.AddSeconds(30);
        if (visit != null && now >= quietUntil)
        {
            // A second visit can begin before the next keyframe.
            var preRoll = frames.GetRange(lastKey, frames.Count - lastKey);
            FinishPart();
            visit = null;
            frames.AddRange(preRoll);
            bytes = frames.Sum(frame => frame.Data.Length);
        }

        // Keep a decodable pre-roll from the last keyframe. Split long visits only at keyframes.
        if (frame.Key && (visit == null || now - segmentStart >= TimeSpan.FromMinutes(2)))
            FinishPart();
        if (bytes + frame.Data.Length > 64 * 1024 * 1024)
            FinishPart();
        if (frames.Count == 0)
        {
            if (!frame.Key)
            {
                Status = "Waiting for a video keyframe";
                return;
            }
            segmentStart = now;
        }
        if (frame.Key) lastKey = frames.Count;
        frames.Add((now, frame.Data));
        bytes += frame.Data.Length;
        Status = visit == null ? "Ready for motion" : "Recording motion";
    }

    private void FinishPart()
    {
        if (frames.Count == 0) return;
        try
        {
            if (visit == null) return;
            Directory.CreateDirectory(Folder);
            var name = $"{visit}-part{++part:D3}.mp4";
            var destination = Path.Combine(Folder, name);
            using (var file = new FileStream(destination + ".partial", FileMode.CreateNew, FileAccess.Write))
            using (var track = new H264Track { TimescaleOverride = 90000, FrameTickOverride = 90000 / fps })
            using (var builder = new Mp4Builder(new SingleStreamOutput(file)))
            {
                builder.AddTrack(track);
                // The advertised frame rate is a limit. Preserve real elapsed time when delivery slows.
                for (var i = 0; i < frames.Count; i++)
                {
                    var duration = i + 1 == frames.Count ? track.FrameTickOverride :
                        (int)Math.Clamp((frames[i + 1].Received - frames[i].Received).TotalSeconds * 90000, 1, 900000);
                    builder.ProcessAnnexBTrackSample(track.TrackID, frames[i].Data, duration);
                }
                builder.FinalizeMedia();
            }
            File.Move(destination + ".partial", destination);
            LastSaved = name;
            StorageError = null;
            logger.LogInformation("Saved motion recording {Name}", name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or ArgumentException or NotSupportedException or OverflowException)
        {
            StorageError = "Could not save a recording. Check storage and the HomeApp console.";
            logger.LogError(ex, "Failed to finalize recording");
        }
        finally
        {
            frames.Clear();
            lastKey = 0;
            bytes = 0;
        }
    }

    private async Task CleanupAsync(CancellationToken cancellation)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                RemoveExpired(DateTime.UtcNow.AddDays(-7));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StorageError = "Recording cleanup failed. Check the HomeApp console.";
                logger.LogError(ex, "Could not clean up old recordings");
            }
        } while (await timer.WaitForNextTickAsync(cancellation));
    }

    private void RemoveExpired(DateTime cutoff)
    {
        foreach (var file in EnumerateRecordings(Folder, includePartial: true))
            if (file.LastWriteTimeUtc < cutoff &&
                (!uploadEnabled || file.Name.EndsWith(".partial", StringComparison.Ordinal)))
                file.Delete();
    }

    internal static IEnumerable<FileInfo> EnumerateRecordings(string folder, bool includePartial)
    {
        if (!Directory.Exists(folder)) yield break;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("HomeApp-*", options))
        {
            var name = file.Name;
            if (includePartial && name.EndsWith(".partial", StringComparison.Ordinal))
                name = name[..^".partial".Length];
            if (Regex.IsMatch(name, @"\AHomeApp-\d{8}-\d{6}-[a-f0-9]{32}-part\d{3,}\.mp4\z"))
                yield return file;
        }
    }
}
