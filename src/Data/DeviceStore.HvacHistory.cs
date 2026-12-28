namespace HomeApp;

internal sealed record HvacThermostat(long Id, string Name);
internal sealed record HvacObservation(long ThermostatId, DateTimeOffset Observed, TccReading Reading,
    double? OutdoorCelsius, DateTimeOffset? RuntimeStart = null, TccActivity? RuntimeActivity = null);

internal sealed partial class DeviceStore
{
    internal void SaveHvacPoll(IReadOnlyList<TccDeviceReading> devices, DateTimeOffset observed, double? outdoorCelsius,
        IReadOnlyDictionary<long, (DateTimeOffset Observed, TccActivity? Activity)> previous, TimeSpan maximumInterval)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var thermostat = connection.CreateCommand();
        thermostat.Transaction = transaction;
        thermostat.CommandText = """
            INSERT INTO HvacThermostats (Id, Name) VALUES ($id, $name)
            ON CONFLICT(Id) DO UPDATE SET Name=excluded.Name WHERE Name <> excluded.Name
            """;
        var thermostatId = thermostat.Parameters.AddWithValue("$id", 0L);
        var name = thermostat.Parameters.AddWithValue("$name", "");

        using var sample = connection.CreateCommand();
        sample.Transaction = transaction;
        sample.CommandText = """
            INSERT INTO HvacReadings (ThermostatId, Observed, IndoorTemperature, IndoorUnit, Humidity, Mode, Activity,
                OutdoorCelsius, RuntimeStart, RuntimeActivity)
            VALUES ($id, $observed, $temperature, $unit, $humidity, $mode, $activity, $outdoor, $start, $runtime)
            """;
        var sampleId = sample.Parameters.AddWithValue("$id", 0L);
        var timestamp = observed.ToUnixTimeMilliseconds();
        sample.Parameters.AddWithValue("$observed", timestamp);
        sample.Parameters.AddWithValue("$outdoor", (object?)outdoorCelsius ?? DBNull.Value);
        var temperature = sample.Parameters.AddWithValue("$temperature", 0d);
        var unit = sample.Parameters.AddWithValue("$unit", "");
        var humidity = sample.Parameters.AddWithValue("$humidity", DBNull.Value);
        var mode = sample.Parameters.AddWithValue("$mode", DBNull.Value);
        var activity = sample.Parameters.AddWithValue("$activity", DBNull.Value);
        var start = sample.Parameters.AddWithValue("$start", DBNull.Value);
        var runtime = sample.Parameters.AddWithValue("$runtime", DBNull.Value);

        foreach (var device in devices)
        {
            thermostatId.Value = device.Id;
            name.Value = device.Name;
            thermostat.ExecuteNonQuery();
            if (device.Reading is not { } reading) continue;

            sampleId.Value = device.Id;
            temperature.Value = reading.Temperature;
            unit.Value = reading.Unit;
            humidity.Value = (object?)reading.Humidity ?? DBNull.Value;
            mode.Value = (object?)(int?)reading.Mode ?? DBNull.Value;
            activity.Value = (object?)(int?)reading.Activity ?? DBNull.Value;
            // Only a consecutive pair with known activity bounds an estimate. Never recover the previous poll from disk.
            if (reading.Activity is not null && previous.TryGetValue(device.Id, out var prior) &&
                prior.Activity is { } priorActivity && prior.Observed.ToUnixTimeMilliseconds() < timestamp &&
                observed - prior.Observed <= maximumInterval)
            {
                start.Value = prior.Observed.ToUnixTimeMilliseconds();
                runtime.Value = (int)priorActivity;
            }
            else
            {
                start.Value = DBNull.Value;
                runtime.Value = DBNull.Value;
            }
            sample.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    internal List<HvacObservation> GetHvacHistory(DateTimeOffset start, DateTimeOffset end)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ThermostatId, Observed, IndoorTemperature, IndoorUnit, Humidity, Mode, Activity, OutdoorCelsius,
                RuntimeStart, RuntimeActivity
            FROM HvacReadings WHERE Observed >= $start AND Observed < $end ORDER BY Observed
            """;
        command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", (end + DashboardThermostatFeed.MaximumHistoryInterval).ToUnixTimeMilliseconds());
        using var reader = command.ExecuteReader();
        List<HvacObservation> readings = [];
        while (reader.Read())
            readings.Add(new(reader.GetInt64(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                new(reader.GetDouble(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetDouble(4),
                    reader.IsDBNull(5) ? null : (TccMode)reader.GetInt32(5),
                    reader.IsDBNull(6) ? null : (TccActivity)reader.GetInt32(6)),
                reader.IsDBNull(7) ? null : reader.GetDouble(7),
                reader.IsDBNull(8) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8)),
                reader.IsDBNull(9) ? null : (TccActivity)reader.GetInt32(9)));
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
