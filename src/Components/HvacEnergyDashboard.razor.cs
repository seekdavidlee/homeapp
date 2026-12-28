using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class HvacEnergyDashboard
{
    private const string DateFormat = "yyyy-MM-dd";
    private HvacPeriod period = HvacPeriod.Daily;
    private DateOnly date;
    private DateTimeOffset now;
    private List<HvacThermostat> thermostats = [];
    private readonly HashSet<long> excluded = [];
    private HvacReport? report;
    private string? loadError;
    private bool hasAccount, celsius, subscribed;

    protected override void OnInitialized()
    {
        date = DateOnly.FromDateTime(Clock.GetLocalNow().DateTime);
        Load();
    }

    protected override void OnAfterRender(bool firstRender)
    {
        if (!firstRender) return;
        Feed.Changed += Refresh;
        subscribed = true;
        Refresh();
    }

    private void Refresh() => _ = InvokeAsync(() =>
    {
        if (!subscribed) return;
        Load();
        StateHasChanged();
    });

    private void SelectPeriod(HvacPeriod value)
    {
        if (period == value) return;
        period = value;
        Load();
    }

    private void ChangeDate(ChangeEventArgs args)
    {
        if (!DateOnly.TryParseExact(args.Value as string, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None,
                out var selected) || selected.Year is < 2 or > 9998)
        {
            loadError = "Choose a valid date between years 2 and 9998.";
            return;
        }
        date = selected;
        Load();
    }

    private void Load()
    {
        try
        {
            now = Clock.GetUtcNow();
            hasAccount = Store.HasTccAccount();
            thermostats = Store.GetHvacThermostats();
            celsius = Store.GetWeatherPreferences()?.Celsius == true;
            var window = HvacWindow.Create(date, period, Clock.LocalTimeZone);
            report = HvacReport.Create(window, thermostats, Store.GetHvacHistory(window.Start, window.End));
            loadError = null;
        }
        catch (SqliteException ex)
        {
            Logger.LogWarning(ex, "Could not load HVAC history.");
            loadError = "Could not load HVAC history. Check database storage.";
        }
    }

    private void Toggle(long id)
    {
        if (!excluded.Add(id)) excluded.Remove(id);
    }

    internal static string DeviceLabel(HvacThermostat device) => $"{device.Name} (TCC {device.Id})";

    public void Dispose()
    {
        if (!subscribed) return;
        subscribed = false;
        Feed.Changed -= Refresh;
    }
}
