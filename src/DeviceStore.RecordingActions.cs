using Microsoft.AspNetCore.DataProtection;

namespace HomeApp;

internal sealed record RecordingAction(Guid Id, string Name, string ProtectedSas, string Prefix)
{
    internal static string VideosRoot(string dataRoot, Guid id) =>
        Path.Combine(dataRoot, "action-recordings", id.ToString("N"));
}

internal sealed record RecordingActionBinding(Guid ActionId, string? Topic, int QuietSeconds = RecordingActionBinding.DefaultQuietSeconds)
{
    internal const int DefaultQuietSeconds = 30;
    internal const int MaxQuietSeconds = 3600;
}

internal sealed partial class DeviceStore
{
    private readonly IDataProtector actionCredentials = protector.CreateProtector("RecordingActionSas.v1");

    internal List<RecordingAction> RecordingActions()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Name, ProtectedSas, Prefix FROM RecordingActions ORDER BY Name COLLATE NOCASE, Id
            """;
        using var reader = command.ExecuteReader();
        List<RecordingAction> actions = [];
        while (reader.Read())
            actions.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        return actions;
    }

    internal List<RecordingActionBinding> RecordingActionBindings(long deviceId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ActionId, Topic, QuietSeconds FROM DeviceRecordingActions WHERE DeviceId=$device ORDER BY ActionId
            """;
        command.Parameters.AddWithValue("$device", deviceId);
        using var reader = command.ExecuteReader();
        List<RecordingActionBinding> bindings = [];
        while (reader.Read())
            bindings.Add(new(Guid.Parse(reader.GetString(0)), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2)));
        return bindings;
    }

    internal List<string> ObservedEventTopics(long deviceId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Topic FROM DeviceEventTopics WHERE DeviceId=$device ORDER BY Topic";
        command.Parameters.AddWithValue("$device", deviceId);
        using var reader = command.ExecuteReader();
        List<string> topics = [];
        while (reader.Read()) topics.Add(reader.GetString(0));
        return topics;
    }

    internal Uri ActionSas(RecordingAction action) =>
        BlobDestination.ContainerSas(actionCredentials.Unprotect(action.ProtectedSas), requireContainerScope: true);

    internal void SaveRecordingAction(Guid? previous, string name, string sas, string prefix)
    {
        name = name.Trim();
        if (name.Length is 0 or > 100) throw new InvalidDataException("Enter an action name of up to 100 characters.");
        var folder = BlobDestination.Prefix(prefix);
        var secret = string.IsNullOrWhiteSpace(sas) ? null :
            actionCredentials.Protect(BlobDestination.ContainerSas(sas, requireContainerScope: true).AbsoluteUri);
        if (previous == null && secret == null) throw new InvalidDataException("Enter a container SAS URL.");

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = previous == null ? """
            INSERT INTO RecordingActions (Id, Name, ProtectedSas, Prefix)
                VALUES ($id, $name, $sas, $prefix)
            """ : """
            UPDATE RecordingActions SET Name=$name, ProtectedSas=COALESCE($sas, ProtectedSas),
                Prefix=$prefix WHERE Id=$id
            """;
        command.Parameters.AddWithValue("$id", (previous ?? Guid.NewGuid()).ToString("N"));
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$sas", (object?)secret ?? DBNull.Value);
        command.Parameters.AddWithValue("$prefix", folder);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidDataException("This action no longer exists. Reload before editing.");
        DevicesChanged?.Invoke();
    }

    internal void AssignRecordingActions(long deviceId, IReadOnlyCollection<RecordingActionBinding> bindings)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$device", deviceId);
        command.CommandText = "SELECT Protocol FROM Devices WHERE Id=$device";
        if (command.ExecuteScalar() is not "ONVIF")
            throw new InvalidDataException("Recording actions can only be assigned to a saved ONVIF device.");
        var actionParameter = command.Parameters.AddWithValue("$action", "");
        var topicParameter = command.Parameters.AddWithValue("$topic", DBNull.Value);
        command.CommandText = """
            SELECT EXISTS (
                SELECT 1 FROM DeviceEventTopics WHERE DeviceId=$device AND Topic=$topic
                UNION ALL
                SELECT 1 FROM DeviceRecordingActions WHERE DeviceId=$device AND ActionId=$action AND Topic IS $topic
            )
            """;
        foreach (var (id, topic, quietSeconds) in bindings)
        {
            if (quietSeconds is < 1 or > RecordingActionBinding.MaxQuietSeconds)
                throw new InvalidDataException($"Enter a quiet time from 1 to {RecordingActionBinding.MaxQuietSeconds} seconds.");
            actionParameter.Value = id.ToString("N");
            topicParameter.Value = (object?)topic ?? DBNull.Value;
            if (command.ExecuteScalar() is not 1L)
                throw new InvalidDataException("Choose an ONVIF event this device has reported.");
        }
        command.CommandText = "DELETE FROM DeviceRecordingActions WHERE DeviceId=$device";
        command.ExecuteNonQuery();
        var quietParameter = command.Parameters.AddWithValue("$quiet", 0);
        command.CommandText = """
            INSERT INTO DeviceRecordingActions (DeviceId, ActionId, Topic, QuietSeconds)
                SELECT $device, Id, $topic, $quiet FROM RecordingActions WHERE Id=$action
            """;
        foreach (var (id, topic, quietSeconds) in bindings)
        {
            actionParameter.Value = id.ToString("N");
            topicParameter.Value = (object?)topic ?? DBNull.Value;
            quietParameter.Value = quietSeconds;
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidDataException("A selected action no longer exists. Reload the device and try again.");
        }
        transaction.Commit();
        DevicesChanged?.Invoke();
    }
}
