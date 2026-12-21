using System.Text.Json.Serialization;

namespace HomeApp;

internal sealed class WeatherForecast(IHttpClientFactory clients, TimeProvider clock, TimeSpan cacheDuration)
{
    // Open-Meteo starts at the current hour; request one extra for 48 upcoming hours.
    internal const int HourlyCount = 49;
    internal const int DailyCount = 7;

    private readonly Dictionary<string, CacheEntry> cache = new(StringComparer.Ordinal);

    internal Task<Forecast> GetAsync(WeatherPreferences preferences, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var location = preferences.Location;
        var coordinates = FormattableString.Invariant($"latitude={location.Latitude}&longitude={location.Longitude}");
        var timezone = Uri.EscapeDataString(location.TimeZone);
        var temperature = preferences.Celsius ? "celsius" : "fahrenheit";
        var wind = preferences.KilometersPerHour ? "kmh" : "mph";
        var request = $"v1/forecast?{coordinates}&timezone={timezone}&temperature_unit={temperature}&wind_speed_unit={wind}" +
            $"&forecast_hours={HourlyCount}&forecast_days={DailyCount}" +
            "&current=temperature_2m,wind_speed_10m,weather_code" +
            "&hourly=temperature_2m,precipitation_probability,weather_code" +
            "&daily=temperature_2m_max,temperature_2m_min,precipitation_probability_max";

        CacheEntry entry;
        lock (cache)
        {
            var now = clock.GetTimestamp();
            if (!cache.TryGetValue(request, out var existing) || IsExpired(existing, now))
            {
                foreach (var (key, cached) in cache)
                    if (IsExpired(cached, now))
                        cache.Remove(key);
                cache[request] = entry = new(now, new(() => FetchAsync(request, now)));
            }
            else
                entry = existing;
        }

        // Closing one dashboard must not cancel a request shared by other dashboards.
        return entry.Fetch.Value.WaitAsync(cancellationToken);
    }

    private bool IsExpired(CacheEntry entry, long now) =>
        entry.Fetch.IsValueCreated && entry.Fetch.Value.IsCompleted &&
        (!entry.Fetch.Value.IsCompletedSuccessfully || clock.GetElapsedTime(entry.RequestedAt, now) >= cacheDuration);

    internal TimeSpan GetRefreshDelay(Forecast? forecast)
    {
        if (forecast is null) return cacheDuration;
        var remaining = cacheDuration - clock.GetElapsedTime(forecast.RequestedAt);
        return remaining <= TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds));
    }

    private async Task<Forecast> FetchAsync(string request, long requestedAt)
    {
        using var client = clients.CreateClient(nameof(WeatherForecast));
        var response = await client.GetFromJsonAsync<ForecastResponse>(request);

        if (response?.Current is not { Time: { } observedAt, Temperature: double currentTemperature,
                Wind: double currentWind, Code: int code } ||
            response.Hourly is not { Time.Length: HourlyCount, Temperature.Length: HourlyCount,
                RainChance.Length: HourlyCount, Code.Length: HourlyCount } hourly ||
            response.Daily is not { Time.Length: DailyCount, High.Length: DailyCount, Low.Length: DailyCount,
                RainChance.Length: DailyCount } daily)
            throw new InvalidDataException("Open-Meteo returned an incomplete forecast.");

        return new(new(observedAt, currentTemperature, currentWind, code),
            hourly.Time.Select((time, i) => new ForecastHour(time, hourly.Temperature[i], hourly.RainChance[i], hourly.Code[i])).ToArray(),
            daily.Time.Select((date, i) => new ForecastDay(date, daily.High[i], daily.Low[i], daily.RainChance[i])).ToArray(),
            requestedAt);
    }

    private sealed record CacheEntry(long RequestedAt, Lazy<Task<Forecast>> Fetch);

    internal sealed record Forecast(CurrentConditions Current, ForecastHour[] Hourly, ForecastDay[] Daily, long RequestedAt)
    {
        internal ForecastHour[] GetUpcomingHours(int count)
        {
            var start = Array.FindIndex(Hourly, hour => hour.LocalTime > Current.LocalTime);
            if (start < 0 || Hourly.Length - start < count)
                throw new InvalidDataException("Open-Meteo returned an incomplete upcoming hourly forecast.");
            return Hourly[start..(start + count)];
        }
    }
    internal sealed record CurrentConditions(DateTime LocalTime, double Temperature, double Wind, int Code)
    {
        internal string Description => DescribeConditions(Code);
    }

    internal static string DescribeConditions(int code) => code switch
    {
        0 => "Clear",
        1 => "Mostly clear",
        2 => "Partly cloudy",
        3 => "Overcast",
        45 or 48 => "Fog",
        51 or 53 or 55 => "Drizzle",
        56 or 57 => "Freezing drizzle",
        61 or 63 or 65 => "Rain",
        66 or 67 => "Freezing rain",
        71 or 73 or 75 or 77 => "Snow",
        80 or 81 or 82 => "Rain showers",
        85 or 86 => "Snow showers",
        95 => "Thunderstorm",
        96 or 99 => "Thunderstorm with hail",
        _ => "Conditions unknown"
    };
    internal sealed record ForecastHour(DateTime LocalTime, double? Temperature, int? RainChance, int? Code);
    internal sealed record ForecastDay(DateOnly LocalDate, double? High, double? Low, int? RainChance);

    private sealed record ForecastResponse(CurrentResponse? Current, HourlyResponse? Hourly, DailyResponse? Daily);
    private sealed record CurrentResponse(DateTime? Time,
        [property: JsonPropertyName("temperature_2m")] double? Temperature,
        [property: JsonPropertyName("wind_speed_10m")] double? Wind,
        [property: JsonPropertyName("weather_code")] int? Code);
    private sealed record HourlyResponse(DateTime[]? Time,
        [property: JsonPropertyName("temperature_2m")] double?[]? Temperature,
        [property: JsonPropertyName("precipitation_probability")] int?[]? RainChance,
        [property: JsonPropertyName("weather_code")] int?[]? Code);
    private sealed record DailyResponse(DateOnly[]? Time,
        [property: JsonPropertyName("temperature_2m_max")] double?[]? High,
        [property: JsonPropertyName("temperature_2m_min")] double?[]? Low,
        [property: JsonPropertyName("precipitation_probability_max")] int?[]? RainChance);
}
