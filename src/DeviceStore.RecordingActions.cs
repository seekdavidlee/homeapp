using Microsoft.AspNetCore.DataProtection;

namespace HomeApp;

internal sealed record BrowserSound(string Key, int Volume);

internal enum RecordingActionKind { SaveToBlob, PlaySound, ShowDashboardCamera }

internal sealed record RecordingAction(Guid Id, string Name, string ProtectedSas, string Prefix, BrowserSound? Sound = null,
    int? DashboardSeconds = null, bool DetectPerson = false)
{
    internal const int MinDashboardSeconds = 5;
    internal const int MaxDashboardSeconds = 60;
    internal const int DefaultDashboardSeconds = 10;
    internal RecordingActionKind Kind => DashboardSeconds != null ? RecordingActionKind.ShowDashboardCamera :
        Sound != null ? RecordingActionKind.PlaySound : RecordingActionKind.SaveToBlob;

    internal static string Label(RecordingActionKind kind) => kind switch
    {
        RecordingActionKind.SaveToBlob => "Save to Blob",
        RecordingActionKind.PlaySound => "Play Sound",
        RecordingActionKind.ShowDashboardCamera => "Show Camera on Dashboard",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static string VideosRoot(string dataRoot, Guid id) =>
        Path.Combine(dataRoot, "action-recordings", id.ToString("N"));
}

internal sealed record RecordingActionBinding(Guid ActionId, string? Topic, int QuietSeconds = RecordingActionBinding.DefaultQuietSeconds)
{
    internal const string VisionMotion = "Vision motion";
    internal const int DefaultQuietSeconds = 30;
    internal const int MaxQuietSeconds = 3600;
    internal const int DefaultDurationSeconds = 2;
    internal const int MaxDurationSeconds = 300;
    internal int DurationSeconds { get; init; } = DefaultDurationSeconds;
    internal BrowserSound? Sound { get; init; }
    internal int? DashboardSeconds { get; init; }
    internal bool DetectPerson { get; init; }
    internal bool RecordsVideo => Sound == null && DashboardSeconds == null;
}

internal sealed partial class DeviceStore
{
    private readonly IDataProtector actionCredentials = protector.CreateProtector("RecordingActionSas.v1");

    internal List<RecordingAction> RecordingActions()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Name, ProtectedSas, Prefix, Sound, Volume, DashboardSeconds, DetectPerson
            FROM RecordingActions ORDER BY Name COLLATE NOCASE, Id
            """;
        using var reader = command.ExecuteReader();
        List<RecordingAction> actions = [];
        while (reader.Read())
            actions.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : new BrowserSound(reader.GetString(4), reader.GetInt32(5)),
                reader.IsDBNull(6) ? null : reader.GetInt32(6), reader.GetBoolean(7)));
        return actions;
    }

    internal List<RecordingActionBinding> RecordingActionBindings(long deviceId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ActionId, Topic, QuietSeconds, Sound, Volume, DurationSeconds, DashboardSeconds,
                DetectPerson FROM DeviceRecordingActions
            JOIN RecordingActions ON Id=ActionId
            WHERE DeviceId=$device AND DetectPerson =
                (SELECT Protocol='RTSP' FROM Devices WHERE Id=$device)
            ORDER BY ActionId
            """;
        command.Parameters.AddWithValue("$device", deviceId);
        using var reader = command.ExecuteReader();
        List<RecordingActionBinding> bindings = [];
        while (reader.Read())
            bindings.Add(new(Guid.Parse(reader.GetString(0)), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2))
            {
                Sound = reader.IsDBNull(3) ? null : new BrowserSound(reader.GetString(3), reader.GetInt32(4)),
                DurationSeconds = reader.GetInt32(5),
                DashboardSeconds = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                DetectPerson = reader.GetBoolean(7)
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

    internal void SaveRecordingAction(Guid? previous, string name, string sas, string prefix, BrowserSound? sound = null,
        int? dashboardSeconds = null, bool detectPerson = false)
    {
        name = name.Trim();
        if (name.Length is 0 or > 100) throw new InvalidDataException("Enter an action name of up to 100 characters.");
        if (sound != null && (sound.Key is not ("classic" or "doorbell") || sound.Volume is < 1 or > 100))
            throw new InvalidDataException("Choose a listed sound and a volume from 1 to 100.");
        if (dashboardSeconds is < RecordingAction.MinDashboardSeconds or > RecordingAction.MaxDashboardSeconds)
            throw new InvalidDataException($"Enter a dashboard duration from {RecordingAction.MinDashboardSeconds} to {RecordingAction.MaxDashboardSeconds} seconds.");
        if (sound != null && dashboardSeconds != null) throw new InvalidDataException("Choose only one action type.");
        var recordsVideo = sound == null && dashboardSeconds == null;
        var folder = recordsVideo ? BlobDestination.Prefix(prefix) : "";
        var secret = !recordsVideo ? "" : string.IsNullOrWhiteSpace(sas) ? null :
            actionCredentials.Protect(BlobDestination.ContainerSas(sas, requireContainerScope: true).AbsoluteUri);
        if (previous == null && secret == null) throw new InvalidDataException("Enter a container SAS URL.");

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = previous == null ? """
            INSERT INTO RecordingActions (Id, Name, ProtectedSas, Prefix, Sound, Volume, DashboardSeconds, DetectPerson)
                VALUES ($id, $name, $sas, $prefix, $sound, $volume, $dashboard, $condition)
            """ : """
            UPDATE RecordingActions SET Name=$name, ProtectedSas=COALESCE($sas, ProtectedSas),
                Prefix=$prefix, Sound=$sound, Volume=$volume, DashboardSeconds=$dashboard, DetectPerson=$condition
                WHERE Id=$id AND (Sound IS NULL)=($sound IS NULL) AND (DashboardSeconds IS NULL)=($dashboard IS NULL)
                    AND (DetectPerson=$condition
                        OR NOT EXISTS (SELECT 1 FROM DeviceRecordingActions WHERE ActionId=$id))
            """;
        command.Parameters.AddWithValue("$id", (previous ?? Guid.NewGuid()).ToString("N"));
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$sas", (object?)secret ?? DBNull.Value);
        command.Parameters.AddWithValue("$prefix", folder);
        command.Parameters.AddWithValue("$sound", (object?)sound?.Key ?? DBNull.Value);
        command.Parameters.AddWithValue("$volume", sound?.Volume ?? 80);
        command.Parameters.AddWithValue("$dashboard", (object?)dashboardSeconds ?? DBNull.Value);
        command.Parameters.AddWithValue("$condition", detectPerson);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidDataException("Reload if the action changed. Remove device assignments before switching between ONVIF and RTSP Vision.");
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
        var protocol = command.ExecuteScalar() as string;
        if (protocol is not ("ONVIF" or "RTSP"))
            throw new InvalidDataException("Choose a saved camera.");
        var rtsp = protocol == "RTSP";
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
            if (rtsp && binding.Topic != RecordingActionBinding.VisionMotion)
                throw new InvalidDataException("Choose Vision motion for an RTSP camera.");
            if (!rtsp && command.ExecuteScalar() is not 1L)
                throw new InvalidDataException("Choose an ONVIF event this device has reported.");
        }
        command.Parameters.AddWithValue("$rtsp", rtsp);
        command.CommandText = """
            DELETE FROM DeviceRecordingActions WHERE DeviceId=$device AND ActionId IN
                (SELECT Id FROM RecordingActions WHERE DetectPerson=$rtsp)
            """;
        command.ExecuteNonQuery();
        var quietParameter = command.Parameters.AddWithValue("$quiet", 0);
        var durationParameter = command.Parameters.AddWithValue("$duration", 0);
        command.CommandText = """
            INSERT INTO DeviceRecordingActions (DeviceId, ActionId, Topic, QuietSeconds, DurationSeconds)
                SELECT $device, Id, $topic, $quiet, $duration FROM RecordingActions WHERE Id=$action
                    AND DetectPerson=$rtsp
            """;
        foreach (var binding in bindings)
        {
            actionParameter.Value = binding.ActionId.ToString("N");
            topicParameter.Value = (object?)binding.Topic ?? DBNull.Value;
            quietParameter.Value = binding.QuietSeconds;
            durationParameter.Value = binding.DurationSeconds;
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidDataException("Choose a person detection action for RTSP or a regular event action for ONVIF.");
        }
        transaction.Commit();
        DevicesChanged?.Invoke();
    }
}
