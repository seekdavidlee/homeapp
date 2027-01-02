using System.Buffers;
using System.Net;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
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
    [DataRow(null, "/")]
    [DataRow(null, "/dashboard")]
    [DataRow("0042", "/sign-in")]
    public async Task DevelopmentVersionAppearsAfterMainContent(string? pin, string path)
    {
        await using var host = await TestHost.StartAsync(pin);

        var html = await host.Client.GetStringAsync(path);
        var document = new HtmlParser().ParseDocument(html);

        Assert.AreEqual("Version development", document.QuerySelector("body > main + footer")?.TextContent);
    }

    [TestMethod]
    public async Task HomeShowsEstimatedRuntimeAndCameraWallStillRendersItsGrid()
    {
        await using var host = await TestHost.StartAsync(null);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var empty = await host.Client.GetStringAsync("/", limit.Token);
        StringAssert.Contains(empty, "No Honeywell TCC account is configured.");
        StringAssert.Contains(empty, "No thermostat history for this period.");

        var store = host.Services.GetRequiredService<DeviceStore>();
        var local = host.Clock.GetLocalNow();
        var now = new DateTimeOffset(local.Date.AddDays(1).AddHours(12), local.Offset);
        host.Clock.SetUtcNow(now);
        var first = now.AddMinutes(-11);
        var reading = new TccReading(21, "C", Mode: TccMode.Auto, Activity: TccActivity.Heating);
        TccDeviceReading[] devices = [new(1, "Downstairs", reading)];
        store.SaveHvacPoll(devices, first, 5, new Dictionary<long, (DateTimeOffset, TccActivity?)>(),
            DashboardThermostatFeed.MaximumHistoryInterval);
        store.SaveHvacPoll(devices, first.AddMinutes(5), 7,
            new Dictionary<long, (DateTimeOffset, TccActivity?)> { [1] = (first, reading.Activity) },
            DashboardThermostatFeed.MaximumHistoryInterval);
        var home = await host.Client.GetStringAsync("/", limit.Token);
        StringAssert.Contains(home, "HVAC runtime chart");
        Assert.IsFalse(home.Contains("<h1>HVAC runtime</h1>", StringComparison.Ordinal));
        StringAssert.Contains(home, "Estimated heating:");
        StringAssert.Contains(home, "Partial data");
        StringAssert.Contains(home, "Outdoor temperature");
        foreach (var marker in new[] { "camera-grid", "<canvas", "rotation-timer", "dashboard-camera-popout", "No cameras yet",
                     "Configure energy estimates", "Estimated cost", "components-reconnect-modal" })
            Assert.IsFalse(home.Contains(marker, StringComparison.Ordinal), marker);
        Assert.IsFalse(HvacTextContainsEnergyUnit(home), "The HVAC section displays kWh.");

        var wall = await host.Client.GetStringAsync("/dashboard", limit.Token);
        StringAssert.Contains(wall, "Full-width dashboard");
        StringAssert.Contains(wall, "<p id=\"components-reconnect-modal\"");
        StringAssert.Contains(wall, "Dashboard connection lost.");
        Assert.IsFalse(wall.Contains("HVAC runtime chart", StringComparison.Ordinal));
        using var circuit = await host.OpenCircuitAsync("/_blazor", limit.Token);
        await circuit.StartAsync(host.Client.BaseAddress!, "/dashboard", wall, limit.Token);
        Assert.IsTrue((await circuit.NextRenderAsync(limit.Token)).AsSpan().IndexOf("camera-grid"u8) >= 0);
    }

    [TestMethod]
    [DataRow("Estimated heating: 2 h", false)]
    [DataRow("Estimated energy: 2 <span>kWh</span>", true)]
    public void HvacEnergyUnitCheckIgnoresBlazorCommentsAndReadsSectionText(string summary, bool expected)
    {
        var html = $$"""
            <p>Energy units outside the HVAC section: kWh</p>
            <section aria-labelledby="hvac-history-heading">
                <h2 id="hvac-history-heading">HVAC runtime chart</h2>
                <!--Blazor:{"descriptor":"abckWhdef"}-->
                <section title="kWh"><p>{{summary}}</p></section>
            </section>
            """;

        Assert.AreEqual(expected, HvacTextContainsEnergyUnit(html));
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
            "/recordings/video/example/0", "/recordings.js", "/dashboard/extra", "/future-feature?wall=1" })
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await host.Client.GetAsync(path)).StatusCode, path);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/dashboard");
        request.Headers.Accept.ParseAdd("text/html; blazor-enhanced-nav=on");
        using var response = await host.Client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsFalse(response.Headers.Contains("blazor-enhanced-nav"));
        var wall = await response.Content.ReadAsStringAsync();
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
        Assert.AreEqual(HttpStatusCode.Unauthorized,
            (await host.Client.PostAsync("/_blazor/negotiate?negotiateVersion=1", null)).StatusCode);
        using var negotiate = await host.Client.PostAsync("/_blazor/negotiate?wall=1&negotiateVersion=1", null);
        Assert.AreEqual(HttpStatusCode.OK, negotiate.StatusCode);
        StringAssert.Contains(await negotiate.Content.ReadAsStringAsync(), "WebSockets");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PrivateLiveConnectionEndsWithoutInterruptingTheWall(bool expire)
    {
        await using var host = await TestHost.StartAsync("0042", "1");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var cancellation = timeout.Token;
        using var signIn = await host.SignInAsync("0042");
        Assert.AreEqual(HttpStatusCode.Redirect, signIn.StatusCode);

        var wall = await host.Client.GetStringAsync("/dashboard", cancellation);
        StringAssert.Contains(wall, """builder.withUrl("/_blazor?wall=1")""");
        using var wallCircuit = await host.OpenCircuitAsync(PinAuthentication.WallHubUrl, cancellation);
        await wallCircuit.StartAsync(host.Client.BaseAddress!, "/dashboard", wall, cancellation);
        await wallCircuit.NextRenderAsync(cancellation);

        using var privateCircuit = await host.OpenCircuitAsync("/_blazor", cancellation);
        var privatePage = await host.Client.GetStringAsync("/", cancellation);
        var privateId = await privateCircuit.StartAsync(host.Client.BaseAddress!, "/", privatePage, cancellation);
        await privateCircuit.NextRenderAsync(cancellation);

        if (expire)
            host.Clock.Advance(TimeSpan.FromHours(1));
        else
        {
            using var form = Form(await host.Client.GetStringAsync("/settings", cancellation));
            using var logout = await host.Client.PostAsync("/sign-out", form, cancellation);
            Assert.AreEqual(HttpStatusCode.Redirect, logout.StatusCode);
        }

        await privateCircuit.WaitForDisconnectAsync(cancellation);
        Assert.AreEqual(HttpStatusCode.Unauthorized,
            (await host.Client.PostAsync("/_blazor/negotiate?negotiateVersion=1", null, cancellation)).StatusCode);
        host.Services.GetRequiredService<DeviceStore>().SaveDashboardReminder(
            null, "Still live", host.Clock.GetLocalNow().DayOfWeek, null);
        while ((await wallCircuit.NextRenderAsync(cancellation)).AsSpan().IndexOf("Still live"u8) < 0) { }

        using var newSignIn = await host.SignInAsync("0042");
        Assert.AreEqual(HttpStatusCode.Redirect, newSignIn.StatusCode);
        using var newCircuit = await host.OpenCircuitAsync("/_blazor", cancellation);
        Assert.IsFalse(await newCircuit.ReconnectAsync(privateId, cancellation));
    }

    [TestMethod]
    [DataRow("127.0.0.1", "https", "https://homeapp.test:8443", HttpStatusCode.Redirect)]
    [DataRow("127.0.0.1", "https", "https://other.test:8443", HttpStatusCode.Forbidden)]
    [DataRow("127.0.0.1", "https", "https://homeapp.test", HttpStatusCode.Forbidden)]
    [DataRow("192.0.2.10", "https", "https://homeapp.test:8443", HttpStatusCode.Forbidden)]
    [DataRow(null, "https", "https://homeapp.test:8443", HttpStatusCode.Forbidden)]
    [DataRow(null, null, "http://homeapp.test:8443", HttpStatusCode.Redirect)]
    public async Task PinSignInChecksTheOriginAgainstTheTrustedRequestScheme(
        string? trustedProxy, string? forwardedProto, string origin, HttpStatusCode expected)
    {
        await using var host = await TestHost.StartAsync("0042", trustedProxy: trustedProxy);
        host.Client.DefaultRequestHeaders.Host = "homeapp.test:8443";
        if (forwardedProto is not null)
            host.Client.DefaultRequestHeaders.Add("X-Forwarded-Proto", forwardedProto);

        using var signIn = await host.SignInAsync("0042", origin: origin);

        Assert.AreEqual(expected, signIn.StatusCode);
        if (expected == HttpStatusCode.Redirect && forwardedProto is not null)
            StringAssert.Contains(signIn.Headers.GetValues("Set-Cookie").Single(), "; secure");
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

    private static bool HvacTextContainsEnergyUnit(string html)
    {
        var document = new HtmlParser().ParseDocument(html);
        var section = document.QuerySelector("""section[aria-labelledby="hvac-history-heading"]""");
        Assert.IsNotNull(section, "The HVAC section was not rendered.");
        return section.TextContent.Contains("kWh", StringComparison.Ordinal);
    }

    private static byte[] ReadBlazorDescriptor(string html)
    {
        var marker = Regex.Match(html, "<!--Blazor:(.*?)-->");
        Assert.IsTrue(marker.Success, "Expected an interactive Blazor component.");
        using var json = JsonDocument.Parse(marker.Groups[1].Value);
        return Convert.FromBase64String(json.RootElement.GetProperty("descriptor").GetString()!);
    }

    private sealed class TestHost(WebApplication app, DirectoryInfo directory, FakeTimeProvider clock) : IAsyncDisposable
    {
        internal CookieContainer Cookies { get; } = new();
        internal FakeTimeProvider Clock { get; } = clock;
        internal IServiceProvider Services => app.Services;
        internal HttpClient Client { get; private set; } = null!;

        internal static async Task<TestHost> StartAsync(string? pin, string? hours = null, string? trustedProxy = null)
        {
            var directory = Directory.CreateTempSubdirectory("homeapp-test-");
            using var configClient = new HttpClient();
            var configuration = await Configuration.LoadAsync(Path.Combine(directory.FullName, ".env"), key => key switch
            {
                "HOMEAPP_AUTH_PIN" => pin,
                "HOMEAPP_AUTH_SESSION_HOURS" => hours,
                "HOMEAPP_DATA_ROOT" => directory.FullName,
                "HOMEAPP_DASHBOARD_HOST" => "homeapp.test",
                "HOMEAPP_TRUSTED_PROXY_IP" => trustedProxy,
                _ => null
            }, configClient);
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ApplicationName = typeof(Program).Assembly.GetName().Name,
                ContentRootPath = AppContext.BaseDirectory
            });
            var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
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

        internal async Task<HttpResponseMessage> SignInAsync(string pin, string target = "/", string? origin = null)
        {
            var page = await Client.GetStringAsync("/sign-in");
            using var form = Form(page, ("pin", pin), ("returnUrl", target));
            using var request = new HttpRequestMessage(HttpMethod.Post, "/sign-in") { Content = form };
            if (origin is not null)
                request.Headers.Add("Origin", origin);
            return await Client.SendAsync(request);
        }

        internal async Task<LiveCircuit> OpenCircuitAsync(string hub, CancellationToken cancellation)
        {
            var protocol = Services.GetServices<IHubProtocol>().Single(protocol => protocol.Name == "blazorpack");
            var endpoint = new UriBuilder(new Uri(Client.BaseAddress!, hub)) { Scheme = "ws" }.Uri;
            var socket = new ClientWebSocket();
            socket.Options.Cookies = Cookies;
            try
            {
                await socket.ConnectAsync(endpoint, cancellation);
                var handshake = new ArrayBufferWriter<byte>();
                HandshakeProtocol.WriteRequestMessage(new(protocol.Name, protocol.Version), handshake);
                await socket.SendAsync(handshake.WrittenMemory, WebSocketMessageType.Text, true, cancellation);
                var circuit = new LiveCircuit(socket, protocol);
                var response = await circuit.ReceiveAsync(cancellation);
                Assert.IsTrue(HandshakeProtocol.TryParseResponseMessage(ref response, out var result));
                Assert.IsNull(result.Error);
                return circuit;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Client?.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }

    private sealed class LiveCircuit(ClientWebSocket socket, IHubProtocol protocol) : IInvocationBinder, IDisposable
    {
        private readonly Queue<HubMessage> messages = new();

        internal async Task<string> StartAsync(Uri baseAddress, string path, string html, CancellationToken cancellation)
        {
            var marker = Regex.Match(html, "<!--Blazor:(.*?)-->");
            Assert.IsTrue(marker.Success);
            var response = await InvokeAsync(new InvocationMessage("start", "StartCircuit",
                [baseAddress.AbsoluteUri, new Uri(baseAddress, path).AbsoluteUri, $"[{marker.Groups[1].Value}]", ""]),
                cancellation);
            Assert.IsInstanceOfType<string>(response);
            return (string)response;
        }

        internal async Task<bool> ReconnectAsync(string id, CancellationToken cancellation) =>
            (bool)(await InvokeAsync(new InvocationMessage("reconnect", "ConnectCircuit", [id]), cancellation))!;

        private async Task<object?> InvokeAsync(InvocationMessage invocation, CancellationToken cancellation)
        {
            await SendAsync(invocation, cancellation);
            var completion = await WaitForAsync<CompletionMessage>(message => message.InvocationId == invocation.InvocationId,
                cancellation);
            Assert.IsNull(completion.Error, completion.Error);
            return completion.Result;
        }

        internal async Task<byte[]> NextRenderAsync(CancellationToken cancellation)
        {
            var render = await WaitForAsync<InvocationMessage>(message => message.Target == "JS.RenderBatch", cancellation);
            await SendAsync(new InvocationMessage("OnRenderCompleted", [render.Arguments[0], null]), cancellation);
            return (byte[])render.Arguments[1]!;
        }

        private Task SendAsync(InvocationMessage invocation, CancellationToken cancellation) =>
            socket.SendAsync(protocol.GetMessageBytes(invocation), WebSocketMessageType.Binary, true, cancellation).AsTask();

        private async Task<T> WaitForAsync<T>(Func<T, bool> predicate, CancellationToken cancellation) where T : HubMessage
        {
            while (true)
            {
                for (var pending = messages.Count; pending > 0; pending--)
                {
                    var message = messages.Dequeue();
                    if (message is T match && predicate(match)) return match;
                    messages.Enqueue(message);
                }

                var payload = await ReceiveAsync(cancellation);
                Assert.IsFalse(payload.IsEmpty, "The connection closed before the expected hub message.");
                while (protocol.TryParseMessage(ref payload, this, out var message))
                {
                    if (message is InvocationMessage { Target: "JS.Error" } error)
                        Assert.Fail($"Blazor circuit failed: {error.Arguments[0]}");
                    messages.Enqueue(message);
                }
            }
        }

        internal async Task WaitForDisconnectAsync(CancellationToken cancellation)
        {
            try
            {
                while (!(await ReceiveAsync(cancellation)).IsEmpty) { }
            }
            catch (WebSocketException error) when (error.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely) { }
        }

        internal async Task<ReadOnlySequence<byte>> ReceiveAsync(CancellationToken cancellation)
        {
            var payload = new ArrayBufferWriter<byte>();
            ValueWebSocketReceiveResult message;
            do
            {
                message = await socket.ReceiveAsync(payload.GetMemory(4096), cancellation);
                payload.Advance(message.Count);
            } while (!message.EndOfMessage);
            return new(payload.WrittenMemory);
        }

        public Type GetReturnType(string invocationId) => invocationId == "start" ? typeof(string) : typeof(bool);
        public Type GetStreamItemType(string streamId) => throw new NotSupportedException();
        public IReadOnlyList<Type> GetParameterTypes(string methodName) => methodName switch
        {
            "JS.RenderBatch" => [typeof(long), typeof(byte[])],
            "JS.Error" => [typeof(string)],
            _ => []
        };

        public void Dispose() => socket.Dispose();
    }
}
