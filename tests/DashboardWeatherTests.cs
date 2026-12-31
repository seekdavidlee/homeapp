using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class DashboardWeatherTests
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("HomeAppWeatherTests-");
    private static readonly WeatherPreferences Settings = new(true, "02108",
        new("Boston", "Massachusetts", 42.35843, -71.05977, "America/New_York"),
        42.35, -71.05, false, false, 1, true);

    [TestCleanup]
    public void Cleanup() => root.Delete(recursive: true);

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task FullWidthDashboard_PutsOnlyTheEnabledWeatherSummaryBesideBothCameras(bool enabled)
    {
        using var handler = new ForecastHandler(ForecastResponse);
        using var client = new HttpClient(handler, disposeHandler: false);
        var configuration = await Configuration.LoadAsync(Path.Combine(root.FullName, ".env"), _ => null, client);
        await using var services = CreateRegistrations(Settings with { Enabled = enabled }, handler, TimeProvider.System)
            .AddSingleton<IConfiguration>(configuration).AddSingleton<DeviceMonitoring>()
            .AddSingleton<RecordingActionUploads>()
            .AddSingleton(provider => new DashboardThermostatFeed(provider.GetRequiredService<DeviceStore>(),
                () => new TccClient(new HttpClient(new ForecastHandler(() => new(HttpStatusCode.ServiceUnavailable)))
                {
                    BaseAddress = new Uri("https://tcc.example.test/")
                }), TimeProvider.System, provider.GetRequiredService<ILogger<DashboardThermostatFeed>>()))
            .AddSingleton<IJSRuntime, DashboardCameraTests.UnusedJsRuntime>().BuildServiceProvider();
        var store = services.GetRequiredService<DeviceStore>();
        store.Save(null, "Front door", "RTSP", "rtsp://192.168.1.1/live", "", "");
        store.Save(null, "Back door", "RTSP", "rtsp://192.168.1.2/live", "", "");

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var calendar = services.GetRequiredService<DashboardCalendarFeed>();
        store.SaveDashboardCalendarPreferences(true);
        var calendarShown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        calendar.Changed += () => calendarShown.TrySetResult();
        await calendar.StartAsync(limit.Token);
        await calendarShown.Task.WaitAsync(limit.Token);
        var thermostats = services.GetRequiredService<DashboardThermostatFeed>();
        store.SaveTccAccount("test-user", "test-password");
        var thermostatsShown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        thermostats.Changed += () => thermostatsShown.TrySetResult();
        await thermostats.StartAsync(limit.Token);
        await thermostatsShown.Task.WaitAsync(limit.Token);

        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(Dashboard.TilesOnly)] = true });
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            WebUtility.HtmlDecode((await renderer.RenderComponentAsync<Dashboard>(parameters)).ToHtmlString()));

        var grid = Regex.Match(html, """<div class="camera-grid">[\s\S]*?</div>\s*(?=<div class="dashboard-bottom">)""");
        StringAssert.Contains(grid.Value, "Main camera");
        StringAssert.Contains(grid.Value, "Rotating camera");
        if (enabled)
        {
            StringAssert.Matches(grid.Value, new Regex(
                """class="rotating-camera"[\s\S]*?</section>\s*</div>\s*<section class="panel dashboard-weather-summary"[\s\S]*Boston, Massachusetts[\s\S]*36°F[\s\S]*Next hour"""));
            Assert.IsFalse(grid.Value.Contains("<table", StringComparison.Ordinal));
            StringAssert.Matches(html[(grid.Index + grid.Length)..], new Regex(
                """<div class="dashboard-bottom">\s*<section class="panel dashboard-weather"[\s\S]*<svg class="forecast-chart"[^>]*role="img"[\s\S]*?</section>\s*<section class="panel dashboard-thermostats"[\s\S]*?</section>\s*<section class="panel dashboard-calendar" """));
        }
        else
        {
            Assert.IsFalse(html.Contains("dashboard-weather", StringComparison.Ordinal));
            Assert.IsNull(handler.Request);
        }
        await calendar.StopAsync(limit.Token);
        await thermostats.StopAsync(limit.Token);
    }

    [TestMethod]
    [DataRow(1, 24, false, "24-hour forecast")]
    [DataRow(2, 24, true, "48-hour forecast")]
    [DataRow(7, 7, false, "7-day forecast")]
    public async Task GivenEnabledWeather_WhenRendered_UsesSavedUnitsAndForecastRange(
        int range, int expectedPoints, bool metric, string heading)
    {
        using var handler = new ForecastHandler(ForecastResponse);
        var html = await RenderAsync(Settings with { ForecastDays = range, Celsius = metric, KilometersPerHour = metric }, handler);

        Assert.IsFalse(html.Contains("<table", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("<details", StringComparison.Ordinal));
        StringAssert.Contains(html, heading);
        var card = Regex.Match(html, """<section[^>]*aria-labelledby="dashboard-next-hour-heading"[^>]*>[\s\S]*?</section>""").Value;
        Assert.IsFalse(card.Contains("<time", StringComparison.Ordinal));
        StringAssert.Contains(card, metric ? "37°C" : "37°F");
        Assert.IsFalse(html.Contains("rotation-timer", StringComparison.Ordinal));
        StringAssert.Contains(html, "Boston, Massachusetts");
        var current = Regex.Match(html, """<section[^>]*aria-labelledby="dashboard-current-weather-heading"[^>]*>[\s\S]*?</section>""").Value;
        StringAssert.Contains(current, ">Now</h3>");
        StringAssert.Contains(current, metric ? "36°C" : "36°F");
        StringAssert.Contains(current, metric ? "Wind 12 km/h" : "Wind 12 mph");
        StringAssert.Contains(current, "Partly cloudy");
        var chart = Regex.Match(html, """<svg class="forecast-chart"[\s\S]*?</svg>""").Value;
        string[] series = range == 7
            ? ["High (°F)", "Low (°F)", "Precipitation chance (%)"]
            : [$"Temperature ({(metric ? "°C" : "°F")})", "Precipitation chance (%)"];
        var start = new DateTime(2026, 12, 20, 7, 0, 0);
        var expectedTimes = Enumerable.Range(0, expectedPoints).Select(index => range == 7
            ? start.AddDays(index).ToString("ddd, MMM d")
            : start.AddHours(1 + index * range).ToString("ddd, MMM d h tt")).ToArray();
        foreach (var label in series)
        {
            var plot = Regex.Match(chart, $"""aria-label="{Regex.Escape(label)}">[\s\S]*?</g>""").Value;
            Assert.AreEqual(expectedPoints, Regex.Count(plot, "<circle"), label);
            var timestamps = Regex.Matches(plot, "<title>([^<]+) · ").Select(match => match.Groups[1].Value).ToArray();
            CollectionAssert.AreEqual(expectedTimes, timestamps, label);
        }
        StringAssert.Contains(chart, range == 7 ? "60%</title>" : "20%</title>");
        if (range == 7)
        {
            StringAssert.Contains(chart, "42°F</title>");
            StringAssert.Contains(chart, "31°F</title>");
        }
        var query = QueryHelpers.ParseQuery(handler.Request!.Query);
        Assert.AreEqual("42.35843", query["latitude"].ToString());
        Assert.AreEqual("-71.05977", query["longitude"].ToString());
        Assert.AreEqual("America/New_York", query["timezone"].ToString());
        Assert.AreEqual(metric ? "celsius" : "fahrenheit", query["temperature_unit"].ToString());
        Assert.AreEqual(metric ? "kmh" : "mph", query["wind_speed_unit"].ToString());
        Assert.AreEqual("49", query["forecast_hours"].ToString());
        Assert.AreEqual("7", query["forecast_days"].ToString());
        CollectionAssert.Contains(query["hourly"].ToString().Split(','), "weather_code");
    }

    [TestMethod]
    public async Task GivenLegacyRotationSettings_WhenRendered_ShowsNextHourAndTheEntireChart()
    {
        using var handler = new ForecastHandler(ForecastResponse);
        var html = await RenderAsync(Settings with { AdditionalForecastHours = 2 }, handler);

        var card = Regex.Match(html, """<section[^>]*aria-labelledby="dashboard-next-hour-heading"[^>]*>[\s\S]*?</section>""");
        StringAssert.Contains(card.Value, """<strong class="dashboard-weather-temperature">37°F</strong>""");
        StringAssert.Matches(card.Value, new Regex(
            """<svg class="dashboard-weather-icon" width="28" height="28"[^>]*aria-label="Clear"[^>]*>\s*<circle"""));
        StringAssert.Matches(card.Value, new Regex(
            """<span class="dashboard-precipitation" role="img" aria-label="Precipitation chance: 20%"[^>]*>\s*<svg[^>]*aria-hidden="true"[^>]*>[\s\S]*?</svg>\s*20%\s*</span>"""));
        var chart = Regex.Match(html, """<svg class="forecast-chart"[\s\S]*?</svg>""");
        Assert.IsTrue(card.Index + card.Length <= chart.Index);
        var temperatures = Regex.Matches(chart.Value, @"Temperature \(°F\): (\d+)°F</title>")
            .Select(match => int.Parse(match.Groups[1].Value)).ToArray();
        CollectionAssert.AreEqual(Enumerable.Range(37, 24).ToArray(), temperatures);
    }

    [TestMethod]
    public async Task GivenUnavailableHourlyReading_WhenRendered_LeavesAGapInTheTemperatureSeries()
    {
        using var handler = new ForecastHandler(() => ForecastResponse(missingTemperatureHour: 3));
        var html = await RenderAsync(Settings, handler);

        var series = Regex.Match(html, """<g class="forecast-temperature"[\s\S]*?</g>""").Value;
        Assert.AreEqual(23, Regex.Count(series, "<circle"));
        Assert.AreEqual(2, Regex.Count(Regex.Match(series, """<path d="([^"]+)""").Groups[1].Value, "M "));
    }

    [TestMethod]
    [DataRow(null, 30)]
    [DataRow("5", 5)]
    public async Task ForecastRequestsInDifferentScopes_ShareAnInFlightRequestAndReuseItUntilExpiry(
        string? configuredMinutes, int expectedMinutes)
    {
        var response = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new ForecastHandler(ForecastResponse, response.Task);
        using var configClient = new HttpClient();
        var configuration = await Configuration.LoadAsync(Path.Combine(root.FullName, ".env"),
            key => key == "HOMEAPP_WEATHER_CACHE_MINUTES" ? configuredMinutes : null, configClient);
        var clock = new DashboardClock();
        await using var services = CreateServices(Settings, handler, clock, configuration.WeatherCacheDuration);
        using var firstScope = services.CreateScope();
        using var secondScope = services.CreateScope();
        using var canceled = new CancellationTokenSource();
        var first = firstScope.ServiceProvider.GetRequiredService<WeatherForecast>();
        var second = secondScope.ServiceProvider.GetRequiredService<WeatherForecast>();

        var firstLoad = first.GetAsync(Settings, canceled.Token);
        var secondLoad = second.GetAsync(Settings with { ForecastDays = 7 }, CancellationToken.None);
        canceled.Cancel();
        response.SetResult();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => firstLoad);
        var forecast = await secondLoad;

        clock.Advance(TimeSpan.FromMinutes(expectedMinutes) - TimeSpan.FromTicks(1));
        Assert.AreSame(forecast, await first.GetAsync(Settings, CancellationToken.None));
        Assert.AreEqual(1, handler.RequestCount);
        clock.Advance(TimeSpan.FromTicks(1));

        Assert.AreNotSame(forecast, await second.GetAsync(Settings, CancellationToken.None));
        Assert.AreEqual(2, handler.RequestCount);
    }

    [TestMethod]
    public async Task DifferentForecastLocationsTimeZonesAndUnits_DoNotShareCacheEntries()
    {
        using var handler = new ForecastHandler(ForecastResponse);
        await using var services = CreateServices(Settings, handler, TimeProvider.System);
        var forecasts = services.GetRequiredService<WeatherForecast>();
        var original = await forecasts.GetAsync(Settings, CancellationToken.None);

        WeatherPreferences[] variants =
        [
            Settings with { Location = Settings.Location with { Latitude = 43 } },
            Settings with { Location = Settings.Location with { Longitude = -72 } },
            Settings with { Location = Settings.Location with { TimeZone = "America/Chicago" } },
            Settings with { Celsius = true },
            Settings with { KilometersPerHour = true }
        ];
        foreach (var variant in variants)
            Assert.AreNotSame(original, await forecasts.GetAsync(variant, CancellationToken.None));

        Assert.AreSame(original, await forecasts.GetAsync(Settings, CancellationToken.None));
        Assert.AreEqual(variants.Length + 1, handler.RequestCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GivenWeatherIsNotEnabled_WhenRendered_DoesNotRequestOrShowWeather(bool hasPreferences)
    {
        using var handler = new ForecastHandler(() => throw new AssertFailedException("Unexpected forecast request."));
        var html = await RenderAsync(hasPreferences ? Settings with { Enabled = false } : null, handler);

        Assert.AreEqual("", html);
        Assert.IsNull(handler.Request);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GivenUnavailableOrIncompleteForecast_WhenRendered_ShowsErrorWithoutControls(bool incomplete)
    {
        using var handler = new ForecastHandler(() => incomplete
            ? ForecastResponse(rainChanceHours: 48)
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var html = await RenderAsync(Settings, handler);

        StringAssert.Contains(html, "Open-Meteo weather is unavailable.");
        Assert.IsFalse(Regex.IsMatch(html, @"<(button|select|a)\b"));
        Assert.IsFalse(html.Contains("forecast-chart", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task GivenOpenDashboard_WhenRefreshFailsThenRecovers_UpdatesThePinnedHour()
    {
        var requests = 0;
        using var handler = new ForecastHandler(() => ++requests switch
        {
            1 => ForecastResponse(),
            2 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            _ => ForecastResponse(observedHour: 1)
        });
        var clock = new DashboardClock();
        var interval = TimeSpan.FromMinutes(5);
        await using var services = CreateServices(Settings, handler, clock, interval);
        await using var renderer = new InteractiveRenderer(services);
        var component = await renderer.StartAsync<DashboardWeather>();
        Assert.IsTrue(await renderer.HasTextAsync(component, "37°F"));

        await renderer.WaitForUpdateAsync(() => clock.Tick(interval));
        Assert.IsFalse(await renderer.HasAttributeAsync(component, "aria-labelledby", "dashboard-next-hour-heading"));
        Assert.IsTrue(await renderer.HasAttributeAsync(component, "role", "alert"));

        await renderer.WaitForUpdateAsync(() => clock.Tick(interval));
        Assert.IsTrue(await renderer.HasTextAsync(component, "38°F"));
        Assert.IsFalse(await renderer.HasAttributeAsync(component, "role", "alert"));
    }

    [TestMethod]
    [DataRow(0, 2)]
    [DataRow(10, 0)]
    public async Task OpenDashboard_RefreshesAtSharedCacheExpiry_EvenAfterADelayedTickOrCacheHit(
        int cachedMinutes, int delayedSeconds)
    {
        using var handler = new ForecastHandler(ForecastResponse);
        var clock = new DashboardClock();
        var interval = TimeSpan.FromMinutes(30);
        await using var services = CreateServices(Settings, handler, clock, interval);
        if (cachedMinutes > 0)
        {
            await services.GetRequiredService<WeatherForecast>().GetAsync(Settings, CancellationToken.None);
            clock.Advance(TimeSpan.FromMinutes(cachedMinutes));
        }

        await using var renderer = new InteractiveRenderer(services);
        await renderer.StartAsync<DashboardWeather>();
        Assert.AreEqual(1, handler.RequestCount);

        var firstDelay = interval - TimeSpan.FromMinutes(cachedMinutes);
        await renderer.WaitForUpdateAsync(() => clock.Tick(firstDelay, TimeSpan.FromSeconds(delayedSeconds)));
        Assert.AreEqual(2, handler.RequestCount);

        await renderer.WaitForUpdateAsync(() => clock.Tick(interval));
        Assert.AreEqual(3, handler.RequestCount);
    }

    [TestMethod]
    public async Task GivenLegacyRotationSettings_WhenSavingRange_PreservesStoredValuesWithoutShowingControls()
    {
        var saved = Settings with { AdditionalForecastHours = 8, ForecastRotationSeconds = 24 };
        using var handler = new ForecastHandler(() => throw new AssertFailedException("Unexpected forecast request."));
        await using var services = CreateServices(saved, handler, TimeProvider.System);
        await using var renderer = new InteractiveRenderer(services);
        var component = await renderer.StartAsync<DashboardWeatherPreferences>();

        Assert.IsFalse(await renderer.HasTextAsync(component, "Forecast rotation interval (seconds)"));
        Assert.IsFalse(await renderer.HasTextAsync(component, "Additional forecast hours per group"));
        await renderer.ChangeAsync(component, "select", "1", "2");
        await renderer.SubmitAsync(component);

        Assert.AreEqual(saved with { ForecastDays = 2 },
            services.GetRequiredService<DeviceStore>().GetWeatherPreferences());
    }

    private async Task<string> RenderAsync(WeatherPreferences? preferences, ForecastHandler handler)
    {
        await using var services = CreateServices(preferences, handler, TimeProvider.System);
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            WebUtility.HtmlDecode((await renderer.RenderComponentAsync<DashboardWeather>()).ToHtmlString()));
    }

    private ServiceProvider CreateServices(WeatherPreferences? preferences, ForecastHandler handler, TimeProvider clock,
        TimeSpan? cacheDuration = null) =>
        CreateRegistrations(preferences, handler, clock, cacheDuration).BuildServiceProvider();

    private IServiceCollection CreateRegistrations(WeatherPreferences? preferences, ForecastHandler handler, TimeProvider clock,
        TimeSpan? cacheDuration = null)
    {
        var store = new DeviceStore(Path.Combine(root.FullName, "devices.db"),
            DataProtectionProvider.Create(root).CreateProtector("TestDevices"));
        store.Initialize();
        if (preferences is not null) store.SaveWeatherPreferences(preferences);
        var services = new ServiceCollection().AddLogging().AddSingleton(store).AddSingleton(clock)
            .AddSingleton(provider => new HomeMaintenanceFeed(store, new(), provider.GetRequiredService<IHttpClientFactory>(),
                clock, provider.GetRequiredService<ILogger<HomeMaintenanceFeed>>()))
            .AddSingleton<DashboardCalendarPrivacy>()
            .AddSingleton(_ => new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri("https://api.open-meteo.com/") })
            .AddSingleton(provider => new WeatherForecast(provider.GetRequiredService<IHttpClientFactory>(),
                clock, cacheDuration ?? Configuration.DefaultWeatherCacheDuration))
            .AddSingleton(provider => new DashboardCalendarFeed(store, new HttpClient(), clock,
                provider.GetRequiredService<ILogger<DashboardCalendarFeed>>()))
            .AddSingleton<WeatherGeocoding>();
        services.AddHttpClient(nameof(WeatherForecast), client => client.BaseAddress = new Uri("https://api.open-meteo.com/"))
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        return services;
    }

    internal static HttpResponseMessage ForecastResponse() => ForecastResponse(rainChanceHours: 49);

    private static HttpResponseMessage ForecastResponse(int rainChanceHours = 49, int observedHour = 0, int? missingTemperatureHour = null)
    {
        var start = new DateTime(2026, 12, 20, 7, 0, 0);
        return new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                current = new { time = start.AddHours(observedHour).AddMinutes(15), temperature_2m = 36, wind_speed_10m = 12, weather_code = 2 },
                hourly = new
                {
                    time = Enumerable.Range(0, 49).Select(hour => start.AddHours(hour + observedHour)),
                    temperature_2m = Enumerable.Range(0, 49).Select(hour => hour == missingTemperatureHour ? (int?)null : 36 + hour + observedHour),
                    precipitation_probability = Enumerable.Repeat(20, rainChanceHours),
                    weather_code = Enumerable.Range(0, 49).Select(hour => hour == 1 ? 0 : 3)
                },
                daily = new
                {
                    time = Enumerable.Range(0, 7).Select(day => DateOnly.FromDateTime(start.AddDays(day))),
                    temperature_2m_max = Enumerable.Repeat(42, 7),
                    temperature_2m_min = Enumerable.Repeat(31, 7),
                    precipitation_probability_max = Enumerable.Repeat(60, 7)
                }
            })
        };
    }

    internal sealed class ForecastHandler(Func<HttpResponseMessage> response, Task? wait = null) : HttpMessageHandler
    {
        internal Uri? Request { get; private set; }
        internal int RequestCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            Request = request.RequestUri;
            if (wait is not null) await wait.WaitAsync(cancellationToken);
            return response();
        }
    }

    private sealed class DashboardClock : TimeProvider
    {
        private readonly List<ManualTimer> timers = [];
        private long ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var oneShot = period == Timeout.InfiniteTimeSpan;
            if (!oneShot) Assert.AreEqual(dueTime, period);
            var timer = new ManualTimer(callback, state, dueTime, ticks + dueTime.Ticks, oneShot, timers);
            timers.Add(timer);
            return timer;
        }

        internal void Advance(TimeSpan interval) => ticks += interval.Ticks;

        internal void Tick(TimeSpan interval, TimeSpan lateness = default)
        {
            var timer = timers.Single(t => t.Delay == interval);
            ticks = Math.Max(ticks, timer.DueAt + lateness.Ticks);
            if (timer.OneShot) timer.Dispose();
            else timer.DueAt += interval.Ticks;
            timer.Tick();
        }

        private sealed class ManualTimer(TimerCallback callback, object? state, TimeSpan delay, long dueAt, bool oneShot,
            List<ManualTimer> timers) : ITimer
        {
            internal TimeSpan Delay { get; } = delay;
            internal long DueAt { get; set; } = dueAt;
            internal bool OneShot { get; } = oneShot;
            internal void Tick() => callback(state);
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => timers.Remove(this);
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

#pragma warning disable BL0006 // Exercise interactive lifecycle and form events that HtmlRenderer does not dispatch.
    internal sealed class InteractiveRenderer(IServiceProvider services)
        : Renderer(services, services.GetRequiredService<ILoggerFactory>())
    {
        private TaskCompletionSource? nextUpdate;
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

        internal Task<int> StartAsync<T>(ParameterView? parameters = null) where T : IComponent => Dispatcher.InvokeAsync(async () =>
        {
            var id = AssignRootComponentId(InstantiateComponent(typeof(T)));
            await RenderRootComponentAsync(id, parameters ?? ParameterView.Empty);
            return id;
        });

        private IEnumerable<RenderTreeFrame> Frames(int id)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            return frames.Array.Take(frames.Count);
        }

        internal Task<bool> HasAttributeAsync(int id, string name, string value) =>
            Dispatcher.InvokeAsync(() => Frames(id).Any(frame => frame.FrameType == RenderTreeFrameType.Attribute &&
                frame.AttributeName == name && Equals(frame.AttributeValue, value)));

        internal Task<bool> HasTextAsync(int id, string text) => Dispatcher.InvokeAsync(() =>
            Frames(id).Any(frame => frame.FrameType switch
            {
                RenderTreeFrameType.Text => frame.TextContent.Contains(text, StringComparison.Ordinal),
                RenderTreeFrameType.Markup => frame.MarkupContent.Contains(text, StringComparison.Ordinal),
                _ => false
            }));

        internal async Task WaitForUpdateAsync(Action trigger)
        {
            var update = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await Dispatcher.InvokeAsync(() =>
            {
                nextUpdate = update;
                trigger();
            });
            await update.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        internal Task ChangeAsync(int id, string element, string oldValue, string value, string? max = null) =>
            DispatchAsync(id, element, "onchange", new ChangeEventArgs { Value = value },
                attributes => attributes.Any(frame => frame.AttributeName == "value" && frame.AttributeValue?.ToString() == oldValue) &&
                    (max is null || attributes.Any(frame => frame.AttributeName == "max" && frame.AttributeValue?.ToString() == max)));

        internal Task SubmitAsync(int id, string? name = null) =>
            DispatchAsync(id, "form", "onsubmit", EventArgs.Empty, attributes =>
                name == null || attributes.Any(frame => frame.AttributeName == "name" && Equals(frame.AttributeValue, name)));

        internal Task ClickAsync(int id, string name) =>
            DispatchAsync(id, "button", "onclick", EventArgs.Empty,
                attributes => attributes.Any(frame => frame.AttributeName == "name" && Equals(frame.AttributeValue, name)));

        internal Task InputAsync(int id, string eventName, string attribute, string match, object value) =>
            DispatchAsync(id, "input", eventName, new ChangeEventArgs { Value = value },
                attributes => attributes.Any(frame => frame.AttributeName == attribute && Equals(frame.AttributeValue, match)));

        private Task DispatchAsync(int id, string element, string eventName, EventArgs args,
            Func<RenderTreeFrame[], bool> matches) => Dispatcher.InvokeAsync(() =>
        {
            var frames = Frames(id).ToArray();
            var handler = frames.Select((frame, index) => (frame, index))
                .Where(pair => pair.frame.FrameType == RenderTreeFrameType.Element && pair.frame.ElementName == element)
                .Select(pair => frames.Skip(pair.index + 1).TakeWhile(frame => frame.FrameType == RenderTreeFrameType.Attribute).ToArray())
                .Where(matches).SelectMany(attributes => attributes).Single(frame => frame.AttributeName == eventName);
            return DispatchEventAsync(handler.AttributeEventHandlerId, null, args);
        });

        protected override void HandleException(Exception exception) => throw new AssertFailedException("Render failed.", exception);

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch)
        {
            nextUpdate?.TrySetResult();
            nextUpdate = null;
            return Task.CompletedTask;
        }
    }
#pragma warning restore BL0006
}
