using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace HomeApp;

internal sealed class AzureBlobRecordingClient(Uri containerSasUri, HttpClient? transport = null) : IRecordingUploadClient
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromMinutes(5) };

    private HttpRequestMessage Request(HttpMethod method, string name)
    {
        var destination = new UriBuilder(containerSasUri)
        {
            Path = $"{containerSasUri.AbsolutePath.TrimEnd('/')}/{string.Join('/', name.Split('/').Select(Uri.EscapeDataString))}"
        }.Uri;
        var request = new HttpRequestMessage(method, destination);
        request.Headers.Add("x-ms-date", DateTimeOffset.UtcNow.ToString("R", CultureInfo.InvariantCulture));
        request.Headers.Add("x-ms-version", "2023-11-03");
        return request;
    }

    internal async Task<HttpResponseMessage> ReadAsync(string name, RangeHeaderValue? range, CancellationToken cancellation)
    {
        using var request = Request(HttpMethod.Get, name);
        request.Headers.Range = range;
        return await (transport ?? Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
    }

    public Task UploadAsync(string name, Stream content, CancellationToken cancellation) =>
        UploadAsync(name, content, "video/mp4", cancellation);

    internal async Task UploadAsync(string name, Stream content, string contentType, CancellationToken cancellation)
    {
        using var request = Request(HttpMethod.Put, name);
        request.Content = new StreamContent(content);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        request.Headers.Add("x-ms-blob-content-type", contentType);
        request.Headers.Add("x-ms-blob-type", "BlockBlob");

        try
        {
            using var response = await (transport ?? Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
            if (response.StatusCode != HttpStatusCode.Created)
                throw new RecordingUploadException($"Azure Blob returned HTTP {(int)response.StatusCode}.");
        }
        catch (HttpRequestException ex) when (!cancellation.IsCancellationRequested)
        {
            throw new RecordingUploadException($"Could not upload to Azure Blob ({ex.HttpRequestError}).");
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new RecordingUploadException("Azure Blob upload timed out.");
        }
    }

}
