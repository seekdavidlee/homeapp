using System.Text;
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
