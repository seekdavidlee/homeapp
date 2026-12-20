using System.Security.Authentication;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using RtspClientSharp.Rtsp;
using SharpMP4.Builders;
using SharpMP4.Tracks;

namespace HomeApp;

internal sealed record RecordingTarget(string VideosRoot, bool UploadEnabled, string? Topic = null,
    int QuietSeconds = RecordingActionBinding.DefaultQuietSeconds, RecordingHistoryTarget? History = null);

internal sealed record RecordingHistoryTarget(DeviceStore Store, Guid ActionId, string Camera, Action? ThumbnailReady = null);

internal sealed class MotionRecorder(OnvifClient camera, DoorbellMonitor monitor,
    ILogger<MotionRecorder> logger, IReadOnlyList<RecordingTarget> targets) : BackgroundService
{
    internal const string TrackedPrefix = "HomeApp-History-";
    private readonly RecordingClip[] clips = targets.Select(target => new RecordingClip(target, logger)).ToArray();

    internal static string RecordingFolder(string videos) =>
        Path.IsPathFullyQualified(videos) ? Path.Combine(videos, "HomeApp") : "";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var active = clips.Where(clip => clip.Folder.Length != 0).ToArray();
        if (active.Length == 0) return;
        var motion = active.Where(clip => clip.Topic == null).ToArray();
        var topics = active.Where(clip => clip.Topic != null).ToArray();
        void OnMotion(DateTimeOffset time)
        {
            foreach (var clip in motion) clip.Trigger(time);
        }
        void OnNotification(DateTimeOffset time, XElement message)
        {
            foreach (var clip in topics)
                if (DoorbellMonitor.MatchesTopic(message, clip.Topic!)) clip.Trigger(time);
        }

        if (motion.Length != 0) monitor.MotionDetected += OnMotion;
        if (topics.Length != 0) monitor.NotificationReceived += OnNotification;
        try
        {
            await Task.WhenAll(active.Select(clip => clip.CleanupAsync(stoppingToken))
                .Append(RecordAsync(active, stoppingToken)));
        }
        finally
        {
            monitor.MotionDetected -= OnMotion;
            monitor.NotificationReceived -= OnNotification;
        }
    }

    private async Task RecordAsync(RecordingClip[] active, CancellationToken cancellation)
    {
        var schema = OnvifClient.Schema;
        while (!cancellation.IsCancellationRequested)
        {
            var fps = 0;
            try
            {
                var services = await camera.GetCapabilitiesAsync(cancellation);
                var profiles = await camera.GetProfilesAsync(services, cancellation);
                var profile = profiles.Where(p => p.Element(schema + "VideoEncoderConfiguration")?
                    .Element(schema + "Encoding")?.Value == "H264")
                    .OrderByDescending(p => p.Element(schema + "Name")?.Value == "mainStream").FirstOrDefault();
                var token = profile?.Attribute("token")?.Value;
                if (string.IsNullOrWhiteSpace(token)) throw new InvalidDataException("No H.264 recording profile.");
                var rate = profile?.Element(schema + "VideoEncoderConfiguration")?.Element(schema + "RateControl");
                if (!int.TryParse(rate?.Element(schema + "FrameRateLimit")?.Value, out fps) || fps <= 0)
                    throw new InvalidDataException("No recording frame rate.");
                var connection = await camera.GetVideoConnectionAsync(services, token, cancellation);
                var waitingForKey = true;
                await foreach (var frame in VideoFrame.ReadAsync(connection, cancellation))
                {
                    if (waitingForKey && !frame.Key) continue;
                    var now = DateTimeOffset.UtcNow;
                    foreach (var clip in active) clip.Accept(frame, now, waitingForKey, fps);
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
                foreach (var clip in active) clip.StreamEnded(fps);
            }
            await Task.Delay(TimeSpan.FromSeconds(5), cancellation);
        }
    }

    internal sealed class RecordingClip
    {
        private readonly RecordingTarget target;
        private readonly ILogger<MotionRecorder> logger;
        private readonly List<(DateTimeOffset Received, byte[] Data)> frames = [];
        private readonly object triggerLock = new();
        private DateTimeOffset? firstTrigger, latestTrigger;
        private int bytes, part, lastKey;
        private string? visit;
        private PendingRecordingHistory? pendingSession;
        private bool sessionSaved, thumbnailStaged;
        private DateTimeOffset quietUntil, segmentStart;

        internal RecordingClip(RecordingTarget target, ILogger<MotionRecorder> logger)
        {
            this.target = target;
            this.logger = logger;
            Folder = RecordingFolder(target.VideosRoot);
            if (Folder.Length != 0) return;
            Status = "Recording disabled: configure an absolute recordings root or make the Videos folder available.";
            logger.LogError("{Status}", Status);
        }

        internal string? Topic => target.Topic;
        internal string Folder { get; }
        internal string Status { get; private set; } = "Connecting to recording stream";
        internal string? LastSaved { get; private set; }
        internal string? StorageError { get; private set; }

        internal void Trigger(DateTimeOffset time)
        {
            lock (triggerLock)
            {
                firstTrigger ??= time;
                latestTrigger = time;
            }
        }

        internal void StreamEnded(int fps)
        {
            // Motion can arrive just after the final frame when a button press cuts power.
            ApplyTrigger(fps);
            FinishPart(fps);
            Status = visit == null ? "Recording stream offline. Retrying." : "Visit paused. Waiting for video.";
        }

        private void ApplyTrigger(int fps)
        {
            DateTimeOffset first, motion;
            lock (triggerLock)
            {
                if (firstTrigger is not { } start || latestTrigger is not { } latest) return;
                first = start;
                motion = latest;
                firstTrigger = latestTrigger = null;
            }
            if (visit != null && first >= quietUntil)
                FinishVisit(fps);
            if (visit == null)
            {
                var prefix = target.History == null ? "HomeApp-" : TrackedPrefix;
                visit = $"{prefix}{first.ToLocalTime():yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
                part = 0;
                sessionSaved = false;
                thumbnailStaged = false;
                if (target.History is { } history)
                {
                    pendingSession = new(visit, history.ActionId, history.Camera, Topic ?? "Motion", first);
                    TrySaveSession();
                }
            }
            quietUntil = motion.AddSeconds(target.QuietSeconds);
        }

        internal void Accept(VideoFrame frame, DateTimeOffset now, bool firstFrame, int fps)
        {
            ApplyTrigger(fps);
            if (firstFrame && visit != null) quietUntil = now.AddSeconds(target.QuietSeconds);
            if (visit != null && now >= quietUntil)
                FinishVisit(fps);

            // Keep a decodable pre-roll from the last keyframe. Split long visits only at keyframes.
            if (frame.Key && (visit == null || now - segmentStart >= TimeSpan.FromMinutes(5)))
                FinishPart(fps);
            if (bytes + frame.Data.Length > 64 * 1024 * 1024)
                FinishPart(fps);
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
            StageThumbnail();
            Status = Topic == null
                ? visit == null ? "Ready for motion" : "Recording motion"
                : visit == null ? "Ready for ONVIF event" : "Recording ONVIF event";
        }

        private void FinishVisit(int fps)
        {
            // A second visit can begin before the next keyframe.
            var preRoll = frames.GetRange(lastKey, frames.Count - lastKey);
            FinishPart(fps);
            visit = null;
            frames.AddRange(preRoll);
            bytes = frames.Sum(frame => frame.Data.Length);
            if (frames.Count != 0) segmentStart = frames[0].Received;
        }

        private void StageThumbnail()
        {
            if (visit == null || thumbnailStaged || frames.Count == 0 || target.History is not { } history) return;
            try
            {
                if (!TrySaveSession()) return;
                Directory.CreateDirectory(Folder);
                var path = Path.Combine(Folder, $"{visit}.h264");
                File.WriteAllBytes(path + ".partial", frames[0].Data);
                File.Move(path + ".partial", path);
                thumbnailStaged = true;
                history.ThumbnailReady?.Invoke();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not stage a still for recording {Session}", visit);
            }
        }

        private void FinishPart(int fps)
        {
            if (frames.Count == 0) return;
            PendingRecordingHistory? partHistory = null;
            try
            {
                if (visit == null) return;
                StageThumbnail();
                var name = $"{visit}-part{++part:D3}.mp4";
                if (pendingSession != null)
                    partHistory = pendingSession with { Part = part, FileName = name };
                Directory.CreateDirectory(Folder);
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
                if (partHistory != null) SaveHistory(partHistory);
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
                if (partHistory != null)
                {
                    try { SaveHistory(partHistory with { Unavailable = true }); }
                    catch (Exception historyError) when (historyError is IOException or UnauthorizedAccessException)
                    {
                        logger.LogError(historyError, "Could not retain history for failed recording part {File}", partHistory.FileName);
                    }
                }
            }
            finally
            {
                frames.Clear();
                lastKey = 0;
                bytes = 0;
            }
        }

        private bool TrySaveSession()
        {
            if (sessionSaved || pendingSession == null) return true;
            try
            {
                SaveHistory(pendingSession);
                sessionSaved = true;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Could not retain recording history for {Session}", visit);
                return false;
            }
        }

        private void SaveHistory(PendingRecordingHistory entry)
        {
            if (target.History is not { } history) return;
            try { entry.Save(history.Store); }
            catch (SqliteException ex)
            {
                logger.LogWarning(ex, "Recording history for {Session} will be retried", entry.Session);
                entry.Stage(Folder);
            }
        }

        internal async Task CleanupAsync(CancellationToken cancellation)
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
            foreach (var file in EnumerateRecordings(Folder, includePartial: true)
                .Concat(EnumerateRecordings(Folder, includePartial: true, thumbnails: true)))
                if (file.LastWriteTimeUtc < cutoff &&
                    (!target.UploadEnabled || file.Name.EndsWith(".partial", StringComparison.Ordinal)))
                    file.Delete();
        }
    }

    internal static IEnumerable<FileInfo> EnumerateRecordings(string folder, bool includePartial, bool thumbnails = false)
    {
        if (!Directory.Exists(folder)) yield break;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        var pattern = thumbnails ? @"\AHomeApp-(?:History-)?\d{8}-\d{6}-[a-f0-9]{32}\.h264\z"
            : @"\AHomeApp-(?:History-)?\d{8}-\d{6}-[a-f0-9]{32}-part\d{3,}\.mp4\z";
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles(thumbnails ? "HomeApp-*.h264*" : "HomeApp-*.mp4*", options))
        {
            var name = file.Name;
            if (includePartial && name.EndsWith(".partial", StringComparison.Ordinal))
                name = name[..^".partial".Length];
            if (Regex.IsMatch(name, pattern))
                yield return file;
        }
    }
}
