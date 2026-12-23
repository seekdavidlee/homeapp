namespace HomeApp;

internal sealed record DashboardReminder(Guid Id, string Name, DayOfWeek Weekday, int? MonthOrdinal)
{
    internal const int MaxNameLength = 100;
    internal static readonly IReadOnlyList<string> Ordinals = ["First", "Second", "Third", "Fourth", "Fifth"];

    internal DateOnly NextOnOrAfter(DateOnly date)
    {
        if (MonthOrdinal is not int ordinal)
            return date.AddDays(DaysUntil(date.DayOfWeek, Weekday));

        var month = new DateOnly(date.Year, date.Month, 1);
        while (true)
        {
            var day = 1 + DaysUntil(month.DayOfWeek, Weekday) + (ordinal - 1) * 7;
            if (day <= DateTime.DaysInMonth(month.Year, month.Month))
            {
                var occurrence = new DateOnly(month.Year, month.Month, day);
                if (occurrence >= date) return occurrence;
            }
            month = month.AddMonths(1);
        }
    }

    private static int DaysUntil(DayOfWeek from, DayOfWeek to) => ((int)to - (int)from + 7) % 7;
}

internal sealed record ReminderOccurrence(string Name, DateOnly Date)
{
    internal static ReminderOccurrence[] ForTile(IEnumerable<DashboardReminder> reminders, DateOnly today)
    {
        var next = reminders.Select(reminder => new ReminderOccurrence(reminder.Name, reminder.NextOnOrAfter(today)))
            .OrderBy(occurrence => occurrence.Date)
            .ThenBy(occurrence => occurrence.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(3).ToArray();
        return next.Length > 0 && next[0].IsDue(today) ? next.Where(occurrence => occurrence.IsDue(today)).ToArray() : next;
    }

    internal bool IsDue(DateOnly today) => Date.DayNumber - today.DayNumber is 0 or 1;
}
