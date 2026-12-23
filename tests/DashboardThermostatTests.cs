using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class DashboardThermostatTests
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("HomeAppThermostatTests-");

    [TestCleanup]
    public void Cleanup() => root.Delete(recursive: true);

    [TestMethod]
    public async Task SavingReplacingAndRemovingTheAccountChangesPollingWithoutRestart()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var store = Open();
        using var first = new PortalHandler();
        using var replacement = new PortalHandler("other-user", "other-password", "Other downstairs");
        var clients = new Queue<PortalHandler>([first, replacement]);
        using var feed = new DashboardThermostatFeed(store, () => CreateClient(clients.Dequeue()), TimeProvider.System,
            NullLogger<DashboardThermostatFeed>.Instance);
        var updates = Observe(feed);
        await feed.StartAsync(limit.Token);
        try
        {
            Assert.IsFalse((await updates.ReadAsync(limit.Token)).Visible);
            Assert.AreEqual("", await Render(feed));
            Assert.AreEqual(0, first.Requests);

            store.SaveTccAccount("test-user", "test+password");
            Assert.AreEqual("Downstairs", (await WaitForReadings()).Devices[0].Name);
            store.SaveTccAccount("other-user", "other-password");
            Assert.IsFalse((await updates.ReadAsync(limit.Token)).Visible);
            Assert.AreEqual("Other downstairs", (await WaitForReadings()).Devices[0].Name);
            Assert.AreEqual(1, first.SignIns);
            Assert.AreEqual(1, replacement.SignIns);

            store.RemoveTccAccount();
            Assert.IsFalse((await updates.ReadAsync(limit.Token)).Visible);
            Assert.AreEqual("", await Render(feed));
        }
        finally { await feed.StopAsync(limit.Token); }

        async Task<ThermostatSnapshot> WaitForReadings()
        {
            while (true)
            {
                var status = await updates.ReadAsync(limit.Token);
                if (status.Devices.Count > 0) return status;
            }
        }
    }

    [TestMethod]
    public async Task IntegrationFormSavesCredentialsWithoutEchoingEitherField()
    {
        var store = Open();
        await using var services = new ServiceCollection().AddLogging().AddSingleton(store).BuildServiceProvider();
        await using var renderer = new DashboardWeatherTests.InteractiveRenderer(services);
        var form = await renderer.StartAsync<TccAccountPreferences>();
        await renderer.InputAsync(form, "oninput", "autocomplete", "off", "test-user");
        await renderer.InputAsync(form, "oninput", "autocomplete", "new-password", "test+password");
        await renderer.SubmitAsync(form);

        Assert.AreEqual("test-user", store.GetTccAccount()?.UserName);
        Assert.AreEqual("test+password", store.GetTccAccount()?.Password);
        Assert.IsTrue(await renderer.HasTextAsync(form, "Credentials are saved"));
        Assert.IsFalse(await renderer.HasAttributeAsync(form, "value", "test-user"));
        Assert.IsFalse(await renderer.HasAttributeAsync(form, "value", "test+password"));
    }

    [TestMethod]
    public async Task HistoryButtonsGroupTheSelectedDateAndDefaultToToday()
    {
        var today = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        var clock = new ScheduledClock(today);
        var store = Open();
        store.SaveHvacPoll([new(1, "Downstairs", new(70, "F", Activity: TccActivity.Heating))],
            today.AddDays(-1), null, new Dictionary<long, (DateTimeOffset, TccActivity?)>(),
            DashboardThermostatFeed.MaximumHistoryInterval);
        using var feed = new DashboardThermostatFeed(store, () => throw new AssertFailedException("Unexpected TCC client."),
            clock, NullLogger<DashboardThermostatFeed>.Instance);
        await using var services = new ServiceCollection().AddLogging().AddSingleton(store).AddSingleton(feed)
            .AddSingleton<TimeProvider>(clock).BuildServiceProvider();
        await using var renderer = new DashboardWeatherTests.InteractiveRenderer(services);
        var dashboard = await renderer.StartAsync<HvacEnergyDashboard>();

        Assert.IsTrue(await renderer.HasAttributeAsync(dashboard, "value", "2026-12-23"));
        Assert.IsFalse(await renderer.HasAttributeAsync(dashboard, "name", "Yearly"));
        Assert.IsTrue(await renderer.HasTextAsync(dashboard, "No thermostat history for this period."));

        await renderer.ClickAsync(dashboard, "Weekly");
        Assert.IsFalse(await renderer.HasTextAsync(dashboard, "No thermostat history for this period."));

        await renderer.ChangeAsync(dashboard, "input", "2026-12-23", "2026-12-01");
        Assert.IsTrue(await renderer.HasTextAsync(dashboard, "No thermostat history for this period."));

        await renderer.ClickAsync(dashboard, "Monthly");
        Assert.IsFalse(await renderer.HasTextAsync(dashboard, "No thermostat history for this period."));
    }

    [TestMethod]
    public async Task PollsEveryFiveMinutesAndPreservesOnlyFailedDevicesLastReadings()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var start = new DateTimeOffset(2026, 12, 21, 14, 0, 0, TimeSpan.Zero);
        var clock = new ScheduledClock(start);
        var store = Open();
        store.SaveTccAccount("test-user", "test+password");
        store.SaveWeatherPreferences(new(true, "60601", new("Chicago", "IL", 41.88, -87.63, "America/Chicago"),
            null, null, false, false, 1, false));
        var weatherRequests = 0;
        using var weatherHandler = new DashboardWeatherTests.ForecastHandler(() => ++weatherRequests == 1
            ? DashboardWeatherTests.ForecastResponse() : new(HttpStatusCode.ServiceUnavailable));
        var services = new ServiceCollection();
        services.AddHttpClient(nameof(WeatherForecast), client => client.BaseAddress = new Uri("https://api.open-meteo.com/"))
            .ConfigurePrimaryHttpMessageHandler(() => weatherHandler);
        await using var provider = services.BuildServiceProvider();
        var weather = new WeatherForecast(provider.GetRequiredService<IHttpClientFactory>(), clock, TimeSpan.FromMinutes(1));
        using var handler = new PortalHandler
        {
            DiscoveryResponse = attempt => attempt is >= 5 and <= 8 ? new(HttpStatusCode.ServiceUnavailable) : null,
        };
        using var feed = new DashboardThermostatFeed(store, () => CreateClient(handler), clock,
            NullLogger<DashboardThermostatFeed>.Instance, weather);
        var updates = Observe(feed);
        await feed.StartAsync(limit.Token);
        try
        {
            Assert.IsTrue((await updates.ReadAsync(limit.Token)).Visible);
            var first = await updates.ReadAsync(limit.Token);
            Assert.AreEqual(new ThermostatStatus(1, "Downstairs", new(70.5, "F", 42, TccMode.Heat, TccActivity.Neither),
                start), first.Devices[0]);
            Assert.AreEqual(new ThermostatStatus(2, "Upstairs", new(21, "C", null, TccMode.Auto, TccActivity.Cooling),
                start), first.Devices[1]);
            Assert.AreEqual(1, handler.SignIns);
            var firstView = await Render(feed);
            StringAssert.Contains(firstView, "70"); // Decimal separator follows the host's culture.
            StringAssert.Contains(firstView, "°F");
            StringAssert.Contains(firstView, "21°C");
            Assert.IsFalse(firstView.Contains("<time", StringComparison.Ordinal));
            Assert.IsFalse(firstView.Contains("Last updated", StringComparison.Ordinal));
            Assert.IsFalse(firstView.Contains(">Indoor humidity", StringComparison.Ordinal));
            StringAssert.Matches(firstView, new Regex(
                """<span class="thermostat-humidity" role="img" aria-label="Indoor humidity: 42%"[^>]*>\s*<svg[^>]*>[\s\S]*?</svg>\s*42%\s*</span>"""));
            StringAssert.Contains(firstView, "class=\"thermostat-mode\" role=\"img\" aria-label=\"Mode: Heat\"");
            StringAssert.Contains(firstView, "class=\"thermostat-activity\" role=\"img\" aria-label=\"Activity: Not heating or cooling\"");
            StringAssert.Contains(firstView, "aria-label=\"Mode: Auto\"");
            StringAssert.Contains(firstView, "aria-label=\"Activity: Cooling\"");
            StringAssert.Contains(firstView, "aria-label=\"Indoor humidity: Unavailable\"");
            Assert.IsFalse(firstView.Contains("test+password", StringComparison.Ordinal));
            Assert.IsFalse(firstView.Contains("99", StringComparison.Ordinal));
            Assert.AreEqual(firstView, await Render(feed));
            Assert.AreEqual(5, handler.Requests);

            await clock.Tick(TimeSpan.FromMinutes(5), limit.Token);
            foreach (var seconds in new[] { 1, 2, 4 })
                await clock.Tick(TimeSpan.FromSeconds(seconds), limit.Token);
            var partial = await updates.ReadAsync(limit.Token);
            Assert.IsNull(partial.Error);
            Assert.AreEqual(new ThermostatStatus(1, "Downstairs", new(71, "F", null, TccMode.Heat, TccActivity.Heating),
                start.AddMinutes(5).AddSeconds(7)), partial.Devices[0]);
            Assert.AreEqual(first.Devices[1] with { Stale = true }, partial.Devices[1]);
            var partialView = await Render(feed);
            StringAssert.Contains(partialView, "aria-label=\"Activity: Heating\"");
            StringAssert.Contains(partialView, "Stale");
            Assert.AreEqual(1, handler.SignIns);
            Assert.AreEqual(11, handler.Requests);

            await clock.Tick(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(7), limit.Token);
            await clock.Tick(TimeSpan.FromSeconds(1), limit.Token);
            var recovered = await updates.ReadAsync(limit.Token);
            Assert.IsNull(recovered.Error);
            Assert.IsTrue(recovered.Devices.All(device => !device.Stale && device.Updated == start.AddMinutes(10).AddSeconds(1)));
            Assert.AreEqual(new TccReading(71, "F", null, TccMode.Cool), recovered.Devices[0].Reading);
            var recoveredView = await Render(feed);
            StringAssert.Contains(recoveredView, "aria-label=\"Mode: Cool\"");
            StringAssert.Contains(recoveredView, "aria-label=\"Activity: Unavailable\"");
            Assert.IsFalse(recoveredView.Contains("Activity: Heating", StringComparison.Ordinal));
            Assert.AreEqual(2, handler.SignIns);

            await clock.Tick(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1), limit.Token);
            foreach (var seconds in new[] { 1, 2, 4 })
                await clock.Tick(TimeSpan.FromSeconds(seconds), limit.Token);
            var failed = await updates.ReadAsync(limit.Token);
            Assert.AreEqual(DashboardThermostatFeed.RefreshError, failed.Error);
            CollectionAssert.AreEqual(recovered.Devices.Select(device => device with { Stale = true }).ToArray(),
                failed.Devices.ToArray());

            await clock.Tick(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(7), limit.Token);
            var nextPoll = await updates.ReadAsync(limit.Token);
            Assert.IsNull(nextPoll.Error);
            Assert.IsTrue(nextPoll.Devices.All(device => !device.Stale));
        }
        finally
        {
            await feed.StopAsync(limit.Token);
        }

        var reopened = Open();
        var persisted = reopened.GetHvacHistory(start, start.AddHours(1));
        Assert.HasCount(7, persisted);
        Assert.AreEqual(new TccReading(70.5, "F", 42, TccMode.Heat, TccActivity.Neither), persisted[0].Reading);
        Assert.AreEqual(20d / 9, persisted[0].OutdoorCelsius);
        var partialHistory = persisted.Single(reading => reading.Observed == start.AddMinutes(5).AddSeconds(7));
        Assert.AreEqual(1L, partialHistory.ThermostatId);
        Assert.AreEqual(start, partialHistory.RuntimeStart);
        Assert.AreEqual(TccActivity.Neither, partialHistory.RuntimeActivity);
        Assert.IsNull(partialHistory.OutdoorCelsius);
        Assert.IsTrue(persisted.Where(reading => reading.Observed > partialHistory.Observed)
            .All(reading => reading.RuntimeStart is null));

        var restart = start.AddMinutes(25);
        using var restartedHandler = new PortalHandler();
        using var restartedFeed = new DashboardThermostatFeed(reopened, () => CreateClient(restartedHandler),
            new ScheduledClock(restart), NullLogger<DashboardThermostatFeed>.Instance);
        var restarted = Observe(restartedFeed);
        await restartedFeed.StartAsync(limit.Token);
        try
        {
            await restarted.ReadAsync(limit.Token);
            await restarted.ReadAsync(limit.Token);
            var afterRestart = reopened.GetHvacHistory(restart, restart.AddMinutes(1));
            Assert.HasCount(2, afterRestart);
            Assert.IsTrue(afterRestart.All(reading => reading.RuntimeStart is null));
        }
        finally { await restartedFeed.StopAsync(limit.Token); }
    }

    [TestMethod]
    public async Task DiscoveryRetriesTransientFailuresWithoutRepeatingSignIn()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new ScheduledClock(DateTimeOffset.UnixEpoch);
        using var handler = new PortalHandler
        {
            DiscoveryResponse = attempt => attempt switch
            {
                1 => throw new HttpRequestException("Temporary connection failure."),
                2 => throw new TaskCanceledException("Request timed out."),
                _ => new(HttpStatusCode.OK) { Content = new StringContent("""[{"Devices":[{"DeviceID":1,"Name":"Downstairs"}]}]""") },
            },
        };
        using var client = CreateClient(handler);

        var read = client.ReadAsync("test-user", "test+password", clock, limit.Token);
        await clock.Tick(TimeSpan.FromSeconds(1), limit.Token);
        await clock.Tick(TimeSpan.FromSeconds(2), limit.Token);
        Assert.IsNotNull((await read.WaitAsync(limit.Token)).Single().Reading);
        Assert.AreEqual(1, handler.SignIns);
        Assert.AreEqual(6, handler.Requests);
    }

    [TestMethod]
    [DataRow(2, 1, true)]
    [DataRow(5, 3, false)]
    public async Task DeviceRateLimitRetriesAfterTenSecondsWithoutSkippingOtherDevices(
        int recoveryAttempt, int retries, bool recovered)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new ScheduledClock(DateTimeOffset.UnixEpoch);
        var requests = new List<(string Name, TimeSpan Elapsed)>();
        var downstairsAttempts = 0;
        using var handler = new PortalHandler
        {
            DeviceResponse = path =>
            {
                var name = path.EndsWith("/1", StringComparison.Ordinal) ? "Downstairs" : "Upstairs";
                requests.Add((name, clock.GetUtcNow() - DateTimeOffset.UnixEpoch));
                return name == "Downstairs" && ++downstairsAttempts < recoveryAttempt
                    ? new(HttpStatusCode.TooManyRequests)
                    : null;
            },
        };
        using var client = CreateClient(handler);

        var read = client.ReadAsync("test-user", "test+password", clock, limit.Token);
        for (var retry = 0; retry < retries; retry++)
            await clock.Tick(TimeSpan.FromSeconds(10), limit.Token);
        var results = await read.WaitAsync(limit.Token);

        var expectedRequests = new[] { ("Downstairs", TimeSpan.Zero), ("Upstairs", TimeSpan.Zero) }
            .Concat(Enumerable.Range(1, retries).Select(retry => ("Downstairs", TimeSpan.FromSeconds(10 * retry))))
            .ToArray();
        CollectionAssert.AreEqual(expectedRequests, requests);
        Assert.AreEqual(recovered, results.Single(device => device.Id == 1).Reading is not null);
        Assert.IsNotNull(results.Single(device => device.Id == 2).Reading);
        Assert.AreEqual(1, handler.SignIns);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.TooManyRequests, null, HttpStatusCode.TooManyRequests)]
    [DataRow(HttpStatusCode.Unauthorized, null, HttpStatusCode.Unauthorized)]
    [DataRow(HttpStatusCode.Found, "/portal/Error/TooManyAttempts", HttpStatusCode.TooManyRequests)]
    [DataRow(HttpStatusCode.Found, null, HttpStatusCode.Unauthorized)]
    public async Task RejectedOrRateLimitedSignInDoesNotRetry(HttpStatusCode status, string? location, HttpStatusCode expected)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new ScheduledClock(DateTimeOffset.UnixEpoch);
        using var handler = new PortalHandler
        {
            SignInResponse = () => new(status) { Headers = { Location = location is null ? null : new Uri(location, UriKind.Relative) } },
            DiscoveryResponse = _ => new(HttpStatusCode.OK)
            {
                Content = new StringContent("<html>Sign in</html>", null, "text/html"),
            },
        };
        using var client = CreateClient(handler);

        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            client.ReadAsync("test-user", "test+password", clock, limit.Token).WaitAsync(limit.Token));
        Assert.AreEqual(expected, error.StatusCode);
        Assert.AreEqual(1, handler.SignIns);
        Assert.AreEqual(location is null && status == HttpStatusCode.Found ? 3 : 2, handler.Requests);
    }

    [TestMethod]
    public async Task CancellationStopsPendingRetry()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var poll = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var clock = new ScheduledClock(DateTimeOffset.UnixEpoch);
        using var handler = new PortalHandler { DiscoveryResponse = _ => new(HttpStatusCode.ServiceUnavailable) };
        using var client = CreateClient(handler);

        var read = client.ReadAsync("test-user", "test+password", clock, poll.Token);
        await clock.WaitForDelay(TimeSpan.FromSeconds(1), limit.Token);
        poll.Cancel();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => read.WaitAsync(limit.Token));
        Assert.AreEqual(3, handler.Requests);
    }

    private DeviceStore Open()
    {
        var store = new DeviceStore(Path.Combine(root.FullName, "devices.db"),
            DataProtectionProvider.Create(root).CreateProtector("TestDevices"));
        store.Initialize();
        return store;
    }

    private static ChannelReader<ThermostatSnapshot> Observe(DashboardThermostatFeed feed)
    {
        var updates = Channel.CreateUnbounded<ThermostatSnapshot>();
        feed.Changed += () => updates.Writer.TryWrite(feed.Snapshot);
        return updates.Reader;
    }

    private static TccClient CreateClient(HttpMessageHandler handler) =>
        new(new HttpClient(handler, disposeHandler: false)
        {
            BaseAddress = new Uri("https://www.mytotalconnectcomfort.com/portal/")
        });

    private static async Task<string> Render(DashboardThermostatFeed feed)
    {
        await using var services = new ServiceCollection().AddLogging().AddSingleton(feed).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            WebUtility.HtmlDecode((await renderer.RenderComponentAsync<DashboardThermostats>()).ToHtmlString()));
    }

    private sealed class PortalHandler(string username = "test-user", string password = "test+password",
        string downstairs = "Downstairs") : HttpMessageHandler
    {
        internal int Requests { get; private set; }
        internal int SignIns { get; private set; }
        internal Func<HttpResponseMessage>? SignInResponse { get; init; }
        internal Func<int, HttpResponseMessage?>? DiscoveryResponse { get; init; }
        internal Func<string, HttpResponseMessage?>? DeviceResponse { get; init; }
        private int polls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var path = request.RequestUri?.PathAndQuery;
            if (path == "/portal/" && request.Method == HttpMethod.Get)
                return Content("sign in");
            if (path == "/portal/" && request.Method == HttpMethod.Post)
            {
                var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.AreEqual(username, form["UserName"].ToString());
                Assert.AreEqual(password, form["Password"].ToString());
                SignIns++;
                return SignInResponse?.Invoke() ?? new(HttpStatusCode.Found);
            }

            Assert.AreEqual("XMLHttpRequest", request.Headers.GetValues("X-Requested-With").Single());
            if (path == "/portal/Location/GetLocationListData?page=1&filter=" && request.Method == HttpMethod.Post)
            {
                polls++;
                if (DiscoveryResponse?.Invoke(polls) is { } response) return response;
                return polls == 3
                    ? new(HttpStatusCode.Found) { Headers = { Location = new Uri("/portal/", UriKind.Relative) } }
                    : Content($$"""[{"Devices":[{"DeviceID":1,"Name":"{{downstairs}}"}]},{"Devices":[{"DeviceID":"2","Name":"Upstairs"}]}]""");
            }
            Assert.AreEqual(HttpMethod.Get, request.Method);
            if (path is not null && DeviceResponse?.Invoke(path) is { } deviceResponse) return deviceResponse;
            return path switch
            {
                "/portal/Device/CheckDataSession/1" => Content(polls switch
                {
                    1 => """
                        {"success":1,"deviceLive":true,"communicationLost":false,"latestData":{"uiData":{
                          "DispTemperature":70.5,"DisplayUnits":"F","HeatSetpoint":99,
                          "IndoorHumidity":42,"IndoorHumiditySensorAvailable":true,"IndoorHumiditySensorNotFault":true,
                          "SystemSwitchPosition":1,"EquipmentOutputStatus":0}}}
                        """,
                    2 => """
                        {"success":1,"deviceLive":true,"communicationLost":false,"latestData":{"uiData":{
                          "DispTemperature":71,"DisplayUnits":"F",
                          "IndoorHumidity":101,"IndoorHumiditySensorAvailable":true,"IndoorHumiditySensorNotFault":true,
                          "SystemSwitchPosition":"1","EquipmentOutputStatus":"1"}}}
                        """,
                    _ => """
                        {"success":1,"deviceLive":true,"communicationLost":false,"latestData":{"uiData":{
                          "DispTemperature":71,"DisplayUnits":"F","IndoorHumidity":"--",
                          "SystemSwitchPosition":3,"EquipmentOutputStatus":null}}}
                        """,
                }),
                "/portal/Device/CheckDataSession/2" => Content(polls == 2
                    ? """{"success":1,"deviceLive":true,"communicationLost":true,"latestData":{"uiData":{"DispTemperature":20,"DisplayUnits":"C"}}}"""
                    : """
                      {"success":1,"deviceLive":true,"communicationLost":false,"latestData":{"uiData":{
                        "DispTemperature":"21","DisplayUnits":"C",
                        "IndoorHumidity":40,"IndoorHumiditySensorAvailable":true,"IndoorHumiditySensorNotFault":false,
                        "SystemSwitchPosition":5,"EquipmentOutputStatus":2}}}
                      """),
                _ => throw new AssertFailedException($"Unexpected request: {request.Method} {path}."),
            };
        }

        private static HttpResponseMessage Content(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };
    }
}
