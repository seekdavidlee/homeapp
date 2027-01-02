using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed record HomeEnergySettings(Uri? BaseUrl = null, bool HasKey = false, int PollMinutes = 1,
    bool Enabled = false);

internal sealed partial class DeviceStore
{
    private readonly IDataProtector energyCredentials = protector.CreateProtector("HomeEnergyIntegrationKey.v1");
    internal event Action? HomeEnergyChanged;

    internal HomeEnergySettings GetHomeEnergyPreferences()
    {
        using var connection = Open();
        return ReadHomeEnergyPreferences(connection).Preferences;
    }

    internal (HomeEnergySettings Preferences, string? Key) GetHomeEnergySource()
    {
        using var connection = Open();
        var (preferences, protectedKey, _) = ReadHomeEnergyPreferences(connection);
        return (preferences, preferences.Enabled ? UnlockHomeEnergyKey(protectedKey) : null);
    }

    internal string GetHomeEnergyKeyFor(Uri baseUrl) => GetHomeEnergyTestSettings(baseUrl, null).Key;

    internal (string Key, string Revision) GetHomeEnergyTestSettings(Uri baseUrl, string? suppliedKey)
    {
        using var connection = Open();
        var (preferences, protectedKey, revision) = ReadHomeEnergyPreferences(connection);
        if (suppliedKey is not null) return (suppliedKey, revision);
        return SameEnergyUrl(baseUrl, preferences.BaseUrl) && UnlockHomeEnergyKey(protectedKey) is { } key
            ? (key, revision) : throw new InvalidDataException("Enter an integration key for this HTTPS base URL.");
    }

    internal void SaveHomeEnergyPreferences(string? address, string? key, string interval, bool enabled, bool removeKey,
        string? expectedRevision = null)
    {
        var baseUrl = IntegrationSettings.ParseBaseUrl(address, "HTTPS base URL");
        var pollMinutes = IntegrationSettings.ParsePollMinutes(interval, "Polling interval");
        var replacement = removeKey ? null : IntegrationSettings.ParseKey(key, "Integration key");
        if (replacement is not null && baseUrl is null)
            throw new InvalidDataException("Enter the HTTPS base URL.");

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var (previous, protectedKey, revision) = ReadHomeEnergyPreferences(connection, transaction);
        if (expectedRevision is not null && revision != expectedRevision)
            throw new InvalidDataException("Home Energy settings changed during the test. Reload the settings and test again.");
        if (removeKey || baseUrl is null || !SameEnergyUrl(baseUrl, previous.BaseUrl))
            protectedKey = null;
        if (replacement is not null)
            protectedKey = energyCredentials.Protect(replacement);
        if (enabled && protectedKey is null)
            throw new InvalidDataException("Enter the HTTPS base URL and integration key to enable polling.");
        if (!removeKey && replacement is null && previous.HasKey && protectedKey is null)
            throw new InvalidDataException("Enter a key for the new URL or choose Remove key.");

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO HomeEnergyPreferences (Singleton, BaseUrl, ProtectedKey, PollMinutes, Enabled, Revision)
            VALUES (1, $url, $key, $minutes, $enabled, $revision)
            ON CONFLICT (Singleton) DO UPDATE SET BaseUrl=excluded.BaseUrl, ProtectedKey=excluded.ProtectedKey,
                PollMinutes=excluded.PollMinutes, Enabled=excluded.Enabled, Revision=excluded.Revision
            """;
        command.Parameters.AddWithValue("$url", (object?)baseUrl?.AbsoluteUri ?? DBNull.Value);
        command.Parameters.AddWithValue("$key", (object?)protectedKey ?? DBNull.Value);
        command.Parameters.AddWithValue("$minutes", pollMinutes);
        command.Parameters.AddWithValue("$enabled", enabled);
        command.Parameters.AddWithValue("$revision", Guid.NewGuid().ToString("N"));
        command.ExecuteNonQuery();
        transaction.Commit();
        HomeEnergyChanged?.Invoke();
    }

    private static bool SameEnergyUrl(Uri url, Uri? previous) =>
        string.Equals(url.AbsoluteUri, previous?.AbsoluteUri, StringComparison.Ordinal);

    private static (HomeEnergySettings Preferences, string? ProtectedKey, string Revision) ReadHomeEnergyPreferences(
        SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT BaseUrl, ProtectedKey, PollMinutes, Enabled, Revision FROM HomeEnergyPreferences WHERE Singleton=1";
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (new(IntegrationSettings.ParseBaseUrl(reader.IsDBNull(0) ? null : reader.GetString(0), "Saved Home Energy URL"),
                !reader.IsDBNull(1), reader.GetInt32(2), reader.GetBoolean(3)),
                reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(4))
            : (new(), null, "");
    }

    private string? UnlockHomeEnergyKey(string? protectedKey) =>
        protectedKey is null ? null : energyCredentials.Unprotect(protectedKey);
}
