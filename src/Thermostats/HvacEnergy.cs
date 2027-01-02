namespace HomeApp;

internal enum HvacPeriod { Daily, Weekly, Monthly }

internal sealed record HvacWindow(DateTimeOffset[] Boundaries, string[] Labels)
{
    internal DateTimeOffset Start => Boundaries[0];
    internal DateTimeOffset End => Boundaries[^1];

    internal static HvacWindow Create(DateOnly date, HvacPeriod period, TimeZoneInfo zone)
    {
        var first = period switch
        {
            HvacPeriod.Weekly => date.AddDays(-((int)date.DayOfWeek + 6) % 7),
            HvacPeriod.Monthly => new(date.Year, date.Month, 1),
            HvacPeriod.Daily => date,
            _ => throw new ArgumentOutOfRangeException(nameof(period))
        };
        var last = period switch
        {
            HvacPeriod.Daily => first.AddDays(1),
            HvacPeriod.Weekly => first.AddDays(7),
            HvacPeriod.Monthly => first.AddMonths(1),
            _ => throw new ArgumentOutOfRangeException(nameof(period))
        };
        var end = Midnight(last);
        List<DateTimeOffset> boundaries = [];
        List<string> labels = [];
        if (period == HvacPeriod.Daily)
        {
            for (var hour = Midnight(first); hour < end; hour = hour.AddHours(1))
            {
                var local = TimeZoneInfo.ConvertTime(hour, zone);
                boundaries.Add(hour);
                labels.Add(local.ToString(zone.IsAmbiguousTime(local.DateTime) ? "HH:mm zzz" : "HH:mm"));
            }
        }
        else
        {
            for (var day = first; day < last; day = day.AddDays(1))
            {
                var start = Midnight(day);
                if (start < Midnight(day.AddDays(1)))
                {
                    boundaries.Add(start);
                    labels.Add(day.ToString("MMM d"));
                }
            }
        }
        boundaries.Add(end);
        return new(boundaries.ToArray(), labels.ToArray());

        DateTimeOffset Midnight(DateOnly day)
        {
            var local = day.ToDateTime(TimeOnly.MinValue);
            while (zone.IsInvalidTime(local))
                local = local.AddMinutes(1);
            var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
            return new DateTimeOffset(local, offset).ToUniversalTime();
        }
    }
}

internal sealed class HvacRuntime
{
    internal TimeSpan Heating { get; private set; }
    internal TimeSpan Cooling { get; private set; }
    internal TimeSpan Idle { get; private set; }
    internal TimeSpan Observed => Heating + Cooling + Idle;

    internal void Add(HvacActivity activity, TimeSpan duration)
    {
        switch (activity)
        {
            case HvacActivity.Heating: Heating += duration; break;
            case HvacActivity.Cooling: Cooling += duration; break;
            case HvacActivity.Neither: Idle += duration; break;
        }
    }
}

internal sealed record HvacSeries(HvacThermostat Device, HvacRuntime[] Buckets, HvacRuntime Total);

public sealed class HvacReport
{
    private HvacReport(HvacWindow window, HvacSeries[] series, double?[] outdoorCelsius, bool hasReadings)
    {
        Window = window;
        Series = series;
        OutdoorCelsius = outdoorCelsius;
        HasReadings = hasReadings;
    }

    internal HvacWindow Window { get; }
    internal HvacSeries[] Series { get; }
    internal double?[] OutdoorCelsius { get; }
    internal bool HasReadings { get; }

    internal static HvacReport Create(HvacWindow window, IReadOnlyList<HvacThermostat> thermostats,
        IEnumerable<HvacObservation> observations)
    {
        var count = window.Labels.Length;
        var series = thermostats.Select(device => new HvacSeries(device,
            Enumerable.Range(0, count).Select(_ => new HvacRuntime()).ToArray(), new())).ToArray();
        var byId = series.ToDictionary(item => item.Device.Id);
        var weather = new (double Celsius, int Count)[count];
        DateTimeOffset? lastWeather = null;
        var hasReadings = false;
        foreach (var reading in observations)
        {
            if (reading.Observed >= window.Start && reading.Observed < window.End)
            {
                hasReadings = true;
                // Every thermostat in a poll shares one weather observation; count it just once.
                if (reading.OutdoorCelsius is { } outdoor && lastWeather != reading.Observed)
                {
                    var index = Bucket(reading.Observed);
                    weather[index].Celsius += outdoor;
                    weather[index].Count++;
                    lastWeather = reading.Observed;
                }
            }

            if (reading.RuntimeStart is not { } start || reading.RuntimeActivity is not { } activity ||
                !byId.TryGetValue(reading.ThermostatId, out var item))
                continue;
            for (var i = Bucket(start < window.Start ? window.Start : start);
                 i < count && window.Boundaries[i] < reading.Observed; i++)
            {
                var from = start > window.Boundaries[i] ? start : window.Boundaries[i];
                var to = reading.Observed < window.Boundaries[i + 1] ? reading.Observed : window.Boundaries[i + 1];
                var duration = to - from;
                item.Buckets[i].Add(activity, duration);
                item.Total.Add(activity, duration);
                hasReadings = true;
            }
        }
        return new(window, series, weather.Select(value => value.Count == 0 ? (double?)null : value.Celsius / value.Count).ToArray(),
            hasReadings);

        int Bucket(DateTimeOffset time)
        {
            var index = Array.BinarySearch(window.Boundaries, time);
            return index < 0 ? ~index - 1 : index;
        }
    }
}
