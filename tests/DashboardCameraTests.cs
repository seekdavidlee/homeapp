using System.Text.RegularExpressions;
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
            var registrations = new ServiceCollection().AddLogging().AddSingleton(store)
                .AddSingleton<IConfiguration>(configuration).AddSingleton<DeviceMonitoring>()
                .AddSingleton<RecordingActionUploads>()
                .AddSingleton(TimeProvider.System)
                .AddSingleton(provider => new DashboardCalendarFeed(store, client, TimeProvider.System,
                    provider.GetRequiredService<ILogger<DashboardCalendarFeed>>()))
                .AddSingleton(provider => new DashboardThermostatFeed(store,
                    () => throw new AssertFailedException("Unexpected TCC client."), TimeProvider.System,
                    provider.GetRequiredService<ILogger<DashboardThermostatFeed>>()))
                .AddSingleton(provider => new WeatherForecast(provider.GetRequiredService<IHttpClientFactory>(),
                    provider.GetRequiredService<TimeProvider>(), configuration.WeatherCacheDuration))
                .AddSingleton<IJSRuntime, UnusedJsRuntime>();
            registrations.AddHttpClient();
            await using var services = registrations.BuildServiceProvider();
            await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(Dashboard.TilesOnly)] = readOnly });
            var html = await renderer.Dispatcher.InvokeAsync(async () =>
                (await renderer.RenderComponentAsync<Dashboard>(parameters)).ToHtmlString());

            Assert.AreEqual(expectedTabStops, Regex.Count(html, """<section[^>]* tabindex="0"[^>]*>"""));
            if (expectedTabStops == 1) StringAssert.Contains(html, """<section aria-label="Camera 2" tabindex="0">""");
            Assert.AreEqual(readOnly, html.Contains("aria-labelledby=\"dashboard-reminders-heading\"", StringComparison.Ordinal));
            Assert.AreEqual(readOnly, html.Contains("Trash day", StringComparison.Ordinal));
            Assert.IsFalse(html.Contains("dashboard-calendar-heading", StringComparison.Ordinal));
            Assert.IsFalse(html.Contains("dashboard-thermostats-heading", StringComparison.Ordinal));
        }
        finally { root.Delete(recursive: true); }
    }

    internal sealed class UnusedJsRuntime : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            throw new AssertFailedException($"Unexpected JS call: {identifier}");

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new AssertFailedException($"Unexpected JS call: {identifier}");
    }
}
