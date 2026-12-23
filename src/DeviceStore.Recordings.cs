namespace HomeApp;

internal sealed record RecordingSession(string Id, Guid ActionId, string Camera, string Topic,
    DateTimeOffset Triggered, bool HasThumbnail, int PartCount);

internal sealed record RecordingPart(Guid ActionId, int Number, bool Unavailable, string? Container, string? BlobName);

internal sealed partial class DeviceStore
{
    internal const int RecordingsPageSize = 6;

    internal void StartRecording(string id, Guid action, string camera, string topic, DateTimeOffset triggered)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO RecordingSessions (Id, ActionId, Camera, Topic, TriggerTicks)
            VALUES ($id, $action, $camera, $topic, $ticks)
            ON CONFLICT(Id) DO NOTHING
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$action", action.ToString("N"));
        command.Parameters.AddWithValue("$camera", camera);
        command.Parameters.AddWithValue("$topic", topic);
        command.Parameters.AddWithValue("$ticks", triggered.UtcTicks);
        command.ExecuteNonQuery();
    }

    internal void AddRecordingPart(string id, int number, string fileName, bool unavailable = false)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO RecordingParts (SessionId, Number, FileName, Unavailable)
            VALUES ($id, $number, $file, $unavailable)
            ON CONFLICT(SessionId, Number) DO UPDATE SET Unavailable=1 WHERE excluded.Unavailable=1
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$number", number);
        command.Parameters.AddWithValue("$file", fileName);
        command.Parameters.AddWithValue("$unavailable", unavailable);
        command.ExecuteNonQuery();
    }

    internal void CompleteThumbnailUpload(Guid action, string session, string container, string blobName)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE RecordingSessions SET ThumbnailContainer=$container, ThumbnailBlobName=$blob
            WHERE Id=$id AND ActionId=$action
            """;
        command.Parameters.AddWithValue("$id", session);
        command.Parameters.AddWithValue("$action", action.ToString("N"));
        command.Parameters.AddWithValue("$container", container);
        command.Parameters.AddWithValue("$blob", blobName);
        RequireTrackedUpload(session, command.ExecuteNonQuery());
    }

    internal void CompleteRecordingUpload(Guid action, string fileName, string container, string blobName)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE RecordingParts SET Container=$container, BlobName=$blob, Unavailable=0 WHERE FileName=$file
                AND SessionId IN (SELECT Id FROM RecordingSessions WHERE ActionId=$action);
            """;
        command.Parameters.AddWithValue("$container", container);
        command.Parameters.AddWithValue("$blob", blobName);
        command.Parameters.AddWithValue("$file", fileName);
        command.Parameters.AddWithValue("$action", action.ToString("N"));
        RequireTrackedUpload(fileName, command.ExecuteNonQuery());
    }

    private static void RequireTrackedUpload(string name, int rows)
    {
        // Older queued files can legitimately have no history.
        if (rows == 0 && name.StartsWith(MotionRecorder.TrackedPrefix, StringComparison.Ordinal))
            throw new InvalidDataException($"Recording history is not registered for {name}.");
    }

    internal List<RecordingSession> RecordingHistory(Guid? action, int page, string? session = null)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.Id, s.ActionId, s.Camera, s.Topic, s.TriggerTicks,
                s.ThumbnailBlobName IS NOT NULL,
                (SELECT COUNT(*) FROM RecordingParts p WHERE p.SessionId=s.Id)
            FROM RecordingSessions s WHERE ($action IS NULL OR s.ActionId=$action)
                AND ($id IS NULL OR s.Id=$id)
            ORDER BY s.TriggerTicks DESC, s.Id DESC LIMIT $limit OFFSET $offset
            """;
        command.Parameters.AddWithValue("$action", (object?)action?.ToString("N") ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", (object?)session ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", RecordingsPageSize + 1);
        command.Parameters.AddWithValue("$offset", (long)page * RecordingsPageSize);
        using var reader = command.ExecuteReader();
        List<RecordingSession> sessions = [];
        while (reader.Read())
            sessions.Add(new(reader.GetString(0), Guid.Parse(reader.GetString(1)), reader.GetString(2),
                reader.GetString(3), new DateTimeOffset(reader.GetInt64(4), TimeSpan.Zero), reader.GetBoolean(5),
                reader.GetInt32(6)));
        return sessions;
    }

    internal List<RecordingPart> RecordingParts(string session, int? part = null)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.ActionId, p.Number, p.Unavailable, p.Container, p.BlobName FROM RecordingParts p
            JOIN RecordingSessions s ON s.Id=p.SessionId
            WHERE s.Id=$id AND ($part IS NULL OR p.Number=$part) ORDER BY p.Number
            """;
        command.Parameters.AddWithValue("$id", session);
        command.Parameters.AddWithValue("$part", (object?)part ?? DBNull.Value);
        using var reader = command.ExecuteReader();
        List<RecordingPart> parts = [];
        while (reader.Read())
            parts.Add(new(Guid.Parse(reader.GetString(0)), reader.GetInt32(1), reader.GetBoolean(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4)));
        return parts;
    }

    internal (Guid Action, string Container, string BlobName)? RecordingThumbnail(string session)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ActionId, ThumbnailContainer, ThumbnailBlobName FROM RecordingSessions
            WHERE Id=$id AND ThumbnailContainer IS NOT NULL AND ThumbnailBlobName IS NOT NULL
            """;
        command.Parameters.AddWithValue("$id", session);
        using var reader = command.ExecuteReader();
        return reader.Read() ? (Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2)) : null;
    }
}
