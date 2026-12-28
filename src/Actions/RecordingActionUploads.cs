using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed class RecordingActionUploads(DeviceStore store, IConfiguration configuration,
    ILogger<RecordingActionUploads> logger, ILogger<BlobRecordingUploader> uploadLogger) : BackgroundService
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);
    private readonly Channel<bool> thumbnailReady = Channel.CreateBounded<bool>(1);

    internal void ThumbnailReady() => thumbnailReady.Writer.TryWrite(true);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(UploadVideosAsync(stoppingToken), UploadThumbnailsAsync(stoppingToken));

    private async Task UploadVideosAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(RetryInterval);
        do
        {
            await UploadActionsAsync(false, stoppingToken);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task UploadThumbnailsAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await UploadActionsAsync(true, stoppingToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(RetryInterval);
            try { await thumbnailReady.Reader.ReadAsync(timeout.Token); }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
        }
    }

    internal async Task UploadActionsAsync(bool thumbnails, CancellationToken stoppingToken)
    {
        try
        {
            await Parallel.ForEachAsync(store.RecordingActions().Where(action => action.Kind == RecordingActionKind.SaveToBlob),
                new ParallelOptions { CancellationToken = stoppingToken, MaxDegreeOfParallelism = 4 },
                (action, token) => UploadAsync(action, thumbnails, token));
        }
        catch (SqliteException ex)
        {
            logger.LogError(ex, "Could not load recording actions for upload. Will retry.");
        }
    }

    private async ValueTask UploadAsync(RecordingAction action, bool thumbnails, CancellationToken token)
    {
        var folder = MotionRecorder.RecordingFolder(RecordingAction.VideosRoot(configuration.DataRoot, action.Id));
        if (!Directory.Exists(folder)) return;
        try
        {
            if (!thumbnails) PendingRecordingHistory.Retry(folder, store, action.Id, token);
            var sas = store.ActionSas(action);
            var client = new AzureBlobRecordingClient(sas);
            var prefix = BlobDestination.Prefix(action.Prefix);
            var container = BlobDestination.ContainerIdentity(sas);
            if (thumbnails)
            {
                foreach (var frame in MotionRecorder.EnumerateRecordings(folder, includePartial: false, thumbnails: true))
                {
                    token.ThrowIfCancellationRequested();
                    var thumbnail = await RecordingThumbnail.CreateAsync(frame, logger, token);
                    if (thumbnail == null) continue;

                    var session = Path.GetFileNameWithoutExtension(frame.Name);
                    var blob = $"{prefix}{session}.jpg";
                    using var image = new MemoryStream(thumbnail, writable: false);
                    await client.UploadAsync(blob, image, "image/jpeg", token);
                    PendingRecordingHistory.ReplayMedia(frame, store, action.Id);
                    store.CompleteThumbnailUpload(action.Id, session, container, blob);
                    PendingRecordingHistory.DeleteUploadedMedia(frame);
                }
            }
            else
            {
                using var uploader = new BlobRecordingUploader(folder, uploadLogger, client, prefix,
                    (file, blob, _) =>
                    {
                        PendingRecordingHistory.ReplayMedia(file, store, action.Id);
                        store.CompleteRecordingUpload(action.Id, file.Name, container, blob);
                        return Task.CompletedTask;
                    });
                await uploader.UploadPendingAsync(token);
            }
        }
        catch (SqliteException ex)
        {
            logger.LogError(ex, "Could not save upload history for recording action {ActionId}. Will retry.", action.Id);
        }
        catch (CryptographicException ex)
        {
            logger.LogError("Cannot load the destination for recording action {ActionId} ({Reason}). Check its SAS and prefix.",
                action.Id, ex.GetType().Name);
        }
        catch (Exception ex) when (ex is RecordingUploadException or IOException or UnauthorizedAccessException
            or InvalidDataException or JsonException)
        {
            logger.LogWarning(ex, "Could not process pending recordings for action {ActionId}. Will retry.", action.Id);
        }
    }
}
