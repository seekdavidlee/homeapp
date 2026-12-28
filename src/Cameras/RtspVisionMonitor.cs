using System.Security.Authentication;
using System.Threading.Channels;
using RtspClientSharp;
using RtspClientSharp.Rtsp;

namespace HomeApp;

internal sealed class RtspVisionMonitor(Device device, IReadOnlyList<RecordingActionBinding> bindings,
    ConnectionParameters connection, ILogger<MotionRecorder> logger, Func<RecordingActionBinding, RecordingTarget> target,
    Func<VideoFrame[], CancellationToken, Task<VisionDetection[]?>> detect, Action<RecordingActionBinding> runBrowser,
    Action<string> report, Action<DateTimeOffset, string> motion) : BackgroundService
{
    private volatile int confidence = device.PersonConfidence;
    private readonly Dictionary<Guid, MotionRecorder.RecordingClip> clips = bindings.Where(b => b.RecordsVideo)
        .ToDictionary(b => b.ActionId, b => new MotionRecorder.RecordingClip(target(b), logger));
    private bool active;
    private readonly List<VideoFrame> group = [];
    private readonly List<(VideoFrame Frame, DateTimeOffset Time)> held = [];
    private Task<VisionDetection[]?>? pending;
    private DateTimeOffset nextSample;
    private int groupBytes, heldBytes;
    private const int MaxBytes = 64 * 1024 * 1024;
    // The MP4 writer uses actual elapsed times except for the last frame.
    private const int NominalFps = 30;

    internal bool Refresh(Device current, IReadOnlyList<RecordingActionBinding> actions)
    {
        if (device with { PersonConfidence = current.PersonConfidence } != current || !bindings.SequenceEqual(actions))
            return false;
        confidence = current.PersonConfidence;
        return true;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(clips.Values.Select(clip => clip.CleanupAsync(stoppingToken)).Append(ReadAsync(stoppingToken)));

    private async Task ReadAsync(CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                await foreach (var frame in VideoFrame.ReadAsync(connection, cancellation))
                    await AcceptAsync(frame, DateTimeOffset.UtcNow, cancellation);
            }
            catch (Exception ex) when (ex is RtspClientException or InvalidCredentialException or ChannelClosedException
                or TimeoutException or IOException or InvalidDataException or OperationCanceledException or System.Net.Sockets.SocketException)
            {
                if (!cancellation.IsCancellationRequested)
                    report($"Vision RTSP stream interrupted ({ex.GetType().Name}). Retrying in 5 seconds.");
            }
            finally
            {
                await ResolveAsync(cancellation);
                foreach (var clip in clips.Values) clip.StreamEnded(NominalFps);
                group.Clear();
                groupBytes = 0;
            }
            await Task.Delay(TimeSpan.FromSeconds(5), cancellation);
        }
    }

    internal async ValueTask AcceptAsync(VideoFrame frame, DateTimeOffset now, CancellationToken cancellation)
    {
        if (frame.Key)
        {
            group.Clear();
            groupBytes = 0;
        }
        if (group.Count == 0 && !frame.Key && groupBytes == 0) return;
        if (groupBytes + frame.Data.Length > MaxBytes)
        {
            if (group.Count != 0) report("Vision sample too large. Waiting for the next keyframe.");
            group.Clear();
            groupBytes = MaxBytes;
        }
        else
        {
            group.Add(frame);
            groupBytes += frame.Data.Length;
        }

        if (pending != null && (pending.IsCompleted || heldBytes + frame.Data.Length > MaxBytes))
            await ResolveAsync(cancellation);

        if (pending == null && now >= nextSample && group.Count > 0)
        {
            foreach (var clip in clips.Values) clip.FinishIfExpired(now, NominalFps);
            if (!clips.Values.Any(clip => clip.Recording))
            {
                nextSample = now.AddSeconds(2);
                pending = detect(group.ToArray(), cancellation);
            }
        }
        if (pending == null)
        {
            Feed(frame, now);
            return;
        }

        // Hold the sampled frame and successors so the recorder retains its pre-roll
        // and uses the original event time, even across a keyframe during inference.
        held.Add((frame, now));
        heldBytes += frame.Data.Length;
        if (pending.IsCompleted) await ResolveAsync(cancellation);
    }

    private async ValueTask ResolveAsync(CancellationToken cancellation)
    {
        if (pending == null) return;
        var result = await pending;
        pending = null;
        if (result != null && !cancellation.IsCancellationRequested)
        {
            var time = held[0].Time;
            var threshold = confidence / 100d;
            var detected = result.Any(d => d.Label == "person" && d.Confidence >= threshold);
            if (detected)
            {
                foreach (var clip in clips.Values) clip.Trigger(time);
                if (!active)
                    foreach (var binding in bindings.Where(b => !b.RecordsVideo)) runBrowser(binding);
            }
            if (active != detected)
                motion(time, detected ? "Person detected" : "Person no longer detected");
            active = detected;
        }
        foreach (var (frame, time) in held) Feed(frame, time);
        held.Clear();
        heldBytes = 0;
    }

    private void Feed(VideoFrame frame, DateTimeOffset now)
    {
        foreach (var clip in clips.Values) clip.Accept(frame, now, firstFrame: false, fps: NominalFps);
    }
}
