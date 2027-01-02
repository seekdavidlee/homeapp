using System.Net;
using System.Security.Cryptography;
using System.Threading.Channels;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class HomeEnergyFeedTests
{
    private const string Address = "https://energy.test/home/";
    private const string Key = "test-energy-key";
    private const string Payload = """
        {
          "generatedAt":"2027-01-02T14:00:00Z",
          "thermostats":{"enabled":true,"error":null,"devices":[
            {"id":1,"name":"Downstairs","latest":{"observed":"2027-01-02T13:59:00Z","temperature":68,"unit":"F","humidity":40,"mode":"Heat","activity":"Heating","stale":false}},
            {"id":2,"name":"Upstairs","latest":null},
            {"id":3,"name":"Basement","latest":{"observed":"2027-01-02T13:59:00Z","temperature":19,"unit":"C","activity":"Idle","stale":true}}
          ]},
          "runtime":{"date":"2027-01-02","timeZone":"America/Chicago","devices":[
            {"id":1,"name":"Downstairs","total":{"heating":5.5,"cooling":0,"idle":12}},
            {"id":2,"name":"Upstairs","total":null}
          ]}
        }
        """;
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("HomeAppEnergyTests-");

    [TestCleanup]
    public void Cleanup() => root.Delete(recursive: true);

    [TestMethod]
    public async Task ShowsReadingsAndDistinguishesMissingAndStaleData()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var clock = new ScheduledClock(DateTimeOffset.Parse("2027-01-02T14:00:00Z"));
        using var handler = new EnergyHandler(Ok(), new(HttpStatusCode.ServiceUnavailable),
            new(HttpStatusCode.OK) { Content = new StringContent("{}") }, Ok());
        var store = Open();
        store.SaveHomeEnergyPreferences(Address, Key, "1", enabled: true, removeKey: false);
        using var feed = new HomeEnergyFeed(store, handler, clock, NullLogger<HomeEnergyFeed>.Instance);
        var updates = Observe(feed);
        await feed.StartAsync(token);
        try
        {
            Assert.IsNull((await updates.ReadAsync(token)).Thermostats);
            var initial = await updates.ReadAsync(token);
            Assert.IsNotNull(initial.Thermostats);
            var readings = await Render<DashboardThermostats>(feed);
            StringAssert.Contains(readings, "68°F");
            StringAssert.Contains(readings, "Indoor humidity: 40%");
            StringAssert.Contains(readings, "Activity: Heating");
            StringAssert.Contains(readings, "Activity: Not heating or cooling");
            StringAssert.Contains(readings, "Indoor temperature unavailable");
            StringAssert.Contains(readings, ">Stale</span>");
            Assert.IsFalse(feed.IsStale(initial.Thermostats.Devices[0].Latest!, initial));

            for (var i = 0; i < 2; i++)
            {
                await clock.Tick(TimeSpan.FromMinutes(1), token);
                var failed = await updates.ReadAsync(token);
                Assert.IsTrue(failed.RefreshFailed);
                Assert.AreSame(initial.Thermostats, failed.Thermostats);
                Assert.IsTrue(feed.IsStale(initial.Thermostats.Devices[0].Latest!, failed));
            }
            StringAssert.Contains(await Render<DashboardThermostats>(feed), "Showing stale readings");
            await clock.Tick(TimeSpan.FromMinutes(1), token);
            Assert.IsFalse((await updates.ReadAsync(token)).RefreshFailed);

            store.SaveHomeEnergyPreferences(Address, "replacement-key", "1", enabled: true, removeKey: false);
            Assert.IsNull((await updates.ReadAsync(token)).Thermostats);
            Assert.IsTrue((await updates.ReadAsync(token)).RefreshFailed);
            StringAssert.Contains(await Render<DashboardThermostats>(feed), "No thermostat readings are available.");
            store.SaveHomeEnergyPreferences(Address, null, "1", enabled: false, removeKey: false);
            var disabled = await updates.ReadAsync(token);
            Assert.IsFalse(disabled.Enabled);
            Assert.IsNull(disabled.Thermostats);
        }
        finally { await feed.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    public async Task ReadingBecomesStaleBetweenPolls()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2027-01-02T14:00:00Z"));
        using var handler = new EnergyHandler(Ok());
        var store = Open();
        store.SaveHomeEnergyPreferences(Address, Key, "120", enabled: true, removeKey: false);
        using var feed = new HomeEnergyFeed(store, handler, clock, NullLogger<HomeEnergyFeed>.Instance);
        var updates = Observe(feed);
        await feed.StartAsync(deadline.Token);
        try
        {
            await updates.ReadAsync(deadline.Token);
            var snapshot = await updates.ReadAsync(deadline.Token);
            var reading = snapshot.Thermostats!.Devices[0].Latest!;
            clock.Advance(TimeSpan.FromMinutes(4.5));
            Assert.IsFalse(feed.IsStale(reading, snapshot));
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.IsTrue(feed.IsStale(reading, snapshot));
            CollectionAssert.AreEqual(new[] { Key }, handler.Keys.ToArray());
        }
        finally { await feed.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    public async Task SuccessfulConnectionTestSavesSettingsAndStartsPollingWithoutEchoingTheKey()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var store = Open();
        using var handler = new EnergyHandler(Ok(), Ok());
        await using var services = new ServiceCollection().AddLogging().AddSingleton(store)
            .AddSingleton(TimeProvider.System).AddSingleton<IHttpClientFactory>(handler).AddSingleton<HomeEnergyFeed>()
            .BuildServiceProvider();
        var feed = services.GetRequiredService<HomeEnergyFeed>();
        var updates = Observe(feed);
        await feed.StartAsync(deadline.Token);
        Assert.IsFalse((await updates.ReadAsync(deadline.Token)).Enabled);
        await using var renderer = new DashboardWeatherTests.InteractiveRenderer(services);
        var page = await renderer.StartAsync<HomeEnergyPreferences>();
        await renderer.InputAsync(page, "onchange", "type", "url", Address);
        await renderer.InputAsync(page, "oninput", "type", "password", Key);
        await renderer.InputAsync(page, "onchange", "type", "number", "3");
        await renderer.ClickAsync(page, "test-connection");
        Assert.IsTrue(await renderer.HasTextAsync(page, "Settings saved and Home Energy polling enabled."));
        Assert.AreEqual((new HomeEnergySettings(new(Address), true, 3, true), Key), Open().GetHomeEnergySource());
        Assert.IsFalse(await renderer.HasAttributeAsync(page, "value", Key));
        Assert.IsFalse(await renderer.HasTextAsync(page, Key));
        Assert.IsTrue((await updates.ReadAsync(deadline.Token)).Enabled);
        Assert.IsNotNull((await updates.ReadAsync(deadline.Token)).Thermostats);
        CollectionAssert.AreEqual(new[] { Key, Key }, handler.Keys.ToArray());

        await renderer.InputAsync(page, "onchange", "role", "switch", false);
        await renderer.SubmitAsync(page);
        Assert.IsFalse(store.GetHomeEnergyPreferences().Enabled);
        Assert.AreEqual(Key, store.GetHomeEnergyKeyFor(new(Address)));
        Assert.IsFalse((await updates.ReadAsync(deadline.Token)).Enabled);
        await feed.StopAsync(deadline.Token);

        Assert.ThrowsExactly<InvalidDataException>(() => store.GetHomeEnergyKeyFor(new("https://different.test/")));
        using var connection = new SqliteConnection($"Data Source={Path.Combine(root.FullName, "devices.db")};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ProtectedKey FROM HomeEnergyPreferences";
        Assert.IsFalse(((string)command.ExecuteScalar()!).Contains(Key, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task RejectedConnectionTestDoesNotReplaceSavedKeyOrEnablePolling()
    {
        var store = Open();
        store.SaveHomeEnergyPreferences(Address, Key, "3", enabled: false, removeKey: false);
        using var handler = new EnergyHandler(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var feed = new HomeEnergyFeed(store, handler, TimeProvider.System, NullLogger<HomeEnergyFeed>.Instance);

        var failure = await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            feed.TestAndEnableAsync(Address, "rejected-key", "10", CancellationToken.None));
        Assert.AreEqual(HttpStatusCode.Unauthorized, failure.StatusCode);
        Assert.AreEqual(new HomeEnergySettings(new(Address), true, 3, false), store.GetHomeEnergyPreferences());
        Assert.AreEqual(Key, store.GetHomeEnergyKeyFor(new(Address)));
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow("rotated-key", false)]
    [DataRow(null, true)]
    public async Task SuccessfulConnectionTestDoesNotUndoConcurrentSettingsChange(string? replacement, bool remove)
    {
        var store = Open();
        store.SaveHomeEnergyPreferences(Address, Key, "3", enabled: true, removeKey: false);
        using var handler = new EnergyHandler(Ok())
        {
            BeforeResponse = () => Open().SaveHomeEnergyPreferences(Address, replacement, "3",
                enabled: false, removeKey: remove)
        };
        using var feed = new HomeEnergyFeed(store, handler, TimeProvider.System, NullLogger<HomeEnergyFeed>.Instance);

        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            feed.TestAndEnableAsync(Address, null, "10", CancellationToken.None));
        StringAssert.Contains(error.Message, "test again");
        Assert.AreEqual(new HomeEnergySettings(new(Address), !remove, 3, false), store.GetHomeEnergyPreferences());
        if (!remove) Assert.AreEqual(replacement ?? Key, store.GetHomeEnergyKeyFor(new(Address)));
    }

    [TestMethod]
    [DataRow("[]")]
    [DataRow("""[{"id":1,"name":"Downstairs","latest":null}]""")]
    public async Task FailedRefreshWithoutCachedReadingsDoesNotClaimTheyAreStale(string devices)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var clock = new ScheduledClock(DateTimeOffset.Parse("2027-01-02T14:00:00Z"));
        using var handler = new EnergyHandler(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$$"""
                {"generatedAt":"2027-01-02T14:00:00Z","thermostats":{"enabled":true,"devices":{{{devices}}} }}
                """)
        }, new(HttpStatusCode.ServiceUnavailable));
        var store = Open();
        store.SaveHomeEnergyPreferences(Address, Key, "1", enabled: true, removeKey: false);
        using var feed = new HomeEnergyFeed(store, handler, clock, NullLogger<HomeEnergyFeed>.Instance);
        var updates = Observe(feed);
        await feed.StartAsync(token);
        try
        {
            await updates.ReadAsync(token);
            Assert.IsNotNull((await updates.ReadAsync(token)).Thermostats);
            await clock.Tick(TimeSpan.FromMinutes(1), token);
            Assert.IsTrue((await updates.ReadAsync(token)).RefreshFailed);
            var html = await Render<DashboardThermostats>(feed);
            StringAssert.Contains(html, "No thermostat readings are available.");
            Assert.IsFalse(html.Contains("Showing stale readings", StringComparison.Ordinal));
        }
        finally { await feed.StopAsync(CancellationToken.None); }
    }

    [TestMethod]
    public void RestoreRequiresProtectionKeysEvenWhenPollingIsDisabled()
    {
        var store = Open();
        store.SaveHomeEnergyPreferences(Address, Key, "1", enabled: false, removeKey: false);
        var backup = Path.Combine(root.FullName, "backup.db");
        store.Snapshot(backup);
        store.SaveHomeEnergyPreferences(Address, null, "1", enabled: false, removeKey: true);

        var other = new DeviceStore(Path.Combine(root.FullName, "devices.db"),
            DataProtectionProvider.Create(root).CreateProtector("different-protection-purpose"));
        Assert.ThrowsExactly<CryptographicException>(() => other.Restore(backup));
        Assert.IsFalse(store.GetHomeEnergyPreferences().HasKey);

        store.Restore(backup);
        Assert.IsFalse(store.GetHomeEnergyPreferences().Enabled);
        Assert.AreEqual(Key, store.GetHomeEnergyKeyFor(new(Address)));
    }

    private DeviceStore Open()
    {
        var store = new DeviceStore(Path.Combine(root.FullName, "devices.db"),
            DataProtectionProvider.Create(root).CreateProtector("test-energy"));
        store.Initialize();
        return store;
    }

    private static HttpResponseMessage Ok() => new(HttpStatusCode.OK) { Content = new StringContent(Payload) };

    private static ChannelReader<HomeEnergyStatus> Observe(HomeEnergyFeed feed)
    {
        var channel = Channel.CreateUnbounded<HomeEnergyStatus>();
        feed.Changed += () => channel.Writer.TryWrite(feed.Status);
        return channel.Reader;
    }

    private static async Task<string> Render<T>(HomeEnergyFeed feed) where T : Microsoft.AspNetCore.Components.IComponent
    {
        await using var services = new ServiceCollection().AddLogging().AddSingleton(feed).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            WebUtility.HtmlDecode((await renderer.RenderComponentAsync<T>()).ToHtmlString()));
    }

    private sealed class EnergyHandler(params HttpResponseMessage[] responses) : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Queue<HttpResponseMessage> pending = new(responses);
        internal List<string?> Keys { get; } = [];
        internal Action? BeforeResponse { get; init; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual(new Uri(Address + "api/dashboard"), request.RequestUri);
            Assert.AreEqual("IntegrationKey", request.Headers.Authorization?.Scheme);
            Keys.Add(request.Headers.Authorization?.Parameter);
            BeforeResponse?.Invoke();
            return Task.FromResult(pending.TryDequeue(out var response) ? response : new(HttpStatusCode.ServiceUnavailable));
        }
    }
}
