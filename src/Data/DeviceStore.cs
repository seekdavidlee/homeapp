using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed record Device(long Id, string Name, string Protocol, Uri Endpoint, string Username,
    string ProtectedPassword, long Revision, string? DefaultStreamToken = null, int PersonConfidence = 60);

internal sealed record DeviceLog(string Kind, DateTimeOffset Received, string Label, string Details = "", string? Topic = null);

internal sealed partial class DeviceStore(string file, IDataProtector protector)
{
    private readonly string connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = file, ForeignKeys = true, Pooling = false, DefaultTimeout = 5
    }.ToString();
    private readonly Lock deviceIdAllocation = new();

    internal event Action<long>? LogsChanged;
    internal event Action? DevicesChanged;
    internal event Action? Restored;

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    internal void Initialize()
    {
        using var connection = Open();
        SchemaInitializer.Initialize(connection, Path.Combine(AppContext.BaseDirectory, "Migrations"));
    }

    internal void Snapshot(string path)
    {
        using var source = Open();
        using var destination = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false }.ToString());
        destination.Open();
        source.BackupDatabase(destination);
    }

    internal void Restore(string path)
    {
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        source.Open();
        using var check = source.CreateCommand();
        check.CommandText = "PRAGMA integrity_check";
        if (check.ExecuteScalar() as string != "ok")
            throw new InvalidDataException("The backup failed SQLite integrity checks.");
        check.CommandText = "SELECT COUNT(*) FROM SchemaMigrations";
        if (check.ExecuteScalar() is not long count || count == 0)
            throw new InvalidDataException("Missing database migration history.");
        SchemaInitializer.Initialize(source, Path.Combine(AppContext.BaseDirectory, "Migrations"));
        check.CommandText = "PRAGMA foreign_key_check";
        if (check.ExecuteScalar() != null)
            throw new InvalidDataException("The backup contains invalid device references.");
        check.CommandText = "SELECT ProtectedPassword FROM Devices";
        using (var reader = check.ExecuteReader())
            while (reader.Read()) protector.Unprotect(reader.GetString(0));
        check.CommandText = "SELECT ProtectedSas FROM RecordingActions WHERE Sound IS NULL AND DashboardSeconds IS NULL";
        using (var reader = check.ExecuteReader())
            while (reader.Read()) actionCredentials.Unprotect(reader.GetString(0));
        if (ReadCalendarPreferences(source).ProtectedFeed is { } protectedFeed)
            UnprotectCalendarFeed(protectedFeed);
        if (ReadHomeMaintenancePreferences(source) is { } maintenance)
            UnlockHomeMaintenanceSettings(maintenance);
        UnlockHomeEnergyKey(ReadHomeEnergyPreferences(source).ProtectedKey);
        ReadVision(source);

        // Keep allocations out of the gap between reading the live counter and replacing the database.
        lock (deviceIdAllocation)
        {
            using var destination = Open();
            using var current = destination.CreateCommand();
            current.CommandText = "SELECT LastId FROM DeviceIdSequence WHERE Singleton=1";
            if (current.ExecuteScalar() is not long lastId)
                throw new InvalidDataException("The live database is missing its device ID sequence.");

            check.CommandText = "UPDATE DeviceIdSequence SET LastId=MAX(LastId, $lastId) WHERE Singleton=1";
            check.Parameters.AddWithValue("$lastId", lastId);
            if (check.ExecuteNonQuery() != 1)
                throw new InvalidDataException("The backup is missing its device ID sequence.");

            // SQLite commits the destination in one transaction, without replacing open files.
            source.BackupDatabase(destination);
        }
        DevicesChanged?.Invoke();
        Restored?.Invoke();
    }

    internal List<Device> List()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, DisplayName, Protocol, Endpoint, Username, ProtectedPassword, Revision, DefaultStreamToken, PersonConfidence
            FROM Devices ORDER BY DisplayName COLLATE NOCASE, Id
            """;
        using var reader = command.ExecuteReader();
        List<Device> devices = [];
        while (reader.Read())
            devices.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                new Uri(reader.GetString(3)), reader.GetString(4), reader.GetString(5), reader.GetInt64(6),
                reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetInt32(8)));
        return devices;
    }

    internal string Password(Device device) => protector.Unprotect(device.ProtectedPassword);

    internal NetworkCredential? RtspCredentials(Device device) =>
        device.Username.Length == 0 ? null : new NetworkCredential(device.Username, Password(device));

    internal long Save(Device? previous, string name, string protocol, string address, string username, string password)
    {
        if (previous != null && previous.Protocol != protocol)
            throw new InvalidDataException("The integration type cannot be changed after the device is saved.");
        name = name.Trim();
        username = username.Trim();
        address = address.Trim();
        if (name.Length is 0 or > 100) throw new InvalidDataException("Enter a display name of up to 100 characters.");
        if (protocol == "ONVIF" && IPAddress.TryParse(address, out var ip))
            address = new UriBuilder("http", ip.ToString()) { Path = "/onvif/device_service" }.Uri.AbsoluteUri;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var endpoint) ||
            !IPAddress.TryParse(endpoint.Host, out var host) || !IsLocalNetwork(host) ||
            endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.Port == 0 ||
            protocol switch
            {
                "ONVIF" => endpoint.Scheme is not ("http" or "https") || endpoint.Query.Length != 0,
                "RTSP" => endpoint.Scheme != "rtsp",
                _ => true
            })
            throw new InvalidDataException("Use a private LAN IP address and the correct protocol. Enter credentials separately.");
        if (protocol == "ONVIF" && username.Length == 0)
            throw new InvalidDataException("Enter the ONVIF username.");
        var retain = previous != null && password.Length == 0 && username.Length != 0;
        if (username.Length == 0 && password.Length != 0)
            throw new InvalidDataException("Enter a username when providing a password.");
        if (retain && (previous!.Endpoint.AbsoluteUri != endpoint.AbsoluteUri || previous.Username != username))
            throw new InvalidDataException("Re-enter the password when changing the address or username.");
        if (!retain && protocol == "ONVIF" && string.IsNullOrWhiteSpace(password))
            throw new InvalidDataException("Enter the ONVIF password or verification code.");

        var protectedPassword = retain ? previous!.ProtectedPassword : protector.Protect(password);
        long id;
        if (previous == null)
        {
            lock (deviceIdAllocation)
                id = WriteDevice(null, name, protocol, endpoint, username, protectedPassword);
        }
        else
            id = WriteDevice(previous, name, protocol, endpoint, username, protectedPassword);
        DevicesChanged?.Invoke();
        return id;
    }

    private long WriteDevice(Device? previous, string name, string protocol, Uri endpoint, string username, string protectedPassword)
    {
        using var connection = Open();
        using var transaction = previous == null ? connection.BeginTransaction() : null;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        if (previous == null)
        {
            command.CommandText = "UPDATE DeviceIdSequence SET LastId=LastId+1 WHERE Singleton=1 RETURNING LastId";
            if (command.ExecuteScalar() is not long nextId)
                throw new InvalidDataException("Could not allocate a device ID. Check database storage.");
            command.Parameters.AddWithValue("$id", nextId);
            command.Parameters.AddWithValue("$protocol", protocol);
        }
        command.CommandText = previous == null ? """
            INSERT INTO Devices (Id, DisplayName, Protocol, Endpoint, Username, ProtectedPassword)
            VALUES ($id, $name, $protocol, $endpoint, $username, $password) RETURNING Id
            """ : """
            UPDATE Devices SET DisplayName=$name, Endpoint=$endpoint,
                Username=$username, ProtectedPassword=$password, Revision=Revision+1,
                DefaultStreamToken=CASE WHEN Endpoint=$endpoint THEN DefaultStreamToken END
            WHERE Id=$id AND Revision=$revision RETURNING Id
            """;
        if (previous != null)
        {
            command.Parameters.AddWithValue("$id", previous.Id);
            command.Parameters.AddWithValue("$revision", previous.Revision);
        }
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$endpoint", endpoint.AbsoluteUri);
        command.Parameters.AddWithValue("$username", username);
        command.Parameters.AddWithValue("$password", protectedPassword);
        if (command.ExecuteScalar() is not long id)
            throw new InvalidDataException("This device changed in another session. Reload before editing.");
        transaction?.Commit();
        return id;
    }

    internal void Delete(Device device)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM Devices WHERE Id=$id AND Revision=$revision AND DefaultStreamToken IS $previous
            """;
        command.Parameters.AddWithValue("$id", device.Id);
        command.Parameters.AddWithValue("$revision", device.Revision);
        command.Parameters.AddWithValue("$previous", (object?)device.DefaultStreamToken ?? DBNull.Value);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidDataException("This device changed or was already deleted. Reload before trying again.");
        DevicesChanged?.Invoke();
    }

    internal void SaveDefaultStream(Device device, string? token)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE Devices SET DefaultStreamToken=$token
            WHERE Id=$id AND Protocol='ONVIF' AND Revision=$revision AND DefaultStreamToken IS $previous
            """;
        command.Parameters.AddWithValue("$id", device.Id);
        command.Parameters.AddWithValue("$revision", device.Revision);
        command.Parameters.AddWithValue("$token", (object?)token ?? DBNull.Value);
        command.Parameters.AddWithValue("$previous", (object?)device.DefaultStreamToken ?? DBNull.Value);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidDataException("Could not save the default stream. Reload the ONVIF device and try again.");
        DevicesChanged?.Invoke();
    }

    private static bool IsLocalNetwork(IPAddress address) =>
        address.IsIPv6UniqueLocal || address.GetAddressBytes() is
            [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _];

    internal void Append(long id, DeviceLog entry)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO DeviceLogs (DeviceId, Kind, Received, Label, Details)
            VALUES ($id, $kind, $time, $label, $details);
            INSERT INTO DeviceEventTopics (DeviceId, Topic)
            SELECT $id, $topic WHERE $kind = 'Event' AND $topic IS NOT NULL
            ON CONFLICT (DeviceId, Topic) DO NOTHING;
            DELETE FROM DeviceLogs WHERE DeviceId=$id AND Kind=$kind AND Id < (
                SELECT Id FROM DeviceLogs WHERE DeviceId=$id AND Kind=$kind ORDER BY Id DESC LIMIT 1 OFFSET $offset
            );
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$kind", entry.Kind);
        command.Parameters.AddWithValue("$time", entry.Received.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$label", entry.Label);
        command.Parameters.AddWithValue("$details", entry.Details);
        command.Parameters.AddWithValue("$topic", (object?)entry.Topic ?? DBNull.Value);
        command.Parameters.AddWithValue("$offset", entry.Kind switch { "Connection" => 39, "Motion" => 7, _ => 99 });
        command.ExecuteNonQuery();
        transaction.Commit();
        LogsChanged?.Invoke(id);
    }

    internal List<DeviceLog> Logs(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Kind, Received, Label, Details FROM DeviceLogs WHERE DeviceId=$id ORDER BY Id DESC";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        List<DeviceLog> entries = [];
        while (reader.Read())
            entries.Add(new(reader.GetString(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)).ToLocalTime(),
                reader.GetString(2), reader.GetString(3)));
        return entries;
    }

    internal void Clear(long id, string kind)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM DeviceLogs WHERE DeviceId=$id AND Kind=$kind";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$kind", kind);
        command.ExecuteNonQuery();
        LogsChanged?.Invoke(id);
    }
}
