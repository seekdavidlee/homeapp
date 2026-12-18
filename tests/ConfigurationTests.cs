using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class ConfigurationTests
{
    private readonly string _envPath = Path.GetTempFileName();

    [TestCleanup]
    public void Cleanup() => File.Delete(_envPath);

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

        Assert.AreEqual("192.0.2.10", config.DoorbellEndpoint.Host);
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

        Assert.AreEqual("192.0.2.20", config.DoorbellEndpoint.Host);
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
}
