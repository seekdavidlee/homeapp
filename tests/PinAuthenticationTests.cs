using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class PinAuthenticationTests
{
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    public async Task DisabledAuthenticationPreservesExistingPages(string? pin)
    {
        await using var host = await TestHost.StartAsync(pin);
        Assert.IsFalse((await host.Client.GetStringAsync("/")).Contains("Sign out", StringComparison.Ordinal));
        Assert.IsFalse((await host.Client.GetStringAsync("/settings")).Contains("Sign out", StringComparison.Ordinal));
        Assert.AreEqual(HttpStatusCode.NotFound, (await host.Client.GetAsync("/sign-in")).StatusCode);
    }

    [TestMethod]
    public async Task OnlyWallDisplayAndItsDependenciesArePublic()
    {
        await using var host = await TestHost.StartAsync("0042");
        using var root = await host.Client.GetAsync("/");
        Assert.AreEqual(HttpStatusCode.Redirect, root.StatusCode);
        Assert.AreEqual("/sign-in?returnUrl=%2F", root.Headers.Location?.OriginalString);
        Assert.AreEqual(HttpStatusCode.Redirect, (await host.Client.GetAsync("/settings/weather")).StatusCode);
        foreach (var path in new[] { "/future-feature", "/recordings/thumbnail/example",
            "/recordings/video/example/0", "/recordings.js", "/dashboard/extra" })
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await host.Client.GetAsync(path)).StatusCode, path);

        var wall = await host.Client.GetStringAsync("/dashboard");
        StringAssert.Contains(wall, "Full-width dashboard");
        StringAssert.Contains(wall, "<!--Blazor:");
        Assert.IsFalse(wall.Contains("Sign out", StringComparison.Ordinal));
        var assets = Regex.Matches(wall, "(?:src|href)=\"([^\"]+\\.(?:js|css))\"");
        Assert.AreEqual(4, assets.Count);
        foreach (Match asset in assets)
            Assert.AreEqual(HttpStatusCode.OK, (await host.Client.GetAsync(asset.Groups[1].Value)).StatusCode, asset.Value);
        Assert.AreEqual(HttpStatusCode.OK, (await host.Client.GetAsync("/classic.wav")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await host.Client.GetAsync("/doorbell.wav")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await host.Client.GetAsync("/_blazor/initializers")).StatusCode);
        using var negotiate = await host.Client.PostAsync("/_blazor/negotiate?negotiateVersion=1", null);
        Assert.AreEqual(HttpStatusCode.OK, negotiate.StatusCode);
        StringAssert.Contains(await negotiate.Content.ReadAsStringAsync(), "WebSockets");
    }

    [TestMethod]
    [DataRow(null, 24)]
    [DataRow("2", 2)]
    public async Task LeadingZeroPinGrantsFixedLifetimeAndRestoresLocalDestination(string? hours, int expected)
    {
        await using var host = await TestHost.StartAsync("000042", hours);
        using var signIn = await host.SignInAsync("000042", "/recordings?page=2");
        Assert.AreEqual(HttpStatusCode.Redirect, signIn.StatusCode);
        Assert.AreEqual("/recordings?page=2", signIn.Headers.Location?.OriginalString);
        var session = signIn.Headers.GetValues("Set-Cookie").Single();
        StringAssert.Contains(session, "httponly");
        StringAssert.Contains(session, "samesite=strict");
        var expires = host.Cookies.GetCookies(host.Client.BaseAddress!)["HomeApp.Session"]!.Expires;
        Assert.IsTrue((expires - host.Clock.GetUtcNow().UtcDateTime - TimeSpan.FromHours(expected)).Duration()
            < TimeSpan.FromSeconds(1));
        Assert.AreEqual(HttpStatusCode.OK, (await host.Client.GetAsync("/future-feature")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await host.Client.GetAsync("/recordings/thumbnail/example")).StatusCode);

        var privateMarker = ReadBlazorDescriptor(await host.Client.GetStringAsync("/settings"));
        using var anonymous = new HttpClient { BaseAddress = host.Client.BaseAddress };
        var wallMarker = ReadBlazorDescriptor(await anonymous.GetStringAsync("/dashboard"));
        var protection = host.Services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Microsoft.AspNetCore.Components.ComponentDescriptorSerializer,V1").ToTimeLimitedDataProtector();
        using (PinBlazorProtection.Enter(null))
        {
            Assert.IsTrue(protection.Unprotect(wallMarker).Length > 0);
            Assert.ThrowsExactly<CryptographicException>(() => protection.Unprotect(privateMarker));
        }

        host.Clock.Advance(TimeSpan.FromHours(expected));
        Assert.AreEqual(HttpStatusCode.Redirect, (await host.Client.GetAsync("/settings")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await host.Client.GetAsync("/dashboard")).StatusCode);
    }

    [TestMethod]
    public async Task InvalidPinThrottlesTemporarilyAndLogoutRevokesTheSession()
    {
        await using var host = await TestHost.StartAsync("0042");
        Assert.AreEqual(HttpStatusCode.BadRequest, (await host.Client.PostAsync("/sign-in", null)).StatusCode);
        for (var attempt = 0; attempt < 5; attempt++)
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await host.SignInAsync("0000")).StatusCode);
        Assert.AreEqual(HttpStatusCode.TooManyRequests, (await host.SignInAsync("0042")).StatusCode);
        host.Clock.Advance(TimeSpan.FromMinutes(5));

        using var signIn = await host.SignInAsync("0042", "//other.test/private");
        Assert.AreEqual(HttpStatusCode.Redirect, signIn.StatusCode);
        Assert.AreEqual("/", signIn.Headers.Location?.OriginalString);
        var oldCookie = host.Cookies.GetCookies(host.Client.BaseAddress!)["HomeApp.Session"]!.ToString();
        Assert.AreEqual(HttpStatusCode.BadRequest, (await host.Client.PostAsync("/sign-out", null)).StatusCode);
        var page = await host.Client.GetStringAsync("/settings");
        var firstButton = Regex.Match(page, "<button[^>]*>([^<]*)</button>");
        Assert.AreEqual("Sign out", firstButton.Groups[1].Value);
        Assert.IsFalse(page[..page.IndexOf("</nav>", StringComparison.Ordinal)].Contains("Sign out", StringComparison.Ordinal));
        Assert.AreEqual(1, Regex.Matches(page, ">Sign out</button>").Count);
        Assert.IsFalse((await host.Client.GetStringAsync("/")).Contains("Sign out", StringComparison.Ordinal));
        using var signOut = await host.Client.PostAsync("/sign-out", Form(page));
        Assert.AreEqual(HttpStatusCode.Redirect, signOut.StatusCode);
        using var formerSession = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            BaseAddress = host.Client.BaseAddress
        };
        formerSession.DefaultRequestHeaders.Add("Cookie", oldCookie);
        Assert.AreEqual(HttpStatusCode.Redirect, (await formerSession.GetAsync("/")).StatusCode);
    }

    [TestMethod]
    [DataRow("Microsoft.AspNetCore.Components.ComponentDescriptorSerializer,V1")]
    [DataRow("Microsoft.AspNetCore.Components.Server.CircuitIdFactory,V1")]
    [DataRow("Microsoft.AspNetCore.Components.Server.State")]
    public async Task BlazorTokensAreOnlyUsableByTheirIssuingSession(string purpose)
    {
        await using var host = await TestHost.StartAsync("0042");
        var protection = host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(purpose);
        var session = new ClaimsPrincipal(new ClaimsIdentity([new(PinAuthentication.SessionClaim, "first")], "test"));
        string token;
        using (PinBlazorProtection.Enter(session))
        {
            token = protection.Protect("private");
            Assert.AreEqual("private", protection.Unprotect(token));
        }
        using (PinBlazorProtection.Enter(null))
            Assert.ThrowsExactly<CryptographicException>(() => protection.Unprotect(token));
        using (PinBlazorProtection.Enter(new ClaimsPrincipal(new ClaimsIdentity(
            [new(PinAuthentication.SessionClaim, "second")], "test"))))
            Assert.ThrowsExactly<CryptographicException>(() => protection.Unprotect(token));
    }

    private static FormUrlEncodedContent Form(string html, params (string Key, string Value)[] values)
    {
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"");
        Assert.IsTrue(token.Success, "Expected an antiforgery token in the form.");
        return new(values.Append(("__RequestVerificationToken", token.Groups[1].Value))
            .Select(pair => new KeyValuePair<string, string>(pair.Item1, pair.Item2)));
    }

    private static byte[] ReadBlazorDescriptor(string html)
    {
        var marker = Regex.Match(html, "<!--Blazor:(.*?)-->");
        Assert.IsTrue(marker.Success, "Expected an interactive Blazor component.");
        using var json = JsonDocument.Parse(marker.Groups[1].Value);
        return Convert.FromBase64String(json.RootElement.GetProperty("descriptor").GetString()!);
    }

    private sealed class TestHost(WebApplication app, DirectoryInfo directory, TestClock clock) : IAsyncDisposable
    {
        internal CookieContainer Cookies { get; } = new();
        internal TestClock Clock { get; } = clock;
        internal IServiceProvider Services => app.Services;
        internal HttpClient Client { get; private set; } = null!;

        internal static async Task<TestHost> StartAsync(string? pin, string? hours = null)
        {
            var directory = Directory.CreateTempSubdirectory("homeapp-test-");
            using var configClient = new HttpClient();
            var configuration = await Configuration.LoadAsync(Path.Combine(directory.FullName, ".env"), key => key switch
            {
                "HOMEAPP_AUTH_PIN" => pin,
                "HOMEAPP_AUTH_SESSION_HOURS" => hours,
                "HOMEAPP_DATA_ROOT" => directory.FullName,
                _ => null
            }, configClient);
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ApplicationName = typeof(Program).Assembly.GetName().Name,
                ContentRootPath = AppContext.BaseDirectory
            });
            var clock = new TestClock();
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            var app = Program.BuildApp(builder, configuration);
            app.MapGet("/future-feature", () => "private");
            var host = new TestHost(app, directory, clock);
            try
            {
                await app.StartAsync();
                host.Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = host.Cookies })
                {
                    BaseAddress = new Uri(app.Urls.Single())
                };
                return host;
            }
            catch
            {
                await host.DisposeAsync();
                throw;
            }
        }

        internal async Task<HttpResponseMessage> SignInAsync(string pin, string target = "/")
        {
            var page = await Client.GetStringAsync("/sign-in");
            using var form = Form(page, ("pin", pin), ("returnUrl", target));
            return await Client.PostAsync("/sign-in", form);
        }

        public async ValueTask DisposeAsync()
        {
            Client?.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }

    private sealed class TestClock : TimeProvider
    {
        private readonly DateTimeOffset start = DateTimeOffset.UtcNow;
        private long elapsed;
        public override DateTimeOffset GetUtcNow() => start.AddTicks(Interlocked.Read(ref elapsed));
        internal void Advance(TimeSpan duration) => Interlocked.Add(ref elapsed, duration.Ticks);
    }
}
