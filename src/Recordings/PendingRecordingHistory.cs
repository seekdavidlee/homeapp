using System.Text.Json;

namespace HomeApp;

internal sealed record PendingRecordingHistory(string Session, Guid Action, string Camera, string Topic,
    DateTimeOffset Triggered, int Part = 0, string? FileName = null, bool Unavailable = false)
{
    private const string Suffix = ".history.json";

    private void Save(DeviceStore store)
    {
        store.StartRecording(Session, Action, Camera, Topic, Triggered);
        if (FileName != null) store.AddRecordingPart(Session, Part, FileName, Unavailable);
    }

    internal void Stage(string folder, string? mediaName = null)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, (mediaName ?? FileName ?? Session) + (Unavailable ? ".unavailable" : "") + Suffix);
        File.WriteAllText(path + ".partial", JsonSerializer.Serialize(this));
        File.Move(path + ".partial", path, overwrite: true);
    }

    internal static void Retry(string folder, DeviceStore store, Guid action, CancellationToken token)
    {
        foreach (var path in Directory.EnumerateFiles(folder, $"{MotionRecorder.TrackedPrefix}*{Suffix}"))
        {
            token.ThrowIfCancellationRequested();
            var name = path[..^Suffix.Length];
            if (name.EndsWith(".h264", StringComparison.Ordinal)) continue;
            var video = name.EndsWith(".mp4", StringComparison.Ordinal);
            if (video && !File.Exists(name)) continue;
            var entry = Read(path, action);
            entry.Save(store);
            // A restore can roll back this write while the video is still queued.
            if (!video) File.Delete(path);
        }
    }

    internal static void ReplayMedia(FileInfo media, DeviceStore store, Guid action)
    {
        var path = media.FullName + Suffix;
        var contents = ReadIfPresent(path);
        if (contents != null) Parse(contents, path, action).Save(store);
    }

    internal static void DeleteUploadedMedia(FileInfo media)
    {
        media.Delete();
        File.Delete(media.FullName + Suffix);
    }

    private static string? ReadIfPresent(string path)
    {
        // Legacy queued files may have no sidecar.
        try { return File.ReadAllText(path); }
        catch (FileNotFoundException) { return null; }
    }

    private static PendingRecordingHistory Read(string path, Guid action) =>
        Parse(File.ReadAllText(path), path, action);

    private static PendingRecordingHistory Parse(string contents, string path, Guid action)
    {
        var entry = JsonSerializer.Deserialize<PendingRecordingHistory>(contents);
        if (entry == null || entry.Action != action)
            throw new InvalidDataException($"Invalid pending recording history: {Path.GetFileName(path)}.");
        return entry;
    }
}
