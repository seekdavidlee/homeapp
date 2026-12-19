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
    [DataRow(null)]
    [DataRow(" ")]
    [DataRow("192.0.2.10")]
    [DataRow("not-an-address")]
    public void GivenDeviceSettings_WhenLaunchingDashboard_IgnoresReportCredentials(string? deviceIp)
    {
        var config = new Configuration(null, true, _envPath, key => key == "DEVICE_IP" ? deviceIp : null);

        Assert.IsNull(config.DoorbellEndpoint);
        Assert.IsNull(config.DoorbellPassword);
    }

    [TestMethod]
    public void GivenInvalidDeviceIp_WhenLaunchingReport_RejectsDeviceIp()
    {
        var error = Assert.ThrowsExactly<InvalidDataException>(
            () => new Configuration(null, false, _envPath, key => key == "DEVICE_IP" ? "not-an-address" : null));

        StringAssert.Contains(error.Message, "DEVICE_IP");
    }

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

                    DEVICE_IP=192.0.2.10
                    VERIFICATION_CODE='example=code'
                    """)
            };
        }));

        var config = await Configuration.LoadAsync(null, false, _envPath,
            key => key == "CONFIG_FILE" && useProcessEnvironment ? url : null, client);

        Assert.AreEqual("192.0.2.10", config.DoorbellEndpoint?.Host);
        Assert.AreEqual("example=code", config.DoorbellPassword);
    }

    [TestMethod]
    public async Task GivenRemoteSettings_WhenSourcesOverlap_LocalAndProcessSettingsWin()
    {
        File.WriteAllText(_envPath, """
            CONFIG_FILE=https://storage.example.test/config/homeapp.env?sig=example
            DEVICE_IP=192.0.2.20
            VERIFICATION_CODE=local-code
            """);
        using var client = new HttpClient(new ConfigHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("DEVICE_IP=192.0.2.10\nVERIFICATION_CODE=remote-code")
        }));

        var config = await Configuration.LoadAsync(null, false, _envPath,
            key => key == "VERIFICATION_CODE" ? "process-code" : null, client);

        Assert.AreEqual("192.0.2.20", config.DoorbellEndpoint?.Host);
        Assert.AreEqual("process-code", config.DoorbellPassword);
    }

    [TestMethod]
    public async Task GivenRemoteSettings_WhenLaunchingDashboard_LoadsHostWithoutConfiguringCamera()
    {
        File.WriteAllText(_envPath, """
            CONFIG_FILE=https://storage.example.test/config/homeapp.env?sig=example
            """);
        using var client = new HttpClient(new ConfigHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                DEVICE_IP=192.0.2.10
                HOMEAPP_DASHBOARD_HOST=homeapp.test
                """)
        }));

        var config = await Configuration.LoadAsync(null, true, _envPath, _ => null, client);

        Assert.AreEqual("homeapp.test", config.DashboardHost);
        Assert.IsNull(config.DoorbellEndpoint);
    }

    [TestMethod]
    public async Task GivenInvalidRemoteDotEnv_WhenStarted_ErrorOmitsRemoteContentAndUrl()
    {
        File.WriteAllText(_envPath, "CONFIG_FILE=https://storage.example.test/config/homeapp.env?sig=example-signature");
        using var client = new HttpClient(new ConfigHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("DEVICE_IP='private-value")
        }));

        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => Configuration.LoadAsync(null, true, _envPath, _ => null, client));

        Assert.AreEqual("CONFIG_FILE must contain valid .env entries with unique keys and matching quotes.", error.Message);
    }

    [TestMethod]
    public void GivenDotEnv_WhenLaunchingDashboard_LoadsOnlyDashboardSettings()
    {
        File.WriteAllText(_envPath, """
            DEVICE_IP=192.0.2.10
            VERIFICATION_CODE=example-code
            HOMEAPP_DOORBELL_PASSWORD='example override'
            HOMEAPP_DASHBOARD_HOST=homeapp.test
            HOMEAPP_DASHBOARD_BIND_ALL=true
            HOMEAPP_BLOB_SAS_URL=not-a-url
            """);

        var config = new Configuration(null, true, _envPath, _ => null);

        Assert.IsNull(config.DoorbellEndpoint);
        Assert.IsNull(config.DoorbellPassword);
        Assert.AreEqual("homeapp.test", config.DashboardHost);
        Assert.IsTrue(config.DashboardBindAll);
    }

    [TestMethod]
    public void GivenOverlappingSettings_WhenLaunchingDashboard_ProcessEnvironmentTakesPriority()
    {
        File.WriteAllText(_envPath, """
            HOMEAPP_DASHBOARD_BIND_ALL=true
            """);

        var config = new Configuration(null, true, _envPath, key => key switch
        {
            "HOMEAPP_DASHBOARD_BIND_ALL" => "false",
            _ => null
        });

        Assert.IsFalse(config.DashboardBindAll);
    }

    private sealed class ConfigHandler(Func<Uri?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request.RequestUri));
    }
}
