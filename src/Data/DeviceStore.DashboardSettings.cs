namespace HomeApp;

internal sealed record DashboardSettings(long? MainDeviceId, int RotationSeconds)
{
    internal const int MinRotationSeconds = 10;
    internal const int MaxRotationSeconds = 60;
}

internal sealed partial class DeviceStore
{
    internal event Action? DashboardSettingsChanged;

    internal DashboardSettings GetDashboardSettings()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT MainDeviceId, RotationSeconds FROM DashboardSettings WHERE Singleton=1";
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidDataException("Dashboard settings are missing. Check database storage.");
        return new(reader.IsDBNull(0) ? null : reader.GetInt64(0), reader.GetInt32(1));
    }

    internal void SetMainDevice(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE DashboardSettings SET MainDeviceId=$id
            WHERE Singleton=1 AND EXISTS (SELECT 1 FROM Devices WHERE Id=$id)
            """;
        command.Parameters.AddWithValue("$id", id);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidDataException("Could not set the main camera. Check that the device still exists and reload.");
        DashboardSettingsChanged?.Invoke();
    }

    internal void SetRotationSeconds(int seconds)
    {
        if (seconds is < DashboardSettings.MinRotationSeconds or > DashboardSettings.MaxRotationSeconds)
            throw new InvalidDataException(
                $"Enter a rotation interval from {DashboardSettings.MinRotationSeconds} to {DashboardSettings.MaxRotationSeconds} seconds.");
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE DashboardSettings SET RotationSeconds=$seconds WHERE Singleton=1";
        command.Parameters.AddWithValue("$seconds", seconds);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidDataException("Dashboard settings are missing. Check database storage.");
        DashboardSettingsChanged?.Invoke();
    }
}
