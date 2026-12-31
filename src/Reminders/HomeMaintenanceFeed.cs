using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed record MaintenanceEvent(string Name, DateOnly Date);
internal sealed record MaintenanceStatus(bool Enabled = false, IReadOnlyList<MaintenanceEvent>? Events = null,
    bool RefreshFailed = false);

internal sealed class HomeMaintenanceFeed(DeviceStore store, HomeMaintenanceSettings defaults,
    IHttpClientFactory clients, TimeProvider clock, ILogger<HomeMaintenanceFeed> logger)
    : BackgroundService
{
    private const int PageSize = 100;
    private readonly Lock settingsLock = new();
    private CancellationTokenSource? activeSettings;
    private volatile MaintenanceStatus status = new();

    internal MaintenanceStatus Status => status;
    internal event Action? Changed;

    internal async Task<(int Checked, long Total)> CheckConnectionAsync(string? address, string? integrationKey,
        CancellationToken cancellationToken)
    {
        var baseUrl = HomeMaintenanceSettings.ParseBaseUrl(address, "HTTPS base URL")
            ?? throw new InvalidDataException("Enter the HTTPS base URL.");
        var key = HomeMaintenanceSettings.ParseKey(integrationKey, "Integration key")
            ?? store.GetHomeMaintenanceKeyFor(defaults, baseUrl);
        using var client = clients.CreateClient(nameof(HomeMaintenanceFeed));
        var page = await ReadActivitiesPageAsync(client, new Uri(baseUrl, "api/activities"), key, 1, cancellationToken);
        return (page.Count, page.TotalCount);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        store.HomeMaintenanceChanged += SettingsChanged;
        store.Restored += SettingsChanged;
        HomeMaintenanceSettings? previous = null;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                lock (settingsLock) activeSettings = lifetime;
                try
                {
                    var settings = store.GetHomeMaintenanceSource(defaults);
                    if (settings.BaseUrl is not { } baseUrl || settings.IntegrationKey is not { } key)
                    {
                        previous = null;
                        Publish(new(), lifetime.Token);
                        await Task.Delay(Timeout.InfiniteTimeSpan, lifetime.Token);
                    }
                    else
                    {
                        if (!string.Equals(baseUrl.AbsoluteUri, previous?.BaseUrl?.AbsoluteUri, StringComparison.Ordinal) ||
                            key != previous?.IntegrationKey)
                            Publish(new(Enabled: true), lifetime.Token);
                        lifetime.Token.ThrowIfCancellationRequested();
                        previous = settings;
                        await PollAsync(new Uri(baseUrl, "api/activities"), key, settings.PollMinutes, lifetime.Token);
                    }
                }
                catch (Exception ex) when (ex is SqliteException or CryptographicException or InvalidDataException)
                {
                    previous = null;
                    logger.LogWarning("Could not read Home Maintenance settings. Check database storage and protection keys.");
                    Publish(new(Enabled: true, RefreshFailed: true), lifetime.Token);
                    try { await Task.Delay(TimeSpan.FromMinutes(HomeMaintenanceSettings.DefaultPollMinutes), clock, lifetime.Token); }
                    catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                finally { lock (settingsLock) activeSettings = null; }
            }
        }
        finally
        {
            store.HomeMaintenanceChanged -= SettingsChanged;
            store.Restored -= SettingsChanged;
        }
    }

    private void SettingsChanged()
    {
        lock (settingsLock) activeSettings?.Cancel();
    }

    private void Publish(MaintenanceStatus value, CancellationToken cancellationToken)
    {
        lock (settingsLock)
        {
            if (cancellationToken.IsCancellationRequested) return;
            status = value;
        }
        Changed?.Invoke();
    }

    private async Task PollAsync(Uri endpoint, string key, int pollMinutes, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var client = clients.CreateClient(nameof(HomeMaintenanceFeed));
                using var refresh = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                refresh.CancelAfter(client.Timeout);
                var events = await FetchAsync(client, endpoint, key, refresh.Token);
                Publish(new(Enabled: true, Events: events), cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or
                InvalidDataException or OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                logger.LogWarning("Could not refresh Home Maintenance reminders. Check HTTPS connectivity and Activities read access.");
                Publish(status with { RefreshFailed = true }, cancellationToken);
            }

            await Task.Delay(TimeSpan.FromMinutes(pollMinutes), clock, cancellationToken);
        }
    }

    private async Task<MaintenanceEvent[]> FetchAsync(HttpClient client, Uri endpoint, string key,
        CancellationToken cancellationToken)
    {
        var events = new List<MaintenanceEvent>();
        long? totalCount = null;
        for (var page = 1; ; page++)
        {
            var result = await ReadActivitiesPageAsync(client, endpoint, key, page, cancellationToken);
            if (totalCount is { } previous && result.TotalCount != previous)
                throw new InvalidDataException("The Activities API returned inconsistent pagination.");
            totalCount = result.TotalCount;
            events.AddRange(result.Events);
            if ((page - 1L) * PageSize + result.Count == totalCount) break;
        }

        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        return events.Where(item => item.Date >= today).OrderBy(item => item.Date)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static async Task<(int Count, long TotalCount, List<MaintenanceEvent> Events)> ReadActivitiesPageAsync(
        HttpClient client, Uri endpoint, string key, int page, CancellationToken cancellationToken)
    {
        var url = QueryHelpers.AddQueryString(endpoint.AbsoluteUri,
            new Dictionary<string, string?>
            {
                ["page"] = page.ToString(CultureInfo.InvariantCulture),
                ["pageSize"] = PageSize.ToString(CultureInfo.InvariantCulture),
                ["includeArchived"] = "false"
            });
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("IntegrationKey", key);
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        var result = await JsonSerializer.DeserializeAsync<ActivityPage>(body, JsonSerializerOptions.Web, cancellationToken);
        var offset = (page - 1L) * PageSize;
        if (result?.Items is not { } items || result.Page != page || result.PageSize != PageSize ||
            result.TotalCount < offset || items.Length != Math.Min(PageSize, result.TotalCount - offset))
            throw new InvalidDataException("The Activities API returned an invalid activity page.");

        var events = new List<MaintenanceEvent>();
        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Name))
                throw new InvalidDataException("The Activities API returned an invalid activity.");
            if (item.NextDueDate is null) continue;
            if (!DateOnly.TryParseExact(item.NextDueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date))
                throw new InvalidDataException("The Activities API returned an invalid due date.");
            if (!item.IsArchived) events.Add(new(item.Name, date));
        }
        return (items.Length, result.TotalCount, events);
    }

    private sealed record ActivityPage(Activity?[]? Items, int Page, int PageSize,
        [property: JsonRequired] long TotalCount);
    private sealed record Activity(string? Name, [property: JsonRequired] bool IsArchived,
        [property: JsonRequired] string? NextDueDate);
}
