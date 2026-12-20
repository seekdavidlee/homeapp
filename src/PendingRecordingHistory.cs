using System.Text.Json;

namespace HomeApp;

internal sealed record PendingRecordingHistory(string Session, Guid Action, string Camera, string Topic,
    DateTimeOffset Triggered, int Part = 0, string? FileName = null, bool Unavailable = false)
{
    private const string Suffix = ".history.json";

    internal void Save(DeviceStore store)
    {
        store.StartRecording(Session, Action, Camera, Topic, Triggered);
        if (FileName != null) store.AddRecordingPart(Session, Part, FileName, Unavailable);
    }

    internal void Stage(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, (FileName ?? Session) + (Unavailable ? ".unavailable" : "") + Suffix);
        File.WriteAllText(path + ".partial", JsonSerializer.Serialize(this));
        File.Move(path + ".partial", path, overwrite: true);
    }

    internal static void Retry(string folder, DeviceStore store, Guid action, CancellationToken token)
    {
        foreach (var path in Directory.EnumerateFiles(folder, $"{MotionRecorder.TrackedPrefix}*{Suffix}"))
        {
            token.ThrowIfCancellationRequested();
            var entry = JsonSerializer.Deserialize<PendingRecordingHistory>(File.ReadAllText(path));
            if (entry == null || entry.Action != action)
                throw new InvalidDataException($"Invalid pending recording history: {Path.GetFileName(path)}.");
            entry.Save(store);
            File.Delete(path);
        }
    }
}
