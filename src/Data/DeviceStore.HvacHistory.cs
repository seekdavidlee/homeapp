namespace HomeApp;

internal sealed record HvacThermostat(long Id, string Name);
internal enum HvacActivity { Neither = 0, Heating = 1, Cooling = 2 }
internal sealed record HvacObservation(long ThermostatId, DateTimeOffset Observed, double? OutdoorCelsius,
    DateTimeOffset? RuntimeStart, HvacActivity? RuntimeActivity);

internal sealed partial class DeviceStore
{
    private static readonly TimeSpan MaximumArchivedRuntimeInterval = TimeSpan.FromMinutes(5.5);

    internal List<HvacObservation> GetHvacHistory(DateTimeOffset start, DateTimeOffset end)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ThermostatId, Observed, OutdoorCelsius, RuntimeStart, RuntimeActivity
            FROM HvacReadings WHERE Observed >= $start AND Observed < $end ORDER BY Observed
            """;
        command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", (end + MaximumArchivedRuntimeInterval).ToUnixTimeMilliseconds());
        using var reader = command.ExecuteReader();
        List<HvacObservation> readings = [];
        while (reader.Read())
            readings.Add(new(reader.GetInt64(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                reader.IsDBNull(2) ? null : reader.GetDouble(2),
                reader.IsDBNull(3) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                reader.IsDBNull(4) ? null : (HvacActivity)reader.GetInt32(4)));
        return readings;
    }

    internal List<HvacThermostat> GetHvacThermostats()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Name FROM HvacThermostats ORDER BY Name COLLATE NOCASE, Id";
        using var reader = command.ExecuteReader();
        List<HvacThermostat> devices = [];
        while (reader.Read())
            devices.Add(new(reader.GetInt64(0), reader.GetString(1)));
        return devices;
    }
}
