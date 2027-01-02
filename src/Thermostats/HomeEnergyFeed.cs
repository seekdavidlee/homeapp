using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed record HomeEnergyStatus(bool Enabled = false, EnergyThermostats? Thermostats = null,
    bool RefreshFailed = false);

internal sealed record EnergyDashboard([property: JsonRequired] DateTimeOffset GeneratedAt,
    EnergyThermostats Thermostats);
internal sealed record EnergyThermostats([property: JsonRequired] bool Enabled, EnergyDevice[] Devices, string? Error);
internal sealed record EnergyDevice([property: JsonRequired] long Id, string Name,
    [property: JsonRequired] EnergyObservation? Latest);
internal sealed record EnergyObservation([property: JsonRequired] DateTimeOffset Observed,
    [property: JsonRequired] double Temperature, string Unit, double? Humidity, string? Mode, string? Activity,
    [property: JsonRequired] bool Stale);

internal sealed class HomeEnergyFeed(DeviceStore store, IHttpClientFactory clients, TimeProvider clock,
    ILogger<HomeEnergyFeed> logger) : BackgroundService
{
    private static readonly TimeSpan ReadingFreshness = TimeSpan.FromMinutes(5.5);
    private readonly Lock settingsLock = new();
    private CancellationTokenSource? activeSettings;
    private volatile HomeEnergyStatus status = new();

    internal HomeEnergyStatus Status => status;
    internal event Action? Changed;

    internal bool IsStale(EnergyObservation reading, HomeEnergyStatus snapshot)
    {
        var age = clock.GetUtcNow() - reading.Observed;
        return snapshot.RefreshFailed || snapshot.Thermostats?.Enabled != true ||
            reading.Stale || age < TimeSpan.Zero || age > ReadingFreshness;
    }

    internal async Task TestAndEnableAsync(string? address, string? integrationKey, string interval, CancellationToken token)
    {
        var baseUrl = IntegrationSettings.ParseBaseUrl(address, "HTTPS base URL")
            ?? throw new InvalidDataException("Enter the HTTPS base URL.");
        IntegrationSettings.ParsePollMinutes(interval, "Polling interval");
        var (key, revision) = store.GetHomeEnergyTestSettings(baseUrl,
            IntegrationSettings.ParseKey(integrationKey, "Integration key"));
        await ReadAsync(baseUrl, key, token);
        token.ThrowIfCancellationRequested();
        store.SaveHomeEnergyPreferences(baseUrl.AbsoluteUri, key, interval, enabled: true, removeKey: false,
            expectedRevision: revision);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        store.HomeEnergyChanged += SettingsChanged;
        store.Restored += SettingsChanged;
        Uri? previousUrl = null;
        string? previousKey = null;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                lock (settingsLock) activeSettings = lifetime;
                var token = lifetime.Token;
                try
                {
                    var (preferences, key) = store.GetHomeEnergySource();
                    var baseUrl = preferences.BaseUrl;
                    if (!preferences.Enabled || baseUrl is null || key is null)
                    {
                        previousUrl = null;
                        previousKey = null;
                        Publish(new(), token);
                        await Task.Delay(Timeout.InfiniteTimeSpan, token);
                        continue;
                    }

                    if (!string.Equals(baseUrl.AbsoluteUri, previousUrl?.AbsoluteUri, StringComparison.Ordinal) ||
                        key != previousKey)
                        Publish(new(Enabled: true), token);
                    token.ThrowIfCancellationRequested();
                    previousUrl = baseUrl;
                    previousKey = key;
                    await PollAsync(baseUrl, key, preferences.PollMinutes, token);
                }
                catch (Exception ex) when (ex is SqliteException or CryptographicException or InvalidDataException)
                {
                    previousUrl = null;
                    previousKey = null;
                    logger.LogWarning("Could not read Home Energy settings. Check database storage and protection keys.");
                    Publish(new(Enabled: true, RefreshFailed: true), token);
                    try { await Task.Delay(TimeSpan.FromMinutes(1), clock, token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                finally { lock (settingsLock) activeSettings = null; }
            }
        }
        finally
        {
            store.HomeEnergyChanged -= SettingsChanged;
            store.Restored -= SettingsChanged;
        }
    }

    private void SettingsChanged()
    {
        lock (settingsLock) activeSettings?.Cancel();
    }

    private void Publish(HomeEnergyStatus value, CancellationToken token)
    {
        lock (settingsLock)
        {
            if (token.IsCancellationRequested) return;
            status = value;
        }
        Changed?.Invoke();
    }

    private async Task PollAsync(Uri baseUrl, string key, int minutes, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var thermostats = await ReadAsync(baseUrl, key, token);
                Publish(new(Enabled: true, Thermostats: thermostats), token);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or
                InvalidDataException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                logger.LogWarning("Could not refresh Home Energy ({ErrorType}, HTTP {StatusCode}).",
                    ex.GetType().Name, (int?)(ex as HttpRequestException)?.StatusCode);
                Publish(status with { RefreshFailed = true }, token);
            }
            await Task.Delay(TimeSpan.FromMinutes(minutes), clock, token);
        }
    }

    private async Task<EnergyThermostats> ReadAsync(Uri baseUrl, string key, CancellationToken token)
    {
        using var client = clients.CreateClient(nameof(HomeEnergyFeed));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUrl, "api/dashboard"));
        request.Headers.Authorization = new AuthenticationHeaderValue("IntegrationKey", key);
        using var response = await client.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        using var body = await response.Content.ReadAsStreamAsync(token);
        var result = await JsonSerializer.DeserializeAsync<EnergyDashboard>(body, JsonSerializerOptions.Web, token);
        if (result is not { Thermostats.Devices: { } devices } ||
            devices.Any(d => d is null || string.IsNullOrWhiteSpace(d.Name) ||
                d.Latest is { Unit: not ("C" or "F") }) ||
            devices.Select(d => d.Id).Distinct().Count() != devices.Length)
            throw new InvalidDataException("Home Energy did not return a valid thermostat feed.");
        return result.Thermostats;
    }
}
