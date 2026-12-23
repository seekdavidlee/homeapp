namespace HomeApp;

internal sealed class BlobRecordingUploader(string folder, ILogger<BlobRecordingUploader> logger,
    IRecordingUploadClient? client, string prefix = "",
    Func<FileInfo, string, CancellationToken, Task>? onUploaded = null) : BackgroundService
{
    public bool Enabled => client != null;
    public string Status { get; private set; } = "Waiting for finalized recordings";
    public string? Error { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Enabled || folder.Length == 0) return;

        do
        {
            await UploadPendingAsync(stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        } while (!stoppingToken.IsCancellationRequested);
    }

    internal async Task UploadPendingAsync(CancellationToken cancellation)
    {
        if (client == null) return;

        var storageError = false;
        try
        {
            foreach (var file in MotionRecorder.EnumerateRecordings(folder, includePartial: false))
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    var blob = prefix + file.Name;
                    using (var content = file.OpenRead())
                        await client.UploadAsync(blob, content, cancellation);
                    if (onUploaded != null) await onUploaded(file, blob, cancellation);

                    Status = $"Last uploaded: {file.Name}";
                    if (onUploaded == null) file.Delete();
                    else PendingRecordingHistory.DeleteUploadedMedia(file);
                    logger.LogInformation("Uploaded motion recording {Name} to Azure Blob", file.Name);
                }
                catch (RecordingUploadException ex)
                {
                    Error = $"{ex.Message} Recordings remain on disk and will be retried.";
                    logger.LogWarning("Recording {Name} will be retried: {Reason}", file.Name, ex.Message);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    storageError = true;
                    logger.LogError(ex, "Could not read or remove local recording {Name}", file.Name);
                }
            }

            Error = storageError ? "Could not read or remove a local recording. Check storage and the HomeApp console." : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = "Could not scan local recordings for upload. Check storage and the HomeApp console.";
            logger.LogError(ex, "Could not scan local recordings for Azure Blob upload");
        }
    }
}
