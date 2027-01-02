using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class HvacEnergyTests
{
    [TestMethod]
    [DataRow((int)HvacPeriod.Daily, 24)]
    [DataRow((int)HvacPeriod.Weekly, 7)]
    [DataRow((int)HvacPeriod.Monthly, 31)]
    public void RuntimeSplitsAtViewBoundariesAndDoesNotCountGaps(int period, int bucketCount)
    {
        var window = HvacWindow.Create(new(2026, 12, 23), (HvacPeriod)period, TimeZoneInfo.Utc);
        var boundary = window.Boundaries[1];
        var report = HvacReport.Create(window, [new(1, "Downstairs"), new(2, "Upstairs")],
        [
            new(1, window.Start.AddMinutes(3), null, window.Start.AddMinutes(-2), HvacActivity.Heating),
            new(1, boundary.AddMinutes(3), 5, boundary.AddMinutes(-2), HvacActivity.Heating),
            new(2, boundary.AddMinutes(3), 5, boundary.AddMinutes(-2), HvacActivity.Cooling),
            new(2, boundary.AddMinutes(8), 9, boundary.AddMinutes(3), HvacActivity.Neither),
            new(2, window.End.AddMinutes(3), 12, window.End.AddMinutes(-2), HvacActivity.Cooling),
        ]);

        Assert.HasCount(bucketCount, report.Series[0].Buckets);
        Assert.AreEqual(TimeSpan.FromMinutes(5), report.Series[0].Buckets[0].Heating);
        Assert.AreEqual(TimeSpan.FromMinutes(3), report.Series[0].Buckets[1].Heating);
        Assert.AreEqual(TimeSpan.Zero, report.Series[0].Buckets[0].Idle);
        Assert.AreEqual(TimeSpan.Zero, report.Series[0].Buckets[0].Cooling);
        Assert.AreEqual(TimeSpan.FromMinutes(7), report.Series[1].Total.Cooling);
        Assert.AreEqual(TimeSpan.FromMinutes(5), report.Series[1].Total.Idle);
        Assert.AreEqual(TimeSpan.FromMinutes(2), report.Series[1].Buckets[^1].Cooling);
        Assert.IsNull(report.OutdoorCelsius[0]);
        Assert.AreEqual(7d, report.OutdoorCelsius[1]);
        Assert.IsNull(report.OutdoorCelsius[^1]);
    }

    [TestMethod]
    public void DailyWindowIncludesBothFallBackHoursAndWeeklyWindowStartsOnMonday()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var date = new DateOnly(2026, 11, 1);
        var daily = HvacWindow.Create(date, HvacPeriod.Daily, zone);
        Assert.HasCount(25, daily.Labels);
        Assert.AreEqual("01:00 -05:00", daily.Labels[1]);
        Assert.AreEqual("01:00 -06:00", daily.Labels[2]);
        Assert.AreEqual(TimeSpan.FromHours(25), daily.End - daily.Start);
        Assert.AreEqual(DayOfWeek.Monday, TimeZoneInfo.ConvertTime(
            HvacWindow.Create(date, HvacPeriod.Weekly, zone).Start, zone).DayOfWeek);
    }

    internal static void SeedArchive(string dbFile, DateTimeOffset first)
    {
        using var connection = new SqliteConnection($"Data Source={dbFile};Pooling=False;Foreign Keys=True");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO HvacThermostats (Id, Name) VALUES (1, 'Downstairs');
            INSERT INTO HvacReadings (ThermostatId, Observed, IndoorTemperature, IndoorUnit, OutdoorCelsius,
                RuntimeStart, RuntimeActivity)
            VALUES (1, $first, 21, 'C', 5, NULL, NULL), (1, $second, 21, 'C', 7, $first, 1);
            """;
        command.Parameters.AddWithValue("$first", first.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$second", first.AddMinutes(5).ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }
}
