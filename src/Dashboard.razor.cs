using System.Security.Authentication;
using System.Threading.Channels;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using RtspClientSharp.Rtsp;

namespace HomeApp;

public partial class Dashboard
{
    private sealed record Profile(string Token, string Name, string Size, string Encoding);
    private static readonly XNamespace Schema = OnvifClient.Schema;
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<(DateTimeOffset Time, string Label)> history = [];
    private sealed record EventEntry(DateTimeOffset Received, string Topic, string Operation, string Details);
    private readonly List<EventEntry> events = [];
    private const int EventLimit = 100;
    private CancellationTokenSource? playback;
    private ElementReference screen;
    private XElement? capabilities;
    private Profile[] profiles = [];
    private string selected = "", model = "-", firmware = "-";
    private string status = "Connecting";
    private bool testing;
    private string? testResult;
    private bool live, failed;
    private readonly List<(DateTimeOffset Time, string Label)> connections = [];
    private DateTimeOffset? lastFrame;

    private void Record(string label)
    {
        connections.Insert(0, (DateTimeOffset.Now, label));
        if (connections.Count > 40) connections.RemoveAt(40);
    }

    private static string Clock(DateTimeOffset? time) => time?.ToString("HH:mm:ss.fff") ?? "Waiting";

    protected override void OnInitialized() => Monitor.Updated += OnUpdate;

    private async Task TestChimeAsync()
    {
        testing = true;
        testResult = null;
        testResult = await DoorbellChime.PlayAsync() ? "Test finished." : "Playback failed. Check Windows audio output.";
        testing = false;
    }

    protected override Task OnAfterRenderAsync(bool firstRender) =>
        firstRender ? ConnectAsync() : Task.CompletedTask;

    private async Task ConnectAsync()
    {
        failed = false;
        status = "Connecting";
        StateHasChanged();
        try
        {
            if (profiles.Length == 0)
            {
                var device = await Camera.GetDeviceInformationAsync(lifetime.Token);
                model = device.Element(OnvifClient.Device + "Model")?.Value ?? "-";
                firmware = device.Element(OnvifClient.Device + "FirmwareVersion")?.Value ?? "-";
                capabilities = await Camera.GetCapabilitiesAsync();
                var available = await Camera.GetProfilesAsync(capabilities);
                profiles = (from profile in available
                            let token = (string?)profile.Attribute("token")
                            let encoder = profile.Element(Schema + "VideoEncoderConfiguration")
                            where !string.IsNullOrEmpty(token) && encoder?.Element(Schema + "Encoding")?.Value == "H264"
                            let size = encoder.Element(Schema + "Resolution")
                            let fps = encoder.Element(Schema + "RateControl")?.Element(Schema + "FrameRateLimit")?.Value
                            select new Profile(token, profile.Element(Schema + "Name")?.Value ?? token,
                                $"{size?.Element(Schema + "Width")?.Value} x {size?.Element(Schema + "Height")?.Value}",
                                fps == null ? "H.264" : $"H.264 / {fps} fps")).ToArray();
                if (profiles.Length == 0) throw new InvalidDataException("No H.264 profiles.");
                if (lifetime.IsCancellationRequested) return;
                selected = profiles.FirstOrDefault(p => p.Name == "subStream")?.Token ?? profiles[0].Token;
            }
            StartVideo();
        }
        catch (Exception ex) when (CameraError(ex))
        {
            if (lifetime.IsCancellationRequested) return;
            failed = true;
            status = "Camera unavailable. Check the connection, verification code and H.264 profiles.";
            StateHasChanged();
        }
    }

    private void ChangeProfile(ChangeEventArgs change)
    {
        if (change.Value is not string token || !profiles.Any(p => p.Token == token)) return;
        selected = token;
        StartVideo();
    }

    private void StartVideo()
    {
        playback?.Cancel();
        playback?.Dispose();
        playback = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        live = failed = false;
        status = "Waiting for video";
        StateHasChanged();
        _ = PlayAsync(selected, playback.Token);
    }

