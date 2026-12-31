using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class DashboardCameraTests
{
    [TestMethod]
    [DataRow(true, 3, 1)]
    [DataRow(true, 2, 0)]
    [DataRow(true, 0, 0)]
    [DataRow(false, 3, 0)]
    [DataRow(false, 0, 0)]
    public async Task OnlyTheReadOnlyDashboardShowsRemindersAndHasACameraTabStopWhenRotating(
        bool readOnly, int cameras, int expectedTabStops)
    {
        var root = Directory.CreateTempSubdirectory("HomeAppCameraTests-");
        try
        {
            var store = new DeviceStore(Path.Combine(root.FullName, "devices.db"),
                DataProtectionProvider.Create(root).CreateProtector("TestDevices"));
            store.Initialize();
            store.SaveDashboardReminder(null, "Trash day", DayOfWeek.Monday, null);
            for (var i = 1; i <= cameras; i++)
                store.Save(null, $"Camera {i}", "RTSP", $"rtsp://192.168.1.{i}/live", "", "");

            using var client = new HttpClient();
            var configuration = await Configuration.LoadAsync(Path.Combine(root.FullName, ".env"), _ => null, client);
            await using var services = CreateServices(store, client, configuration, TimeProvider.System);
            await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(Dashboard.TilesOnly)] = readOnly });
            var html = await renderer.Dispatcher.InvokeAsync(async () =>
                (await renderer.RenderComponentAsync<Dashboard>(parameters)).ToHtmlString());

            Assert.AreEqual(expectedTabStops, Regex.Count(html, """<section[^>]* tabindex="0"[^>]*>"""));
            if (expectedTabStops == 1) StringAssert.Contains(html, """<section aria-label="Camera 2" tabindex="0">""");
            Assert.AreEqual(readOnly, html.Contains("aria-labelledby=\"dashboard-reminders-heading\"", StringComparison.Ordinal));
            Assert.AreEqual(readOnly, html.Contains("Trash day", StringComparison.Ordinal));
            Assert.IsFalse(html.Contains("Home Maintenance", StringComparison.Ordinal));
            Assert.IsFalse(html.Contains("dashboard-calendar-heading", StringComparison.Ordinal));
            Assert.IsFalse(html.Contains("dashboard-thermostats-heading", StringComparison.Ordinal));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task MatchingEventsReuseDashboardPlayersAndRotationReturnsAfterTheLatestDuration()
    {
        var root = Directory.CreateTempSubdirectory("HomeAppCameraTests-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var store = new DeviceStore(Path.Combine(root.FullName, "devices.db"),
                DataProtectionProvider.Create(root).CreateProtector("TestDevices"));
            store.Initialize();
            const string topic = "Camera/Alarm";
            long AddCamera(string name, int suffix, int seconds)
            {
                var deviceId = store.Save(null, name, "ONVIF", $"192.168.1.{suffix}", "admin", "code");
                store.Append(deviceId, new("Event", DateTimeOffset.Now, "Alarm", Topic: topic));
                store.SaveRecordingAction(null, name, "", "", dashboardSeconds: seconds);
                var action = store.RecordingActions().Single(action => action.Name == name);
                store.AssignRecordingActions(deviceId, [new(action.Id, topic)]);
                return deviceId;
            }
            var front = AddCamera("Front", 1, 5);
            var back = AddCamera("Back", 2, 60);
            var side = AddCamera("Side", 3, 10);

            using var client = new HttpClient();
            var clock = new ScheduledClock(DateTimeOffset.UtcNow);
            var configuration = await Configuration.LoadAsync(Path.Combine(root.FullName, ".env"), _ => null, client);
            await using var services = CreateServices(store, client, configuration, clock);
            await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(Dashboard.TilesOnly)] = true });
            var wall = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<Dashboard>(parameters));
            var home = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<Dashboard>());
            var monitoring = services.GetRequiredService<DeviceMonitoring>();
            Task Send(long id, string eventTopic) => renderer.Dispatcher.InvokeAsync(() =>
                monitoring.RunBrowserActions(id, store.RecordingActionBindings(id)
                    .Select(binding => new DeviceMonitoring.BrowserActionTrigger(binding)).ToArray(), clock.GetUtcNow(),
                    new XElement("NotificationMessage", new XElement("Topic", eventTopic))));
            Task<string> WallHtml() => renderer.Dispatcher.InvokeAsync(wall.ToHtmlString);
            Task Tick() => renderer.Dispatcher.InvokeAsync(() => clock.Tick(TimeSpan.FromSeconds(1), timeout.Token));

            await Send(front, "Camera/Unassigned");
            Assert.IsFalse((await WallHtml()).Contains("dashboard-camera-popout", StringComparison.Ordinal));
            await Send(front, topic);
            var dialog = await WallHtml();
            StringAssert.Matches(dialog, new Regex(
                """class="rotating-camera"[\s\S]*?<section aria-label="Event camera: Front" class="dashboard-camera-popout" role="dialog" aria-modal="true" """));
            StringAssert.Contains(dialog, """max="5" value="5" """.TrimEnd());
            Assert.AreEqual(1, Regex.Count(dialog, """<canvas[^>]*aria-label="Front video" """.TrimEnd()));
            Assert.IsFalse(dialog.Contains("<button", StringComparison.Ordinal));
            Assert.IsFalse(dialog.Contains("rotation-timer", StringComparison.Ordinal));
            Assert.IsFalse((await renderer.Dispatcher.InvokeAsync(home.ToHtmlString)).Contains("dashboard-camera-popout", StringComparison.Ordinal));

            await Tick();
            StringAssert.Contains(await WallHtml(), """max="5" value="4" """.TrimEnd());
            await Send(back, topic);
            dialog = await WallHtml();
            StringAssert.Contains(dialog, """class="main-dashboard-camera"><section aria-label="Event camera: Back" class="dashboard-camera-popout" role="dialog" """.TrimEnd());
            Assert.AreEqual(1, Regex.Count(dialog, """<canvas[^>]*aria-label="Back video" """.TrimEnd()));
            StringAssert.Contains(dialog, """max="60" value="60" """.TrimEnd());
            for (var i = 0; i < 59; i++) await Tick();
            StringAssert.Contains(await WallHtml(), """max="60" value="1" """.TrimEnd());
            await Tick();
            var restored = await WallHtml();
            Assert.IsFalse(restored.Contains("dashboard-camera-popout", StringComparison.Ordinal));
            StringAssert.Contains(restored, "rotation-timer");

            await Send(side, topic);
            dialog = await WallHtml();
            StringAssert.Contains(dialog, """class="dashboard-camera-backdrop"></div><section aria-label="Event camera: Side" """.TrimEnd());
            StringAssert.Contains(dialog, """<div inert><div class="camera-grid">""");
        }
        finally { root.Delete(recursive: true); }
    }

    private static ServiceProvider CreateServices(DeviceStore store, HttpClient client, Configuration configuration, TimeProvider clock)
    {
        var registrations = new ServiceCollection().AddLogging().AddSingleton(store)
            .AddSingleton<IConfiguration>(configuration).AddSingleton<DeviceMonitoring>()
            .AddSingleton<RecordingActionUploads>()
            .AddSingleton(clock)
            .AddSingleton(provider => new HomeMaintenanceFeed(store, new(), provider.GetRequiredService<IHttpClientFactory>(),
                clock, provider.GetRequiredService<ILogger<HomeMaintenanceFeed>>()))
            .AddSingleton<DashboardCalendarPrivacy>()
            .AddSingleton(provider => new DashboardCalendarFeed(store, client, clock,
                provider.GetRequiredService<ILogger<DashboardCalendarFeed>>()))
            .AddSingleton(provider => new DashboardThermostatFeed(store,
                () => throw new AssertFailedException("Unexpected TCC client."), clock,
                provider.GetRequiredService<ILogger<DashboardThermostatFeed>>()))
            .AddSingleton(provider => new WeatherForecast(provider.GetRequiredService<IHttpClientFactory>(),
                clock, configuration.WeatherCacheDuration))
            .AddSingleton<IJSRuntime, UnusedJsRuntime>();
        registrations.AddHttpClient();
        return registrations.BuildServiceProvider();
    }

    internal sealed class UnusedJsRuntime : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            throw new AssertFailedException($"Unexpected JS call: {identifier}");

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new AssertFailedException($"Unexpected JS call: {identifier}");
    }
}
