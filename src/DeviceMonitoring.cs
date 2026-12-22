using System.Security.Cryptography;
using System.Threading.Channels;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using static SQLitePCL.raw;

namespace HomeApp;

internal sealed class DeviceMonitoring(DeviceStore store, IConfiguration configuration,
    ILogger<DoorbellMonitor> logger, ILogger<MotionRecorder> recorderLogger, RecordingActionUploads uploads) : BackgroundService
{
    private sealed record RunningDevice(Device Device, OnvifClient Camera, DoorbellMonitor Monitor)
    {
        internal volatile BrowserActionTrigger[] BrowserActions = [];
        internal RecordingActionBinding[] Bindings { get; set; } = [];
        internal MotionRecorder? Recorder { get; set; }
    }

    internal sealed class BrowserActionTrigger(RecordingActionBinding binding)
    {
        internal RecordingActionBinding Binding { get; } = binding;
        private DateTimeOffset? lastMotion;
        private bool reportsMotionEnd;

        internal bool ShouldRun(DateTimeOffset received, XElement message)
        {
            if (Binding.Topic == null) return false;
            if (!DoorbellMonitor.MatchesTopic(message, Binding.Topic))
            {
                if (string.Equals(DoorbellMonitor.Topic(message), Binding.Topic, StringComparison.Ordinal) &&
                    DoorbellMonitor.MotionState(message, includeInitialized: true) == DoorbellMonitor.MotionEvent.Ended)
                    lastMotion = null;
                return false;
            }
            var motion = DoorbellMonitor.MotionState(message);
            if (motion == null) return true;
            if (motion == DoorbellMonitor.MotionEvent.Ended)
            {
                reportsMotionEnd = true;
                lastMotion = null;
                return false;
            }
            // Some cameras send only active notifications, without an end transition.
            var run = lastMotion == null || (!reportsMotionEnd && received - lastMotion >= TimeSpan.FromSeconds(30));
            lastMotion = received;
            return run;
        }
    }

    internal event Action<long, RecordingActionBinding>? SoundRequested;
    internal event Action<long, int>? DashboardCameraRequested;

    internal void RunBrowserActions(long deviceId, BrowserActionTrigger[] triggers, DateTimeOffset received, XElement message)
    {
        foreach (var trigger in triggers)
        {
            if (!trigger.ShouldRun(received, message)) continue;
            if (trigger.Binding.DashboardSeconds is int seconds)
                DashboardCameraRequested?.Invoke(deviceId, seconds);
            else if (trigger.Binding.Sound != null)
                SoundRequested?.Invoke(deviceId, trigger.Binding);
        }
    }

    private readonly Channel<bool> changes = Channel.CreateBounded<bool>(1);
    private readonly Dictionary<long, RunningDevice> running = [];

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        store.DevicesChanged += Refresh;
        try
        {
            Refresh();
            var retryDelayMs = 250;
            await foreach (var _ in changes.Reader.ReadAllAsync(stoppingToken))
            {
                Dictionary<long, Device> devices;
                Dictionary<long, List<RecordingActionBinding>> actions;
                try
                {
                    // Finish the database reads before changing any running monitors.
                    // Dashboard stream changes don't affect event monitoring or recording.
                    devices = store.List().Where(d => d.Protocol == "ONVIF")
                        .ToDictionary(d => d.Id, d => d with { DefaultStreamToken = null });
                    actions = devices.Keys.ToDictionary(id => id, store.RecordingActionBindings);
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode is SQLITE_BUSY or SQLITE_LOCKED)
                {
                    logger.LogWarning(ex, "Camera monitoring refresh blocked by SQLite; retrying in {DelayMs} ms", retryDelayMs);
                    await Task.Delay(retryDelayMs, stoppingToken);
                    Refresh();
                    retryDelayMs = Math.Min(retryDelayMs * 2, 5000);
                    continue;
                }

                retryDelayMs = 250;
                foreach (var pair in running.ToArray())
                    if (devices.GetValueOrDefault(pair.Key) != pair.Value.Device)
                        await StopDeviceAsync(pair.Key);

                foreach (var device in running.Values)
                    await RefreshRecordersAsync(device, actions[device.Device.Id], stoppingToken);

                foreach (var device in devices.Values.Where(d => !running.ContainsKey(d.Id)))
                {
                    try
                    {
                        var camera = new OnvifClient(device.Endpoint, device.Username, store.Password(device));
                        var monitor = new DoorbellMonitor(camera, logger);
                        var connected = false;
                        var subscribed = false;
                        monitor.Updated += (label, result) =>
                        {
                            if (monitor.LastCheck != null && !connected)
                            {
                                connected = true;
                                Record(device.Id, "Camera responding", null);
                            }
                            if (result != null && !subscribed)
                            {
                                subscribed = true;
                                Record(device.Id, "Listening for camera events", null);
                            }
                            Record(device.Id, label, result);
                        };
                        var current = new RunningDevice(device, camera, monitor);
                        running.Add(device.Id, current);
                        monitor.NotificationReceived += (received, message) =>
                            RunBrowserActions(device.Id, current.BrowserActions, received, message);
                        await RefreshRecordersAsync(current, actions[device.Id], stoppingToken);
                        await monitor.StartAsync(stoppingToken);
                    }
                    catch (CryptographicException)
                    {
                        logger.LogError("Cannot decrypt credentials for device {DeviceId}", device.Id);
                        Record(device.Id, "Credentials unavailable. Edit the device and enter its password again.", null);
                    }
                }
            }
        }
        finally
        {
            store.DevicesChanged -= Refresh;
            await Task.WhenAll(running.Keys.ToArray().Select(StopDeviceAsync));
        }
    }

    private void Refresh() => changes.Writer.TryWrite(true);

    private async Task StopDeviceAsync(long id)
    {
        var device = running[id];
        running.Remove(id);
        using (device.Camera)
        using (device.Monitor)
        {
            await device.Monitor.StopAsync(CancellationToken.None);
            if (device.Recorder != null) await StopRecorderAsync(device.Recorder);
        }
    }

    private async Task RefreshRecordersAsync(RunningDevice device, List<RecordingActionBinding> actions,
        CancellationToken token)
    {
        var previous = device.BrowserActions;
        device.BrowserActions = actions.Where(action => !action.RecordsVideo)
            .Select(action => previous.FirstOrDefault(trigger => trigger.Binding == action) ?? new BrowserActionTrigger(action))
            .ToArray();
        var bindings = actions.Where(action => action.RecordsVideo).ToArray();
        if (bindings.SequenceEqual(device.Bindings)) return;
        if (device.Recorder != null) await StopRecorderAsync(device.Recorder);
        device.Recorder = null;
        device.Bindings = bindings;
        if (bindings.Length != 0)
        {
            var targets = bindings.Select(binding => new RecordingTarget(
                RecordingAction.VideosRoot(configuration.DataRoot, binding.ActionId), UploadEnabled: true,
                binding.Topic, binding.QuietSeconds,
                new RecordingHistoryTarget(binding.ActionId, device.Device.Name, uploads.ThumbnailReady))).ToArray();
            var recorder = new MotionRecorder(device.Camera, device.Monitor, recorderLogger,
                targets);
            device.Recorder = recorder;
            await recorder.StartAsync(token);
        }
    }

    private static async Task StopRecorderAsync(MotionRecorder recorder)
    {
        using (recorder)
            await recorder.StopAsync(CancellationToken.None);
    }

    private void Record(long id, string? label, XElement? result)
    {
        try
        {
            if (label != null) store.Append(id, new("Connection", DateTimeOffset.Now, label));
            if (result == null) return;
            foreach (var entry in Notifications(result))
                store.Append(id, entry);
        }
        catch (SqliteException ex)
        {
            logger.LogError(ex, "Failed to save logs for device {DeviceId}", id);
        }
    }

    internal static IEnumerable<DeviceLog> Notifications(XElement result)
    {
        foreach (var message in DoorbellMonitor.Notifications(result))
        {
            var topic = DoorbellMonitor.Topic(message);
            var data = message.Descendants(OnvifClient.Schema + "Message").FirstOrDefault();
            var received = DateTimeOffset.Now;
            var operation = data?.Attribute("PropertyOperation")?.Value;
            var label = string.IsNullOrEmpty(topic) ? "No topic" : topic;
            if (label.Contains("://")) label = "[redacted]";
            var observedTopic = topic is { Length: > 0 and <= 512 } && !topic.Contains("://") &&
                !topic.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ? topic : null;
            yield return new("Event", received, $"{label} {operation}".TrimEnd(), EventDetails(data ?? message), observedTopic);
            var motion = DoorbellMonitor.MotionState(message) switch
            {
                DoorbellMonitor.MotionEvent.Active => "Motion detected",
                DoorbellMonitor.MotionEvent.Ended => "Motion ended",
                DoorbellMonitor.MotionEvent.Update => "Motion update",
                _ => null
            };
            if (motion != null) yield return new("Motion", received, motion);
        }
    }

    internal static string EventDetails(XElement message)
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
}
