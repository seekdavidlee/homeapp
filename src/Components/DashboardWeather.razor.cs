using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class DashboardWeather
{
    [Parameter] public RenderFragment<(RenderFragment? Summary, RenderFragment Chart)>? ChildContent { get; set; }

    private readonly CancellationTokenSource lifetime = new();
    private WeatherPreferences? preferences;
    private WeatherForecast.Forecast? forecast;
    private WeatherForecast.ForecastHour? nextHour;
    private WeatherForecastChart.Point[] chartPoints = [];
    private bool loading, settingsFailed;
    private string? error;

    protected override Task OnInitializedAsync()
    {
        try
        {
            if (Store.GetWeatherPreferences() is { Enabled: true } saved)
            {
                preferences = saved;
                return LoadForecastAsync(saved);
            }
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException)
        {
            settingsFailed = true;
        }
        return Task.CompletedTask;
    }

    protected override Task OnAfterRenderAsync(bool firstRender) =>
        firstRender && preferences is { } saved ? RefreshAsync(saved, lifetime.Token) : Task.CompletedTask;

    private async Task RefreshAsync(WeatherPreferences saved, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(Forecasts.GetRefreshDelay(forecast), Clock, cancellationToken);
                if (cancellationToken.IsCancellationRequested) return;
                await LoadForecastAsync(saved);
                if (!cancellationToken.IsCancellationRequested) StateHasChanged();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private async Task LoadForecastAsync(WeatherPreferences saved)
    {
        var cancellationToken = lifetime.Token;
        loading = forecast is null && error is null;
        try
        {
            var weather = await Forecasts.GetAsync(saved, cancellationToken);
            if (cancellationToken.IsCancellationRequested) return;
            var hours = weather.GetUpcomingHours(saved.ForecastDays == 7 ? 1 : saved.ForecastDays * 24);
            nextHour = hours[0];
            if (saved.ForecastDays == 7)
            {
                chartPoints = weather.Daily.Select(day => new WeatherForecastChart.Point(
                    day.LocalDate.ToDateTime(TimeOnly.MinValue), day.High, day.Low, day.RainChance)).ToArray();
            }
            else
            {
                chartPoints = hours.Where((_, index) => index % saved.ForecastDays == 0)
                    .Select(hour => new WeatherForecastChart.Point(hour.LocalTime, hour.Temperature, null, hour.RainChance)).ToArray();
            }
            forecast = weather;
            error = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
        {
            forecast = null;
            nextHour = null;
            error = "Open-Meteo weather is unavailable.";
        }
        finally { loading = false; }
    }

    private string Temperature(double? value) =>
        value is { } temperature ? $"{temperature:0}°{(preferences?.Celsius == true ? "C" : "F")}" : "Unavailable";

    private static string Precipitation(int? chance) => chance is { } percent ? $"{percent}%" : "Unavailable";

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
