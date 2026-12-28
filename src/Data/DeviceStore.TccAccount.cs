using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed partial class DeviceStore
{
    internal const int MaxTccCredentialLength = 1024;
    private readonly IDataProtector tccUsername = protector.CreateProtector("TccAccount.v1", "Username");
    private readonly IDataProtector tccPassword = protector.CreateProtector("TccAccount.v1", "Password");
    internal event Action? TccAccountChanged;

    internal bool HasTccAccount()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM TccAccount WHERE Singleton=1)";
        return command.ExecuteScalar() is 1L;
    }

    internal NetworkCredential? GetTccAccount()
    {
        using var connection = Open();
        return ReadTccAccount(connection);
    }

    private NetworkCredential? ReadTccAccount(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ProtectedUsername, ProtectedPassword FROM TccAccount WHERE Singleton=1";
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new(tccUsername.Unprotect(reader.GetString(0)), tccPassword.Unprotect(reader.GetString(1)))
            : null;
    }

    internal void SaveTccAccount(string username, string password)
    {
        username = username.Trim();
        if (username.Length is 0 or > MaxTccCredentialLength ||
            string.IsNullOrWhiteSpace(password) || password.Length > MaxTccCredentialLength)
            throw new InvalidDataException($"Enter both a TCC username and password, up to {MaxTccCredentialLength} characters each.");

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO TccAccount VALUES (1, $username, $password)
            ON CONFLICT (Singleton) DO UPDATE SET ProtectedUsername=excluded.ProtectedUsername,
                ProtectedPassword=excluded.ProtectedPassword
            """;
        command.Parameters.AddWithValue("$username", tccUsername.Protect(username));
        command.Parameters.AddWithValue("$password", tccPassword.Protect(password));
        command.ExecuteNonQuery();
        TccAccountChanged?.Invoke();
    }

    internal void RemoveTccAccount()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM TccAccount WHERE Singleton=1";
        if (command.ExecuteNonQuery() != 0)
            TccAccountChanged?.Invoke();
    }
}
