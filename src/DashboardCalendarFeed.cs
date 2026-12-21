using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Ical.Net;
using Ical.Net.Evaluation;
using Microsoft.Data.Sqlite;
using NodaTime.TimeZones;

namespace HomeApp;

internal sealed record CalendarStatus(bool Visible = false, CalendarAgenda? Agenda = null,
    DateTimeOffset? Updated = null, string? Error = null, DateTimeOffset Now = default);

internal sealed partial class DashboardCalendarFeed(DeviceStore store, HttpClient client, TimeProvider clock,
    ILogger<DashboardCalendarFeed> logger) : BackgroundService
{
    internal const int MaxFeedBytes = 8 * 1024 * 1024;
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(15);
    internal const string SetupError =
        "Add a Google Calendar secret iCal address on the Calendar page.";
    private const string LoadError = "Could not load Google Calendar. Check the secret iCal address and connectivity.";
    internal const int MaxAddressLength = 2048;
    private readonly Lock preferenceLock = new();
    private CancellationTokenSource? preferenceLifetime;
    private volatile CalendarStatus status = new();

    internal CalendarStatus Status => status;
    internal event Action? Changed;

    [GeneratedRegex(@"\A/calendar/ical/[^/]+/private-[A-Za-z0-9_-]+/basic\.ics\z", RegexOptions.CultureInvariant)]
    private static partial Regex PrivatePath();

    internal static Uri? ValidateAddress(string? address)
    {
        if (address is null || address.Length > MaxAddressLength ||
            !Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.Host != "calendar.google.com" || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !PrivatePath().IsMatch(uri.AbsolutePath))
            return null;

        var calendarId = Uri.UnescapeDataString(uri.Segments[3].TrimEnd('/'));
        return calendarId.All(c => char.IsAsciiLetterOrDigit(c) || c is '@' or '.' or '-' or '_' or '+') ? uri : null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        store.DashboardCalendarChanged += PreferencesChanged;
        store.Restored += PreferencesChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                lock (preferenceLock) preferenceLifetime = lifetime;
                try
                {
                    var (enabled, feed) = store.GetDashboardCalendarSource();
                    if (!enabled)
                    {
                        Publish(new(), lifetime.Token);
                        await Task.Delay(Timeout.InfiniteTimeSpan, lifetime.Token);
                    }
                    else if (feed is null)
                    {
                        Publish(new(true, Error: SetupError), lifetime.Token);
                        await Task.Delay(Timeout.InfiniteTimeSpan, lifetime.Token);
                    }
                    else
                        await RefreshAsync(feed, lifetime.Token);
                }
                catch (Exception ex) when (ex is SqliteException or InvalidDataException)
                {
                    logger.LogWarning("Could not read dashboard calendar preferences.");
                    Publish(new(true, Error: "Could not load calendar preferences. Check database storage."), lifetime.Token);
                    try { await Task.Delay(RefreshInterval, clock, lifetime.Token); }
                    catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                }
                catch (CryptographicException)
                {
                    logger.LogWarning("Could not unlock the saved Google Calendar address.");
                    Publish(new(true, Error: "Could not unlock the saved calendar address. Re-enter it on the Calendar page."), lifetime.Token);
                    try { await Task.Delay(Timeout.InfiniteTimeSpan, lifetime.Token); }
                    catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                finally { lock (preferenceLock) preferenceLifetime = null; }
            }
        }
        finally
        {
            store.DashboardCalendarChanged -= PreferencesChanged;
            store.Restored -= PreferencesChanged;
        }
    }

    private void PreferencesChanged()
    {
        lock (preferenceLock)
        {
            preferenceLifetime?.Cancel();
            status = new();
        }
        Changed?.Invoke();
    }

    private void Publish(CalendarStatus value, CancellationToken cancellationToken)
    {
        lock (preferenceLock)
        {
            if (cancellationToken.IsCancellationRequested) return;
            status = value;
        }
        Changed?.Invoke();
    }

    private async Task RefreshAsync(Uri uri, CancellationToken cancellationToken)
    {
        Publish(new(true), cancellationToken);
        DateTimeOffset? updated = null;
        Calendar? calendar = null;
        CalendarAgenda? agenda = null;
        var nextFetch = clock.GetUtcNow();
        string? error = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = clock.GetUtcNow();
            if (now >= nextFetch)
            {
                try
                {
                    var fetched = await FetchAsync(uri, cancellationToken);
                    var fetchedAt = clock.GetUtcNow();
                    var next = CalendarAgenda.Build(fetched, fetchedAt, clock.LocalTimeZone);
                    cancellationToken.ThrowIfCancellationRequested();
                    (calendar, agenda, updated, error) = (fetched, next, fetchedAt, null);
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException ||
                    IsCalendarDataError(ex))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // Neither the request URI nor upstream exception text is safe to log.
                    logger.LogWarning("Could not refresh the private Google Calendar agenda.");
                    error = LoadError;
                }
                now = clock.GetUtcNow();
                nextFetch = now + RefreshInterval;
            }
            if (calendar is not null && (agenda is null || now >= agenda.NextMidnight))
            {
                try { agenda = CalendarAgenda.Build(calendar, now, clock.LocalTimeZone); }
                catch (Exception ex) when (IsCalendarDataError(ex))
                {
                    logger.LogWarning("Could not recalculate the private Google Calendar agenda.");
                    agenda = null;
                    error = LoadError;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            Publish(new(true, agenda, updated, error, now), cancellationToken);
            var wake = nextFetch;
            if (agenda is not null)
            {
                if (agenda.NextMidnight < wake) wake = agenda.NextMidnight;
                foreach (var item in agenda.Events)
                {
                    if (item.Start > now && item.Start < wake) wake = item.Start;
                    if (item.End > now && item.End < wake) wake = item.End;
                }
            }
            var delay = wake - clock.GetUtcNow();
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, clock, cancellationToken);
        }
    }

    private async Task<Calendar> FetchAsync(Uri uri, CancellationToken cancellationToken)
    {
        var text = await client.GetStringAsync(uri, cancellationToken);
        if (!text.TrimStart().StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase) ||
            !text.TrimEnd().EndsWith("END:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected an iCalendar document.");
        return Calendar.Load(text) ?? throw new InvalidDataException("Could not read the iCalendar document.");
    }

    private static bool IsCalendarDataError(Exception ex) =>
        ex is InvalidDataException or FormatException or ArgumentException or EvaluationException or
            DateTimeZoneNotFoundException or InvalidOperationException or OverflowException or SerializationException;

    public override void Dispose()
    {
        base.Dispose();
        client.Dispose();
    }
}
