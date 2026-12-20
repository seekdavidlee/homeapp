using System.Text;
using System.Net;
using System.Net.Http.Headers;
using HomeApp;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace HomeApp.Tests;

[TestClass]
public sealed class BlobRecordingUploaderTests
{
    private const string Clip = "HomeApp-20261217-064723-00112233445566778899aabbccddeeff-part001.mp4";
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("homeapp-recordings-");

    [TestCleanup]
    public void Cleanup() => folder.Delete(recursive: true);

    [TestMethod]
    public async Task FailedUploadPreservesClipAndNewWorkerRetriesFromDisk()
    {
        var path = WriteRecording(Clip);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-8));
        var offline = new FakeUploadClient((_, _, _) =>
            Task.FromException(new RecordingUploadException("Simulated outage.")));
        using (var uploader = CreateUploader(offline))
        {
            await uploader.UploadPendingAsync(CancellationToken.None);
            Assert.IsTrue(File.Exists(path));
            Assert.IsNotNull(uploader.Error);
        }

        var delivered = new List<string>();
        var online = new FakeUploadClient(async (name, content, cancellation) =>
        {
            Assert.IsTrue(File.Exists(path));
            using var reader = new StreamReader(content, Encoding.UTF8, leaveOpen: true);
            Assert.AreEqual("video data", await reader.ReadToEndAsync(cancellation));
            delivered.Add(name);
        });
        using var restarted = CreateUploader(online);
        await restarted.UploadPendingAsync(CancellationToken.None);

        CollectionAssert.AreEqual(new[] { Clip }, delivered);
        Assert.IsFalse(File.Exists(path));
        Assert.IsNull(restarted.Error);
    }

    [TestMethod]
    public async Task OnlyFinalizedRecordingFilesAreUploaded()
    {
        var completed = WriteRecording(Clip);
        var partial = WriteRecording(Clip + ".partial");
        var unrelated = WriteRecording("unrelated.mp4");
        var delivered = new List<string>();
        using var uploader = CreateUploader(new FakeUploadClient((name, _, _) =>
        {
            delivered.Add(name);
            return Task.CompletedTask;
        }));

        await uploader.UploadPendingAsync(CancellationToken.None);

        CollectionAssert.AreEqual(new[] { Clip }, delivered);
        Assert.IsFalse(File.Exists(completed));
        Assert.IsTrue(File.Exists(partial));
        Assert.IsTrue(File.Exists(unrelated));
    }

    [TestMethod]
    public async Task NoUploadClientLeavesLocalRecordingUntouched()
    {
        var path = WriteRecording(Clip);
        using var uploader = CreateUploader(null);

        await uploader.UploadPendingAsync(CancellationToken.None);

        Assert.IsTrue(File.Exists(path));
    }

    [TestMethod]
    public async Task PrefixedClipIsUploadedUnderSeparateEncodedBlobPathSegments()
    {
        var path = WriteRecording(Clip);
        using var transport = new HttpClient(new BlobTransport(Clip, "video/mp4"));
        var client = new AzureBlobRecordingClient(new Uri("https://example.blob.core.windows.net/clips?sr=c&sig=fake"), transport);
        using var uploader = new BlobRecordingUploader(folder.FullName, NullLogger<BlobRecordingUploader>.Instance,
            client, "north door/camera#1/");
        await uploader.UploadPendingAsync(default);
        Assert.IsFalse(File.Exists(path));
        Assert.IsNull(uploader.Error);
    }

    [TestMethod]
    public async Task StillIsStoredAsAJpegUnderTheRecordingPrefix()
    {
        const string image = "HomeApp-20261217-064723-00112233445566778899aabbccddeeff.jpg";
        using var transport = new HttpClient(new BlobTransport(image, "image/jpeg"));
        var client = new AzureBlobRecordingClient(new Uri("https://example.blob.core.windows.net/clips?sr=c&sig=fake"), transport);
        using var bytes = new MemoryStream([0xff, 0xd8, 0xff, 0xd9]);
        await client.UploadAsync($"north door/camera#1/{image}", bytes, "image/jpeg", default);
    }

    private sealed class BlobTransport(string name, string contentType) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.AreEqual(HttpMethod.Put, request.Method);
            Assert.AreEqual("/clips/north%20door/camera%231/" + name, request.RequestUri?.AbsolutePath);
            Assert.AreEqual("?sr=c&sig=fake", request.RequestUri?.Query);
            Assert.AreEqual(contentType, request.Content?.Headers.ContentType?.MediaType);
            Assert.AreEqual(contentType, request.Headers.GetValues("x-ms-blob-content-type").Single());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created));
        }
    }

    [TestMethod]
    public async Task PlaybackReadsExactBlobAndForwardsByteRange()
    {
        using var transport = new HttpClient(new PlaybackTransport());
        var client = new AzureBlobRecordingClient(new Uri("https://example.blob.core.windows.net/clips?sr=c&sp=rcw&sig=fake"), transport);
        using var response = await client.ReadAsync($"north door/camera#1/{Clip}", new RangeHeaderValue(256, 511), default);
        Assert.AreEqual(HttpStatusCode.PartialContent, response.StatusCode);
    }

    private sealed class PlaybackTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual("/clips/north%20door/camera%231/" + Clip, request.RequestUri?.AbsolutePath);
            Assert.AreEqual("?sr=c&sp=rcw&sig=fake", request.RequestUri?.Query);
            Assert.AreEqual("bytes=256-511", request.Headers.Range?.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent));
        }
    }

    private BlobRecordingUploader CreateUploader(IRecordingUploadClient? client) =>
        new(folder.FullName, NullLogger<BlobRecordingUploader>.Instance, client);

    private string WriteRecording(string name)
    {
        var path = Path.Combine(folder.FullName, name);
        File.WriteAllText(path, "video data");
        return path;
    }

    private sealed class FakeUploadClient(Func<string, Stream, CancellationToken, Task> upload) : IRecordingUploadClient
    {
        public Task UploadAsync(string name, Stream content, CancellationToken cancellation) =>
            upload(name, content, cancellation);
    }
}
