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
    public void GivenNoDeviceIp_WhenLaunchingDashboard_NoLegacyDoorbellIsConfigured(string? deviceIp)
    {
        var config = new Configuration(null, true, _envPath, key => key == "DEVICE_IP" ? deviceIp : null);

        Assert.IsNull(config.DoorbellEndpoint);
        Assert.IsNull(config.DoorbellPassword);
    }

    [TestMethod]
    public void GivenInvalidDeviceIp_WhenLaunchingDashboard_RejectsDeviceIp()
    {
        var error = Assert.ThrowsExactly<InvalidDataException>(
            () => new Configuration(null, true, _envPath, key => key == "DEVICE_IP" ? "not-an-address" : null));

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

        var config = await Configuration.LoadAsync(null, true, _envPath,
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

        var config = await Configuration.LoadAsync(null, true, _envPath,
            key => key == "VERIFICATION_CODE" ? "process-code" : null, client);

        Assert.AreEqual("192.0.2.20", config.DoorbellEndpoint?.Host);
        Assert.AreEqual("process-code", config.DoorbellPassword);
    }

    [TestMethod]
    public async Task GivenEmptyLocalUploadUrl_WhenRemoteEnablesUploads_UploadsRemainDisabled()
    {
        File.WriteAllText(_envPath, """
            CONFIG_FILE=https://storage.example.test/config/homeapp.env?sig=example
            HOMEAPP_BLOB_SAS_URL=
            """);
        using var client = new HttpClient(new ConfigHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                DEVICE_IP=192.0.2.10
                HOMEAPP_BLOB_SAS_URL=https://storage.example.test/clips?sr=c&sig=example
                """)
        }));

        var config = await Configuration.LoadAsync(null, true, _envPath, _ => null, client);

        Assert.IsNull(config.BlobSasUri);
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
    public void GivenDotEnv_WhenLaunchingDashboard_LoadsAllSettings()
    {
        File.WriteAllText(_envPath, """
            DEVICE_IP=192.0.2.10
            VERIFICATION_CODE=example-code
            HOMEAPP_DOORBELL_PASSWORD='example override'
            HOMEAPP_DASHBOARD_HOST=homeapp.test
            HOMEAPP_DASHBOARD_BIND_ALL=true
            HOMEAPP_RECORDINGS_ROOT="local recordings"
            HOMEAPP_BLOB_SAS_URL="https://storage.example.test/clips?sr=c&sig=example%3D"
            """);

        var config = new Configuration(null, true, _envPath, _ => null);

        Assert.AreEqual("192.0.2.10", config.DoorbellEndpoint?.Host);
        Assert.AreEqual("example override", config.DoorbellPassword);
        Assert.AreEqual("homeapp.test", config.DashboardHost);
        Assert.IsTrue(config.DashboardBindAll);
        Assert.AreEqual("local recordings", config.RecordingsRoot);
        Assert.AreEqual("https://storage.example.test/clips?sr=c&sig=example%3D", config.BlobSasUri?.AbsoluteUri);
    }

    [TestMethod]
    public void GivenOverlappingSettings_WhenLaunchingDashboard_ProcessEnvironmentTakesPriority()
    {
        File.WriteAllText(_envPath, """
            DEVICE_IP=192.0.2.10
            VERIFICATION_CODE=example-code
            HOMEAPP_DASHBOARD_BIND_ALL=true
            HOMEAPP_BLOB_SAS_URL=https://storage.example.test/clips?sr=c&sig=example
            """);

        var config = new Configuration(null, true, _envPath, key => key switch
        {
            "DEVICE_IP" => "192.0.2.20",
            "HOMEAPP_DASHBOARD_BIND_ALL" => "false",
            "HOMEAPP_BLOB_SAS_URL" => "",
            _ => null
        });

        Assert.AreEqual("192.0.2.20", config.DoorbellEndpoint?.Host);
        Assert.AreEqual("example-code", config.DoorbellPassword);
        Assert.IsFalse(config.DashboardBindAll);
        Assert.IsNull(config.BlobSasUri);
    }

    [TestMethod]
    public void GivenInvalidSasInDotEnv_WhenLaunchingDashboard_RejectsSas()
    {
        File.WriteAllText(_envPath, """
            DEVICE_IP=192.0.2.10
            HOMEAPP_BLOB_SAS_URL=not-a-url
            """);

        var error = Assert.ThrowsExactly<InvalidDataException>(
            () => new Configuration(null, true, _envPath, _ => null));

        StringAssert.Contains(error.Message, "HOMEAPP_BLOB_SAS_URL");
    }

    private sealed class ConfigHandler(Func<Uri?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request.RequestUri));
    }
}
