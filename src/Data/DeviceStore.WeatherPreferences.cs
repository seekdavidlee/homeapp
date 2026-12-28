namespace HomeApp;

internal sealed record WeatherLocation(string City, string State, double Latitude, double Longitude, string TimeZone)
{
    internal bool IsValid => !string.IsNullOrWhiteSpace(City) && !string.IsNullOrWhiteSpace(State) &&
        ValidCoordinates(Latitude, Longitude) && !string.IsNullOrWhiteSpace(TimeZone) &&
        TimeZoneInfo.TryFindSystemTimeZoneById(TimeZone, out _);

    internal static bool ValidCoordinates(double latitude, double longitude) =>
        latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180;
}

internal sealed record WeatherPreferences(
    bool Enabled, string Zip, WeatherLocation Location, double? OverrideLatitude, double? OverrideLongitude,
    bool Celsius, bool KilometersPerHour, int ForecastDays, bool ShowAlerts,
    int AdditionalForecastHours = WeatherPreferences.DefaultAdditionalForecastHours,
    int ForecastRotationSeconds = WeatherPreferences.DefaultForecastRotationSeconds)
{
    internal const int DefaultAdditionalForecastHours = 5;
    internal const int MaxAdditionalForecastHours = 23;
    internal const int DefaultForecastRotationSeconds = 15;
    internal const int MaxForecastRotationSeconds = 30;

    internal static bool ValidZip(string zip) => zip.Length == 5 && zip.All(char.IsAsciiDigit);
    internal static bool ValidAdditionalForecastHours(int hours) => hours is >= 1 and <= MaxAdditionalForecastHours;
    internal static bool ValidForecastRotationSeconds(int seconds) => seconds is >= DefaultForecastRotationSeconds and <= MaxForecastRotationSeconds;
}

internal sealed partial class DeviceStore
{
    internal WeatherPreferences? GetWeatherPreferences()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Enabled, Zip, City, State, Latitude, Longitude, TimeZone, OverrideLatitude, OverrideLongitude,
                   Celsius, KilometersPerHour, ForecastDays, ShowAlerts, AdditionalForecastHours, ForecastRotationSeconds
            FROM WeatherPreferences WHERE Singleton=1
            """;
        using var reader = command.ExecuteReader();
        return !reader.Read() ? null : new(
            reader.GetBoolean(0), reader.GetString(1),
            new(reader.GetString(2), reader.GetString(3), reader.GetDouble(4), reader.GetDouble(5), reader.GetString(6)),
            reader.IsDBNull(7) ? null : reader.GetDouble(7), reader.IsDBNull(8) ? null : reader.GetDouble(8),
            reader.GetBoolean(9), reader.GetBoolean(10), reader.GetInt32(11), reader.GetBoolean(12),
            reader.GetInt32(13), reader.GetInt32(14));
    }

    internal void SaveWeatherPreferences(WeatherPreferences preferences)
    {
        if (!WeatherPreferences.ValidZip(preferences.Zip) || !preferences.Location.IsValid)
            throw new InvalidDataException("Look up a five-digit US ZIP code and confirm a city and state.");
        if ((preferences.OverrideLatitude is not null || preferences.OverrideLongitude is not null) &&
            !(preferences.OverrideLatitude is double latitude && preferences.OverrideLongitude is double longitude &&
              WeatherLocation.ValidCoordinates(latitude, longitude)))
            throw new InvalidDataException("Enter both coordinates: latitude from -90 to 90 and longitude from -180 to 180.");
        if (preferences.ForecastDays is not (1 or 2 or 7))
            throw new InvalidDataException("Choose a default forecast range.");
        if (!WeatherPreferences.ValidAdditionalForecastHours(preferences.AdditionalForecastHours))
            throw new InvalidDataException($"Choose 1 to {WeatherPreferences.MaxAdditionalForecastHours} additional forecast hours.");
        if (!WeatherPreferences.ValidForecastRotationSeconds(preferences.ForecastRotationSeconds))
            throw new InvalidDataException($"Choose a forecast rotation interval from {WeatherPreferences.DefaultForecastRotationSeconds} to {WeatherPreferences.MaxForecastRotationSeconds} seconds.");

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO WeatherPreferences (Singleton, Enabled, Zip, City, State, Latitude, Longitude, TimeZone,
                OverrideLatitude, OverrideLongitude, Celsius, KilometersPerHour, ForecastDays, ShowAlerts,
                AdditionalForecastHours, ForecastRotationSeconds) VALUES
                (1, $enabled, $zip, $city, $state, $latitude, $longitude, $timeZone,
                 $overrideLatitude, $overrideLongitude, $celsius, $kilometersPerHour, $forecastDays, $showAlerts,
                 $additionalForecastHours, $forecastRotationSeconds)
            ON CONFLICT (Singleton) DO UPDATE SET
                Enabled=excluded.Enabled, Zip=excluded.Zip, City=excluded.City, State=excluded.State,
                Latitude=excluded.Latitude, Longitude=excluded.Longitude, TimeZone=excluded.TimeZone,
                OverrideLatitude=excluded.OverrideLatitude, OverrideLongitude=excluded.OverrideLongitude,
                Celsius=excluded.Celsius, KilometersPerHour=excluded.KilometersPerHour,
                ForecastDays=excluded.ForecastDays, ShowAlerts=excluded.ShowAlerts,
                AdditionalForecastHours=excluded.AdditionalForecastHours, ForecastRotationSeconds=excluded.ForecastRotationSeconds
            """;
        command.Parameters.AddWithValue("$enabled", preferences.Enabled);
        command.Parameters.AddWithValue("$zip", preferences.Zip);
        command.Parameters.AddWithValue("$city", preferences.Location.City);
        command.Parameters.AddWithValue("$state", preferences.Location.State);
        command.Parameters.AddWithValue("$latitude", preferences.Location.Latitude);
        command.Parameters.AddWithValue("$longitude", preferences.Location.Longitude);
        command.Parameters.AddWithValue("$timeZone", preferences.Location.TimeZone);
        command.Parameters.AddWithValue("$overrideLatitude", (object?)preferences.OverrideLatitude ?? DBNull.Value);
        command.Parameters.AddWithValue("$overrideLongitude", (object?)preferences.OverrideLongitude ?? DBNull.Value);
        command.Parameters.AddWithValue("$celsius", preferences.Celsius);
        command.Parameters.AddWithValue("$kilometersPerHour", preferences.KilometersPerHour);
        command.Parameters.AddWithValue("$forecastDays", preferences.ForecastDays);
        command.Parameters.AddWithValue("$showAlerts", preferences.ShowAlerts);
        command.Parameters.AddWithValue("$additionalForecastHours", preferences.AdditionalForecastHours);
        command.Parameters.AddWithValue("$forecastRotationSeconds", preferences.ForecastRotationSeconds);
        command.ExecuteNonQuery();
    }
}
