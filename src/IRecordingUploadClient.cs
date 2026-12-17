namespace HomeApp;

internal interface IRecordingUploadClient
{
    // Complete only after storage accepts the clip; report retryable failures without exposing credentials.
    Task UploadAsync(string name, Stream content, CancellationToken cancellation);
}

internal sealed class RecordingUploadException(string message) : Exception(message);
