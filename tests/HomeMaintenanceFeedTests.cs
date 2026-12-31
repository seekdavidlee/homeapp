using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class HomeMaintenanceFeedTests
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("HomeAppMaintenanceTests-");

    [TestCleanup]
    public void Cleanup() => root.Delete(recursive: true);

    [TestMethod]
    public async Task PollsAtStartupAndOnScheduleAndRetainsResultsUntilARefreshSucceeds()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var clock = new ScheduledClock(new DateTimeOffset(2027, 1, 25, 12, 0, 0, TimeSpan.Zero));
        var interval = TimeSpan.FromMinutes(2);
        var settings = new HomeMaintenanceSettings(new Uri("https://maintenance.test/"), "test-key", 2);
        var firstPage = new[]
        {
            new Activity("Later", "2027-01-30"),
            new Activity("Archived", "2027-01-25", true),
            new Activity("Past", "2027-01-24")
        }.Concat(Enumerable.Repeat(new Activity("Unscheduled", null), 97)).ToArray();
        using var handler = new ActivityHandler(
            (1, () => Page(1, 101, firstPage)),
            (2, () => Page(2, 101, new Activity("Today", "2027-01-25"))),
            (1, () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
            (1, () => Page(1, 1, new Activity("Bad date", "not-a-date"))),
            (1, () => Page(1, 0)),
            (1, () => Page(1, 1, new Activity("New", "2027-02-01"))));
        using var feed = new HomeMaintenanceFeed(OpenStore(), settings, handler, clock,
            NullLogger<HomeMaintenanceFeed>.Instance);
        var changes = Channel.CreateUnbounded<MaintenanceStatus>();
        feed.Changed += () => changes.Writer.TryWrite(feed.Status);

        await feed.StartAsync(token);
        try
        {
            Assert.IsTrue((await changes.Reader.ReadAsync(token)).Enabled);
            var initial = await changes.Reader.ReadAsync(token);
            Assert.IsFalse(initial.RefreshFailed);
            CollectionAssert.AreEqual(new[] { "Today", "Later" }, initial.Events?.Select(item => item.Name).ToArray());

            for (var failure = 0; failure < 2; failure++)
            {
                await clock.Tick(interval, token);
                var stale = await changes.Reader.ReadAsync(token);
                Assert.IsTrue(stale.RefreshFailed);
                Assert.AreSame(initial.Events, stale.Events);
            }

            await clock.Tick(interval, token);
            var empty = await changes.Reader.ReadAsync(token);
            Assert.IsFalse(empty.RefreshFailed);
            Assert.IsNotNull(empty.Events);
            Assert.HasCount(0, empty.Events);

            await clock.Tick(interval, token);
            var recovered = await changes.Reader.ReadAsync(token);
            Assert.IsFalse(recovered.RefreshFailed);
            Assert.AreEqual("New", recovered.Events?.Single().Name);
            Assert.AreEqual(0, handler.RemainingResponses);
        }
        finally
        {
            await feed.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task SavingSettingsStartsPollingImmediatelyAndRemovingKeyClearsTheTile()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var clock = new ScheduledClock(new DateTimeOffset(2027, 1, 25, 12, 0, 0, TimeSpan.Zero));
        using var handler = new ActivityHandler((1, () => Page(1, 1, new Activity("Filter", "2027-01-26"))));
        var store = OpenStore();
        var defaults = new HomeMaintenanceSettings();
        using var feed = new HomeMaintenanceFeed(store, defaults, handler, clock,
            NullLogger<HomeMaintenanceFeed>.Instance);
        var changes = Channel.CreateUnbounded<MaintenanceStatus>();
        feed.Changed += () => changes.Writer.TryWrite(feed.Status);

        await feed.StartAsync(token);
        try
        {
            Assert.IsFalse((await changes.Reader.ReadAsync(token)).Enabled);
            store.SaveHomeMaintenancePreferences(defaults, "https://maintenance.test", "test-key", "120", false);
            Assert.IsTrue((await changes.Reader.ReadAsync(token)).Enabled);
            Assert.AreEqual("Filter", (await changes.Reader.ReadAsync(token)).Events?.Single().Name);
            await clock.WaitForDelay(TimeSpan.FromMinutes(120), token);

            store.SaveHomeMaintenancePreferences(defaults, "https://maintenance.test", null, "120", true);
            var removed = await changes.Reader.ReadAsync(token);
            Assert.IsFalse(removed.Enabled);
            Assert.IsNull(removed.Events);
        }
        finally
        {
            await feed.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Verifies that a failed settings reload does not discard reminders for the same source.</summary>
    [TestMethod]
    public async Task SettingsReadFailureRetainsEventsUntilTheSameSourceRefreshesSuccessfully()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var clock = new ScheduledClock(new DateTimeOffset(2027, 1, 25, 12, 0, 0, TimeSpan.Zero));
        var interval = TimeSpan.FromMinutes(2);
        const string address = "https://maintenance.test";
        var defaults = new HomeMaintenanceSettings();
        using var handler = new ActivityHandler(
            (1, () => Page(1, 1, new Activity("Filter", "2027-01-26"))),
            (1, () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
            (1, () => Page(1, 1, new Activity("New", "2027-02-01"))));
        var store = OpenStore();
        store.SaveHomeMaintenancePreferences(defaults, address, "test-key", "2", false);
        using var feed = new HomeMaintenanceFeed(store, defaults, handler, clock,
            NullLogger<HomeMaintenanceFeed>.Instance);
        var changes = Channel.CreateUnbounded<MaintenanceStatus>();
        feed.Changed += () => changes.Writer.TryWrite(feed.Status);

        await feed.StartAsync(token);
        try
        {
            await changes.Reader.ReadAsync(token);
            var initial = await changes.Reader.ReadAsync(token);
            await clock.WaitForDelay(interval, token);

            using (var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(root.FullName, "devices.db"),
                    Pooling = false
                }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "UPDATE HomeMaintenancePreferences SET ProtectedKey = 'AAAA' WHERE Singleton = 1";
                command.ExecuteNonQuery();
            }
            store.SaveHomeMaintenancePreferences(defaults, address, null, "2", false);
            var stale = await changes.Reader.ReadAsync(token);
            Assert.IsTrue(stale.RefreshFailed);
            Assert.AreSame(initial.Events, stale.Events);
            await clock.WaitForDelay(TimeSpan.FromMinutes(HomeMaintenanceSettings.DefaultPollMinutes), token);

            store.SaveHomeMaintenancePreferences(defaults, address, "test-key", "2", false);
            var failedRefresh = await changes.Reader.ReadAsync(token);
            Assert.IsTrue(failedRefresh.RefreshFailed);
            Assert.AreSame(initial.Events, failedRefresh.Events);

            await clock.Tick(interval, token);
            var recovered = await changes.Reader.ReadAsync(token);
            Assert.IsFalse(recovered.RefreshFailed);
            Assert.AreEqual("New", recovered.Events?.Single().Name);
        }
        finally
        {
            await feed.StopAsync(CancellationToken.None);
        }
    }

    private DeviceStore OpenStore()
    {
        var store = new DeviceStore(Path.Combine(root.FullName, "devices.db"),
            DataProtectionProvider.Create(root).CreateProtector("TestDevices"));
        store.Initialize();
        return store;
    }

    private static HttpResponseMessage Page(int page, int totalCount, params Activity[] items) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(new { items, page, pageSize = 100, totalCount }) };

    private sealed record Activity(string Name, string? NextDueDate, bool IsArchived = false);

    private sealed class ActivityHandler(params (int Page, Func<HttpResponseMessage> Respond)[] responses)
        : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Queue<(int Page, Func<HttpResponseMessage> Respond)> pending = new(responses);
        internal int RemainingResponses => pending.Count;

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (page, respond) = pending.Dequeue();
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual($"https://maintenance.test/api/activities?page={page}&pageSize=100&includeArchived=false",
                request.RequestUri?.AbsoluteUri);
            Assert.AreEqual("IntegrationKey", request.Headers.Authorization?.Scheme);
            Assert.AreEqual("test-key", request.Headers.Authorization?.Parameter);
            return Task.FromResult(respond());
        }
    }
}
