using Microsoft.AspNetCore.Components;

namespace HomeApp;

public partial class Database
{
    [Parameter] public bool RestoreView { get; set; }
    private readonly CancellationTokenSource lifetime = new();
    private string url = "";
    private string prefix = "";
    private string frequency = "hourly";
    private bool busy;
    private TimeOnly time = new(2, 0);
    private int? retentionDays;
    private string? error, restored;
    private List<DatabaseBackup>? items;
    private DatabaseBackup? selected;

    protected override async Task OnInitializedAsync()
    {
        retentionDays = Backups.Settings?.RetentionDays;
        prefix = Backups.Settings?.Prefix?.TrimEnd('/') ?? "";
        if (Backups.Settings?.DailyAt is { } start)
        {
            frequency = "daily";
            time = start;
        }
        if (RestoreView && Backups.Settings != null) await Refresh();
    }

    private Task Save() => Run(async () =>
    {
        await Backups.SaveAsync(url, frequency == "daily" ? time : null, retentionDays, prefix);
        url = "";
        prefix = Backups.Settings?.Prefix?.TrimEnd('/') ?? "";
    });

    private Task BackupNow() => Run(() => Backups.BackupAsync(DateTimeOffset.Now, lifetime.Token));

    private Task Refresh() => Run(async () =>
    {
        selected = null;
        items = await Backups.ListAsync(lifetime.Token);
    });

    private void Select(DatabaseBackup item)
    {
        restored = error = null;
        selected = item;
    }

    private void CancelRestore() => selected = null;

    private Task Restore(DatabaseBackup item) => Run(async () =>
    {
        await Backups.RestoreAsync(item, lifetime.Token);
        restored = item.Name;
        selected = null;
    });

    private async Task Run(Func<Task> operation)
    {
        if (busy) return;
        busy = true;
        error = null;
        try { await operation(); }
        catch (Exception ex) when (DatabaseBackups.IsExpected(ex)) { error = DatabaseBackups.Message(ex); }
        finally { busy = false; }
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
