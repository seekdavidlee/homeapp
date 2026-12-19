using Microsoft.AspNetCore.DataProtection;

namespace HomeApp;

internal sealed record BrowserSound(string Key, int Volume);

internal sealed record RecordingAction(Guid Id, string Name, string ProtectedSas, string Prefix, BrowserSound? Sound = null)
{
    internal static string VideosRoot(string dataRoot, Guid id) =>
        Path.Combine(dataRoot, "action-recordings", id.ToString("N"));
}

internal sealed record RecordingActionBinding(Guid ActionId, string? Topic, int QuietSeconds = RecordingActionBinding.DefaultQuietSeconds)
{
    internal const int DefaultQuietSeconds = 30;
    internal const int MaxQuietSeconds = 3600;
    internal const int DefaultDurationSeconds = 2;
    internal const int MaxDurationSeconds = 300;
    internal int DurationSeconds { get; init; } = DefaultDurationSeconds;
    internal BrowserSound? Sound { get; init; }
}

internal sealed partial class DeviceStore
{
    private readonly IDataProtector actionCredentials = protector.CreateProtector("RecordingActionSas.v1");

    internal List<RecordingAction> RecordingActions()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Name, ProtectedSas, Prefix, Sound, Volume FROM RecordingActions ORDER BY Name COLLATE NOCASE, Id
            """;
        using var reader = command.ExecuteReader();
        List<RecordingAction> actions = [];
        while (reader.Read())
            actions.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : new BrowserSound(reader.GetString(4), reader.GetInt32(5))));
        return actions;
    }

    internal List<RecordingActionBinding> RecordingActionBindings(long deviceId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ActionId, Topic, QuietSeconds, Sound, Volume, DurationSeconds FROM DeviceRecordingActions
            JOIN RecordingActions ON Id=ActionId WHERE DeviceId=$device ORDER BY ActionId
            """;
        command.Parameters.AddWithValue("$device", deviceId);
        using var reader = command.ExecuteReader();
        List<RecordingActionBinding> bindings = [];
        while (reader.Read())
            bindings.Add(new(Guid.Parse(reader.GetString(0)), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2))
            {
                Sound = reader.IsDBNull(3) ? null : new BrowserSound(reader.GetString(3), reader.GetInt32(4)),
                DurationSeconds = reader.GetInt32(5)
            });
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

    internal void SaveRecordingAction(Guid? previous, string name, string sas, string prefix, BrowserSound? sound = null)
    {
        name = name.Trim();
        if (name.Length is 0 or > 100) throw new InvalidDataException("Enter an action name of up to 100 characters.");
        if (sound != null && (sound.Key is not ("classic" or "doorbell") || sound.Volume is < 1 or > 100))
            throw new InvalidDataException("Choose a listed sound and a volume from 1 to 100.");
        var folder = sound == null ? BlobDestination.Prefix(prefix) : "";
        var secret = sound != null ? "" : string.IsNullOrWhiteSpace(sas) ? null :
            actionCredentials.Protect(BlobDestination.ContainerSas(sas, requireContainerScope: true).AbsoluteUri);
        if (previous == null && secret == null) throw new InvalidDataException("Enter a container SAS URL.");

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = previous == null ? """
            INSERT INTO RecordingActions (Id, Name, ProtectedSas, Prefix, Sound, Volume)
                VALUES ($id, $name, $sas, $prefix, $sound, $volume)
            """ : """
            UPDATE RecordingActions SET Name=$name, ProtectedSas=COALESCE($sas, ProtectedSas),
                Prefix=$prefix, Sound=$sound, Volume=$volume WHERE Id=$id AND (Sound IS NULL)=($sound IS NULL)
            """;
        command.Parameters.AddWithValue("$id", (previous ?? Guid.NewGuid()).ToString("N"));
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$sas", (object?)secret ?? DBNull.Value);
        command.Parameters.AddWithValue("$prefix", folder);
        command.Parameters.AddWithValue("$sound", (object?)sound?.Key ?? DBNull.Value);
        command.Parameters.AddWithValue("$volume", sound?.Volume ?? 80);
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
            throw new InvalidDataException("Event actions can only be assigned to a saved ONVIF device.");
        var actionParameter = command.Parameters.AddWithValue("$action", "");
        var topicParameter = command.Parameters.AddWithValue("$topic", DBNull.Value);
        command.CommandText = """
            SELECT EXISTS (
                SELECT 1 FROM DeviceEventTopics WHERE DeviceId=$device AND Topic=$topic
                UNION ALL
                SELECT 1 FROM DeviceRecordingActions WHERE DeviceId=$device AND ActionId=$action AND Topic IS $topic
            )
            """;
        foreach (var binding in bindings)
        {
            if (binding.DurationSeconds is < 1 or > RecordingActionBinding.MaxDurationSeconds)
                throw new InvalidDataException($"Enter a playback duration from 1 to {RecordingActionBinding.MaxDurationSeconds} seconds.");
            if (binding.QuietSeconds is < 1 or > RecordingActionBinding.MaxQuietSeconds)
                throw new InvalidDataException($"Enter a quiet time from 1 to {RecordingActionBinding.MaxQuietSeconds} seconds.");
            actionParameter.Value = binding.ActionId.ToString("N");
            topicParameter.Value = (object?)binding.Topic ?? DBNull.Value;
            if (command.ExecuteScalar() is not 1L)
                throw new InvalidDataException("Choose an ONVIF event this device has reported.");
        }
        command.CommandText = "DELETE FROM DeviceRecordingActions WHERE DeviceId=$device";
        command.ExecuteNonQuery();
        var quietParameter = command.Parameters.AddWithValue("$quiet", 0);
        var durationParameter = command.Parameters.AddWithValue("$duration", 0);
        command.CommandText = """
            INSERT INTO DeviceRecordingActions (DeviceId, ActionId, Topic, QuietSeconds, DurationSeconds)
                SELECT $device, Id, $topic, $quiet, $duration FROM RecordingActions WHERE Id=$action
            """;
        foreach (var binding in bindings)
        {
            actionParameter.Value = binding.ActionId.ToString("N");
            topicParameter.Value = (object?)binding.Topic ?? DBNull.Value;
            quietParameter.Value = binding.QuietSeconds;
            durationParameter.Value = binding.DurationSeconds;
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidDataException("A selected action no longer exists. Reload the device and try again.");
        }
        transaction.Commit();
        DevicesChanged?.Invoke();
    }
}