    private async Task PlayAsync(string token, CancellationToken cancellation)
    {
        var interrupted = false;
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                await StreamAsync(token, cancellation);
            }
            catch (Exception ex) when (CameraError(ex) || ex is RtspClientException or InvalidCredentialException
                or JSException or ChannelClosedException or TimeoutException)
            {
                if (cancellation.IsCancellationRequested) return;
                var reason = ex switch
                {
                    JSException => "Browser decoder error",
                    TimeoutException or OperationCanceledException => "Video stalled",
                    InvalidCredentialException => "Video authentication failed",
                    _ => "Video disconnected"
                };
                if (!interrupted || live) Record($"{reason}. Last frame: {Clock(lastFrame)}");
                interrupted = true;
                live = false;
                failed = true;
                if (ex is InvalidCredentialException || ex is JSException && !await JS.InvokeAsync<bool>("doorVideo.supported", cancellation))
                {
                    status = ex is JSException ? "H.264 unavailable. Try desktop Edge or Chrome." : reason;
                    StateHasChanged();
                    return;
                }
                status = $"{reason}. Retrying in 5 seconds";
                StateHasChanged();
                await Task.Delay(TimeSpan.FromSeconds(5), cancellation);
                status = "Reconnecting video";
                StateHasChanged();
            }
        }
    }

    private async Task StreamAsync(string token, CancellationToken cancellation)
    {
        await JS.InvokeVoidAsync("doorVideo.reset", cancellation, screen);
        var connection = await Camera.GetVideoConnectionAsync(capabilities!, token);
        cancellation.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        await foreach (var frame in VideoFrame.ReadAsync(connection, cancellation))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(live ? 6 : 12));
            var drawn = await JS.InvokeAsync<long>("doorVideo.push", timeout.Token, frame.Key, frame.Data);
            cancellation.ThrowIfCancellationRequested();
            if (drawn < 0) throw new TimeoutException("No decoded frames.");
            if (drawn == 0) continue;
            var previous = lastFrame;
            lastFrame = DateTimeOffset.FromUnixTimeMilliseconds(drawn).ToLocalTime();
            if (!live)
            {
                Record($"Video live ({token})");
                live = true;
                failed = false;
                StateHasChanged();
            }
            else if (previous?.Second != lastFrame.Value.Second) StateHasChanged();
        }
    }

    private void OnUpdate(string? connection, XElement? result)
    {
        _ = InvokeAsync(() =>
        {
            if (lifetime.IsCancellationRequested) return;
            if (connection != null) Record(connection);
            if (result != null)
            {
                foreach (var message in DoorbellMonitor.Notifications(result))
                {
                    var topic = message.Elements().FirstOrDefault(e => e.Name.LocalName == "Topic")?.Value.Trim();
                    var data = message.Descendants(Schema + "Message").FirstOrDefault();
                    var received = DateTimeOffset.Now;
                    var operation = data?.Attribute("PropertyOperation")?.Value;
                    events.Insert(0, new EventEntry(received, string.IsNullOrEmpty(topic) ? "No topic" : topic,
                        operation ?? "", EventDetails(data ?? message)));
                    if (events.Count > EventLimit) events.RemoveAt(EventLimit);

                    var label = DoorbellMonitor.MotionState(message) switch
                    {
                        DoorbellMonitor.MotionEvent.Active => "Motion detected",
                        DoorbellMonitor.MotionEvent.Ended => "Motion ended",
                        DoorbellMonitor.MotionEvent.Update => "Motion update",
                        _ => null
                    };
                    if (label == null) continue;
                    history.Insert(0, (received, label));
                    if (history.Count > 8) history.RemoveAt(8);
                }
            }
            StateHasChanged();
        });
    }

    private static string EventDetails(XElement message)
    {
        var fields = message.Descendants().Where(e => e.Name.LocalName == "SimpleItem")
            .Take(24).Select(item =>
            {
                var name = item.Attribute("Name")?.Value ?? "Item";
                var value = item.Attribute("Value")?.Value ?? item.Value;
                if (new[] { "password", "credential", "secret", "token", "verification", "uri", "url" }
                    .Any(key => name.Contains(key, StringComparison.OrdinalIgnoreCase)) || value.Contains("://"))
                    value = "[redacted]";
                return $"{item.Parent?.Name.LocalName}.{name}={value}";
            });
        var details = string.Join("  |  ", fields);
        return details.Length > 512 ? details[..512] + "..." : details;
    }

    private static bool CameraError(Exception ex) =>
        ex is HttpRequestException or InvalidDataException or XmlException or OperationCanceledException;

    public void Dispose()
    {
        Monitor.Updated -= OnUpdate;
        lifetime.Cancel();
        playback?.Dispose();
        lifetime.Dispose();
    }
}
