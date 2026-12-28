using Microsoft.AspNetCore.Components;
using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class Dashboard
{
    [Parameter] public bool TilesOnly { get; set; }

    private Device? main, secondary, standby, poppedOutCamera;
    private List<Device> devices = [];
    private CancellationTokenSource? popoutExpiry;
    private int popoutSeconds, popoutRemaining;
    private List<Device> otherCameras = [];
    private readonly Dictionary<long, DeviceVideo> rotationVideos = [];
    private int rotationSeconds;
    private long rotationId;
    private long? rotationCursor;
    private string? rotationNotice;
    private bool loadFailed, disposed;

    private Device? NextCamera
    {
        get
        {
            if (secondary is null || otherCameras.Count < 2) return null;
            var cursor = rotationCursor ?? secondary.Id;
            var index = otherCameras.FindIndex(device => device.Id == cursor);
            var next = (index + 1) % otherCameras.Count;
            if (otherCameras[next].Id == secondary.Id) next = (next + 1) % otherCameras.Count;
            return otherCameras[next];
        }
    }

    protected override void OnInitialized()
    {
        Store.DevicesChanged += Refresh;
        Store.DashboardSettingsChanged += Refresh;
        if (TilesOnly) Monitoring.DashboardCameraRequested += ShowCamera;
        Load();
    }

    private bool UsesDashboardPlayer(long deviceId) =>
        !loadFailed && (main?.Id == deviceId || secondary?.Id == deviceId || standby?.Id == deviceId);

    private void Refresh() => _ = InvokeAsync(() =>
    {
        if (disposed) return;
        Load();
        StateHasChanged();
    });

    private void Load()
    {
        try
        {
            var settings = Store.GetDashboardSettings();
            devices = Store.List();
            if (poppedOutCamera != null)
            {
                var activeId = poppedOutCamera.Id;
                poppedOutCamera = devices.Find(device => device.Id == activeId);
                if (poppedOutCamera == null) ClosePopout();
            }
            var previousNext = NextCamera;
            var nextMain = devices.Find(device => device.Id == settings.MainDeviceId) ?? devices.FirstOrDefault();
            otherCameras = devices.FindAll(device => device.Id != nextMain?.Id);
            var nextSecondary = otherCameras.Find(device => device.Id == secondary?.Id) ?? otherCameras.FirstOrDefault();
            var camerasChanged = nextMain?.Id != main?.Id || nextSecondary != secondary;
            var intervalChanged = settings.RotationSeconds != rotationSeconds;
            main = nextMain;
            secondary = nextSecondary;
            rotationSeconds = settings.RotationSeconds;
            if (camerasChanged || !otherCameras.Exists(device => device.Id == rotationCursor))
                rotationCursor = null;
            if (camerasChanged || intervalChanged || previousNext != NextCamera)
            {
                rotationId++;
                standby = null;
                rotationVideos.Clear();
                rotationNotice = null;
            }
            loadFailed = false;
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException)
        {
            rotationId++;
            standby = null;
            rotationVideos.Clear();
            rotationNotice = null;
            loadFailed = true;
        }
    }

    private void ShowCamera(long deviceId, int seconds) => _ = InvokeAsync(async () =>
    {
        if (disposed || loadFailed || devices.Find(device => device.Id == deviceId) is not { } camera) return;
        var previous = popoutExpiry;
        using var expiry = new CancellationTokenSource();
        popoutExpiry = expiry;
        previous?.Cancel();
        poppedOutCamera = camera;
        popoutSeconds = seconds;
        var started = Clock.GetTimestamp();
        var duration = TimeSpan.FromSeconds(seconds);
        rotationId++;
        if (standby?.Id != deviceId) standby = null;
        rotationVideos.Clear();
        rotationNotice = null;
        try
        {
            while (true)
            {
                var remaining = duration - Clock.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero) break;
                popoutRemaining = (int)Math.Ceiling(remaining.TotalSeconds);
                StateHasChanged();
                var nextSecond = remaining - TimeSpan.FromSeconds(popoutRemaining - 1);
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(nextSecond.TotalMilliseconds)), Clock, expiry.Token);
                if (popoutExpiry != expiry || disposed || poppedOutCamera == null) return;
            }
            ClearPopout();
            StateHasChanged();
        }
        catch (OperationCanceledException) when (expiry.IsCancellationRequested) { }
        finally
        {
            if (popoutExpiry == expiry) popoutExpiry = null;
        }
    });

    private void ClosePopout()
    {
        ClearPopout();
        popoutExpiry?.Cancel();
    }

    private void ClearPopout()
    {
        poppedOutCamera = null;
        standby = null;
    }

    private void WarmNextCamera(long id)
    {
        if (disposed || loadFailed || id != rotationId) return;
        standby = NextCamera;
    }

    private bool AdvanceRotation(long id, int? readyPlayback)
    {
        if (disposed || loadFailed || id != rotationId || standby is not { } next) return true;
        if (readyPlayback is not null &&
            (!rotationVideos.TryGetValue(next.Id, out var video) || video.ReadyPlayback != readyPlayback))
            return false;

        rotationCursor = next.Id;
        if (readyPlayback is not null) secondary = next;
        rotationNotice = readyPlayback is not null ? null : $"Skipped {next.Name}: no video available.";
        standby = null;
        rotationVideos.Clear();
        rotationId++;
        StateHasChanged();
        return true;
    }

    public void Dispose()
    {
        disposed = true;
        Store.DevicesChanged -= Refresh;
        Store.DashboardSettingsChanged -= Refresh;
        Monitoring.DashboardCameraRequested -= ShowCamera;
        popoutExpiry?.Cancel();
    }
}
