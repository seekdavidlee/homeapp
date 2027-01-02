namespace HomeApp;

public partial class HomeEnergyRuntime
{
    private HomeEnergyStatus status = new();
    private bool disposed, pastDate;
    private PeriodicTimer? dateTimer;

    protected override void OnInitialized()
    {
        Feed.Changed += Refresh;
        ReadStatus();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || disposed) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        dateTimer = timer;
        while (await timer.WaitForNextTickAsync())
        {
            if (disposed || status.Dashboard?.Runtime is not { } runtime) continue;
            var isPast = Feed.IsPastRuntimeDate(runtime);
            if (pastDate == isPast) continue;
            pastDate = isPast;
            StateHasChanged();
        }
    }

    private void Refresh() => _ = InvokeAsync(() =>
    {
        if (disposed) return;
        ReadStatus();
        StateHasChanged();
    });

    private void ReadStatus()
    {
        status = Feed.Status;
        pastDate = status.Dashboard?.Runtime is { } runtime && Feed.IsPastRuntimeDate(runtime);
    }

    public void Dispose()
    {
        disposed = true;
        dateTimer?.Dispose();
        Feed.Changed -= Refresh;
    }
}
