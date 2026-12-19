using System.Xml;
using System.Xml.Linq;

namespace HomeApp;

internal sealed class DoorbellMonitor(OnvifClient camera, ILogger<DoorbellMonitor> logger) : BackgroundService
{
    public event Action<string?, XElement?>? Updated;
    public event Action<DateTimeOffset>? MotionDetected;
    internal event Action<DateTimeOffset, XElement>? NotificationReceived;
    private long lastCheckTicks, lastPullTicks;
    public DateTimeOffset? LastCheck => LocalTime(Interlocked.Read(ref lastCheckTicks));
    public DateTimeOffset? LastPull => LocalTime(Interlocked.Read(ref lastPullTicks));
    private static DateTimeOffset? LocalTime(long ticks) =>
        ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero).ToLocalTime();
    public bool CheckFailed { get; private set; }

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
                var services = await camera.GetCapabilitiesAsync(cancellation);
                await foreach (var result in camera.WatchEventsAsync(services, cancellation))
                {
                    var received = DateTimeOffset.UtcNow;
                    Interlocked.Exchange(ref lastPullTicks, received.UtcTicks);
                    foreach (var message in Notifications(result))
                    {
                        NotificationReceived?.Invoke(received, message);
                        if (MotionState(message) != MotionEvent.Active) continue;
                        MotionDetected?.Invoke(received);
                    }
                    Updated?.Invoke(interrupted ? "Event subscription recovered" : null, result);
                    interrupted = false;
                }
            }
            catch (Exception ex) when (CameraError(ex))
            {
                if (cancellation.IsCancellationRequested) return;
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

    public static MotionEvent? MotionState(XElement message, bool includeInitialized = false)
    {
        var topic = Topic(message);
        if (topic?.EndsWith("/MotionAlarm") != true && topic?.EndsWith("/Motion") != true) return null;
        var schema = OnvifClient.Schema;
        var data = message.Descendants(schema + "Message").FirstOrDefault();
        var operation = data?.Attribute("PropertyOperation")?.Value;
        if (operation == "Deleted" || (operation == "Initialized" && !includeInitialized)) return null;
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
