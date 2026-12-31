using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class DashboardReminders
{
    private readonly CancellationTokenSource lifetime = new();
    private List<DashboardReminder> reminders = [];
    private ReminderOccurrence[] occurrences = [];
    private DateOnly today;
    private bool loadFailed, disposed;

    protected override void OnInitialized()
    {
        Store.DashboardRemindersChanged += Refresh;
        Store.Restored += Refresh;
        MaintenanceFeed.Changed += RefreshMaintenance;
        Load();
    }

    private void RefreshMaintenance() => _ = InvokeAsync(() =>
    {
        if (!disposed) StateHasChanged();
    });

    private void Refresh() => _ = InvokeAsync(() =>
    {
        if (disposed) return;
        Load();
        StateHasChanged();
    });

    private void Load()
    {
        try
        {
            reminders = Store.ListDashboardReminders();
            loadFailed = false;
        }
        catch (SqliteException) { loadFailed = true; }
        UpdateOccurrences(LocalDate);
    }

    private DateOnly LocalDate => DateOnly.FromDateTime(Clock.GetLocalNow().DateTime);

    private void UpdateOccurrences(DateOnly date)
    {
        today = date;
        occurrences = ReminderOccurrence.ForTile(reminders, today);
    }

    protected override Task OnAfterRenderAsync(bool firstRender) =>
        firstRender ? RefreshDateAsync(lifetime.Token) : Task.CompletedTask;

    private async Task RefreshDateAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), Clock);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                if (disposed) return;
                var date = LocalDate;
                if (date == today) continue;
                UpdateOccurrences(date);
                StateHasChanged();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        disposed = true;
        Store.DashboardRemindersChanged -= Refresh;
        Store.Restored -= Refresh;
        MaintenanceFeed.Changed -= RefreshMaintenance;
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
