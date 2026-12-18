using System.Net;
using System.Security.Cryptography;
using System.Xml.Linq;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

/// <summary>Exercises the published schema and the saved device lifecycle against real SQLite files.</summary>
[TestClass]
public sealed class DeviceStoreTests
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("HomeAppTests-");

    private DeviceStore Open(string protectionPurpose = "TestDevices")
    {
        var protector = DataProtectionProvider.Create(root).CreateProtector(protectionPurpose);
        var store = new DeviceStore(Path.Combine(root.FullName, "devices.db"), protector);
        store.Initialize();
        return store;
    }

    /// <summary>Removes the isolated test database and keys.</summary>
    [TestCleanup]
    public void Cleanup() => root.Delete(recursive: true);

    /// <summary>Checks local wall-clock boundaries including a non-whole-hour UTC offset.</summary>
    [TestMethod]
    public void GivenLocalSchedule_WhenMinuteChanges_OnlyRunsAtConfiguredTime()
    {
        var start = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.FromMinutes(330));
        var hourly = new BackupSettings("protected", null);
        var daily = hourly with { DailyAt = new TimeOnly(0, 15) };
        Assert.IsTrue(hourly.Due(start));
        Assert.IsFalse(hourly.Due(start.AddMinutes(15)));
        Assert.IsTrue(daily.Due(start.AddMinutes(15)));
        Assert.IsFalse(daily.Due(start.AddMinutes(75)));
    }

    /// <summary>Exercises protected upload, list and live recovery through the Azure SDK.</summary>
    [TestMethod]
    public async Task GivenDatabaseBackup_WhenRestored_ReplacesLiveDataAndRejectsTampering()
    {
        var store = Open();
        var id = store.Save(null, "Door", "ONVIF", "192.168.1.20", "admin", "code");
        store.Append(id, new("Motion", DateTimeOffset.Now, "Motion detected"));
        using var handler = new BlobHandler();
        using var transport = new HttpClientTransport(handler);
        DatabaseBackups CreateService() => new(store, root.FullName,
            DataProtectionProvider.Create(root).CreateProtector("TestBackups"), NullLogger<DatabaseBackups>.Instance,
            new BlobClientOptions { Transport = transport });
        using (var setup = CreateService())
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                setup.SaveAsync("http://example.blob.core.windows.net/backups?sig=fake", null));
            await setup.SaveAsync("https://example.blob.core.windows.net/backups?sig=fake", null);
            await setup.SaveAsync("", new TimeOnly(0, 15));
        }
        Assert.IsFalse(File.ReadAllText(Path.Combine(root.FullName, "database-backup.json")).Contains("sig=fake"));
        using var backups = CreateService();
        await backups.StartAsync(default);
        Assert.AreEqual(new TimeOnly(0, 15), backups.Settings?.DailyAt);
        await backups.StopAsync(default);
        await backups.BackupAsync(new DateTimeOffset(2026, 3, 1, 0, 15, 0, TimeSpan.FromHours(5)), default);
        var item = (await backups.ListAsync(default)).Single();
        StringAssert.StartsWith(item.Name, "2026/03/01/devices-001500-");
        store.Clear(id, "Motion");
        store.Save(null, "Side", "RTSP", "rtsp://192.168.1.21/live", "", "");
        var refreshes = 0;
        store.DevicesChanged += () => refreshes++;
        await backups.RestoreAsync(item, default);
        Assert.AreEqual(1, refreshes);
        Assert.AreEqual("code", store.Password(store.List().Single()));
        Assert.AreEqual("Motion detected", store.Logs(id).Single().Label);
        store.Clear(id, "Motion");
        handler.Content[^1] ^= 1;
        await Assert.ThrowsAsync<CryptographicException>(() => backups.RestoreAsync(item, default));
        Assert.AreEqual(0, store.Logs(id).Count);
        Assert.AreEqual(1, refreshes);
    }

    /// <summary>Verifies the retention cutoff and conditional deletion through the Azure SDK.</summary>
    [TestMethod]
    public async Task GivenDefaultRetention_WhenBackupExpires_DeletesOnlyTheMatchingBlob()
    {
        using var handler = new BlobHandler();
        using var transport = new HttpClientTransport(handler);
        using var backups = new DatabaseBackups(Open(), root.FullName,
            DataProtectionProvider.Create(root).CreateProtector("TestBackups"), NullLogger<DatabaseBackups>.Instance,
            new BlobClientOptions { Transport = transport });
        await backups.SaveAsync("https://example.blob.core.windows.net/backups?sig=fake", null);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => backups.SaveAsync("", null, 91));
        var uploaded = new DateTimeOffset(2026, 3, 1, 0, 15, 0, TimeSpan.Zero);
        await backups.BackupAsync(uploaded, default);

        await backups.PruneAsync(uploaded.AddDays(60), default);
        Assert.AreEqual(0, handler.Deletes);
        await backups.PruneAsync(uploaded.AddDays(60).AddSeconds(1), default);
        Assert.AreEqual(1, handler.Deletes);
    }

    private sealed class BlobHandler : HttpMessageHandler
    {
        private string name = "";
        internal byte[] Content { get; private set; } = [];
        internal int Deletes { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            StringAssert.Contains(uri.Query, "sig=fake");
            if (request.Method == HttpMethod.Put)
            {
                name = uri.AbsolutePath["/backups/".Length..];
                Content = await request.Content!.ReadAsByteArrayAsync(token);
                return new(HttpStatusCode.Created);
            }
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
            if (query.ContainsKey("delimiter"))
            {
                var prefix = query["prefix"].ToString();
                var end = name.IndexOf('/', prefix.Length);
                var entry = end < 0 ? "" : $"<BlobPrefix><Name>{name[..(end + 1)]}</Name></BlobPrefix>";
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent($"<EnumerationResults><Blobs>{entry}</Blobs><NextMarker/></EnumerationResults>")
                };
            }
            if (query.TryGetValue("comp", out var operation) && operation == "list")
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent($"""
                        <EnumerationResults><Blobs><Blob><Name>{name}</Name><Properties>
                        <Last-Modified>Sun, 01 Mar 2026 00:15:00 GMT</Last-Modified>
                        <Etag>"abc"</Etag><Content-Length>{Content.Length}</Content-Length>
                        <BlobType>BlockBlob</BlobType></Properties></Blob></Blobs><NextMarker/></EnumerationResults>
                        """)
                };
            Assert.AreEqual("/backups/" + name, uri.AbsolutePath);
            Assert.AreEqual("\"abc\"", request.Headers.IfMatch.Single().Tag);
            if (request.Method == HttpMethod.Delete)
            {
                Deletes++;
                return new(HttpStatusCode.Accepted);
            }
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Content), Headers = { ETag = new("\"abc\"") } };
        }
    }

    /// <summary>Verifies edits, credential retention and stale edit rejection.</summary>
    [TestMethod]
    public void GivenSavedCamera_WhenReopenedAndRenamed_PreservesIdentityAndCredentials()
    {
        var store = Open();
        var id = store.Save(null, "Door", "ONVIF", "192.168.1.20", "admin", "test-code");
        var device = store.List().Single();
        Assert.AreEqual("http://192.168.1.20/onvif/device_service", device.Endpoint.AbsoluteUri);
        Assert.AreNotEqual("test-code", device.ProtectedPassword);
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.Save(device, "Door", "ONVIF", "192.168.1.21", "admin", ""));
        store.Save(device, "Porch", "ONVIF", device.Endpoint.AbsoluteUri, "admin", "");
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.Save(device, "Stale", "ONVIF", device.Endpoint.AbsoluteUri, "admin", ""));
        var reopened = Open();
        var edited = reopened.List().Single();
        Assert.AreEqual(id, edited.Id);
        Assert.AreEqual("Porch", edited.Name);
        Assert.AreEqual("test-code", reopened.Password(edited));
    }

    /// <summary>Verifies direct RTSP credentials are used only when configured.</summary>
    [TestMethod]
    [DataRow("", "")]
    [DataRow("viewer", "stream-password")]
    public void GivenRtspStream_WhenOpened_UsesCredentialsOnlyIfConfigured(string username, string password)
    {
        var store = Open();
        store.Save(null, "Side", "RTSP", "rtsp://192.168.1.20/live", username, password);
        var reopened = username.Length == 0 ? Open("DifferentProtectionPurpose") : Open();

        var credentials = reopened.RtspCredentials(reopened.List().Single());

        if (username.Length == 0)
        {
            Assert.IsNull(credentials);
        }
        else
        {
            Assert.IsNotNull(credentials);
            Assert.AreEqual(username, credentials.UserName);
            Assert.AreEqual(password, credentials.Password);
        }
    }

    /// <summary>Verifies a saved RTSP stream can switch to anonymous playback.</summary>
    [TestMethod]
    public void GivenAuthenticatedRtspStream_WhenCredentialsCleared_ConnectsAnonymously()
    {
        const string address = "rtsp://192.168.1.20/live";
        var store = Open();
        store.Save(null, "Side", "RTSP", address, "viewer", "stream-password");
        store.Save(store.List().Single(), "Side", "RTSP", address, "", "");

        Assert.IsNull(store.RtspCredentials(store.List().Single()));
    }

    /// <summary>Rejects non-LAN addresses, embedded credentials and mismatched protocols.</summary>
    [TestMethod]
    [DataRow("rtsp://user:pass@192.168.1.20/live")]
    [DataRow("http://192.168.1.20/live")]
    [DataRow("rtsp://127.0.0.1/live")]
    [DataRow("rtsp://203.0.113.1/live")]
    public void GivenInvalidStream_WhenSaved_RejectsAddress(string address)
    {
        var store = Open();
        Assert.ThrowsExactly<InvalidDataException>(() => store.Save(null, "Side", "RTSP", address, "", ""));
        Assert.AreEqual(0, store.List().Count);
    }

    /// <summary>Checks retention and clearing across devices and log categories.</summary>
    [TestMethod]
    public void GivenMultipleDevices_WhenReopened_LogsAreBoundedAndIsolated()
    {
        var store = Open();
        var first = store.Save(null, "Side", "RTSP", "rtsp://192.168.1.20:554/live", "", "");
        var second = store.Save(null, "Back", "ONVIF", "10.0.0.5", "admin", "test-code");
        store.Append(first, new("Connection", DateTimeOffset.Now, "Live"));
        foreach (var (kind, limit) in new[] { ("Connection", 40), ("Motion", 8), ("Event", 100) })
        {
            for (var i = 0; i <= limit; i++)
                store.Append(second, new(kind, DateTimeOffset.Now, i.ToString()));
            var entries = store.Logs(second).Where(log => log.Kind == kind).ToList();
            Assert.AreEqual(limit, entries.Count);
            Assert.AreEqual(limit.ToString(), entries[0].Label);
            Assert.AreEqual("1", entries[^1].Label);
        }
        var reopened = Open();
        reopened.Clear(second, "Connection");
        Assert.AreEqual(108, reopened.Logs(second).Count);
        Assert.AreEqual("Live", reopened.Logs(first).Single().Label);
    }

    /// <summary>Checks saved diagnostics against a motion notification with sensitive fields.</summary>
    [TestMethod]
    public void GivenMotionMessage_WhenLogged_RedactsSecretsAndReportsMotion()
    {
        var result = XElement.Parse("""
            <Response xmlns:tt="http://www.onvif.org/ver10/schema">
              <NotificationMessage><Topic>Camera/Motion</Topic><tt:Message PropertyOperation="Changed">
                <tt:Data><tt:SimpleItem Name="State" Value="true"/>
                  <tt:SimpleItem Name="Password" Value="hidden-value"/>
                  <tt:SimpleItem Name="Stream" Value="rtsp://hidden-value"/>
                </tt:Data>
              </tt:Message></NotificationMessage>
            </Response>
            """);
        var logs = DeviceMonitoring.Notifications(result).ToList();
        Assert.IsFalse(logs[0].Details.Contains("hidden-value"));
        StringAssert.Contains(logs[0].Details, "State=true");
        Assert.AreEqual("Motion detected", logs[1].Label);
    }

    /// <summary>Verifies atomic pending upgrades and refusal to apply migrations over unknown history.</summary>
    [TestMethod]
    public void GivenBrokenMigration_WhenUpgrading_RollsBackBatchAndRejectsDivergentHistory()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        void Add(string version, string sql)
        {
            var directory = root.CreateSubdirectory(version);
            File.WriteAllText(Path.Combine(directory.FullName, "push.sql"), sql);
            File.WriteAllText(Path.Combine(directory.FullName, "rollback.sql"), $"DELETE FROM SchemaMigrations WHERE Version='{version}'");
        }
        Add("20260101000000", "CREATE TABLE Original (Id INTEGER)");
        SchemaInitializer.Initialize(connection, root.FullName);
        Add("20260102000000", "CREATE TABLE Pending (Id INTEGER)");
        Add("20260103000000", "INVALID SQL");
        Assert.ThrowsExactly<SqliteException>(() => SchemaInitializer.Initialize(connection, root.FullName));
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM SchemaMigrations";
        Assert.AreEqual(1L, command.ExecuteScalar());
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name='Pending'";
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.CommandText = "UPDATE SchemaMigrations SET Version='20260102000000'";
        command.ExecuteNonQuery();
        Assert.ThrowsExactly<InvalidOperationException>(() => SchemaInitializer.Initialize(connection, root.FullName));
    }
}
