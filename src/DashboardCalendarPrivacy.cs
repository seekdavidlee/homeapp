using System.Globalization;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed record CalendarPrivacyWindow(DateTimeOffset Start, DateTimeOffset End);

internal readonly record struct CalendarPrivacyStatus(CalendarPrivacyWindow? Window, DateTimeOffset Now, bool Unavailable)
{
    internal bool Hidden => Unavailable || (Window is { } window && window.Start <= Now);
}

internal sealed class DashboardCalendarPrivacy : IDisposable
{
    // Blazor appends seconds to minute-only datetime-local change events.
    private static readonly string[] StartFormats = ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"];
    private readonly DeviceStore store;
    private readonly TimeProvider clock;
    private readonly ILogger<DashboardCalendarPrivacy> logger;
    private readonly Lock gate = new();
    private CalendarPrivacyWindow? window;
    private ITimer? timer;
    private bool unavailable, disposed;

    public DashboardCalendarPrivacy(DeviceStore store, TimeProvider clock, ILogger<DashboardCalendarPrivacy> logger)
    {
        (this.store, this.clock, this.logger) = (store, clock, logger);
        store.Restored += Reload;
        Reload();
    }

    internal event Action? Changed;
    internal TimeZoneInfo TimeZone => clock.LocalTimeZone;

    internal CalendarPrivacyStatus Status
    {
        get
        {
            lock (gate)
            {
                var now = clock.GetUtcNow();
                return new(window is { } saved && saved.End > now ? saved : null, now, unavailable);
            }
        }
    }

    internal void Start(string duration, string? scheduledStart = null)
    {
        if (!int.TryParse(duration, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) || minutes <= 0)
            throw new InvalidDataException("Enter a duration in positive whole minutes.");

        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (window is { } existing && existing.End > now)
                throw new InvalidDataException("Cancel the current privacy timer before starting a new one.");

            var start = now;
            if (scheduledStart is not null)
            {
                if (!DateTime.TryParseExact(scheduledStart, StartFormats, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var local) || TimeZone.IsInvalidTime(local) || TimeZone.IsAmbiguousTime(local))
                    throw new InvalidDataException("Enter a valid start date and time that occurs once in the displayed time zone.");
                start = TimeZoneInfo.ConvertTimeToUtc(local, TimeZone);
                if (start <= now)
                    throw new InvalidDataException("Choose a start date and time in the future.");
            }

            if (start > DateTimeOffset.MaxValue.AddMinutes(-minutes))
                throw new InvalidDataException("The duration is too long for the selected start time.");
            Save(new(start, start.AddMinutes(minutes)));
        }
        Changed?.Invoke();
    }

    internal void Cancel(CalendarPrivacyWindow expected)
    {
        lock (gate)
        {
            if (window != expected || unavailable)
                throw new InvalidDataException("The privacy timer changed. Check its current status before canceling.");
            Save(null);
        }
        Changed?.Invoke();
    }

    private void Save(CalendarPrivacyWindow? value)
    {
        store.SaveCalendarPrivacyWindow(value);
        window = value;
        unavailable = false;
        ArmTimer();
    }

    private void Reload()
    {
        lock (gate)
        {
            if (disposed) return;
            try
            {
                window = store.GetCalendarPrivacyWindow();
                unavailable = false;
            }
            catch (Exception ex) when (ex is SqliteException or ArgumentOutOfRangeException)
            {
                logger.LogWarning("Could not read the calendar privacy timer. The calendar will remain hidden.");
                window = null;
                unavailable = true;
            }
            ArmTimer();
        }
        Changed?.Invoke();
    }

    private void OnTimer()
    {
        lock (gate)
        {
            if (disposed) return;
            ArmTimer();
        }
        Changed?.Invoke();
    }

    private void ArmTimer()
    {
        timer?.Dispose();
        timer = null;
        var now = clock.GetUtcNow();
        if (window is not { } saved || saved.End <= now) return;
        var delay = (saved.Start > now ? saved.Start : saved.End) - now;
        // Bound timer waits for far-future schedules and recheck wall-clock time at each wake.
        delay = TimeSpan.FromTicks(Math.Clamp(delay.Ticks, TimeSpan.TicksPerMillisecond, TimeSpan.TicksPerDay));
        timer = clock.CreateTimer(_ => OnTimer(), null, delay, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            timer?.Dispose();
            store.Restored -= Reload;
        }
    }
}
