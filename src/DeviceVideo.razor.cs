using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using System.Security.Authentication;
using System.Threading.Channels;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using RtspClientSharp;
using RtspClientSharp.Rtsp;

namespace HomeApp;

public partial class DeviceVideo
{
    /// <summary>Labels a dashboard tile and hides device-detail controls.</summary>
    [Parameter] public string? DashboardRole { get; set; }
    /// <summary>Hides camera links and controls in the full-width dashboard.</summary>
    [Parameter] public bool ReadOnly { get; set; }
    [Parameter] public bool Obscured { get; set; }
    [Parameter] public RenderFragment? PopoutFooter { get; set; }
    [Parameter] public EventCallback PopoutDismissed { get; set; }
    /// <summary>Names the next camera when the tile is cycling through multiple cameras.</summary>
    [Parameter] public string? NextCameraName { get; set; }
    [Parameter] public bool RotationStandby { get; set; }
    [Parameter] public string? RotationNotice { get; set; }
    /// <summary>Supplies the identity and duration of the current rotation interval.</summary>
    [Parameter] public (long Id, int Seconds)? RotationTimer { get; set; }
    [Parameter] public EventCallback<long> RotationWarming { get; set; }
    [Parameter] public Func<long, int?, bool>? RotationElapsed { get; set; }
    [CascadingParameter] private Device Device { get; set; } = default!;
    private OnvifClient? savedCamera;
    private ConnectionParameters? rtspConnection;
    private string? logError, streamError;
    private sealed record Profile(string Token, string Name, string Size);
    private static readonly XNamespace Schema = OnvifClient.Schema;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? playback;
    private ElementReference screen;
    private ElementReference player;
    private ElementReference tile;
    private XElement? capabilities;
    private Profile[] profiles = [];
    private string? defaultStreamToken;
    private string status = "Connecting";
    private ElementReference rotationRing;
    private long? watchedRotationId, failedRotationId;
    private bool live, failed, popoutFocused;
    private int playbackVersion;
    internal int? ReadyPlayback => live ? playbackVersion : null;
    private DateTimeOffset? lastFrame;
    private bool DefaultStreamUnavailable =>
        defaultStreamToken != null && profiles.Length > 0 && !profiles.Any(p => p.Token == defaultStreamToken);

    private void Record(string label)
    {
        try
        {
            Store.Append(Device.Id, new("Connection", DateTimeOffset.Now, label));
            logError = null;
        }
        catch (SqliteException)
        {
            logError = "Could not save video connection history. Check database storage.";
        }
    }

    private static string Clock(DateTimeOffset? time) => time?.ToString("HH:mm:ss.fff") ?? "Waiting";

    /// <inheritdoc/>
    protected override void OnInitialized() => defaultStreamToken = Device.DefaultStreamToken;

    /// <inheritdoc/>
    protected override Task OnAfterRenderAsync(bool firstRender)
    {
        var video = firstRender ? ConnectAsync() : Task.CompletedTask;
        var isPoppedOut = PopoutFooter != null;
        if (isPoppedOut != popoutFocused)
        {
            popoutFocused = isPoppedOut;
            video = Task.WhenAll(video, SetPopoutFocusAsync(isPoppedOut));
        }
        if (RotationTimer is not { } timer || timer.Id == watchedRotationId) return video;
        watchedRotationId = timer.Id;
        return Task.WhenAll(video, WatchRotationAsync(timer.Id, rotationRing, lifetime.Token));
    }

    private async Task SetPopoutFocusAsync(bool isPoppedOut)
    {
        try { await JS.InvokeVoidAsync("doorVideo.setPopoutFocus", tile, isPoppedOut); }
        catch (JSDisconnectedException) { /* This tab is no longer connected. */ }
    }

    private Task HandleKey(KeyboardEventArgs args) =>
        PopoutFooter != null && args.Key == "Escape" ? PopoutDismissed.InvokeAsync() : Task.CompletedTask;

