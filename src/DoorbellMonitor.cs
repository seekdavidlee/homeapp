using System.Xml;
using System.Xml.Linq;

namespace HomeApp;

internal sealed class DoorbellMonitor(OnvifClient camera, ILogger<DoorbellMonitor> logger, bool chimeEnabled = true) : BackgroundService
{
    private readonly PressDetector detector = new();
    public event Action<string?, XElement?>? Updated;
    public event Action<DateTimeOffset>? MotionDetected;
    internal event Action<DateTimeOffset, XElement>? NotificationReceived;
    private long lastCheckTicks, lastPullTicks;
    public DateTimeOffset? LastCheck => LocalTime(Interlocked.Read(ref lastCheckTicks));
    public DateTimeOffset? LastPull => LocalTime(Interlocked.Read(ref lastPullTicks));
    private static DateTimeOffset? LocalTime(long ticks) =>
        ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero).ToLocalTime();
    public bool CheckFailed { get; private set; }
    public string EventStatus { get; private set; } = "Waiting for camera";
    public string ChimeStatus { get; private set; } = "Waiting for motion followed by a camera outage.";

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(CheckCameraAsync(stoppingToken), MonitorEventsAsync(stoppingToken));

    private async Task CheckCameraAsync(CancellationToken cancellation)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                await camera.GetDeviceInformationAsync(timeout.Token);
                var recovered = CheckFailed;
                Interlocked.Exchange(ref lastCheckTicks, DateTimeOffset.UtcNow.UtcTicks);
                CheckFailed = false;
                Updated?.Invoke(recovered ? "Camera check recovered" : null, null);
            }
            catch (Exception ex) when (CameraError(ex))
            {
                if (cancellation.IsCancellationRequested) return;
                if (CheckFailed) continue;
                CheckFailed = true;
                Updated?.Invoke($"Camera check failed. Last success: {LastCheck:HH:mm:ss.fff}", null);
                var lostConnection = ex is OperationCanceledException or HttpRequestException { StatusCode: null };
                if (!chimeEnabled || !lostConnection || LastCheck == null || !detector.ShouldRing(DateTimeOffset.Now)) continue;

                var alert = $"Possible doorbell press at {DateTimeOffset.Now:HH:mm:ss}";
                ChimeStatus = alert;
                logger.LogInformation("{Alert}", alert);
                Updated?.Invoke(alert, null);
                if (!await DoorbellChime.PlayAsync())
                {
                    ChimeStatus = $"{alert}. Windows audio playback failed.";
                    logger.LogError("Doorbell chime playback failed");
                    Updated?.Invoke(ChimeStatus, null);
                }
            }
        } while (await timer.WaitForNextTickAsync(cancellation));
    }

    private async Task MonitorEventsAsync(CancellationToken cancellation)
    {
        var interrupted = false;
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                EventStatus = "Subscribing to camera events";
                Updated?.Invoke(null, null);
                var services = await camera.GetCapabilitiesAsync(cancellation);
                await foreach (var result in camera.WatchEventsAsync(services, cancellation))
                {
                    var received = DateTimeOffset.UtcNow;
                    Interlocked.Exchange(ref lastPullTicks, received.UtcTicks);
                    EventStatus = "Listening for camera events";
                    foreach (var message in Notifications(result))
                    {
                        NotificationReceived?.Invoke(received, message);
                        if (MotionState(message) != MotionEvent.Active) continue;
                        detector.Motion(received);
                        MotionDetected?.Invoke(received);
                    }
                    Updated?.Invoke(interrupted ? "Event subscription recovered" : null, result);
                    interrupted = false;
                }
            }
            catch (Exception ex) when (CameraError(ex))
            {
                if (cancellation.IsCancellationRequested) return;
                EventStatus = "Events unavailable. Retrying in 5 seconds";
                if (!interrupted) logger.LogWarning("Doorbell event subscription unavailable: {Error}", ex.GetType().Name);
                Updated?.Invoke(interrupted ? null : $"Event stream interrupted. Last response: {LastPull:HH:mm:ss.fff}", null);
                interrupted = true;
                await Task.Delay(TimeSpan.FromSeconds(5), cancellation);
            }
        }
    }

    public static IEnumerable<XElement> Notifications(XElement result) =>
        result.Elements().Where(e => e.Name.LocalName == "NotificationMessage");

    internal static string? Topic(XElement message) =>
        message.Elements().FirstOrDefault(e => e.Name.LocalName == "Topic")?.Value.Trim();

    internal static bool MatchesTopic(XElement message, string topic) =>
        string.Equals(Topic(message), topic, StringComparison.Ordinal) &&
        message.Descendants(OnvifClient.Schema + "Message").FirstOrDefault()?.Attribute("PropertyOperation")?.Value
            is not ("Initialized" or "Deleted");

    internal enum MotionEvent { Active, Ended, Update }

    public static MotionEvent? MotionState(XElement message)
    {
        var topic = Topic(message);
        if (topic?.EndsWith("/MotionAlarm") != true && topic?.EndsWith("/Motion") != true) return null;
        var schema = OnvifClient.Schema;
        var data = message.Descendants(schema + "Message").FirstOrDefault();
        if (data?.Attribute("PropertyOperation")?.Value is "Initialized" or "Deleted") return null;
        var state = data?.Element(schema + "Data")?.Elements(schema + "SimpleItem")
            .FirstOrDefault(e => (string?)e.Attribute("Name") is "IsMotion" or "State" or "Motion")?.Attribute("Value")?.Value;
        return state?.ToLowerInvariant() switch
        {
            "false" or "0" => MotionEvent.Ended,
            "true" or "1" => MotionEvent.Active,
            _ => MotionEvent.Update
        };
    }

    private static bool CameraError(Exception ex) =>
        ex is HttpRequestException or InvalidDataException or XmlException or OperationCanceledException;
}

internal sealed class PressDetector
{
    private long lastMotion;
    private DateTimeOffset? lastRing;

    public void Motion(DateTimeOffset now) => Interlocked.Exchange(ref lastMotion, now.UtcTicks);

    public bool ShouldRing(DateTimeOffset now)
    {
        var elapsed = now.UtcTicks - Interlocked.Read(ref lastMotion);
        if (elapsed < 0 || elapsed > TimeSpan.FromSeconds(15).Ticks ||
            now - lastRing < TimeSpan.FromSeconds(60)) return false;
        lastRing = now;
        return true;
    }
}
