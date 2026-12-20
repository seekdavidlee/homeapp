using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed class RecordingMedia(DeviceStore store, ILogger<RecordingMedia> logger)
{
    internal string? PlaybackProblem(RecordingPart part) => Resolve(part).Problem;

    private (Uri? Sas, string? Problem) Resolve(RecordingPart part)
    {
        if (part.Unavailable) return (null, "This part could not be saved.");
        var action = store.RecordingActions().Find(action => action.Id == part.ActionId && action.Sound == null);
        if (action == null) return (null, "The Save to Blob action no longer exists.");
        if (part.BlobName == null) return (null, "Pending upload.");
        try
        {
            var sas = store.ActionSas(action);
            if (BlobDestination.ContainerIdentity(sas) != part.Container)
                return (null, "This part was uploaded to a different container.");
            return BlobDestination.CanRead(sas)
                ? (sas, null)
                : (null, "Add Read permission to the action’s container SAS to play this part.");
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException)
        {
            logger.LogWarning("Cannot load playback credentials for action {ActionId} ({Reason})", action.Id, ex.GetType().Name);
            return (null, "Playback credentials are unavailable. Check the action’s container SAS.");
        }
    }

    internal async Task StreamAsync(HttpContext context, string session, int part)
    {
        var response = context.Response;
        response.Headers.CacheControl = "private, no-store";
        RangeHeaderValue? range = null;
        if (context.Request.Headers.TryGetValue("Range", out var value) &&
            (!RangeHeaderValue.TryParse(value, out range) || range.Unit != "bytes" || range.Ranges.Count != 1))
        {
            response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
            return;
        }

        var cancellation = context.RequestAborted;
        try
        {
            var recording = store.RecordingParts(session, part).SingleOrDefault();
            if (recording?.BlobName is not { } blob || Resolve(recording).Sas is not { } sas)
            {
                response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            using var source = await new AzureBlobRecordingClient(sas).ReadAsync(blob, range, cancellation);
            if (source.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent or HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                response.StatusCode = (int)source.StatusCode;
                response.Headers.AcceptRanges = "bytes";
                if (source.Content.Headers.ContentRange is { } contentRange)
                    response.Headers.ContentRange = contentRange.ToString();
                if (source.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) return;
                response.ContentType = "video/mp4";
                response.ContentLength = source.Content.Headers.ContentLength;
                await source.Content.CopyToAsync(response.Body, cancellation);
            }
            else
            {
                logger.LogWarning("Azure playback for {Session} part {Part} returned HTTP {Status}",
                    session, part, (int)source.StatusCode);
                response.StatusCode = source.StatusCode switch
                {
                    HttpStatusCode.NotFound => StatusCodes.Status404NotFound,
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => StatusCodes.Status403Forbidden,
                    _ => StatusCodes.Status502BadGateway
                };
            }
        }
        catch (Exception ex) when (ex is SqliteException or IOException or HttpRequestException ||
            (ex is OperationCanceledException && !cancellation.IsCancellationRequested))
        {
            logger.LogWarning("Cannot stream {Session} part {Part} ({Reason})", session, part, ex.GetType().Name);
            if (response.HasStarted) context.Abort();
            else
            {
                response.ContentLength = null;
                response.StatusCode = StatusCodes.Status502BadGateway;
            }
        }
    }
}