    private async Task WatchRotationAsync(long id, ElementReference ring, CancellationToken cancellation)
    {
        try
        {
            using var observer = DotNetObjectReference.Create(this);
            await JS.InvokeVoidAsync("doorVideo.watchRotation", cancellation, ring, observer, id);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (JSDisconnectedException) { }
        catch (JSException)
        {
            if (!cancellation.IsCancellationRequested && RotationTimer?.Id == id)
            {
                failedRotationId = id;
                StateHasChanged();
            }
        }
    }

    [JSInvokable]
    public async Task<bool> WarmRotation(long id)
    {
        if (lifetime.IsCancellationRequested || RotationTimer?.Id != id) return false;
        await RotationWarming.InvokeAsync(id);
        return true;
    }

    [JSInvokable]
    public bool TryAdvanceRotation(long id, int? readyPlayback)
    {
        if (lifetime.IsCancellationRequested || RotationTimer?.Id != id) return true;
        var advance = RotationElapsed ?? throw new InvalidOperationException("Camera rotation callback is missing.");
        return advance(id, readyPlayback);
    }

    private async Task ConnectAsync()
    {
        failed = false;
        status = "Connecting";
        StateHasChanged();
        try
        {
            if (Device.Protocol == "RTSP")
            {
                rtspConnection ??= OnvifClient.VideoConnection(Device.Endpoint, Store.RtspCredentials(Device));
                StartVideo("RTSP");
                return;
            }
            if (profiles.Length == 0)
            {
                savedCamera ??= new OnvifClient(Device.Endpoint, Device.Username, Store.Password(Device));
                capabilities = await savedCamera.GetCapabilitiesAsync(lifetime.Token);
                if (lifetime.IsCancellationRequested) return;
                var available = await savedCamera.GetProfilesAsync(capabilities);
                profiles = (from profile in available
                            let token = (string?)profile.Attribute("token")
                            let encoder = profile.Element(Schema + "VideoEncoderConfiguration")
                            where !string.IsNullOrEmpty(token) && encoder?.Element(Schema + "Encoding")?.Value == "H264"
                            let size = encoder.Element(Schema + "Resolution")
                            select new Profile(token, profile.Element(Schema + "Name")?.Value ?? token,
                                $"{size?.Element(Schema + "Width")?.Value} x {size?.Element(Schema + "Height")?.Value}")).ToArray();
                if (profiles.Length == 0) throw new InvalidDataException("No H.264 profiles.");
                if (lifetime.IsCancellationRequested) return;
            }
            StartVideo(SelectStream());
        }
        catch (Exception ex) when (CameraError(ex) || ex is CryptographicException or SqliteException)
        {
            if (lifetime.IsCancellationRequested) return;
            failed = true;
            status = ex switch
            {
                CryptographicException => "Credentials unavailable. Edit the device and enter its password again.",
                SqliteException => "Device database unavailable.",
                _ => "Camera unavailable. Check the connection, verification code and H.264 profiles."
            };
            Record(status);
            StateHasChanged();
        }
    }

    private string SelectStream() =>
        profiles.FirstOrDefault(p => p.Token == defaultStreamToken)?.Token
        ?? profiles.FirstOrDefault(p => p.Name == "subStream")?.Token
        ?? profiles[0].Token;

    private void SaveDefaultStream(string? value)
    {
        streamError = null;
        var token = string.IsNullOrEmpty(value) ? null : value;
        if (profiles.Length == 0 || (token != null && !profiles.Any(p => p.Token == token)))
        {
            streamError = "Choose an available stream or Automatic.";
            return;
        }

        if (token == defaultStreamToken) return;
        try
        {
            var previous = SelectStream();
            Store.SaveDefaultStream(Device with { DefaultStreamToken = defaultStreamToken }, token);
            defaultStreamToken = token;
            var selected = SelectStream();
            if (selected != previous) StartVideo(selected);
        }
        catch (InvalidDataException ex) { streamError = ex.Message; }
        catch (SqliteException) { streamError = "Could not save the default stream. Check database storage."; }
    }

    private void StartVideo(string token)
    {
        playback?.Cancel();
        playback?.Dispose();
        playback = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        live = failed = false;
        status = "Waiting for video";
        StateHasChanged();
        _ = PlayAsync(token, playback.Token);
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
                or JSException or ChannelClosedException or TimeoutException or NotSupportedException or IOException)
            {
                if (cancellation.IsCancellationRequested) return;
                var reason = ex switch
                {
                    JSException => "Browser playback error",
                    NotSupportedException => "H.264 playback unavailable. Try a browser with H.264 video support.",
                    TimeoutException or OperationCanceledException => "Video stalled",
                    InvalidCredentialException => "Video authentication failed",
                    _ => "Video disconnected"
                };
                if (!interrupted || live) Record($"{reason}. Last frame: {Clock(lastFrame)}");
                interrupted = true;
                live = false;
                failed = true;
                if (ex is InvalidCredentialException or NotSupportedException)
                {
                    status = reason;
                    StateHasChanged();
                    return;
                }
                status = $"{reason}. Retrying in 5 seconds";
                StateHasChanged();
                try { await Task.Delay(TimeSpan.FromSeconds(5), cancellation); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
                status = "Reconnecting video";
                StateHasChanged();
            }
        }
    }

    private async Task StreamAsync(string token, CancellationToken cancellation)
    {
        var mode = await JS.InvokeAsync<string>("doorVideo.reset", cancellation, screen, player);
        using var mp4 = mode == "media-source" ? new LiveMp4() : null;
        if (mode is not ("webcodecs" or "media-source")) throw new NotSupportedException();
        var connection = rtspConnection ?? await savedCamera!.GetVideoConnectionAsync(capabilities!, token, cancellation);
        cancellation.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var fragmentReceived = Stopwatch.GetTimestamp();
        await foreach (var frame in VideoFrame.ReadAsync(connection, cancellation))
        {
            long drawn;
            if (mp4 != null)
            {
                var now = Stopwatch.GetTimestamp();
                if (mp4.Push(frame, now) is not { } segment)
                {
                    if (Stopwatch.GetElapsedTime(fragmentReceived, now) > TimeSpan.FromSeconds(15))
                        throw new TimeoutException("No live MP4 fragments.");
                    continue;
                }
                fragmentReceived = now;
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                drawn = await JS.InvokeAsync<long>("doorVideo.pushMp4", timeout.Token, screen, mp4.Codec, segment);
            }
            else
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(live ? 6 : 12));
                drawn = await JS.InvokeAsync<long>("doorVideo.push", timeout.Token, screen, frame.Key, frame.Data);
            }
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            cancellation.ThrowIfCancellationRequested();
            if (drawn == -2) throw new NotSupportedException();
            if (drawn < 0) throw new TimeoutException("No decoded frames.");
            if (drawn == 0) continue;
            lastFrame = DateTimeOffset.FromUnixTimeMilliseconds(drawn).ToLocalTime();
            if (!live)
            {
                Record("Video live");
                playbackVersion++;
                live = true;
                failed = false;
                StateHasChanged();
            }
        }
    }

    private static bool CameraError(Exception ex) =>
        ex is HttpRequestException or InvalidDataException or XmlException or OperationCanceledException;

    /// <inheritdoc/>
    public void Dispose()
    {
        lifetime.Cancel();
        savedCamera?.Dispose();
        playback?.Dispose();
        lifetime.Dispose();
    }
}
