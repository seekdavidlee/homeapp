namespace HomeApp;

public partial class DashboardThermostats
{
    private const string UnknownIcon = "M9 8a3 3 0 1 1 4.5 2.6C12 11.5 12 12 12 14m0 4h.01";
    private const string ThermometerIcon = "M8 14V5a2 2 0 1 0-4 0v9a4 4 0 1 0 4 0ZM6 10v7";
    private HomeEnergyStatus snapshot = new();
    private bool disposed;
    private PeriodicTimer? freshnessTimer;

    private static (string Path, string Label) ModeIcon(string? mode) => mode switch
    {
        "EmergencyHeat" => (ThermometerIcon + " M17 6v7m0 4h.01", "Mode: Emergency heat"),
        "Heat" => (ThermometerIcon + " M17 16V6m-3 3 3-3 3 3", "Mode: Heat"),
        "Cool" => (ThermometerIcon + " M17 6v10m-3-3 3 3 3-3", "Mode: Cool"),
        "Auto" => ("M5 10a7 7 0 0 1 12-4l2 2m0-4v4h-4M19 14a7 7 0 0 1-12 4l-2-2m0 4v-4h4", "Mode: Auto"),
        "Off" => ("M12 3v9m-4.5-6a7.5 7.5 0 1 0 9 0", "Mode: Off"),
        _ => (UnknownIcon, "Mode: Unavailable"),
    };

    private static (string Path, string Label) ActivityIcon(string? activity) => activity switch
    {
        "Heating" => ("M12 3c2 4 6 7 6 12a6 6 0 0 1-12 0c0-3 2-5 3-6 0 3 2 3 2 3 2-2 2-6 1-9Z", "Activity: Heating"),
        "Cooling" => ("M12 3v18M4.2 7.5l15.6 9m-15.6 0 15.6-9M9 5l3 3 3-3m-6 14 3-3 3 3", "Activity: Cooling"),
        "Idle" => ("M8 12h8", "Activity: Not heating or cooling"),
        _ => (UnknownIcon, "Activity: Unavailable"),
    };

    protected override void OnInitialized()
    {
        Feed.Changed += Refresh;
        snapshot = Feed.Status;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || disposed) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        freshnessTimer = timer;
        while (await timer.WaitForNextTickAsync())
        {
            if (!disposed && snapshot.Dashboard?.Thermostats.Devices.Length > 0) StateHasChanged();
        }
    }

    private void Refresh() => _ = InvokeAsync(() =>
    {
        if (disposed) return;
        snapshot = Feed.Status;
        StateHasChanged();
    });

    public void Dispose()
    {
        disposed = true;
        freshnessTimer?.Dispose();
        Feed.Changed -= Refresh;
    }
}
