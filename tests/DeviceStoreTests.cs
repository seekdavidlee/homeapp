using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Xml.Linq;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.JSInterop;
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

    [TestMethod]
    public void DashboardRemindersPersistEditsAndDeletesAndRejectInvalidSchedules()
    {
        var store = Open();
        store.SaveDashboardReminder(null, " Trash day ", DayOfWeek.Monday, null);
        var saved = Open().ListDashboardReminders().Single();
        Assert.AreEqual(new DashboardReminder(saved.Id, "Trash day", DayOfWeek.Monday, null), saved);

        store.SaveDashboardReminder(saved.Id, "Recycling", DayOfWeek.Saturday, 1);
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.SaveDashboardReminder(saved.Id, "Recycling", DayOfWeek.Saturday, 6));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.SaveDashboardReminder(null, " ", DayOfWeek.Monday, null));
        Assert.AreEqual(new DashboardReminder(saved.Id, "Recycling", DayOfWeek.Saturday, 1),
            Open().ListDashboardReminders().Single());

        store.DeleteDashboardReminder(saved.Id);
        Assert.HasCount(0, Open().ListDashboardReminders());
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.SaveDashboardReminder(saved.Id, "Stale edit", DayOfWeek.Monday, null));
    }

    [TestMethod]
    public void GivenExistingDashboard_WhenRemindersAndCalendarMigrationIsAppliedAndRolledBack_KeepsCameraSettings()
    {
        const string migration = "20261221043014";
        var migrations = CopyMigrationsBefore(migration);

        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        connection.Open();
        SchemaInitializer.Initialize(connection, migrations);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE DashboardSettings SET RotationSeconds=45";
        command.ExecuteNonQuery();

        var scripts = CopyMigration(migrations, migration);
        SchemaInitializer.Initialize(connection, migrations);
        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = "INSERT INTO DashboardReminders VALUES ('reminder', 'Trash', 1, NULL)";
        command.ExecuteNonQuery();
        command.CommandText = "SELECT Enabled FROM DashboardCalendarPreferences WHERE Singleton=1";
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.CommandText = "UPDATE DashboardCalendarPreferences SET Enabled=1 WHERE Singleton=1";
        Assert.AreEqual(1, command.ExecuteNonQuery());

        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            command.Transaction = transaction;
            command.CommandText = File.ReadAllText(Path.Combine(scripts, "rollback.sql"));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        command.Transaction = null;
        command.CommandText = "SELECT COUNT(*) FROM SchemaMigrations WHERE Version=$version";
        command.Parameters.AddWithValue("$version", migration);
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.Parameters.Clear();
        command.CommandText = "SELECT RotationSeconds FROM DashboardSettings";
        Assert.AreEqual(45L, command.ExecuteScalar());
        command.CommandText = """
            SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('DashboardReminders', 'DashboardCalendarPreferences')
            """;
        Assert.AreEqual(0L, command.ExecuteScalar());
        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = "SELECT COUNT(*) FROM DashboardReminders";
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.CommandText = "SELECT Enabled FROM DashboardCalendarPreferences WHERE Singleton=1";
        Assert.AreEqual(0L, command.ExecuteScalar());
    }

    [TestMethod]
    public void HomeEnergyCutoverRemovesLegacyCredentialsButKeepsHvacHistory()
    {
        const string migration = "20270102160000";
        var migrations = CopyMigrationsBefore(migration);
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        connection.Open();
        SchemaInitializer.Initialize(connection, migrations);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO TccAccount VALUES (1, 'old-user', 'old-password');
            INSERT INTO HvacThermostats VALUES (1, 'Downstairs');
            INSERT INTO HvacReadings (ThermostatId, Observed, IndoorTemperature, IndoorUnit, RuntimeStart, RuntimeActivity)
            VALUES (1, 1000, 68, 'F', 500, 1);
            """;
        command.ExecuteNonQuery();

        var scripts = CopyMigration(migrations, migration);
        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name = 'TccAccount'";
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.CommandText = "SELECT COUNT(*) FROM HomeEnergyPreferences";
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.CommandText = "SELECT RuntimeStart FROM HvacReadings";
        Assert.AreEqual(500L, command.ExecuteScalar());

        command.CommandText = File.ReadAllText(Path.Combine(scripts, "rollback.sql"));
        command.ExecuteNonQuery();
        command.CommandText = "SELECT COUNT(*) FROM TccAccount";
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.CommandText = "SELECT RuntimeStart FROM HvacReadings";
        Assert.AreEqual(500L, command.ExecuteScalar());
    }

    [TestMethod]
    public void TccAndDashboardActionMigrationUpgradesAndRollsBackWithoutChangingExistingSettings()
    {
        const string migration = "20261221213144";
        var migrations = CopyMigrationsBefore(migration);
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        connection.Open();
        SchemaInitializer.Initialize(connection, migrations);
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE DashboardSettings SET RotationSeconds=45;
            INSERT INTO RecordingActions (Id, Name, ProtectedSas, Prefix, Sound) VALUES ('bell', 'Chime', '', '', 'classic');
            """;
        command.ExecuteNonQuery();

        var scripts = CopyMigration(migrations, migration);
        SchemaInitializer.Initialize(connection, migrations);
        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = """
            INSERT INTO TccAccount VALUES (1, 'protected-username', 'protected-password');
            INSERT INTO RecordingActions (Id, Name, ProtectedSas, Prefix, DashboardSeconds) VALUES ('show', 'Show Camera', '', '', 5);
            """;
        Assert.AreEqual(2, command.ExecuteNonQuery());
        command.CommandText = "SELECT DashboardSeconds FROM RecordingActions WHERE Id='bell'";
        Assert.AreEqual(DBNull.Value, command.ExecuteScalar());

        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            command.Transaction = transaction;
            command.CommandText = File.ReadAllText(Path.Combine(scripts, "rollback.sql"));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        command.Transaction = null;
        command.CommandText = "SELECT RotationSeconds FROM DashboardSettings";
        Assert.AreEqual(45L, command.ExecuteScalar());
        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = "SELECT COUNT(*) FROM TccAccount";
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.CommandText = "SELECT Id FROM RecordingActions";
        Assert.AreEqual("bell", command.ExecuteScalar());
        command.CommandText = "SELECT COUNT(*) FROM RecordingActions WHERE Id='show'";
        Assert.AreEqual(0L, command.ExecuteScalar());
    }

    [TestMethod]
    public void CalendarPrivacyAndHvacMigrationUpgradesAndRollsBackWithoutRemovingTheTccAccount()
    {
        const string migration = "20261223150345";
        var migrations = CopyMigrationsBefore(migration);
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        connection.Open();
        SchemaInitializer.Initialize(connection, migrations);
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO TccAccount VALUES (1, 'protected-username', 'protected-password')";
        command.ExecuteNonQuery();

        var scripts = CopyMigration(migrations, migration);
        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = """
            INSERT INTO DashboardCalendarPrivacy VALUES (1, 1000, 2000);
            INSERT INTO HvacThermostats VALUES (1, 'Downstairs');
            INSERT INTO HvacReadings (ThermostatId, Observed, IndoorTemperature, IndoorUnit) VALUES (1, 1000, 68, 'F');
            """;
        command.ExecuteNonQuery();
        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = "SELECT IndoorTemperature FROM HvacReadings";
        Assert.AreEqual(68d, command.ExecuteScalar());
        command.CommandText = "SELECT EndsUtcTicks FROM DashboardCalendarPrivacy";
        Assert.AreEqual(2000L, command.ExecuteScalar());

        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            command.Transaction = transaction;
            command.CommandText = File.ReadAllText(Path.Combine(scripts, "rollback.sql"));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        command.Transaction = null;
        command.CommandText = "SELECT ProtectedUsername FROM TccAccount";
        Assert.AreEqual("protected-username", command.ExecuteScalar());
        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = "SELECT (SELECT COUNT(*) FROM HvacReadings) + (SELECT COUNT(*) FROM DashboardCalendarPrivacy)";
        Assert.AreEqual(0L, command.ExecuteScalar());
    }

    [TestMethod]
    public void RecordingHistoryPaginatesBySessionAndPreservesPartStatesAndOriginalDestination()
    {
        var store = Open();
        var action = Guid.NewGuid();
        var start = DateTimeOffset.UtcNow;
        for (var i = 0; i < 7; i++)
            store.StartRecording($"session{i}", action, "Front door", "Camera/Motion", start.AddMinutes(i));
        store.StartRecording("other-action", Guid.NewGuid(), "Back door", "Camera/Motion", start.AddMinutes(8));
        store.AddRecordingPart("session6", 2, "second.mp4");
        store.AddRecordingPart("session6", 1, "first.mp4");
        store.AddRecordingPart("session6", 3, "failed.mp4");
        store.AddRecordingPart("session6", 3, "failed.mp4", unavailable: true);
        const string container = "https://example.blob.core.windows.net/clips";
        store.CompleteThumbnailUpload(action, "session6", container, "front/session6.jpg");
        Assert.IsTrue(store.RecordingHistory(action, 0)[0].HasThumbnail);
        Assert.IsNull(store.RecordingParts("session6", 1).Single().BlobName);
        store.CompleteRecordingUpload(action, "first.mp4", container, "front/first.mp4");

        var reopened = Open();
        var firstPage = reopened.RecordingHistory(action, 0);
        CollectionAssert.AreEqual(new[] { "session6", "session5", "session4", "session3", "session2", "session1" },
            firstPage.Take(6).Select(session => session.Id).ToArray());
        Assert.AreEqual("session0", reopened.RecordingHistory(action, 1).Single().Id);
        Assert.AreEqual("other-action", reopened.RecordingHistory(null, 0)[0].Id);
        Assert.AreEqual(new RecordingSession("session6", action, "Front door", "Camera/Motion",
            start.AddMinutes(6), true, 3), firstPage[0]);
        Assert.AreEqual((action, container, "front/session6.jpg"), reopened.RecordingThumbnail("session6")!.Value);
        CollectionAssert.AreEqual(new RecordingPart[]
        {
            new(action, 1, false, container, "front/first.mp4"),
            new(action, 2, false, null, null),
            new(action, 3, true, null, null)
        }, reopened.RecordingParts("session6"));
    }

    [TestMethod]
    [DataRow(14, "2026-12-20 2:17 PM")]
    [DataRow(0, "2026-12-20 12:17 AM")]
    public async Task RecordingTileAndPlayerDisplayLocalTimeWithoutSecondsOrOffset(int hour, string expected)
    {
        var store = Open();
        const string session = "session";
        var triggered = new DateTimeOffset(new DateTime(2026, 12, 20, hour, 17, 22, DateTimeKind.Local));
        store.StartRecording(session, Guid.NewGuid(), "Front door", "Camera/Motion", triggered.ToUniversalTime());
        await using var services = new ServiceCollection().AddLogging().AddSingleton(store)
            .AddSingleton<RecordingMedia>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(Recordings.SessionId)] = session });
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<Recordings>(parameters)).ToHtmlString());

        StringAssert.Contains(html, $"<span>{expected}</span>");
        StringAssert.Contains(html, $"<p>{expected}</p>");
    }

    [TestMethod]
    public async Task FailedStillExtractionPreservesStagedFrameForRetry()
    {
        var store = Open();
        store.SaveRecordingAction(null, "Front door", "https://example.blob.core.windows.net/clips?sr=c&sig=fake", "");
        var action = store.RecordingActions().Single().Id;
        const string session = "HomeApp-20261220-140811-00112233445566778899aabbccddeeff";
        store.StartRecording(session, action, "Front door", "Camera/Motion", DateTimeOffset.UtcNow);
        var folder = MotionRecorder.RecordingFolder(RecordingAction.VideosRoot(root.FullName, action));
        Directory.CreateDirectory(folder);
        var frame = Path.Combine(folder, $"{session}.h264");
        await File.WriteAllBytesAsync(frame, []);
        using var uploads = new RecordingActionUploads(store, new MonitoringConfiguration(root.FullName),
            NullLogger<RecordingActionUploads>.Instance, NullLogger<BlobRecordingUploader>.Instance);

        await uploads.UploadActionsAsync(thumbnails: true, CancellationToken.None);

        Assert.IsTrue(File.Exists(frame));
        Assert.IsNull(store.RecordingThumbnail(session));
    }

    [TestMethod]
    public void RecordingHistoryMigrationAppliesAndRollsBackThumbnailReferencesWithSessions()
    {
        const string migration = "20261220164314";
        var migrations = CopyMigrationsBefore(migration);
        var scripts = CopyMigration(migrations, migration);
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        connection.Open();
        SchemaInitializer.Initialize(connection, migrations);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO RecordingSessions (Id, ActionId, Camera, Topic, TriggerTicks, ThumbnailContainer, ThumbnailBlobName)
            VALUES ('session', 'action', 'Front', 'Motion', 0, 'container', 'session.jpg');
            """;
        command.ExecuteNonQuery();

        using (var transaction = connection.BeginTransaction())
        {
            command.Transaction = transaction;
            command.CommandText = File.ReadAllText(Path.Combine(scripts, "rollback.sql"));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        command.Transaction = null;
        command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('RecordingSessions', 'RecordingParts')";
        Assert.AreEqual(0L, command.ExecuteScalar());
        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = "SELECT COUNT(ThumbnailBlobName) FROM RecordingSessions";
        Assert.AreEqual(0L, command.ExecuteScalar());
    }

    [TestMethod]
    public void PlaybackRequiresReadAndNeverUsesCredentialsForADifferentContainer()
    {
        var store = Open();
        const string container = "https://example.blob.core.windows.net/clips";
        store.SaveRecordingAction(null, "Front door", container + "?sr=c&sp=cw&sig=fake", "current");
        var action = store.RecordingActions().Single().Id;
        var part = new RecordingPart(action, 1, false, container, "original/clip.mp4");
        var media = new RecordingMedia(store, NullLogger<RecordingMedia>.Instance);
        Assert.AreEqual("Pending upload.", media.PlaybackProblem(part with { BlobName = null }));
        StringAssert.Contains(media.PlaybackProblem(part), "Add Read permission");

        store.SaveRecordingAction(action, "Front door", container + "/?sr=c&sp=rcw&sig=rotated", "new-prefix");
        Assert.IsNull(media.PlaybackProblem(part));
        store.SaveRecordingAction(action, "Front door", "https://example.blob.core.windows.net/other?sr=c&sp=rcw&sig=fake", "");
        StringAssert.Contains(media.PlaybackProblem(part), "different container");
    }

    [TestMethod]
    public void GivenDashboardMainCamera_WhenReplacedOrDeleted_KeepsOneSelectionAndPreservesInterval()
    {
        var store = Open();
        var front = store.Save(null, "Front", "RTSP", "rtsp://192.168.1.20/live", "", "");
        var side = store.Save(null, "Side", "RTSP", "rtsp://192.168.1.21/live", "", "");
        store.SetMainDevice(front);
        store.SetRotationSeconds(45);
        store.SetMainDevice(side);

        var reopened = Open();
        Assert.AreEqual(new DashboardSettings(side, 45), reopened.GetDashboardSettings());
        reopened.Delete(reopened.List().Single(device => device.Id == front));
        Assert.ThrowsExactly<InvalidDataException>(() => reopened.SetMainDevice(front));
        Assert.AreEqual(new DashboardSettings(side, 45), reopened.GetDashboardSettings());

        reopened.Delete(reopened.List().Single(device => device.Id == side));
        Assert.AreEqual(new DashboardSettings(null, 45), Open().GetDashboardSettings());
    }

    [TestMethod]
    public void GivenDashboardRotationInterval_WhenSaved_EnforcesInclusiveBounds()
    {
        var store = Open();
        store.SetRotationSeconds(10);
        Assert.ThrowsExactly<InvalidDataException>(() => store.SetRotationSeconds(9));
        Assert.AreEqual(10, store.GetDashboardSettings().RotationSeconds);

        store.SetRotationSeconds(60);
        Assert.ThrowsExactly<InvalidDataException>(() => store.SetRotationSeconds(61));
        Assert.AreEqual(60, store.GetDashboardSettings().RotationSeconds);
    }

    [TestMethod]
    public void GivenWeatherPreferences_WhenReopened_KeepsLocationUnitsOverridesAndRotation()
    {
        var store = Open();
        Assert.IsNull(store.GetWeatherPreferences());
        var settings = new WeatherPreferences(true, "02108",
            new("Boston", "Massachusetts", 42.35843, -71.05977, "America/New_York"),
            42.35, -71.05, true, true, 1, false, 8, 24);
        store.SaveWeatherPreferences(settings);
        Assert.AreEqual(settings, Open().GetWeatherPreferences());

        var disabled = settings with
        {
            Enabled = false, OverrideLatitude = null, OverrideLongitude = null, AdditionalForecastHours = 23,
            ForecastRotationSeconds = 30
        };
        store.SaveWeatherPreferences(disabled);
        Assert.AreEqual(disabled, Open().GetWeatherPreferences());
    }

    [TestMethod]
    public void GivenInvalidWeatherPreferences_WhenSaved_KeepsPreviousSettings()
    {
        var store = Open();
        var settings = new WeatherPreferences(true, "02108",
            new("Boston", "Massachusetts", 42.35843, -71.05977, "America/New_York"),
            null, null, false, false, 1, true);
        store.SaveWeatherPreferences(settings);
        foreach (var invalid in new[]
        {
            settings with { Zip = "2108" },
            settings with { OverrideLatitude = 42.35 },
            settings with { OverrideLatitude = 42.35, OverrideLongitude = -181 },
            settings with { ForecastDays = 3 },
            settings with { AdditionalForecastHours = 0 },
            settings with { AdditionalForecastHours = 24 },
            settings with { ForecastRotationSeconds = 14 },
            settings with { ForecastRotationSeconds = 31 }
        })
            Assert.ThrowsExactly<InvalidDataException>(() => store.SaveWeatherPreferences(invalid));
        Assert.AreEqual(settings, Open().GetWeatherPreferences());
    }

    /// <summary>Verifies that startup resumes after a database lock without another change notification.</summary>
    [TestMethod]
    public async Task GivenLockedDatabase_WhenLockClears_MonitoringStartsCamera()
    {
        var store = Open();
        store.Save(null, "Door", "ONVIF", "192.168.1.20", "admin", "code");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var databasePath = Path.Combine(root.FullName, "devices.db");
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = databasePath, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Devices SET Endpoint = $endpoint";
        command.Parameters.AddWithValue("$endpoint", $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/onvif");
        command.ExecuteNonQuery();
        command.CommandText = "BEGIN EXCLUSIVE";
        command.ExecuteNonQuery();

        var logger = new MonitoringLockLogger();
        var configuration = new MonitoringConfiguration(root.FullName);
        using var uploads = new RecordingActionUploads(store, configuration, NullLogger<RecordingActionUploads>.Instance,
            NullLogger<BlobRecordingUploader>.Instance);
        using var monitoring = new DeviceMonitoring(store, configuration, logger, NullLogger<MotionRecorder>.Instance, uploads);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await monitoring.StartAsync(timeout.Token);
        try
        {
            await logger.LockObserved.Task.WaitAsync(timeout.Token);
            command.CommandText = "ROLLBACK";
            command.ExecuteNonQuery();

            using var cameraConnection = await listener.AcceptTcpClientAsync(timeout.Token);
            Assert.IsFalse(monitoring.ExecuteTask!.IsCompleted);
        }
        finally
        {
            await monitoring.StopAsync(CancellationToken.None);
        }
    }

    private sealed record MonitoringConfiguration(string DataRoot) : IConfiguration
    {
        public bool DashboardBindAll => false;
        public string? DashboardHost => null;
    }

    private sealed class MonitoringLockLogger : ILogger<DoorbellMonitor>
    {
        internal TaskCompletionSource LockObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (exception is SqliteException) LockObserved.TrySetResult();
        }
    }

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
    [DataRow("", "")]
    [DataRow("/homeapp/primary/", "homeapp/primary/")]
    public async Task GivenDatabaseBackup_WhenRestored_ReplacesLiveDataAndRejectsTampering(string prefix, string folder)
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
            await setup.SaveAsync("", new TimeOnly(0, 15), prefix: prefix);
        }
        Assert.IsFalse(File.ReadAllText(Path.Combine(root.FullName, "database-backup.json")).Contains("sig=fake"));
        using var backups = CreateService();
        await backups.StartAsync(default);
        Assert.AreEqual(new TimeOnly(0, 15), backups.Settings?.DailyAt);
        await backups.StopAsync(default);
        await backups.BackupAsync(new DateTimeOffset(2026, 3, 1, 0, 15, 0, TimeSpan.FromHours(5)), default);
        var item = (await backups.ListAsync(default)).Single();
        StringAssert.StartsWith(item.Name, folder + "2026/03/01/devices-001500-");
        Assert.AreEqual(folder, handler.ListPrefixes.Single());
        await backups.SaveAsync("", new TimeOnly(0, 15), prefix: "different");
        Assert.AreEqual(0, (await backups.ListAsync(default)).Count);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => backups.RestoreAsync(item, default));
        await backups.SaveAsync("", new TimeOnly(0, 15), prefix: prefix);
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
    [DataRow("")]
    [DataRow("homeapp/primary/")]
    public async Task GivenDefaultRetention_WhenBackupExpires_DeletesOnlyTheMatchingBlob(string folder)
    {
        using var handler = new BlobHandler();
        using var transport = new HttpClientTransport(handler);
        using var backups = new DatabaseBackups(Open(), root.FullName,
            DataProtectionProvider.Create(root).CreateProtector("TestBackups"), NullLogger<DatabaseBackups>.Instance,
            new BlobClientOptions { Transport = transport });
        await backups.SaveAsync("https://example.blob.core.windows.net/backups?sig=fake", null, prefix: folder);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => backups.SaveAsync("", null, 91));
        var uploaded = new DateTimeOffset(2026, 3, 1, 0, 15, 0, TimeSpan.Zero);
        await backups.BackupAsync(uploaded, default);

        await backups.PruneAsync(uploaded.AddDays(60), default);
        Assert.AreEqual(0, handler.Deletes);
        await backups.PruneAsync(uploaded.AddDays(60).AddSeconds(1), default);
        Assert.AreEqual(1, handler.Deletes);
        CollectionAssert.AreEqual(new[] { folder, folder + "2026/", folder + "2026/03/" },
            handler.HierarchyPrefixes.Distinct().ToArray());
        Assert.IsTrue(handler.ListPrefixes.All(prefix => prefix == folder + "2026/03/01/devices-"));
    }

    private sealed class BlobHandler : HttpMessageHandler
    {
        private string name = "";
        internal byte[] Content { get; private set; } = [];
        internal int Deletes { get; private set; }
        internal List<string> ListPrefixes { get; } = [];
        internal List<string> HierarchyPrefixes { get; } = [];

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
                HierarchyPrefixes.Add(prefix);
                var end = name.StartsWith(prefix, StringComparison.Ordinal) ? name.IndexOf('/', prefix.Length) : -1;
                var entry = end < 0 ? "" : $"<BlobPrefix><Name>{name[..(end + 1)]}</Name></BlobPrefix>";
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent($"<EnumerationResults><Blobs>{entry}</Blobs><NextMarker/></EnumerationResults>")
                };
            }
            if (query.TryGetValue("comp", out var operation) && operation == "list")
            {
                var prefix = query["prefix"].ToString();
                ListPrefixes.Add(prefix);
                var entry = name.StartsWith(prefix, StringComparison.Ordinal) ? $"""
                    <Blob><Name>{name}</Name><Properties>
                    <Last-Modified>Sun, 01 Mar 2026 00:15:00 GMT</Last-Modified>
                    <Etag>"abc"</Etag><Content-Length>{Content.Length}</Content-Length>
                    <BlobType>BlockBlob</BlobType></Properties></Blob>
                    """ : "";
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent($"<EnumerationResults><Blobs>{entry}</Blobs><NextMarker/></EnumerationResults>")
                };
            }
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

    /// <summary>Checks that one motion topic can drive independent recording and browser actions.</summary>
    [TestMethod]
    public void GivenMotion_WhenSoundAndRecordingAreAssigned_BothSurviveReopenAndSoundCanBeRemoved()
    {
        var store = Open();
        var device = store.Save(null, "Front", "ONVIF", "192.168.1.20", "admin", "code");
        const string topic = "Camera/Motion";
        store.Append(device, new("Event", DateTimeOffset.Now, "Motion", Topic: topic));
        store.SaveRecordingAction(null, "Video", "https://example.blob.core.windows.net/clips?sr=c&sig=fake", "");
        store.SaveRecordingAction(null, "Chime", "", "", new("classic", 80));
        var actions = store.RecordingActions();
        var video = actions.Single(a => a.Name == "Video");
        var chime = actions.Single(a => a.Name == "Chime");
        var playback = new RecordingActionBinding(chime.Id, topic) { DurationSeconds = 300 };
        store.AssignRecordingActions(device, [new(video.Id, topic, 60), playback]);
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.AssignRecordingActions(device, [playback with { DurationSeconds = 301 }]));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.AssignRecordingActions(device, [playback with { DurationSeconds = 0 }]));
        var sound = new BrowserSound("doorbell", 35);
        store.SaveRecordingAction(chime.Id, "Bell", "", "", sound);

        var reopened = Open();
        var bindings = reopened.RecordingActionBindings(device);
        Assert.AreEqual(playback with { Sound = sound }, bindings.Single(b => b.Sound != null));
        var recording = bindings.Single(b => b.Sound == null);
        Assert.AreEqual(new RecordingActionBinding(video.Id, topic, 60), recording);
        reopened.AssignRecordingActions(device, [recording]);
        Assert.AreEqual(recording, reopened.RecordingActionBindings(device).Single());
    }

    [TestMethod]
    public void DashboardActionDurationIsValidatedAndSurvivesEditAndRestore()
    {
        var store = Open();
        var device = store.Save(null, "Front", "ONVIF", "192.168.1.20", "admin", "code");
        const string topic = "Camera/Alarm";
        store.Append(device, new("Event", DateTimeOffset.Now, "Alarm", Topic: topic));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.SaveRecordingAction(null, "Show front", "", "", dashboardSeconds: 4));
        store.SaveRecordingAction(null, "Show front", "", "", dashboardSeconds: 5);
        var action = store.RecordingActions().Single();
        store.AssignRecordingActions(device, [new(action.Id, topic)]);
        Assert.AreEqual(5, store.RecordingActionBindings(device).Single().DashboardSeconds);
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.SaveRecordingAction(action.Id, action.Name, "", "", dashboardSeconds: 61));
        store.SaveRecordingAction(action.Id, action.Name, "", "", dashboardSeconds: 60);

        var backup = Path.Combine(root.FullName, "dashboard-action.db");
        store.Snapshot(backup);
        store.Restore(backup);
        var reopened = Open();
        Assert.AreEqual(RecordingActionKind.ShowDashboardCamera, reopened.RecordingActions().Single().Kind);
        var binding = reopened.RecordingActionBindings(device).Single();
        Assert.AreEqual(topic, binding.Topic);
        Assert.AreEqual(60, binding.DashboardSeconds);
        Assert.IsFalse(binding.RecordsVideo);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task VisionSetupIconIsDisabledOnlyWhenConnectionIsSaved(bool configured)
    {
        var store = Open();
        if (configured)
            store.SaveVision("http://homeapp-vision:8000", new string('a', 32));

        await using var services = new ServiceCollection().AddLogging().AddSingleton(store)
            .AddSingleton<IConfiguration>(new MonitoringConfiguration(root.FullName)).AddSingleton<DeviceMonitoring>()
            .AddSingleton<RecordingActionUploads>()
            .AddSingleton<Microsoft.JSInterop.IJSRuntime, DashboardCameraTests.UnusedJsRuntime>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<Actions>()).ToHtmlString());

        var label = configured ? "HomeApp Vision already configured" : "Set up HomeApp Vision";
        var button = System.Text.RegularExpressions.Regex.Match(html, $"""<button[^>]*aria-label="{label}"[^>]*>""");
        Assert.IsTrue(button.Success);
        Assert.AreEqual(configured, button.Value.Contains(" disabled", StringComparison.Ordinal));
        Assert.AreEqual(configured, html.Contains(">Edit connection</button>", StringComparison.Ordinal));
        Assert.AreEqual(configured, html.Contains(">Test saved connection</button>", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains(">Save connection</button>", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task RtspCameraOffersPersonDetectedAndAnOrdinarySavedAction()
    {
        var store = Open();
        var id = store.Save(null, "Front", "RTSP", "rtsp://192.168.1.20/live", "", "");
        store.SaveRecordingAction(null, "Front chime", "", "", new("classic", 80));
        var action = store.RecordingActions().Single();
        await using var services = new ServiceCollection().AddLogging().AddSingleton(store)
            .AddSingleton<IConfiguration>(new MonitoringConfiguration(root.FullName)).AddSingleton<DeviceMonitoring>()
            .AddSingleton<RecordingActionUploads>()
            .AddSingleton<NavigationManager, UnusedNavigationManager>()
            .AddSingleton<Microsoft.JSInterop.IJSRuntime, DashboardCameraTests.UnusedJsRuntime>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(Integrations.DeviceId)] = id });
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<Integrations>(parameters)).ToHtmlString());

        StringAssert.Contains(html, $"<option value=\"{RecordingActionBinding.VisionMotion}\">Person detected</option>");
        StringAssert.Contains(html, $"<option value=\"{action.Id}\">Front chime (Play Sound)</option>");
        Assert.IsTrue(html.IndexOf("Event trigger", StringComparison.Ordinal) < html.IndexOf("Action to run", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task RtspCameraShowsConfidenceReadOnlyUntilEditingAndClosesEditorOnlyAfterSaving()
    {
        var store = Open();
        var id = store.Save(null, "Front", "RTSP", "rtsp://192.168.1.20/live", "", "");
        store.SavePersonConfidence(id, 75);
        await using var services = new ServiceCollection().AddLogging().AddSingleton(store)
            .AddSingleton<IConfiguration>(new MonitoringConfiguration(root.FullName)).AddSingleton<DeviceMonitoring>()
            .AddSingleton<RecordingActionUploads>()
            .AddSingleton<NavigationManager, UnusedNavigationManager>()
            .AddSingleton<IJSRuntime, CameraWithoutPlaybackJsRuntime>().BuildServiceProvider();
        await using var renderer = new DashboardWeatherTests.InteractiveRenderer(services);
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(Integrations.DeviceId)] = id });
        var component = await renderer.StartAsync<Integrations>(parameters);

        Assert.IsTrue(await renderer.HasTextAsync(component, "75%"));
        Assert.IsFalse(await renderer.HasTextAsync(component, "Save confidence"));
        await renderer.ClickAsync(component, "edit-person-confidence");
        Assert.IsTrue(await renderer.HasTextAsync(component, "Save confidence"));

        await renderer.ChangeAsync(component, "input", "75", "9", max: "100");
        await renderer.SubmitAsync(component, "person-confidence");
        Assert.IsTrue(await renderer.HasTextAsync(component, "Enter a person confidence from 10 to 100%."));
        Assert.IsTrue(await renderer.HasTextAsync(component, "Save confidence"));
        Assert.AreEqual(75, store.List().Single().PersonConfidence);

        await renderer.ChangeAsync(component, "input", "9", "85", max: "100");
        await renderer.SubmitAsync(component, "person-confidence");
        Assert.AreEqual(85, store.List().Single().PersonConfidence);
        Assert.IsTrue(await renderer.HasTextAsync(component, "85%"));
        Assert.IsFalse(await renderer.HasTextAsync(component, "Save confidence"));
        await renderer.ClickAsync(component, "edit-person-confidence");
        Assert.IsTrue(await renderer.HasAttributeAsync(component, "value", "85"));
    }

    [TestMethod]
    public async Task EditingSavedCameraShowsProtocolWithoutOfferingProtocolChoices()
    {
        var store = Open();
        var id = store.Save(null, "Front", "RTSP", "rtsp://192.168.1.20/live", "", "");
        await using var services = new ServiceCollection().AddLogging().AddSingleton(store)
            .AddSingleton<IConfiguration>(new MonitoringConfiguration(root.FullName)).AddSingleton<DeviceMonitoring>()
            .AddSingleton<RecordingActionUploads>()
            .AddSingleton<NavigationManager, UnusedNavigationManager>()
            .AddSingleton<IJSRuntime, CameraWithoutPlaybackJsRuntime>().BuildServiceProvider();
        await using var renderer = new DashboardWeatherTests.InteractiveRenderer(services);
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(Integrations.DeviceId)] = id });
        var component = await renderer.StartAsync<Integrations>(parameters);

        await renderer.ClickAsync(component, "edit-device");

        Assert.IsTrue(await renderer.HasTextAsync(component, "Integration:"));
        Assert.IsTrue(await renderer.HasTextAsync(component, "RTSP"));
        Assert.IsFalse(await renderer.HasAttributeAsync(component, "value", "TCC"));
    }

    private sealed class CameraWithoutPlaybackJsRuntime : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            InvokeAsync<T>(identifier, CancellationToken.None, args);

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            identifier is "initializeDeviceSound" or "doorVideo.reset"
                ? ValueTask.FromResult<T>(default!)
                : throw new AssertFailedException($"Unexpected JS call: {identifier}");
    }

    private sealed class UnusedNavigationManager : NavigationManager
    {
        public UnusedNavigationManager() => Initialize("http://localhost/", "http://localhost/integrations/1");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void VisionRollbackRemovesRtspAssignmentsButKeepsSharedActionsAndOnvifAssignments(bool previouslyMarkedForVision)
    {
        const string version = "20261223202442";
        var migrations = CopyMigrationsBefore(version);
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        connection.Open();
        SchemaInitializer.Initialize(connection, migrations);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Devices (Id, DisplayName, Protocol, Endpoint, Username, ProtectedPassword)
            VALUES (1, 'Front', 'ONVIF', '192.168.1.20', 'admin', ''),
                   (2, 'Side', 'RTSP', 'rtsp://192.168.1.21/live', '', '');
            INSERT INTO RecordingActions (Id, Name, ProtectedSas, Prefix, Sound) VALUES ('bell','Bell','','','classic');
            INSERT INTO DeviceRecordingActions (DeviceId, ActionId, Topic) VALUES (1, 'bell', 'Camera/Motion');
            """;
        command.ExecuteNonQuery();
        var scripts = CopyMigration(migrations, version);
        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = "SELECT DetectPerson FROM RecordingActions";
        Assert.AreEqual(0L, command.ExecuteScalar());
        if (previouslyMarkedForVision)
        {
            command.CommandText = "UPDATE RecordingActions SET DetectPerson=1";
            command.ExecuteNonQuery();
        }
        command.CommandText = "INSERT INTO DeviceRecordingActions (DeviceId, ActionId, Topic) VALUES (2, 'bell', $topic)";
        command.Parameters.AddWithValue("$topic", RecordingActionBinding.VisionMotion);
        command.ExecuteNonQuery();
        command.CommandText = File.ReadAllText(Path.Combine(scripts, "rollback.sql"));
        command.ExecuteNonQuery();
        command.CommandText = "SELECT Sound FROM RecordingActions";
        Assert.AreEqual("classic", command.ExecuteScalar());
        command.CommandText = "SELECT COUNT(*) FROM DeviceRecordingActions WHERE DeviceId=2";
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.CommandText = "SELECT Topic FROM DeviceRecordingActions WHERE DeviceId=1 AND ActionId='bell'";
        Assert.AreEqual("Camera/Motion", command.ExecuteScalar());
    }

    [TestMethod]
    [DataRow("http://192.168.0.110:8000")]
    [DataRow("http://10.0.0.10:8000")]
    [DataRow("http://172.16.0.10:8000")]
    [DataRow("http://172.31.0.10:8000")]
    public void VisionConnectionCanBeSavedAndLoadedWithAPrivateIPv4Origin(string url)
    {
        Assert.AreEqual(url + "/", Open().SaveVision(url, new string('a', 32)));
        var reopened = Open();
        Assert.AreEqual(url + "/", reopened.VisionUrl());
        Assert.IsNotNull(reopened.Vision());
    }

    [TestMethod]
    [DataRow("http://172.15.0.10:8000")]
    [DataRow("http://172.32.0.10:8000")]
    [DataRow("http://169.254.169.254:8000")]
    [DataRow("http://192.168.0.110:8000/detect")]
    public void VisionRejectsHttpOutsideAllowedOrigins(string url)
    {
        Assert.ThrowsExactly<InvalidDataException>(() => VisionClient.Endpoint(url));
    }

    [TestMethod]
    public async Task PersonDetectionSharesTheCameraThresholdAndDistinguishesMatchesFromFailures()
    {
        var store = Open();
        const string topic = RecordingActionBinding.VisionMotion;
        var device = store.Save(null, "Front", "RTSP", "rtsp://192.168.1.20/live", "", "");
        var onvif = store.Save(null, "Other", "ONVIF", "192.168.1.21", "admin", "code");
        store.SaveVision("http://homeapp-vision:8000", new string('a', 32));
        Assert.ThrowsExactly<InvalidDataException>(() => store.SaveVision("http://remote.example", new string('b', 32)));
        var side = store.Save(null, "Side", "RTSP", "rtsp://192.168.1.22/live", "", "");
        Assert.ThrowsExactly<InvalidDataException>(() => store.SavePersonConfidence(onvif, 60));
        Assert.ThrowsExactly<InvalidDataException>(() => store.SavePersonConfidence(device, 9));
        Assert.ThrowsExactly<InvalidDataException>(() => store.SavePersonConfidence(device, 101));
        store.SaveRecordingAction(null, "Bell", "", "", new("classic", 80));
        store.SaveRecordingAction(null, "Show", "", "", dashboardSeconds: 10);
        var bindings = store.RecordingActions().Select(a => new RecordingActionBinding(a.Id, topic)).ToArray();
        store.AssignRecordingActions(device, bindings);
        store.AssignRecordingActions(side, bindings);
        store.SavePersonConfidence(device, 75);
        var reopened = Open();
        Assert.AreEqual("http://homeapp-vision:8000/", reopened.VisionUrl());
        Assert.IsNotNull(reopened.Vision());
        Assert.ThrowsExactly<CryptographicException>(() => Open("Other").Vision());
        var camera = reopened.List().Single(d => d.Id == device);
        Assert.AreEqual(60, reopened.List().Single(d => d.Id == side).PersonConfidence);
        Assert.AreEqual(75, camera.PersonConfidence);
        List<string> events = [];
        VisionDetection[]? result = null;
        var calls = 0;
        using var monitor = new RtspVisionMonitor(camera, reopened.RecordingActionBindings(device),
            VideoFrame.Connection(camera.Endpoint, null), NullLogger<MotionRecorder>.Instance,
            _ => throw new InvalidOperationException(), (_, _) => { calls++; return Task.FromResult(result); },
            binding => events.Add(binding.Sound?.Key ?? "dashboard"), Assert.Fail, (_, _) => { });
        var start = DateTimeOffset.UtcNow;
        foreach (var (label, score, match) in new[] { ("dog", .99, false), ("person", .74, false),
            ("person", .75, true), ("", 0, false), ("person", .80, false), ("cat", .95, false), ("person", .95, true) })
        {
            events.Clear();
            calls = 0;
            result = label == "" ? null : [new(label, score, [1, 2, 3, 4])];
            await monitor.AcceptAsync(new(true, [1]), start, CancellationToken.None);
            await monitor.AcceptAsync(new(false, [2]), start.AddMilliseconds(1999), CancellationToken.None);
            Assert.AreEqual(1, calls);
            CollectionAssert.AreEquivalent(match ? new[] { "classic", "dashboard" } : Array.Empty<string>(), events);
            start = start.AddSeconds(2);
        }
    }

    [TestMethod]
    public async Task VisionServiceFailuresKeepDiagnosticsFreeOfTokensAndResponseBodies()
    {
        var store = Open();
        var device = store.Save(null, "Front", "RTSP", "rtsp://192.168.1.20/live", "", "");
        var token = Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        var status = 503;
        app.MapPost("/detect", async context =>
        {
            if (context.Request.Headers.Authorization != $"Bearer {token}" || context.Request.ContentType != "image/jpeg")
            {
                context.Response.StatusCode = 401;
                return;
            }
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync("private response"u8.ToArray());
        });
        await app.StartAsync();
        store.SaveVision(app.Urls.Single(), token);
        var configuration = new MonitoringConfiguration(root.FullName);
        using var uploads = new RecordingActionUploads(store, configuration, NullLogger<RecordingActionUploads>.Instance,
            NullLogger<BlobRecordingUploader>.Instance);
        using var monitoring = new DeviceMonitoring(store, configuration, NullLogger<DoorbellMonitor>.Instance,
            NullLogger<MotionRecorder>.Instance, uploads);
        Task<VisionDetection[]?> Detect() => monitoring.DetectAsync(device,
            _ => Task.FromResult<byte[]>([0xff, 0xd8, 0xff, 0xff, 0xd9]), CancellationToken.None);
        Assert.IsNull(await Detect());
        StringAssert.Contains(store.Logs(device).First().Label, "ServiceUnavailable");
        status = 200;
        Assert.IsNull(await Detect());
        StringAssert.Contains(store.Logs(device).First().Label, "JsonException");
        await app.StopAsync();
        Assert.IsNull(await Detect());
        StringAssert.Contains(store.Logs(device).First().Label, "HttpRequestException");
        foreach (var log in store.Logs(device))
        {
            Assert.IsFalse(log.Label.Contains(token));
            Assert.IsFalse(log.Label.Contains("private response"));
        }
    }

    [TestMethod]
    public void MalformedVisionResultsAreNotNegativeDetections()
    {
        Assert.IsEmpty(VisionClient.Parse("""{"detections":[],"inferenceMs":0}"""u8.ToArray()));
        Assert.ThrowsExactly<InvalidDataException>(() => VisionClient.Parse("""{"inferenceMs":4}"""u8.ToArray()));
        Assert.ThrowsExactly<System.Text.Json.JsonException>(() => VisionClient.Parse("""{"detections":[]}"""u8.ToArray()));
        Assert.ThrowsExactly<InvalidDataException>(() => VisionClient.Parse(
            """{"detections":[{"label":"car","confidence":1.2,"box":[1,2,3,4]}],"inferenceMs":5}"""u8.ToArray()));
        Assert.ThrowsExactly<InvalidDataException>(() => VisionClient.Parse(
            """{"detections":[{"label":"dog","confidence":0.9,"box":[5,1,3,4]}],"inferenceMs":5}"""u8.ToArray()));
    }

    /// <summary>Motion end rearms the alert immediately, with a fallback for active-only cameras.</summary>
    [TestMethod]
    public void GivenMotionBurst_WhenEventsRepeat_PlaysOnceUntilEndOrMissingEndTimeout()
    {
        var trigger = new DeviceMonitoring.BrowserActionTrigger(new(Guid.NewGuid(), "Camera/Motion")
            { Sound = new("classic", 80), DurationSeconds = 1 });
        var now = DateTimeOffset.UtcNow;
        var message = XElement.Parse("""
            <NotificationMessage xmlns:tt="http://www.onvif.org/ver10/schema">
              <Topic>Camera/Motion</Topic>
              <tt:Message PropertyOperation="Initialized"><tt:Data><tt:SimpleItem Name="IsMotion" Value="true"/></tt:Data></tt:Message>
            </NotificationMessage>
            """);
        Assert.IsFalse(trigger.ShouldRun(now, message));
        message.Descendants(OnvifClient.Schema + "Message").Single().SetAttributeValue("PropertyOperation", "Changed");
        Assert.IsTrue(trigger.ShouldRun(now, message));
        Assert.IsFalse(trigger.ShouldRun(now.AddSeconds(29), message));
        Assert.IsTrue(trigger.ShouldRun(now.AddSeconds(59), message));
        var state = message.Descendants(OnvifClient.Schema + "SimpleItem").Single();
        state.SetAttributeValue("Value", "false");
        Assert.IsFalse(trigger.ShouldRun(now.AddSeconds(60), message));
        state.SetAttributeValue("Value", "true");
        Assert.IsTrue(trigger.ShouldRun(now.AddSeconds(61), message));
        Assert.IsFalse(trigger.ShouldRun(now.AddSeconds(120), message));
    }

    [TestMethod]
    [DataRow("Camera/Motion", "false", true)]
    [DataRow("Camera/Motion", "true", false)]
    [DataRow("Other/Motion", "false", false)]
    public void GivenMotionEndWasPreviouslyReported_WhenSubscriptionRestarts_OnlyMatchingIdleStateRearms(
        string snapshotTopic, string snapshotState, bool playsAfterRecovery)
    {
        var trigger = new DeviceMonitoring.BrowserActionTrigger(new(Guid.NewGuid(), "Camera/Motion")
            { Sound = new("classic", 80), DurationSeconds = 1 });
        var now = DateTimeOffset.UtcNow;
        var message = XElement.Parse("""
            <NotificationMessage xmlns:tt="http://www.onvif.org/ver10/schema">
              <Topic>Camera/Motion</Topic>
              <tt:Message PropertyOperation="Changed"><tt:Data><tt:SimpleItem Name="IsMotion" Value="false"/></tt:Data></tt:Message>
            </NotificationMessage>
            """);
        var operation = message.Descendants(OnvifClient.Schema + "Message").Single();
        var state = message.Descendants(OnvifClient.Schema + "SimpleItem").Single();
        Assert.IsFalse(trigger.ShouldRun(now, message));
        state.SetAttributeValue("Value", "true");
        Assert.IsTrue(trigger.ShouldRun(now.AddSeconds(1), message));

        message.Element("Topic")!.Value = snapshotTopic;
        operation.SetAttributeValue("PropertyOperation", "Initialized");
        state.SetAttributeValue("Value", snapshotState);
        Assert.IsFalse(trigger.ShouldRun(now.AddSeconds(45), message));

        message.Element("Topic")!.Value = "Camera/Motion";
        operation.SetAttributeValue("PropertyOperation", "Changed");
        state.SetAttributeValue("Value", "true");
        Assert.AreEqual(playsAfterRecovery, trigger.ShouldRun(now.AddSeconds(46), message));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SharedActionUsesEachCamerasTriggerAfterReopen(bool previouslyMarkedForVision)
    {
        const string sas = "https://example.blob.core.windows.net/clips?sr=c&sig=fake";
        var store = Open();
        var front = store.Save(null, "Front", "ONVIF", "192.168.1.20", "admin", "code");
        var back = store.Save(null, "Back", "ONVIF", "192.168.1.21", "admin", "code");
        var rtsp = store.Save(null, "Side", "RTSP", "rtsp://192.168.1.22/live", "", "");
        const string alarm = "Camera/Alarm", motion = "Camera/Motion";
        store.Append(front, new("Event", DateTimeOffset.Now, $"{alarm} Changed", Topic: alarm));
        store.Append(back, new("Event", DateTimeOffset.Now, $"{motion} Changed", Topic: motion));
        store.SaveRecordingAction(null, "Archive", sas, "");
        var id = store.RecordingActions().Single().Id;
        if (previouslyMarkedForVision)
        {
            using var connection = new SqliteConnection($"Data Source={Path.Combine(root.FullName, "devices.db")}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE RecordingActions SET DetectPerson=1";
            command.ExecuteNonQuery();
        }
        store.AssignRecordingActions(front, [new(id, alarm, 75)]);
        store.AssignRecordingActions(back, [new(id, motion)]);
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.AssignRecordingActions(rtsp, [new(id, alarm)]));
        store.AssignRecordingActions(rtsp, [new(id, RecordingActionBinding.VisionMotion, 45)]);
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.AssignRecordingActions(front, [new(id, RecordingActionBinding.VisionMotion)]));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.AssignRecordingActions(front, [new(id, motion)]));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.AssignRecordingActions(front, [new(Guid.NewGuid(), alarm)]));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.AssignRecordingActions(front, [new(id, alarm, 0)]));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.AssignRecordingActions(front, [new(id, alarm, 3601)]));
        store.SaveRecordingAction(id, "Archive", "", "/front/archive/");

        var reopened = Open();
        Assert.AreEqual(new RecordingActionBinding(id, alarm, 75), reopened.RecordingActionBindings(front).Single());
        Assert.AreEqual(new RecordingActionBinding(id, motion, 30), reopened.RecordingActionBindings(back).Single());
        Assert.AreEqual(new RecordingActionBinding(id, RecordingActionBinding.VisionMotion, 45), reopened.RecordingActionBindings(rtsp).Single());
        var action = reopened.RecordingActions().Single();
        Assert.AreEqual("front/archive/", action.Prefix);
        Assert.AreEqual(sas, reopened.ActionSas(action).AbsoluteUri);
        Assert.IsFalse(action.ProtectedSas.Contains("sig=fake"));
        reopened.AssignRecordingActions(front, []);
        Assert.AreEqual(0, reopened.RecordingActionBindings(front).Count);
        Assert.AreEqual(motion, reopened.RecordingActionBindings(back).Single().Topic);
        Assert.AreEqual(RecordingActionBinding.VisionMotion, reopened.RecordingActionBindings(rtsp).Single().Topic);
    }

    [TestMethod]
    public void GivenDeviceWithLogsAndSharedAction_WhenDeleted_OnlyItsLiveDataIsRemoved()
    {
        var store = Open();
        var other = store.Save(null, "Back", "ONVIF", "192.168.1.21", "admin", "code");
        var id = store.Save(null, "Front", "ONVIF", "192.168.1.20", "admin", "code");
        var device = store.List().Single(item => item.Id == id);
        const string topic = "Camera/Motion";
        var now = DateTimeOffset.UtcNow;
        store.Append(id, new("Connection", now, "Connected"));
        store.Append(id, new("Motion", now, "Motion detected"));
        store.Append(id, new("Event", now, "Motion changed", Topic: topic));
        store.Append(other, new("Event", now, "Motion changed", Topic: topic));
        store.SaveRecordingAction(null, "Chime", "", "", new("classic", 80));
        var action = store.RecordingActions().Single();
        var binding = new RecordingActionBinding(action.Id, topic);
        store.AssignRecordingActions(id, [binding]);
        store.AssignRecordingActions(other, [binding]);

        var refreshes = 0;
        store.DevicesChanged += () =>
        {
            Assert.AreEqual(other, store.List().Single().Id);
            refreshes++;
        };
        store.Delete(device);
        Assert.ThrowsExactly<InvalidDataException>(() => store.Delete(device));
        Assert.AreEqual(1, refreshes);

        var reopened = Open();
        Assert.AreEqual(other, reopened.List().Single().Id);
        Assert.AreEqual(0, reopened.Logs(id).Count);
        Assert.AreEqual(0, reopened.ObservedEventTopics(id).Count);
        Assert.AreEqual(0, reopened.RecordingActionBindings(id).Count);
        Assert.AreEqual(topic, reopened.ObservedEventTopics(other).Single());
        Assert.AreEqual("Motion changed", reopened.Logs(other).Single().Label);
        Assert.AreEqual(binding, reopened.RecordingActionBindings(other).Single() with { Sound = null });
        Assert.AreEqual(action, reopened.RecordingActions().Single());

        var replacement = reopened.Save(null, "Replacement", "RTSP", "rtsp://192.168.1.22/live", "", "");
        Assert.AreNotEqual(id, replacement);
        Assert.ThrowsExactly<SqliteException>(() => store.Append(id, new("Connection", now, "Late log")));
        Assert.AreEqual(0, reopened.Logs(replacement).Count);
    }

    [TestMethod]
    public void GivenStaleDevice_WhenDeleted_PreservesNewerEdit()
    {
        var store = Open();
        store.Save(null, "Front", "RTSP", "rtsp://192.168.1.20/live", "", "");
        var stale = store.List().Single();
        store.Save(stale, "Renamed", stale.Protocol, stale.Endpoint.AbsoluteUri, "", "");

        Assert.ThrowsExactly<InvalidDataException>(() => store.Delete(stale));
        Assert.AreEqual("Renamed", store.List().Single().Name);
        store.Delete(store.List().Single());
        Assert.AreEqual(0, store.List().Count);
    }

    [TestMethod]
    [DataRow(null, "main-profile")]
    [DataRow("main-profile", null)]
    [DataRow("main-profile", "other-profile")]
    public void GivenStaleDevice_WhenDeleted_PreservesNewerDefaultStream(string? previous, string? next)
    {
        var store = Open();
        store.Save(null, "Front", "ONVIF", "192.168.1.20", "admin", "secret");
        if (previous != null)
            store.SaveDefaultStream(store.List().Single(), previous);
        var stale = store.List().Single();
        store.SaveDefaultStream(stale, next);

        Assert.ThrowsExactly<InvalidDataException>(() => store.Delete(stale));
        var current = store.List().Single();
        Assert.AreEqual(next, current.DefaultStreamToken);
        store.Delete(current);
        Assert.AreEqual(0, store.List().Count);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void GivenDifferentIdCounters_WhenRestored_DoesNotReuseAnIdFromEitherDatabase(bool olderBackup)
    {
        var store = Open();
        const string endpoint = "rtsp://192.168.1.20/live";
        var firstId = store.Save(null, "First", "RTSP", endpoint, "", "");
        var backup = Path.Combine(root.FullName, "backup.db");
        if (olderBackup) store.Snapshot(backup);
        var retiredId = store.Save(null, "Retired", "RTSP", endpoint, "", "");
        store.Delete(store.List().Single(device => device.Id == retiredId));
        if (!olderBackup)
        {
            store.Snapshot(backup);
            store = new DeviceStore(Path.Combine(root.FullName, "replacement.db"),
                DataProtectionProvider.Create(root).CreateProtector("TestDevices"));
            store.Initialize();
        }

        store.Restore(backup);
        Assert.AreEqual(firstId, store.List().Single().Id);
        var newId = store.Save(null, "New", "RTSP", endpoint, "", "");
        Assert.IsTrue(newId > retiredId, $"New device ID {newId} must be greater than retired ID {retiredId}.");
        Assert.ThrowsExactly<SqliteException>(() => store.Append(retiredId, new("Connection", DateTimeOffset.UtcNow, "Late log")));
        Assert.AreEqual(0, store.Logs(newId).Count);
    }

    [TestMethod]
    public void GivenNotifications_WhenHistoryIsCleared_OnlyDistinctValidTopicsRemainForTheDevice()
    {
        var store = Open();
        var front = store.Save(null, "Front", "ONVIF", "192.168.1.20", "admin", "code");
        var back = store.Save(null, "Back", "ONVIF", "192.168.1.21", "admin", "code");
        var result = XElement.Parse("""
            <Response xmlns:tt="http://www.onvif.org/ver10/schema">
              <NotificationMessage><Topic>tns1:Camera/Alarm</Topic><tt:Message PropertyOperation="Initialized"/></NotificationMessage>
              <NotificationMessage><Topic>tns1:Camera/Alarm</Topic><tt:Message PropertyOperation="Changed"/></NotificationMessage>
              <NotificationMessage><Topic>tns1:Camera/Motion</Topic></NotificationMessage>
              <NotificationMessage><Topic>http://private-value</Topic></NotificationMessage>
              <NotificationMessage/>
            </Response>
            """);
        foreach (var log in DeviceMonitoring.Notifications(result)) store.Append(front, log);
        store.Clear(front, "Event");

        var reopened = Open();
        Assert.AreEqual(0, reopened.Logs(front).Count(entry => entry.Kind == "Event"));
        CollectionAssert.AreEqual(new[] { "tns1:Camera/Alarm", "tns1:Camera/Motion" }, reopened.ObservedEventTopics(front));
        Assert.AreEqual(0, reopened.ObservedEventTopics(back).Count);
    }

    /// <summary>Checks that the initial migration can be undone and reapplied on a populated database.</summary>
    [TestMethod]
    public void GivenInitialSchema_WhenRolledBack_CanReapplyMigration()
    {
        var (migrations, initial) = CopyInitialMigration();
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        connection.Open();
        SchemaInitializer.Initialize(connection, migrations);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Devices (Id, DisplayName, Protocol, Endpoint, Username, ProtectedPassword)
            VALUES (1, 'Front', 'ONVIF', 'http://192.168.1.20/', 'admin', 'protected');
            INSERT INTO RecordingActions (Id, Name, ProtectedSas, Prefix)
            VALUES ('alarm', 'Alarm', 'protected', '');
            INSERT INTO DeviceRecordingActions (DeviceId, ActionId, Topic) VALUES (1, 'alarm', 'Camera/Alarm');
            """;
        command.ExecuteNonQuery();

        using (var transaction = connection.BeginTransaction())
        {
            command.Transaction = transaction;
            command.CommandText = File.ReadAllText(Path.Combine(initial, "rollback.sql"));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        command.Transaction = null;
        command.CommandText = "SELECT COUNT(*) FROM SchemaMigrations";
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'table' AND name <> 'SchemaMigrations'";
        Assert.AreEqual(0L, command.ExecuteScalar());

        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = "SELECT Version FROM SchemaMigrations";
        Assert.AreEqual(Path.GetFileName(initial), command.ExecuteScalar());
        command.CommandText = "SELECT COUNT(*) FROM DeviceRecordingActions";
        Assert.AreEqual(0L, command.ExecuteScalar());
    }

    [TestMethod]
    public void GivenExistingDatabase_WhenUpgraded_AllocatesAboveThePreviousHighestDeviceId()
    {
        var (migrations, _) = CopyInitialMigration();
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(root.FullName, "devices.db")};Foreign Keys=True"))
        {
            connection.Open();
            SchemaInitializer.Initialize(connection, migrations);
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Devices (Id, DisplayName, Protocol, Endpoint, Username, ProtectedPassword)
                VALUES (42, 'Front', 'ONVIF', 'http://192.168.1.20/', 'admin', 'protected');
                INSERT INTO DeviceLogs (DeviceId, Kind, Received, Label, Details)
                VALUES (42, 'Connection', 0, 'Connected', '');
                """;
            command.ExecuteNonQuery();
        }

        var store = Open();
        var existing = store.List().Single();
        Assert.AreEqual(42L, existing.Id);
        Assert.AreEqual("Connected", store.Logs(existing.Id).Single().Label);
        Assert.AreEqual(new DashboardSettings(null, 30), store.GetDashboardSettings());
        store.Delete(existing);
        Assert.IsTrue(Open().Save(null, "New", "RTSP", "rtsp://192.168.1.21/live", "", "") > existing.Id);
    }

    [TestMethod]
    public void GivenReleaseSchema_WhenRolledBack_ReappliesAsOneMigrationWithoutLosingDevices()
    {
        const string release = "20261219224438";
        var (migrations, _) = CopyInitialMigration();
        CopyMigration(migrations, release);
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        connection.Open();
        SchemaInitializer.Initialize(connection, migrations);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Devices (Id, DisplayName, Protocol, Endpoint, Username, ProtectedPassword)
            VALUES (42, 'Front', 'ONVIF', 'http://192.168.1.20/', 'admin', 'protected');
            UPDATE DeviceIdSequence SET LastId = 50;
            UPDATE DashboardSettings SET MainDeviceId = 42, RotationSeconds = 45;
            """;
        command.ExecuteNonQuery();

        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            command.Transaction = transaction;
            command.CommandText = File.ReadAllText(Path.Combine(migrations, release, "rollback.sql"));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        command.Transaction = null;
        command.CommandText = "SELECT Version FROM SchemaMigrations";
        using (var history = command.ExecuteReader())
        {
            Assert.IsTrue(history.Read());
            Assert.AreEqual("20261219005321", history.GetString(0));
            Assert.IsFalse(history.Read());
        }
        command.CommandText = "SELECT DisplayName FROM Devices WHERE Id = 42";
        Assert.AreEqual("Front", command.ExecuteScalar());
        command.CommandText = "PRAGMA foreign_key_check";
        Assert.IsNull(command.ExecuteScalar());

        SchemaInitializer.Initialize(connection, migrations);
        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = "SELECT COUNT(*) FROM SchemaMigrations";
        Assert.AreEqual(2L, command.ExecuteScalar());
        command.CommandText = "SELECT LastId FROM DeviceIdSequence";
        Assert.AreEqual(42L, command.ExecuteScalar());
        command.CommandText = "SELECT RotationSeconds FROM DashboardSettings WHERE MainDeviceId IS NULL";
        Assert.AreEqual(30L, command.ExecuteScalar());
    }

    [TestMethod]
    public void GivenExistingDashboard_WhenWeatherMigrationIsAppliedAndRolledBack_KeepsCameraSettings()
    {
        const string weather = "20261220122500";
        var (migrations, _) = CopyInitialMigration();
        CopyMigration(migrations, "20261219224438");
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        connection.Open();
        SchemaInitializer.Initialize(connection, migrations);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE DashboardSettings SET RotationSeconds=45";
        command.ExecuteNonQuery();

        CopyMigration(migrations, weather);
        SchemaInitializer.Initialize(connection, migrations);
        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = "SELECT COUNT(*) FROM WeatherPreferences";
        Assert.AreEqual(0L, command.ExecuteScalar());

        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            command.Transaction = transaction;
            command.CommandText = File.ReadAllText(Path.Combine(migrations, weather, "rollback.sql"));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        command.Transaction = null;
        command.CommandText = "SELECT COUNT(*) FROM SchemaMigrations WHERE Version=$weather";
        command.Parameters.AddWithValue("$weather", weather);
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name='WeatherPreferences'";
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.CommandText = "SELECT RotationSeconds FROM DashboardSettings";
        Assert.AreEqual(45L, command.ExecuteScalar());
    }

    [TestMethod]
    public void GivenSavedWeather_WhenRotationMigrationIsAppliedAndRolledBack_PreservesExistingPreferences()
    {
        const string rotation = "20261220131834";
        var (migrations, _) = CopyInitialMigration();
        CopyMigration(migrations, "20261219224438");
        CopyMigration(migrations, "20261220122500");
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        connection.Open();
        SchemaInitializer.Initialize(connection, migrations);
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO WeatherPreferences (Singleton, Enabled, Zip, City, State, Latitude, Longitude, TimeZone,
                Celsius, KilometersPerHour, ForecastDays, ShowAlerts)
            VALUES (1, 1, '02108', 'Boston', 'Massachusetts', 42.35, -71.05, 'America/New_York', 1, 0, 2, 1);
            """;
        command.ExecuteNonQuery();

        var scripts = CopyMigration(migrations, rotation);
        SchemaInitializer.Initialize(connection, migrations);
        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = "SELECT AdditionalForecastHours || '/' || ForecastRotationSeconds FROM WeatherPreferences";
        Assert.AreEqual("5/15", command.ExecuteScalar());
        command.CommandText = "UPDATE WeatherPreferences SET AdditionalForecastHours=10, ForecastRotationSeconds=25";
        command.ExecuteNonQuery();

        using (var transaction = connection.BeginTransaction(deferred: false))
        {
            command.Transaction = transaction;
            command.CommandText = File.ReadAllText(Path.Combine(scripts, "rollback.sql"));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        command.Transaction = null;
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('WeatherPreferences') WHERE name IN ('AdditionalForecastHours', 'ForecastRotationSeconds')";
        Assert.AreEqual(0L, command.ExecuteScalar());
        command.CommandText = "SELECT Zip || '/' || Celsius || '/' || ForecastDays FROM WeatherPreferences";
        Assert.AreEqual("02108/1/2", command.ExecuteScalar());

        SchemaInitializer.Initialize(connection, migrations);
        command.CommandText = "SELECT AdditionalForecastHours || '/' || ForecastRotationSeconds FROM WeatherPreferences";
        Assert.AreEqual("5/15", command.ExecuteScalar());
    }

    private (string Root, string Initial) CopyInitialMigration()
    {
        var migrations = Path.Combine(root.FullName, "initial-migrations");
        return (migrations, CopyMigration(migrations, "20261219005321"));
    }

    private string CopyMigrationsBefore(string migration)
    {
        var migrations = root.CreateSubdirectory("Migrations").FullName;
        var packaged = Path.Combine(AppContext.BaseDirectory, "Migrations");
        foreach (var path in Directory.EnumerateDirectories(packaged))
        {
            var version = Path.GetFileName(path);
            if (string.CompareOrdinal(version, migration) < 0)
                CopyMigration(migrations, version);
        }
        return migrations;
    }

    private static string CopyMigration(string migrations, string version)
    {
        var initial = Directory.CreateDirectory(Path.Combine(migrations, version)).FullName;
        foreach (var script in new[] { "push.sql", "rollback.sql" })
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Migrations", version, script), Path.Combine(initial, script));
        return initial;
    }

    [TestMethod]
    [DataRow("Camera/Alarm", "Changed", true)]
    [DataRow("Camera/Alarm", "Initialized", false)]
    [DataRow("Camera/Alarm", "Deleted", false)]
    [DataRow("Camera/Alarm/Other", "Changed", false)]
    public void GivenExactTopic_WhenNotificationArrives_MatchesOnlyLiveEvents(string topic, string operation, bool triggers)
    {
        var message = new XElement("NotificationMessage", new XElement("Topic", topic),
            new XElement(OnvifClient.Schema + "Message", new XAttribute("PropertyOperation", operation)));
        Assert.AreEqual(triggers, DoorbellMonitor.MatchesTopic(message, "Camera/Alarm"));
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

    [TestMethod]
    [DataRow("ONVIF", "192.168.1.20", "RTSP", "rtsp://192.168.1.20/live")]
    [DataRow("RTSP", "rtsp://192.168.1.20/live", "ONVIF", "192.168.1.20")]
    public void GivenSavedCamera_WhenChangingProtocol_RejectsEdit(
        string originalProtocol, string originalAddress, string newProtocol, string newAddress)
    {
        var store = Open();
        store.Save(null, "Front", originalProtocol, originalAddress, "admin", "code");
        var device = store.List().Single();

        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.Save(device, "Front", newProtocol, newAddress, "admin", "new-code"));
        Assert.AreEqual(device, store.List().Single());
    }

    /// <summary>Verifies dashboard stream preferences survive restarts and unrelated device edits.</summary>
    [TestMethod]
    public void GivenOnvifDevice_WhenSavingDefaultStream_PersistsUntilCleared()
    {
        var store = Open();
        store.Save(null, "Door", "ONVIF", "192.168.1.20", "admin", "code");
        var automatic = store.List().Single();
        Assert.IsNull(automatic.DefaultStreamToken);

        store.SaveDefaultStream(automatic, "main-profile");
        Assert.ThrowsExactly<InvalidDataException>(() => store.SaveDefaultStream(automatic, "other-profile"));
        store.Save(automatic, "Porch", "ONVIF", "192.168.1.20", "admin", "");

        var reopened = Open();
        var saved = reopened.List().Single();
        Assert.AreEqual("main-profile", saved.DefaultStreamToken);
        reopened.SaveDefaultStream(saved, null);
        Assert.IsNull(Open().List().Single().DefaultStreamToken);
    }

    /// <summary>Verifies a profile token isn't carried over to a replacement camera.</summary>
    [TestMethod]
    public void GivenSavedDefaultStream_WhenEndpointChanges_RevertsToAutomatic()
    {
        var store = Open();
        store.Save(null, "Door", "ONVIF", "192.168.1.20", "admin", "code");
        var original = store.List().Single();
        store.SaveDefaultStream(original, "main-profile");

        store.Save(original, "Door", "ONVIF", "192.168.1.21", "admin", "new-code");

        Assert.IsNull(store.List().Single().DefaultStreamToken);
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
