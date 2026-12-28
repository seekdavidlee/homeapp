using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class DashboardWeatherPreferences
{
    private readonly CancellationTokenSource lifetime = new();
    private string zip = "";
    private WeatherLocation[] locations = [];
    private int selectedLocation = -1;
    private bool loaded, lookingUp, enabled;
    private enum Temperature { Fahrenheit, Celsius }
    private enum WindSpeed { Mph, Kmh }
    private Temperature temperature;
    private WindSpeed windSpeed;
    private bool showAlerts = true;
    private int forecastDays = 1;
    private (int Hours, int Seconds) savedRotation =
        (WeatherPreferences.DefaultAdditionalForecastHours, WeatherPreferences.DefaultForecastRotationSeconds);
    private double? overrideLatitude, overrideLongitude;
    private string? zipError, error, notice;

    protected override void OnInitialized()
    {
        try
        {
            if (Store.GetWeatherPreferences() is { } saved)
            {
                zip = saved.Zip;
                locations = [saved.Location];
                selectedLocation = 0;
                enabled = saved.Enabled;
                temperature = saved.Celsius ? Temperature.Celsius : Temperature.Fahrenheit;
                windSpeed = saved.KilometersPerHour ? WindSpeed.Kmh : WindSpeed.Mph;
                showAlerts = saved.ShowAlerts;
                forecastDays = saved.ForecastDays;
                savedRotation = (saved.AdditionalForecastHours, saved.ForecastRotationSeconds);
                overrideLatitude = saved.OverrideLatitude;
                overrideLongitude = saved.OverrideLongitude;
            }
            loaded = true;
        }
        catch (SqliteException) { error = "Could not load weather preferences. Check database storage."; }
    }

    private static string LocationLabel(WeatherLocation location) =>
        FormattableString.Invariant($"{location.City}, {location.State} ({location.Latitude}, {location.Longitude})");

    private void ZipChanged()
    {
        zipError = error = notice = null;
        locations = [];
        selectedLocation = -1;
        overrideLatitude = overrideLongitude = null;
    }

    private async Task LookupAsync()
    {
        if (lookingUp) return;
        zipError = error = notice = null;
        lookingUp = true;
        var requestedZip = zip;
        var cancellationToken = lifetime.Token;
        try
        {
            var matches = await Geocoding.FindAsync(requestedZip, cancellationToken);
            if (zip != requestedZip || cancellationToken.IsCancellationRequested) return;
            locations = matches;
            selectedLocation = -1;
            notice = locations.Length == 1
                ? "Confirm the city and state before saving."
                : "This ZIP matches multiple locations. Confirm the city and state before saving.";
        }
        catch (InvalidDataException ex) { if (zip == requestedZip) zipError = ex.Message; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (zip == requestedZip && !cancellationToken.IsCancellationRequested)
                zipError = "Open-Meteo ZIP lookup is unavailable. Try again.";
        }
        finally { lookingUp = false; }
    }

    private void Save()
    {
        if (lookingUp) return;
        zipError = error = notice = null;
        if (selectedLocation < 0 || selectedLocation >= locations.Length)
        {
            zipError = "Look up a five-digit US ZIP code and confirm a city and state before saving.";
            return;
        }
        try
        {
            Store.SaveWeatherPreferences(new(enabled, zip, locations[selectedLocation], overrideLatitude,
                overrideLongitude, temperature == Temperature.Celsius, windSpeed == WindSpeed.Kmh, forecastDays, showAlerts,
                savedRotation.Hours, savedRotation.Seconds));
            notice = "Weather preferences saved.";
        }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (SqliteException) { error = "Could not save weather preferences. Check database storage."; }
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
