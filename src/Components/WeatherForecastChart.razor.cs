using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Components;

namespace HomeApp;

public partial class WeatherForecastChart
{
    [Parameter, EditorRequired] public Point[] Points { get; set; } = [];
    [Parameter, EditorRequired] public string TemperatureUnit { get; set; } = "";
    [Parameter] public bool Daily { get; set; }

    public sealed record Point(DateTime Time, double? Temperature, double? Low, int? RainChance);
    private sealed record Series(string Label, string Style, double?[] Values, bool Percentage = false);

    private const int Left = 54, Right = 586, Top = 16, Bottom = 206, Height = Bottom - Top;
    private Series[] series = [];
    private double temperatureMin, temperatureStep;

    protected override void OnParametersSet()
    {
        var temperatures = Points.SelectMany(point => new[] { point.Temperature, point.Low }).OfType<double>().ToArray();
        temperatureMin = temperatures.Length == 0 ? 0 : Math.Floor(temperatures.Min());
        temperatureStep = temperatures.Length == 0 ? 0 : Math.Max(1, Math.Ceiling((temperatures.Max() - temperatureMin) / 4));

        var temperature = new Series(Daily ? $"High ({TemperatureUnit})" : $"Temperature ({TemperatureUnit})",
            "forecast-temperature", Points.Select(point => point.Temperature).ToArray());
        var precipitation = new Series("Precipitation chance (%)", "forecast-precipitation",
            Points.Select(point => (double?)point.RainChance).ToArray(), Percentage: true);
        series = Daily
            ? [temperature, new($"Low ({TemperatureUnit})", "forecast-low", Points.Select(point => point.Low).ToArray()), precipitation]
            : [temperature, precipitation];
    }

    private double X(int index) => Left + (Right - Left) * (double)index / Math.Max(1, Points.Length - 1);

    private double Y(Series line, double value) =>
        Bottom - Height * (line.Percentage ? value / 100 : (value - temperatureMin) / (temperatureStep * 4));

    private static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private string TimeLabel(Point point) => point.Time.ToString(Daily ? "ddd, MMM d" : "ddd, MMM d h tt");
    private string ValueLabel(Series line, double value) =>
        $"{value:0.#}{(line.Percentage ? "%" : TemperatureUnit)}";

    private string Trace(Series line)
    {
        var path = new StringBuilder();
        var connected = false;
        for (var index = 0; index < line.Values.Length; index++)
        {
            if (line.Values[index] is not { } value)
            {
                connected = false;
                continue;
            }
            path.Append(connected ? " L " : " M ").Append(Number(X(index))).Append(' ').Append(Number(Y(line, value)));
            connected = true;
        }
        return path.ToString();
    }
}
