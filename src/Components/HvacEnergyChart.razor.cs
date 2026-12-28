using System.Globalization;
using Microsoft.AspNetCore.Components;

namespace HomeApp;

public partial class HvacEnergyChart
{
    [Parameter, EditorRequired] public HvacReport Report { get; set; } = default!;
    [Parameter, EditorRequired] public IReadOnlySet<long> Excluded { get; set; } = default!;
    [Parameter] public DateTimeOffset Now { get; set; }
    [Parameter] public bool Celsius { get; set; }

    private HvacSeries[] selected = [];
    private double?[] outdoor = [];
    private double runtimeScale, outdoorMin, outdoorMax;
    private string Unit => Celsius ? "°C" : "°F";

    protected override void OnParametersSet()
    {
        selected = Report.Series.Where(series => !Excluded.Contains(series.Device.Id)).ToArray();
        runtimeScale = Math.Max(1, Math.Ceiling(selected.SelectMany(series => series.Buckets)
            .Select(bucket => (bucket.Heating + bucket.Cooling).TotalHours).DefaultIfEmpty().Max()));
        outdoor = Report.OutdoorCelsius.Select(value => Celsius ? value : value * 9 / 5 + 32).ToArray();
        if (outdoor.Min() is { } min && outdoor.Max() is { } max)
        {
            outdoorMin = Math.Floor(min) - 1;
            outdoorMax = Math.Ceiling(max) + 1;
        }
    }

    private int AxisStep => Math.Max(1, (Report.Window.Labels.Length + 5) / 6);

    private TimeSpan Expected(DateTimeOffset start, DateTimeOffset end) =>
        Now <= start ? TimeSpan.Zero : (Now < end ? Now : end) - start;
    private string Temperature(double? value) => value is { } temperature ? $"{temperature:0.#}{Unit}" : "Missing";
    private static string Hours(TimeSpan duration) => duration.TotalHours.ToString("0.##");
    private static string RuntimeValue(HvacRuntime bucket, TimeSpan duration) =>
        bucket.Observed == TimeSpan.Zero ? "—" : Hours(duration);
    private static string RuntimeLabel(HvacRuntime bucket) => bucket.Observed == TimeSpan.Zero ? "No runtime data" :
        $"Heating {Hours(bucket.Heating)} h, cooling {Hours(bucket.Cooling)} h, idle {Hours(bucket.Idle)} h";
    private static string Percent(double fraction) => (fraction * 100).ToString("0.###", CultureInfo.InvariantCulture) + "%";
}
