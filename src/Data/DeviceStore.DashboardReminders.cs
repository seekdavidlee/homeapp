namespace HomeApp;

internal sealed partial class DeviceStore
{
    internal event Action? DashboardRemindersChanged;

    internal List<DashboardReminder> ListDashboardReminders()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Name, Weekday, MonthOrdinal FROM DashboardReminders ORDER BY Name COLLATE NOCASE, Id";
        using var reader = command.ExecuteReader();
        List<DashboardReminder> reminders = [];
        while (reader.Read())
            reminders.Add(new(reader.GetGuid(0), reader.GetString(1), (DayOfWeek)reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3)));
        return reminders;
    }

    internal void SaveDashboardReminder(Guid? id, string name, DayOfWeek weekday, int? monthOrdinal)
    {
        name = name.Trim();
        if (name.Length is 0 or > DashboardReminder.MaxNameLength)
            throw new InvalidDataException($"Enter a reminder name of 1 to {DashboardReminder.MaxNameLength} characters.");
        if (!Enum.IsDefined(weekday) || monthOrdinal is < 1 or > 5)
            throw new InvalidDataException("Choose a valid reminder schedule.");

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = id is null
            ? "INSERT INTO DashboardReminders (Id, Name, Weekday, MonthOrdinal) VALUES ($id, $name, $weekday, $ordinal)"
            : "UPDATE DashboardReminders SET Name=$name, Weekday=$weekday, MonthOrdinal=$ordinal WHERE Id=$id";
        command.Parameters.AddWithValue("$id", id ?? Guid.NewGuid());
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$weekday", (int)weekday);
        command.Parameters.AddWithValue("$ordinal", (object?)monthOrdinal ?? DBNull.Value);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidDataException("Could not save the reminder. Check that it still exists and reload.");
        DashboardRemindersChanged?.Invoke();
    }

    internal void DeleteDashboardReminder(Guid id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM DashboardReminders WHERE Id=$id";
        command.Parameters.AddWithValue("$id", id);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidDataException("The reminder no longer exists. Reload to see the current reminders.");
        DashboardRemindersChanged?.Invoke();
    }
}
