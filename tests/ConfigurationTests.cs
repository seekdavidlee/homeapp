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
    [DataRow("0")]
    [DataRow("121")]
    [DataRow("")]
    [DataRow("1.5")]
    public async Task InvalidMaintenanceIntervalIsRejectedEvenWhenIntegrationIsDisabled(string minutes)
    {
        using var client = new HttpClient();
        File.WriteAllText(_envPath, $"HOMEAPP_MAINTENANCE_POLL_MINUTES={minutes}");
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            Configuration.LoadAsync(_envPath, _ => null, client));
        StringAssert.Contains(error.Message, "HOMEAPP_MAINTENANCE_POLL_MINUTES");
    }

    [TestMethod]
    [DataRow("1", 1)]
    [DataRow("120", 120)]
    [DataRow(null, 15)]
    public async Task MaintenanceConfigurationPreservesHttpsPrefixAndAcceptsInclusiveInterval(
        string? minutes, int expected)
    {
        using var client = new HttpClient();
        var config = await Configuration.LoadAsync(_envPath, key => key switch
        {
            "HOMEAPP_MAINTENANCE_BASE_URL" => "https://maintenance.test:8443/prefix",
            "HOMEAPP_MAINTENANCE_INTEGRATION_KEY" => "fixture-key",
            "HOMEAPP_MAINTENANCE_POLL_MINUTES" => minutes,
            _ => null
        }, client);

        Assert.AreEqual(new Uri("https://maintenance.test:8443/prefix/"), config.Maintenance.BaseUrl);
        Assert.AreEqual(expected, config.Maintenance.PollMinutes);
    }

    [TestMethod]
    public async Task MaintenanceRequiresBothUrlAndKeyAndRejectsPlainHttp()
    {
        using var client = new HttpClient();
        var config = await Configuration.LoadAsync(_envPath,
            key => key == "HOMEAPP_MAINTENANCE_BASE_URL" ? "https://maintenance.test" : null, client);
        Assert.IsNull(config.Maintenance.IntegrationKey);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Configuration.LoadAsync(_envPath,
            key => key == "HOMEAPP_MAINTENANCE_BASE_URL" ? "http://maintenance.test" : null, client));
    }

    [TestMethod]
    [DataRow("0001")]
    [DataRow("00001")]
    [DataRow("000001")]
    public async Task DotEnvPreservesPinDigitsAndDefaultLifetime(string pin)
    {
        File.WriteAllText(_envPath, $"HOMEAPP_AUTH_PIN={pin}");
        using var client = new HttpClient();
        var config = await Configuration.LoadAsync(_envPath, _ => null, client);
        Assert.AreEqual(pin, config.AuthPin);
        Assert.AreEqual(TimeSpan.FromHours(24), config.AuthSessionLifetime);
    }

    [TestMethod]
    [DataRow("HOMEAPP_AUTH_PIN", "123")]
    [DataRow("HOMEAPP_AUTH_PIN", "1234567")]
    [DataRow("HOMEAPP_AUTH_PIN", "١٢٣٤")]
    [DataRow("HOMEAPP_AUTH_PIN", "12a4")]
    [DataRow("HOMEAPP_AUTH_SESSION_HOURS", "")]
    [DataRow("HOMEAPP_AUTH_SESSION_HOURS", "-1")]
    [DataRow("HOMEAPP_AUTH_SESSION_HOURS", "0")]
    [DataRow("HOMEAPP_AUTH_SESSION_HOURS", "1.5")]
    [DataRow("HOMEAPP_AUTH_SESSION_HOURS", "2147483647")]
    [DataRow("HOMEAPP_AUTH_SESSION_HOURS", "256204779")]
    public async Task InvalidAuthenticationSettingsFailWithoutExposingThePin(string key, string value)
    {
        using var client = new HttpClient();
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            Configuration.LoadAsync(_envPath, setting => setting == key ? value :
                setting == "HOMEAPP_AUTH_PIN" ? "0012" : null, client));
        StringAssert.Contains(error.Message, key);
        if (key == "HOMEAPP_AUTH_PIN") Assert.IsFalse(error.Message.Contains(value, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task AcceptsLargestRepresentableWholeHourSession()
    {
        using var client = new HttpClient();
        var config = await Configuration.LoadAsync(_envPath, key => key switch
        {
            "HOMEAPP_AUTH_PIN" => "0012",
            "HOMEAPP_AUTH_SESSION_HOURS" => "256204778",
            _ => null
        }, client);
        Assert.AreEqual(TimeSpan.FromHours(256204778), config.AuthSessionLifetime);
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

                    HOMEAPP_DASHBOARD_HOST='homeapp.test'
                    HOMEAPP_DASHBOARD_BIND_ALL=true
                    """)
            };
        }));

        var config = await Configuration.LoadAsync(_envPath,
            key => key == "CONFIG_FILE" && useProcessEnvironment ? url : null, client);

        Assert.AreEqual("homeapp.test", config.DashboardHost);
        Assert.IsTrue(config.DashboardBindAll);
        Assert.AreEqual(5180, config.DashboardPort);
        Assert.AreEqual(TimeSpan.FromMinutes(30), config.WeatherCacheDuration);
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
            HOMEAPP_TRUSTED_PROXY_IP=::1
            PORT=8080
            HOMEAPP_WEATHER_CACHE_MINUTES=5
            """);

        using var client = new HttpClient();
        var config = await Configuration.LoadAsync(_envPath, _ => null, client);

        Assert.AreEqual("homeapp.test", config.DashboardHost);
        Assert.IsTrue(config.DashboardBindAll);
        Assert.AreEqual(IPAddress.IPv6Loopback, config.TrustedProxyIp);
        Assert.AreEqual(8080, config.DashboardPort);
        Assert.AreEqual(TimeSpan.FromMinutes(5), config.WeatherCacheDuration);
    }

    [TestMethod]
    [DataRow(null, 8081)]
    [DataRow("--port", 8082)]
    [DataRow("--port=8082", 8082)]
    public async Task GivenMultiplePortSources_WhenStarted_UsesHighestPriority(string? option, int expected)
    {
        File.WriteAllText(_envPath, "PORT=8080");
        using var client = new HttpClient();
        string[] args = option switch
        {
            null => [],
            "--port" => ["--port", "8082"],
            _ => [option]
        };

        var config = await Configuration.LoadAsync(_envPath, key => key == "PORT" ? "8081" : null, client, args);

        Assert.AreEqual(expected, config.DashboardPort);
    }

    [TestMethod]
    [DataRow("--port")]
    [DataRow("--port=65536")]
    [DataRow("--urls")]
    public async Task GivenInvalidCommandLine_WhenStarted_RejectsArguments(string option)
    {
        using var client = new HttpClient();
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => Configuration.LoadAsync(_envPath, _ => null, client, [option]));

        StringAssert.Contains(error.Message, "--port");
    }

    [TestMethod]
    [DataRow("HOMEAPP_DATA_ROOT", "relative")]
    [DataRow("HOMEAPP_DASHBOARD_HOST", "http://homeapp.test:5180")]
    [DataRow("HOMEAPP_TRUSTED_PROXY_IP", "caddy.test")]
    [DataRow("HOMEAPP_TRUSTED_PROXY_IP", "192.0.2.0/24")]
    [DataRow("PORT", "0")]
    [DataRow("PORT", "not-a-port")]
    [DataRow("HOMEAPP_WEATHER_CACHE_MINUTES", "0")]
    [DataRow("HOMEAPP_WEATHER_CACHE_MINUTES", "0.5")]
    [DataRow("HOMEAPP_WEATHER_CACHE_MINUTES", "71583")]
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
