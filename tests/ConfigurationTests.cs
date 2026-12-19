using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class ConfigurationTests
{
    private readonly string _envPath = Path.GetTempFileName();

    [TestCleanup]
    public void Cleanup() => File.Delete(_envPath);

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GivenOnlyConfigFile_WhenStarted_LoadsRemoteSettings(bool useProcessEnvironment)
    {
        const string url = "https://storage.example.test/config/homeapp.env?sig=example";
        File.WriteAllText(_envPath, useProcessEnvironment ? "" : $"CONFIG_FILE={url}");
        using var client = new HttpClient(new ConfigHandler(uri =>
        {
            Assert.AreEqual(url, uri?.AbsoluteUri);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    # Remote settings

                    HOMEAPP_DASHBOARD_HOST='homeapp.test'
                    HOMEAPP_DASHBOARD_BIND_ALL=true
                    """)
            };
        }));

        var config = await Configuration.LoadAsync(_envPath,
            key => key == "CONFIG_FILE" && useProcessEnvironment ? url : null, client);

        Assert.AreEqual("homeapp.test", config.DashboardHost);
        Assert.IsTrue(config.DashboardBindAll);
    }

    [TestMethod]
    public async Task GivenRemoteSettings_WhenSourcesOverlap_LocalAndProcessSettingsWin()
    {
        File.WriteAllText(_envPath, """
            CONFIG_FILE=https://storage.example.test/config/homeapp.env?sig=example
            HOMEAPP_DASHBOARD_HOST=local.test
            HOMEAPP_DASHBOARD_BIND_ALL=true
            """);
        using var client = new HttpClient(new ConfigHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("HOMEAPP_DASHBOARD_HOST=remote.test\nHOMEAPP_DASHBOARD_BIND_ALL=true")
        }));

        var config = await Configuration.LoadAsync(_envPath,
            key => key == "HOMEAPP_DASHBOARD_BIND_ALL" ? "false" : null, client);

        Assert.AreEqual("local.test", config.DashboardHost);
        Assert.IsFalse(config.DashboardBindAll);
    }

    [TestMethod]
    public async Task GivenInvalidRemoteDotEnv_WhenStarted_ErrorOmitsRemoteContentAndUrl()
    {
        File.WriteAllText(_envPath, "CONFIG_FILE=https://storage.example.test/config/homeapp.env?sig=example-signature");
        using var client = new HttpClient(new ConfigHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("HOMEAPP_DASHBOARD_HOST='private-value")
        }));

        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => Configuration.LoadAsync(_envPath, _ => null, client));

        Assert.AreEqual("CONFIG_FILE must contain valid .env entries with unique keys and matching quotes.", error.Message);
    }

    [TestMethod]
    public async Task GivenDotEnv_WhenLaunchingDashboard_LoadsDashboardSettings()
    {
        File.WriteAllText(_envPath, """
            HOMEAPP_DASHBOARD_HOST=homeapp.test
            HOMEAPP_DASHBOARD_BIND_ALL=true
            """);

        using var client = new HttpClient();
        var config = await Configuration.LoadAsync(_envPath, _ => null, client);

        Assert.AreEqual("homeapp.test", config.DashboardHost);
        Assert.IsTrue(config.DashboardBindAll);
    }

    [TestMethod]
    [DataRow("HOMEAPP_DATA_ROOT", "relative")]
    [DataRow("HOMEAPP_DASHBOARD_HOST", "http://homeapp.test:5180")]
    public async Task GivenInvalidDashboardSetting_WhenStarted_RejectsSetting(string setting, string value)
    {
        using var client = new HttpClient();
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => Configuration.LoadAsync(_envPath, key => key == setting ? value : null, client));

        StringAssert.Contains(error.Message, setting);
    }

    private sealed class ConfigHandler(Func<Uri?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request.RequestUri));
    }
}
