using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed record HomeEnergyStatus(Uri? BaseUrl = null, bool Enabled = false,
    EnergyDashboard? Dashboard = null, bool RefreshFailed = false);

internal sealed record EnergyDashboard([property: JsonRequired] DateTimeOffset GeneratedAt,
    EnergyThermostats Thermostats, EnergyRuntime Runtime);
internal sealed record EnergyThermostats([property: JsonRequired] bool Enabled, EnergyDevice[] Devices, string? Error);
internal sealed record EnergyDevice([property: JsonRequired] long Id, string Name,
    [property: JsonRequired] EnergyObservation? Latest);
internal sealed record EnergyObservation([property: JsonRequired] DateTimeOffset Observed,
    [property: JsonRequired] double Temperature, string Unit, double? Humidity, string? Mode, string? Activity,
    [property: JsonRequired] bool Stale);
internal sealed record EnergyRuntime([property: JsonRequired] DateOnly Date, string TimeZone, EnergyRuntimeDevice[] Devices);
internal sealed record EnergyRuntimeDevice([property: JsonRequired] long Id, string Name,
    [property: JsonRequired] EnergyRuntimeTotal? Total);
internal sealed record EnergyRuntimeTotal([property: JsonRequired] double Heating,
    [property: JsonRequired] double Cooling, [property: JsonRequired] double Idle);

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
        return snapshot.RefreshFailed || snapshot.Dashboard?.Thermostats.Enabled != true ||
            reading.Stale || age < TimeSpan.Zero || age > ReadingFreshness;
    }

    internal bool IsPastRuntimeDate(EnergyRuntime runtime) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(runtime.TimeZone, out var zone) &&
        runtime.Date < DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);

    internal async Task CheckConnectionAsync(string? address, string? integrationKey, CancellationToken token)
    {
        var baseUrl = IntegrationSettings.ParseBaseUrl(address, "HTTPS base URL")
            ?? throw new InvalidDataException("Enter the HTTPS base URL.");
        var key = IntegrationSettings.ParseKey(integrationKey, "Integration key") ?? store.GetHomeEnergyKeyFor(baseUrl);
        await ReadAsync(baseUrl, key, token);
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
                        Publish(new(baseUrl), token);
                        await Task.Delay(Timeout.InfiniteTimeSpan, token);
                        continue;
                    }

                    if (!string.Equals(baseUrl.AbsoluteUri, previousUrl?.AbsoluteUri, StringComparison.Ordinal) ||
                        key != previousKey)
                        Publish(new(baseUrl, Enabled: true), token);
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
                var dashboard = await ReadAsync(baseUrl, key, token);
                Publish(new(baseUrl, Enabled: true, Dashboard: dashboard), token);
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

    private async Task<EnergyDashboard> ReadAsync(Uri baseUrl, string key, CancellationToken token)
    {
        using var client = clients.CreateClient(nameof(HomeEnergyFeed));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUrl, "api/dashboard"));
        request.Headers.Authorization = new AuthenticationHeaderValue("IntegrationKey", key);
        using var response = await client.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        using var body = await response.Content.ReadAsStreamAsync(token);
        var result = await JsonSerializer.DeserializeAsync<EnergyDashboard>(body, JsonSerializerOptions.Web, token);
        if (result is not { Thermostats.Devices: { } thermostats, Runtime.Devices: { } runtime } ||
            string.IsNullOrWhiteSpace(result.Runtime.TimeZone) ||
            thermostats.Any(d => d is null || string.IsNullOrWhiteSpace(d.Name) ||
                d.Latest is { Unit: not ("C" or "F") }) ||
            runtime.Any(d => d is null || string.IsNullOrWhiteSpace(d.Name) ||
                d.Total is { } total && (total.Heating < 0 || total.Cooling < 0 || total.Idle < 0)) ||
            thermostats.Select(d => d.Id).Distinct().Count() != thermostats.Length ||
            runtime.Select(d => d.Id).Distinct().Count() != runtime.Length)
            throw new InvalidDataException("Home Energy did not return a valid dashboard response.");
        return result;
    }
}
