namespace HomeApp;

public partial class DashboardCalendar
{
    private CalendarStatus status = new();
    private bool disposed;

    private (AgendaEvent[] Today, AgendaEvent[] Upcoming, AgendaEvent? Next) VisibleEvents(CalendarAgenda agenda)
    {
        var now = status.Now;
        var events = agenda.Events.Where(item => item.Start > now || item.End > now).ToArray();
        return (events.Where(item => item.Day == agenda.Today).ToArray(),
            events.Where(item => item.Day > agenda.Today).ToArray(),
            events.FirstOrDefault(item => !item.AllDay && item.Start > now));
    }

    private static string FormatEventTime(DateTimeOffset time, bool includeDate) =>
        includeDate ? $"{time:MMM d}, {time:t}" : time.ToString("t");

    protected override void OnInitialized()
    {
        Feed.Changed += Refresh;
        Privacy.Changed += Refresh;
        status = Feed.Status;
    }

    private void Refresh() => _ = InvokeAsync(() =>
    {
        if (disposed) return;
        status = Feed.Status;
        StateHasChanged();
    });

    public void Dispose()
    {
        disposed = true;
        Feed.Changed -= Refresh;
        Privacy.Changed -= Refresh;
    }
}
