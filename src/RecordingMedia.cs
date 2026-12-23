using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed class RecordingMedia(DeviceStore store, ILogger<RecordingMedia> logger)
{
    internal string? PlaybackProblem(RecordingPart part) => part.Unavailable
        ? "This part could not be saved."
        : Resolve(part.ActionId, part.Container, part.BlobName).Problem;

    private (Uri? Sas, string? Problem) Resolve(Guid actionId, string? container, string? blob)
    {
        var action = store.RecordingActions().Find(action => action.Id == actionId && action.Kind == RecordingActionKind.SaveToBlob);
        if (action == null) return (null, "The Save to Blob action no longer exists.");
        if (blob == null) return (null, "Pending upload.");
        try
        {
            var sas = store.ActionSas(action);
            if (BlobDestination.ContainerIdentity(sas) != container)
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

    internal async Task StreamAsync(HttpContext context, string session, int? part = null)
    {
        var response = context.Response;
        response.Headers.CacheControl = "private, no-store";
        RangeHeaderValue? range = null;
        if (part != null && context.Request.Headers.TryGetValue("Range", out var value) &&
            (!RangeHeaderValue.TryParse(value, out range) || range.Unit != "bytes" || range.Ranges.Count != 1))
        {
            response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
            return;
        }

        var cancellation = context.RequestAborted;
        try
        {
            string? blob = null;
            Uri? sas = null;
            var contentType = part == null ? "image/jpeg" : "video/mp4";
            if (part == null)
            {
                if (store.RecordingThumbnail(session) is { } thumbnail)
                {
                    blob = thumbnail.BlobName;
                    (sas, _) = Resolve(thumbnail.Action, thumbnail.Container, blob);
                }
            }
            else if (store.RecordingParts(session, part).SingleOrDefault() is { Unavailable: false } recording)
            {
                blob = recording.BlobName;
                if (blob != null)
                    (sas, _) = Resolve(recording.ActionId, recording.Container, blob);
            }
            if (blob == null || sas == null)
            {
                response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            using var source = await new AzureBlobRecordingClient(sas).ReadAsync(blob, range, cancellation);
            if (source.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent or HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                response.StatusCode = (int)source.StatusCode;
                if (part != null) response.Headers.AcceptRanges = "bytes";
                if (source.Content.Headers.ContentRange is { } contentRange)
                    response.Headers.ContentRange = contentRange.ToString();
                if (source.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) return;
                response.ContentType = contentType;
                response.ContentLength = source.Content.Headers.ContentLength;
                await source.Content.CopyToAsync(response.Body, cancellation);
            }
            else
            {
                logger.LogWarning("Azure playback for {Session} ({Media}) returned HTTP {Status}",
                    session, part is int number ? $"part {number}" : "thumbnail", (int)source.StatusCode);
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
            logger.LogWarning("Cannot stream {Session} ({Media}): {Reason}", session,
                part is int number ? $"part {number}" : "thumbnail", ex.GetType().Name);
            if (response.HasStarted) context.Abort();
            else
            {
                response.ContentLength = null;
                response.StatusCode = StatusCodes.Status502BadGateway;
            }
        }
    }
}
