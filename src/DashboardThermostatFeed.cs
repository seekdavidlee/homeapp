using System.Net;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed record ThermostatStatus(long Id, string Name, TccReading? Reading = null,
    DateTimeOffset? Updated = null, bool Stale = false);

internal sealed record ThermostatSnapshot(bool Visible, IReadOnlyList<ThermostatStatus> Devices, string? Error = null);

internal sealed class DashboardThermostatFeed(DeviceStore store, Func<TccClient> createClient, TimeProvider clock,
    ILogger<DashboardThermostatFeed> logger) : BackgroundService
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);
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
        while (!cancellationToken.IsCancellationRequested)
        {
            var started = clock.GetTimestamp();
            await RefreshAsync(client, account.UserName, account.Password, cancellationToken);
            var delay = RefreshInterval - clock.GetElapsedTime(started);
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, clock, cancellationToken);
        }
    }

    private async Task RefreshAsync(TccClient client, string username, string password, CancellationToken cancellationToken)
    {
        var devices = snapshot.Devices.ToDictionary(device => device.Id, MarkStale);
        string? error = null;
        try
        {
            var results = await client.ReadAsync(username, password, clock.GetLocalNow(), cancellationToken);
            var updated = clock.GetUtcNow();
            foreach (var result in results)
            {
                devices[result.Id] = result.Reading is { } reading
                    ? new(result.Id, result.Name, reading, updated)
                    : devices.TryGetValue(result.Id, out var previous)
                        ? previous with { Name = result.Name }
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

        cancellationToken.ThrowIfCancellationRequested();
        Publish(new(true, devices.Values.OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(device => device.Id).ToArray(), error), cancellationToken);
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
