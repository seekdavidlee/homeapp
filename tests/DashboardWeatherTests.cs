using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
    [DataRow(1, 5, false, "24-hour forecast")]
    [DataRow(2, 48, true, "48-hour forecast")]
    [DataRow(7, 7, false, "7-day forecast")]
    public async Task GivenEnabledWeather_WhenRendered_UsesSavedUnitsAndForecastRange(
        int range, int expectedRows, bool metric, string heading)
    {
        using var handler = new ForecastHandler(ForecastResponse);
        var html = await RenderAsync(Settings with { ForecastDays = range, Celsius = metric, KilometersPerHour = metric }, handler);

        Assert.AreEqual(expectedRows + 1, Regex.Count(html, "<tr>"));
        StringAssert.Contains(html, heading);
        Assert.AreEqual(range == 1, html.Contains(">Next hour</h3>", StringComparison.Ordinal));
        Assert.AreEqual(range == 1, html.Contains("class=\"rotation-timer\"", StringComparison.Ordinal));
        Assert.IsFalse(Regex.IsMatch(html, @"<(button|select|a)\b"));
        StringAssert.Contains(html, "Boston, Massachusetts");
        StringAssert.Contains(html, metric ? "36°C" : "36°F");
        StringAssert.Contains(html, metric ? "Wind 12 km/h" : "Wind 12 mph");
        StringAssert.Contains(html, "Partly cloudy");
        StringAssert.Contains(html, range == 7 ? "High / Low" : "Temperature");
        var query = QueryHelpers.ParseQuery(handler.Request!.Query);
        Assert.AreEqual("42.35843", query["latitude"].ToString());
        Assert.AreEqual("-71.05977", query["longitude"].ToString());
        Assert.AreEqual("America/New_York", query["timezone"].ToString());
        Assert.AreEqual(metric ? "celsius" : "fahrenheit", query["temperature_unit"].ToString());
        Assert.AreEqual(metric ? "kmh" : "mph", query["wind_speed_unit"].ToString());
        Assert.AreEqual("48", query["forecast_hours"].ToString());
        Assert.AreEqual("7", query["forecast_days"].ToString());
    }

    [TestMethod]
    public async Task GivenCustomGroupSize_WhenRendered_ShowsNextHourOutsideTheRotatingTable()
    {
        using var handler = new ForecastHandler(ForecastResponse);
        var html = await RenderAsync(Settings with { AdditionalForecastHours = 2 }, handler);

        var card = Regex.Match(html, """<section[^>]*aria-labelledby="dashboard-next-hour-heading"[^>]*>[\s\S]*?</section>""");
        StringAssert.Contains(card.Value, "<strong>37°F</strong>");
        var table = Regex.Match(html, """<table aria-label="Later hours in local time">[\s\S]*?</table>""");
        Assert.IsTrue(card.Index + card.Length <= table.Index);
        var temperatures = Regex.Matches(table.Value, @"<td>(\d+)°F</td>").Select(match => match.Groups[1].Value).ToArray();
        CollectionAssert.AreEqual(new[] { "38", "39" }, temperatures);
    }

    [TestMethod]
    [DataRow(2, 20)]
    [DataRow(22, 30)]
    public async Task GivenMultipleForecastGroups_WhenRendered_ShowsNextGroupAndUsesSavedInterval(int groupSize, int seconds)
    {
        using var handler = new ForecastHandler(ForecastResponse);
        var html = await RenderAsync(Settings with
        {
            AdditionalForecastHours = groupSize, ForecastRotationSeconds = seconds
        }, handler);

        var nextStart = new DateTime(2026, 12, 20, 7, 0, 0).AddHours(groupSize + 2);
        var nextHours = groupSize == 22 ? $"{nextStart:ddd h tt}" : $"{nextStart:ddd h tt} – {nextStart.AddHours(1):ddd h tt}";
        StringAssert.Contains(html, $"Next: {nextHours}");
        StringAssert.Contains(html, $"style=\"--rotation-duration:{seconds}s\"");
        StringAssert.Contains(html, "aria-label=\"Time until the next forecast group\"");
    }

    [TestMethod]
    public async Task GivenOneForecastGroup_WhenRendered_DoesNotShowRotationRing()
    {
        using var handler = new ForecastHandler(ForecastResponse);
        var html = await RenderAsync(Settings with { AdditionalForecastHours = 23 }, handler);

        StringAssert.Contains(html, "Later hours in local time");
        Assert.IsFalse(html.Contains("class=\"rotation-timer\"", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Given24HourForecast_WhenGrouped_PinsUpcomingHourAndIncludesPartialFinalGroup()
    {
        using var handler = new ForecastHandler(ForecastResponse);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.open-meteo.com/") };
        var weather = await new WeatherForecast(client).GetAsync(Settings, CancellationToken.None);

        var (nextHour, pages) = weather.GetHourlyRotation(5);

        Assert.AreEqual(weather.Hourly[1], nextHour);
        CollectionAssert.AreEqual(new[] { 5, 5, 5, 5, 3 }, pages.Select(page => page.Length).ToArray());
        CollectionAssert.AreEqual(weather.Hourly[2..25], pages.SelectMany(page => page).ToArray());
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
            ? ForecastResponse(rainChanceHours: 47)
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var html = await RenderAsync(Settings, handler);

        StringAssert.Contains(html, "Open-Meteo weather is unavailable.");
        Assert.IsFalse(Regex.IsMatch(html, @"<(button|select|a)\b"));
        Assert.IsFalse(html.Contains("<table", StringComparison.Ordinal));
    }

    private async Task<string> RenderAsync(WeatherPreferences? preferences, ForecastHandler handler)
    {
        var store = new DeviceStore(Path.Combine(root.FullName, "devices.db"),
            DataProtectionProvider.Create(root).CreateProtector("TestDevices"));
        store.Initialize();
        if (preferences is not null) store.SaveWeatherPreferences(preferences);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.open-meteo.com/") };
        await using var services = new ServiceCollection().AddLogging()
            .AddSingleton(store).AddSingleton(new WeatherForecast(client)).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            WebUtility.HtmlDecode((await renderer.RenderComponentAsync<DashboardWeather>()).ToHtmlString()));
    }

    private static HttpResponseMessage ForecastResponse() => ForecastResponse(rainChanceHours: 48);

    private static HttpResponseMessage ForecastResponse(int rainChanceHours)
    {
        var start = new DateTime(2026, 12, 20, 7, 0, 0);
        return new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                current = new { time = start.AddMinutes(15), temperature_2m = 36, wind_speed_10m = 12, weather_code = 2 },
                hourly = new
                {
                    time = Enumerable.Range(0, 48).Select(hour => start.AddHours(hour)),
                    temperature_2m = Enumerable.Range(36, 48),
                    precipitation_probability = Enumerable.Repeat(20, rainChanceHours)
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

    private sealed class ForecastHandler(Func<HttpResponseMessage> response) : HttpMessageHandler
    {
        internal Uri? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request.RequestUri;
            return Task.FromResult(response());
        }
    }
}
