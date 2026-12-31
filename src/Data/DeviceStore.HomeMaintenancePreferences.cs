using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed partial class DeviceStore
{
    private readonly IDataProtector maintenanceCredentials = protector.CreateProtector("HomeMaintenanceIntegrationKey.v1");
    internal event Action? HomeMaintenanceChanged;

    internal (Uri? BaseUrl, bool HasKey, int PollMinutes) GetHomeMaintenancePreferences(HomeMaintenanceSettings defaults)
    {
        using var connection = Open();
        return ReadHomeMaintenancePreferences(connection) is { } saved
            ? (saved.BaseUrl, saved.ProtectedKey is not null, saved.PollMinutes)
            : (defaults.BaseUrl, defaults.IntegrationKey is not null, defaults.PollMinutes);
    }

    internal HomeMaintenanceSettings GetHomeMaintenanceSource(HomeMaintenanceSettings defaults)
    {
        using var connection = Open();
        return ReadHomeMaintenancePreferences(connection) is { } saved
            ? UnlockHomeMaintenanceSettings(saved) : defaults;
    }

    internal string GetHomeMaintenanceKeyFor(HomeMaintenanceSettings defaults, Uri baseUrl)
    {
        using var connection = Open();
        var saved = ReadHomeMaintenancePreferences(connection);
        RequireMatchingMaintenanceUrl(baseUrl, saved is null ? defaults.BaseUrl : saved.BaseUrl);
        return (saved is null ? defaults.IntegrationKey : UnlockHomeMaintenanceSettings(saved).IntegrationKey)
            ?? throw new InvalidDataException("Enter the integration key.");
    }

    internal void SaveHomeMaintenancePreferences(HomeMaintenanceSettings defaults, string? address,
        string? key, string interval, bool removeKey)
    {
        var baseUrl = HomeMaintenanceSettings.ParseBaseUrl(address, "HTTPS base URL");
        var pollMinutes = HomeMaintenanceSettings.ParsePollMinutes(interval, "Polling interval");
        var replacement = removeKey ? null : HomeMaintenanceSettings.ParseKey(key, "Integration key");

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var saved = ReadHomeMaintenancePreferences(connection, transaction);
        string? protectedKey = null;
        if (!removeKey)
        {
            if (baseUrl is null) throw new InvalidDataException("Enter the HTTPS base URL.");
            if (replacement is not null)
                protectedKey = maintenanceCredentials.Protect(replacement);
            else
            {
                RequireMatchingMaintenanceUrl(baseUrl, saved is null ? defaults.BaseUrl : saved.BaseUrl);
                protectedKey = saved is null && defaults.IntegrationKey is { } defaultKey
                    ? maintenanceCredentials.Protect(defaultKey) : saved?.ProtectedKey;
                if (protectedKey is null) throw new InvalidDataException("Enter the integration key.");
            }
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO HomeMaintenancePreferences (Singleton, BaseUrl, ProtectedKey, PollMinutes)
            VALUES (1, $url, $key, $minutes)
            ON CONFLICT (Singleton) DO UPDATE SET BaseUrl=excluded.BaseUrl,
                ProtectedKey=excluded.ProtectedKey, PollMinutes=excluded.PollMinutes
            """;
        command.Parameters.AddWithValue("$url", (object?)baseUrl?.AbsoluteUri ?? DBNull.Value);
        command.Parameters.AddWithValue("$key", (object?)protectedKey ?? DBNull.Value);
        command.Parameters.AddWithValue("$minutes", pollMinutes);
        command.ExecuteNonQuery();
        transaction.Commit();
        HomeMaintenanceChanged?.Invoke();
    }

    private static void RequireMatchingMaintenanceUrl(Uri baseUrl, Uri? previousUrl)
    {
        if (!string.Equals(baseUrl.AbsoluteUri, previousUrl?.AbsoluteUri, StringComparison.Ordinal))
            throw new InvalidDataException("Enter an integration key for this HTTPS base URL.");
    }

    private static SavedMaintenancePreferences? ReadHomeMaintenancePreferences(SqliteConnection connection,
        SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT BaseUrl, ProtectedKey, PollMinutes FROM HomeMaintenancePreferences WHERE Singleton=1";
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new(HomeMaintenanceSettings.ParseBaseUrl(reader.IsDBNull(0) ? null : reader.GetString(0), "Saved Home Maintenance URL"),
                reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2))
            : null;
    }

    private HomeMaintenanceSettings UnlockHomeMaintenanceSettings(SavedMaintenancePreferences saved) =>
        new(saved.BaseUrl, saved.ProtectedKey is { } key ? maintenanceCredentials.Unprotect(key) : null, saved.PollMinutes);

    private sealed record SavedMaintenancePreferences(Uri? BaseUrl, string? ProtectedKey, int PollMinutes);
}
