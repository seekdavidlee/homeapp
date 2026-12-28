using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed record ThermostatStatus(long Id, string Name, TccReading? Reading = null,
    DateTimeOffset? Updated = null, bool Stale = false);

internal sealed record ThermostatSnapshot(bool Visible, IReadOnlyList<ThermostatStatus> Devices, string? Error = null,
    string? HistoryError = null);

internal sealed class DashboardThermostatFeed(DeviceStore store, Func<TccClient> createClient, TimeProvider clock,
    ILogger<DashboardThermostatFeed> logger, WeatherForecast? weather = null) : BackgroundService
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan MaximumHistoryInterval = RefreshInterval + TimeSpan.FromSeconds(30);
    internal const string RefreshError = "Could not refresh thermostats from TCC. Check sign-in and connectivity.";
    private readonly Lock accountLock = new();
    private CancellationTokenSource? activeAccount;
    private volatile ThermostatSnapshot snapshot = new(false, []);

    internal ThermostatSnapshot Snapshot => snapshot;
    internal event Action? Changed;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        store.TccAccountChanged += AccountChanged;
        store.Restored += AccountChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                lock (accountLock) activeAccount = lifetime;
                try { await PollAccountAsync(lifetime.Token); }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                finally { lock (accountLock) activeAccount = null; }
            }
        }
        finally
        {
            store.TccAccountChanged -= AccountChanged;
            store.Restored -= AccountChanged;
        }
    }

    private async Task PollAccountAsync(CancellationToken cancellationToken)
    {
        NetworkCredential? account;
        try { account = store.GetTccAccount(); }
        catch (Exception ex) when (ex is SqliteException or CryptographicException)
        {
            logger.LogWarning("Could not read the saved Honeywell TCC account.");
            Publish(new(true, [], "Could not load the saved TCC account. Check storage or re-enter the credentials in Devices."),
                cancellationToken);
            await Task.Delay(RefreshInterval, clock, cancellationToken);
            return;
        }

        Publish(new(account is not null, []), cancellationToken);
        if (account is null)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return;
        }

        using var client = createClient();
        Dictionary<long, (DateTimeOffset Observed, TccActivity? Activity)> previous = [];
        while (!cancellationToken.IsCancellationRequested)
        {
            var started = clock.GetTimestamp();
            await RefreshAsync(client, account.UserName, account.Password, previous, cancellationToken);
            var delay = RefreshInterval - clock.GetElapsedTime(started);
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, clock, cancellationToken);
        }
    }

    private async Task RefreshAsync(TccClient client, string username, string password,
        Dictionary<long, (DateTimeOffset Observed, TccActivity? Activity)> previous, CancellationToken cancellationToken)
    {
        var devices = snapshot.Devices.ToDictionary(device => device.Id, MarkStale);
        string? error = null;
        string? historyError = null;
        IReadOnlyList<TccDeviceReading> results = [];
        DateTimeOffset updated = default;
        try
        {
            results = await client.ReadAsync(username, password, clock, cancellationToken);
            updated = clock.GetUtcNow();
            foreach (var result in results)
            {
                devices[result.Id] = result.Reading is { } reading
                    ? new(result.Id, result.Name, reading, updated)
                    : devices.TryGetValue(result.Id, out var lastStatus)
                        ? lastStatus with { Name = result.Name }
                        : new(result.Id, result.Name);
            }
            if (results.Count == 0)
            {
                error = "No thermostats found in TCC.";
                logger.LogWarning("TCC did not report any thermostats.");
            }
            else if (results.Any(device => device.Reading is null) || results.Count < devices.Count)
            {
                logger.LogWarning("TCC did not report current readings for all dashboard thermostats.");
            }
        }
        catch (Exception ex) when (TccClient.IsReadFailure(ex) && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Could not refresh dashboard thermostats from TCC.");
            error = RefreshError;
        }

        var saved = false;
        if (results.Count != 0)
        {
            double? outdoor = results.Any(device => device.Reading is not null)
                ? await ReadOutdoorAsync(cancellationToken) : null;
            try
            {
                lock (accountLock)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    store.SaveHvacPoll(results, updated, outdoor, previous, MaximumHistoryInterval);
                    saved = true;
                }
            }
            catch (SqliteException ex)
            {
                logger.LogWarning(ex, "Could not save the HVAC history poll.");
                historyError = "Could not save the latest thermostat history. Check database storage.";
            }
        }
        previous.Clear();
        if (saved)
            foreach (var device in results)
                if (device.Reading is { } reading)
                    previous.Add(device.Id, (updated, reading.Activity));

        cancellationToken.ThrowIfCancellationRequested();
        Publish(new(true, devices.Values.OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(device => device.Id).ToArray(), error, historyError), cancellationToken);
    }

    private async Task<double?> ReadOutdoorAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (weather is not null && store.GetWeatherPreferences() is { Enabled: true } preferences)
            {
                var forecast = await weather.GetAsync(preferences, cancellationToken);
                var temperature = forecast.Current.Temperature;
                if (double.IsFinite(temperature))
                    return preferences.Celsius ? temperature : (temperature - 32) * 5 / 9;
                logger.LogWarning("Weather returned a non-finite outdoor temperature for HVAC history.");
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            ex is SqliteException or HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
        {
            logger.LogWarning("Outdoor temperature is unavailable for this HVAC history poll.");
        }
        return null;
    }

    private static ThermostatStatus MarkStale(ThermostatStatus device) => device with { Stale = device.Reading is not null };

    private void AccountChanged()
    {
        lock (accountLock)
        {
            snapshot = new(false, []);
            activeAccount?.Cancel();
        }
        Changed?.Invoke();
    }

    private void Publish(ThermostatSnapshot value, CancellationToken cancellationToken)
    {
        lock (accountLock)
        {
            if (cancellationToken.IsCancellationRequested) return;
            snapshot = value;
        }
        Changed?.Invoke();
    }
}
