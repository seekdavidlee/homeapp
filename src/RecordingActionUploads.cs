using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed class RecordingActionUploads(DeviceStore store, IConfiguration configuration,
    ILogger<RecordingActionUploads> logger, ILogger<BlobRecordingUploader> uploadLogger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                await Parallel.ForEachAsync(store.RecordingActions().Where(action => action.Sound == null),
                    new ParallelOptions { CancellationToken = stoppingToken, MaxDegreeOfParallelism = 4 }, UploadAsync);
            }
            catch (SqliteException ex)
            {
                logger.LogError(ex, "Could not load recording actions for upload. Will retry.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async ValueTask UploadAsync(RecordingAction action, CancellationToken token)
    {
        var folder = MotionRecorder.RecordingFolder(RecordingAction.VideosRoot(configuration.DataRoot, action.Id));
        if (!Directory.Exists(folder)) return;
        try
        {
            var sas = store.ActionSas(action);
            var client = new AzureBlobRecordingClient(sas);
            using var uploader = new BlobRecordingUploader(folder, uploadLogger, client, BlobDestination.Prefix(action.Prefix),
                async (file, blob, cancellation) =>
                {
                    var thumbnail = store.NeedsRecordingThumbnail(action.Id, file.Name)
                        ? await RecordingThumbnail.CreateAsync(file, logger, cancellation) : null;
                    store.CompleteRecordingUpload(action.Id, file.Name, BlobDestination.ContainerIdentity(sas), blob, thumbnail);
                });
            await uploader.UploadPendingAsync(token);
        }
        catch (SqliteException ex)
        {
            logger.LogError(ex, "Could not save upload history for recording action {ActionId}. Will retry.", action.Id);
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException)
        {
            logger.LogError("Cannot load the destination for recording action {ActionId} ({Reason}). Check its SAS and prefix.",
                action.Id, ex.GetType().Name);
        }
    }
}
