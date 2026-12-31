using System.Net;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class HomeMaintenancePreferencesTests
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("HomeAppMaintenancePreferencesTests-");

    [TestCleanup]
    public void Cleanup() => root.Delete(recursive: true);

    [TestMethod]
    public async Task SettingsFormSavesAllFieldsAndNeverRendersTheSavedKey()
    {
        const string key = "test-key-not-for-rendering";
        const string address = "https://maintenance.test/";
        using var client = new HttpClient();
        var defaults = await Configuration.LoadAsync(Path.Combine(root.FullName, ".env"), _ => null, client);
        var store = OpenStore();
        await using var services = Register(store, defaults).BuildServiceProvider();
        await using var renderer = new DashboardWeatherTests.InteractiveRenderer(services);

        var page = await renderer.StartAsync<HomeMaintenancePreferences>();
        await renderer.InputAsync(page, "onchange", "type", "url", address);
        await renderer.InputAsync(page, "oninput", "type", "password", key);
        await renderer.InputAsync(page, "onchange", "type", "number", "120");
        await renderer.SubmitAsync(page);

        var saved = OpenStore().GetHomeMaintenanceSource(defaults.Maintenance);
        Assert.AreEqual(new Uri(address), saved.BaseUrl);
        Assert.AreEqual(120, saved.PollMinutes);
        Assert.AreEqual(key, saved.IntegrationKey);

        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = Path.Combine(root.FullName, "devices.db"), Pooling = false }
                .ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ProtectedKey FROM HomeMaintenancePreferences";
        var ciphertext = command.ExecuteScalar() as string;
        Assert.IsNotNull(ciphertext);
        Assert.IsFalse(ciphertext.Contains(key, StringComparison.Ordinal));

        await using var htmlRenderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await htmlRenderer.Dispatcher.InvokeAsync(async () =>
            (await htmlRenderer.RenderComponentAsync<HomeMaintenancePreferences>()).ToHtmlString());
        StringAssert.Contains(html, "A key is configured");
        Assert.IsFalse(html.Contains(key, StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(false, 200, """{"items":[{"name":"Filter","isArchived":false,"nextDueDate":"2027-01-26"}],"page":1,"pageSize":100,"totalCount":1}""",
        "Records checked: 1; total reported: 1.")]
    [DataRow(true, 200, """{"items":[],"page":1,"pageSize":100,"totalCount":0}""",
        "Records checked: 0; total reported: 0.")]
    [DataRow(false, 200, """{"items":[{"name":"Filter","isArchived":false,"nextDueDate":"incorrect"}],"page":1,"pageSize":100,"totalCount":1}""",
        "The Activities API returned an invalid due date.")]
    [DataRow(false, 200, "<html>Not the API</html>", "The Activities API did not return valid Activities JSON.")]
    [DataRow(false, 401, "Untrusted error body", "Home Maintenance rejected the key.")]
    public async Task TestsTheActivitiesPayloadWithoutSaving(bool useSavedKey, int status, string payload, string expected)
    {
        const string address = "https://maintenance.test/";
        const string key = "test-key-not-for-rendering";
        using var configurationClient = new HttpClient();
        var defaults = await Configuration.LoadAsync(Path.Combine(root.FullName, ".env"), _ => null, configurationClient);
        var store = OpenStore();
        if (useSavedKey) store.SaveHomeMaintenancePreferences(defaults.Maintenance, address, key, "15", false);
        using var handler = new ActivityHandler((HttpStatusCode)status, payload);
        await using var services = Register(store, defaults).AddSingleton<IHttpClientFactory>(handler).BuildServiceProvider();
        await using var renderer = new DashboardWeatherTests.InteractiveRenderer(services);

        var page = await renderer.StartAsync<HomeMaintenancePreferences>();
        if (!useSavedKey)
        {
            await renderer.InputAsync(page, "onchange", "type", "url", address);
            await renderer.InputAsync(page, "oninput", "type", "password", key);
        }
        await renderer.ClickAsync(page, "test-connection");

        Assert.IsTrue(await renderer.HasTextAsync(page, expected));
        Assert.IsFalse(await renderer.HasTextAsync(page, key));
        Assert.IsFalse(await renderer.HasTextAsync(page, payload));
        Assert.AreEqual(1, handler.Requests);
        Assert.AreEqual(useSavedKey, store.GetHomeMaintenancePreferences(defaults.Maintenance).HasKey);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ExistingKeyIsKeptForTheSameUrlButIsNotReusedForADifferentUrl(bool initiallySaved)
    {
        const string address = "https://maintenance.test/";
        const string key = "fixture-key";
        var defaults = new HomeMaintenanceSettings(new Uri(address), key);
        var store = OpenStore();
        if (initiallySaved) store.SaveHomeMaintenancePreferences(new(), address, key, "15", false);

        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.SaveHomeMaintenancePreferences(defaults, "https://other.test/", null, "30", false));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            store.GetHomeMaintenanceKeyFor(defaults, new Uri("https://other.test/")));
        Assert.AreEqual(new Uri(address), store.GetHomeMaintenanceSource(defaults).BaseUrl);

        store.SaveHomeMaintenancePreferences(defaults, address.TrimEnd('/'), null, "30", false);
        var source = store.GetHomeMaintenanceSource(defaults);
        Assert.AreEqual(key, source.IntegrationKey);
        Assert.AreEqual(30, source.PollMinutes);

        store.SaveHomeMaintenancePreferences(defaults, address, null, "30", true);
        Assert.IsNull(store.GetHomeMaintenanceSource(defaults).IntegrationKey);
    }

    private static IServiceCollection Register(DeviceStore store, Configuration configuration) =>
        new ServiceCollection().AddLogging().AddHttpClient().AddSingleton(store).AddSingleton(configuration)
            .AddSingleton(provider => new HomeMaintenanceFeed(store, configuration.Maintenance,
                provider.GetRequiredService<IHttpClientFactory>(), TimeProvider.System,
                provider.GetRequiredService<ILogger<HomeMaintenanceFeed>>()));

    private DeviceStore OpenStore()
    {
        var store = new DeviceStore(Path.Combine(root.FullName, "devices.db"),
            DataProtectionProvider.Create(root).CreateProtector("TestDevices"));
        store.Initialize();
        return store;
    }

    private sealed class ActivityHandler(HttpStatusCode status, string payload) : HttpMessageHandler, IHttpClientFactory
    {
        internal int Requests { get; private set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual("https://maintenance.test/api/activities?page=1&pageSize=100&includeArchived=false",
                request.RequestUri?.AbsoluteUri);
            Assert.AreEqual("IntegrationKey", request.Headers.Authorization?.Scheme);
            Assert.AreEqual("test-key-not-for-rendering", request.Headers.Authorization?.Parameter);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(payload) });
        }
    }
}
