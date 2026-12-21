using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed partial class DeviceStore
{
    private readonly IDataProtector calendarCredentials = protector.CreateProtector("GoogleCalendarFeed.v1");
    internal event Action? DashboardCalendarChanged;

    internal (bool Enabled, bool HasFeed) GetDashboardCalendarPreferences()
    {
        using var connection = Open();
        var (enabled, protectedFeed) = ReadCalendarPreferences(connection);
        return (enabled, protectedFeed is not null);
    }

    internal (bool Enabled, Uri? Feed) GetDashboardCalendarSource()
    {
        using var connection = Open();
        var (enabled, protectedFeed) = ReadCalendarPreferences(connection);
        return (enabled, enabled && protectedFeed is not null ? UnprotectCalendarFeed(protectedFeed) : null);
    }

    private static (bool Enabled, string? ProtectedFeed) ReadCalendarPreferences(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Enabled, ProtectedFeed FROM DashboardCalendarPreferences WHERE Singleton=1";
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidDataException("The database is missing its calendar preferences.");
        return (reader.GetBoolean(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    private Uri UnprotectCalendarFeed(string protectedFeed) =>
        DashboardCalendarFeed.ValidateAddress(calendarCredentials.Unprotect(protectedFeed)) ??
        throw new InvalidDataException("The saved calendar address is not a private Google Calendar iCal address.");

    internal void SaveDashboardCalendarPreferences(bool enabled, string? address = null, bool removeFeed = false)
    {
        string? protectedFeed = null;
        if (!removeFeed && !string.IsNullOrWhiteSpace(address))
        {
            var feed = DashboardCalendarFeed.ValidateAddress(address) ??
                throw new InvalidDataException("Enter the secret iCal address from Google Calendar, not the public address.");
            protectedFeed = calendarCredentials.Protect(feed.AbsoluteUri);
        }

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO DashboardCalendarPreferences VALUES (1, $enabled, $feed)
            ON CONFLICT (Singleton) DO UPDATE SET Enabled=excluded.Enabled,
                ProtectedFeed=CASE WHEN $remove THEN NULL ELSE COALESCE(excluded.ProtectedFeed, ProtectedFeed) END
            WHERE Enabled<>excluded.Enabled OR $feed IS NOT NULL OR ($remove AND ProtectedFeed IS NOT NULL)
            """;
        command.Parameters.AddWithValue("$enabled", enabled);
        command.Parameters.AddWithValue("$feed", (object?)protectedFeed ?? DBNull.Value);
        command.Parameters.AddWithValue("$remove", removeFeed);
        if (command.ExecuteNonQuery() != 0)
            DashboardCalendarChanged?.Invoke();
    }
}
