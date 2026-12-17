using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;

Uri? endpoint = null;
var dashboard = args is ["--dashboard", ..];
if (dashboard) args = args[1..];
else if (args is ["--report"]) args = [];
if (args is [var simulator] && Uri.TryCreate(simulator, UriKind.Absolute, out var local)
    && local.IsLoopback && local.Scheme == Uri.UriSchemeHttp)
    endpoint = local;
else if (args.Length > 0)
{
    Console.Error.WriteLine("Usage: HomeApp [--dashboard] [loopback HTTP simulator URL] | HomeApp --report");
    return 1;
}
var password = Environment.GetEnvironmentVariable("HOMEAPP_DOORBELL_PASSWORD");
if (endpoint is null)
{
    try
    {
        var deviceIp = Environment.GetEnvironmentVariable("DEVICE_IP");
        if (string.IsNullOrWhiteSpace(deviceIp))
            deviceIp = ReadEnvValue("DEVICE_IP");
        if (!IPAddress.TryParse(deviceIp, out var address))
            throw new InvalidDataException("Set DEVICE_IP to a valid IP address in the environment or .env.");

        endpoint = new UriBuilder(Uri.UriSchemeHttp, address.ToString()) { Path = "/onvif/device_service" }.Uri;
        if (string.IsNullOrWhiteSpace(password))
            password = Environment.GetEnvironmentVariable("VERIFICATION_CODE");
        if (string.IsNullOrWhiteSpace(password))
            password = ReadEnvValue("VERIFICATION_CODE");
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
    {
        Console.Error.WriteLine($"Cannot load doorbell configuration: {ex.Message}");
        return 1;
    }
}
if (string.IsNullOrWhiteSpace(password) && !Console.IsInputRedirected)
{
    Console.Write($"Doorbell verification code for admin at {endpoint.Host} (hidden): ");
    var input = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace && input.Length > 0) input.Length--;
        if (!char.IsControl(key.KeyChar)) input.Append(key.KeyChar);
    }
    Console.WriteLine();
    password = input.ToString();
}

if (string.IsNullOrWhiteSpace(password))
{
    Console.Error.WriteLine("Enter a verification code, set HOMEAPP_DOORBELL_PASSWORD, or configure VERIFICATION_CODE in the environment or .env.");
    return 1;
}

if (dashboard)
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseStaticWebAssets();
    var bindAll = string.Equals(Environment.GetEnvironmentVariable("HOMEAPP_DASHBOARD_BIND_ALL"),
        "true", StringComparison.OrdinalIgnoreCase);
    builder.WebHost.ConfigureKestrel(options =>
    {
        if (bindAll)
            options.ListenAnyIP(5180);
        else
            options.ListenLocalhost(5180);
    });
    builder.Services.AddSingleton(_ => new OnvifClient(endpoint, "admin", password));
    builder.Services.AddSingleton<HomeApp.DoorbellMonitor>();
    builder.Services.AddHostedService(provider => provider.GetRequiredService<HomeApp.DoorbellMonitor>());
    builder.Services.AddSingleton(provider => new HomeApp.MotionRecorder(
        provider.GetRequiredService<OnvifClient>(), provider.GetRequiredService<HomeApp.DoorbellMonitor>(),
        provider.GetRequiredService<ILogger<HomeApp.MotionRecorder>>(),
        endpoint.IsLoopback ? Path.Combine(Path.GetTempPath(), "HomeAppSimulator") :
            Environment.GetEnvironmentVariable("HOMEAPP_RECORDINGS_ROOT") ??
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos, Environment.SpecialFolderOption.DoNotVerify)));
    builder.Services.AddHostedService(provider => provider.GetRequiredService<HomeApp.MotionRecorder>());
    builder.Services.AddRazorComponents().AddInteractiveServerComponents(options =>
        options.DisconnectedCircuitRetentionPeriod = TimeSpan.FromSeconds(10));
    var app = builder.Build();
    app.Use(async (context, next) =>
    {
        var request = context.Request;
        if (request.Host.Host is not ("localhost" or "127.0.0.1" or "::1" or "[::1]") ||
            (request.Headers.TryGetValue("Origin", out var origin) && origin != $"http://{request.Host}"))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        context.Response.Headers["X-Frame-Options"] = "DENY";
        await next();
    });
    app.UseAntiforgery();
    app.MapStaticAssets();
    app.MapRazorComponents<HomeApp.App>().AddInteractiveServerRenderMode();
    await app.RunAsync();
    return 0;
}

try
{
    using var client = new OnvifClient(endpoint, "admin", password);
    var device = await client.GetDeviceInformationAsync();
    Console.WriteLine($"Device: {device.Element(OnvifClient.Device + "Manufacturer")?.Value} " +
        device.Element(OnvifClient.Device + "Model")?.Value);
    Console.WriteLine($"Firmware: {device.Element(OnvifClient.Device + "FirmwareVersion")?.Value}");

    var capabilities = await client.GetCapabilitiesAsync();
    Console.WriteLine("Capabilities:");
    foreach (var service in capabilities.Elements())
    {
        Console.WriteLine($"  {service.Name.LocalName}");
        foreach (var flag in service.Descendants().Where(e => !e.HasElements && e.Name.LocalName != "XAddr"))
            Console.WriteLine($"    {flag.Name.LocalName}: {flag.Value}");
    }

    var profiles = await client.GetProfilesAsync(capabilities);
    Console.WriteLine($"Media profiles: {profiles.Length}");
    foreach (var profile in profiles)
    {
        var schema = OnvifClient.Schema;
        var encoder = profile.Element(schema + "VideoEncoderConfiguration");
        var resolution = encoder?.Element(schema + "Resolution");
        Console.WriteLine($"  {profile.Element(schema + "Name")?.Value} ({profile.Attribute("token")?.Value})");
        if (resolution != null)
            Console.WriteLine($"    {encoder?.Element(schema + "Encoding")?.Value} " +
                $"{resolution.Element(schema + "Width")?.Value}x{resolution.Element(schema + "Height")?.Value}");
    }
    var complete = true;
    async Task ReportAsync(string title, Func<Task> read)
    {
        Console.WriteLine($"{title}:");
        try
        {
            await read();
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or XmlException or TaskCanceledException)
        {
            complete = false;
            Console.Error.WriteLine($"  {title} unavailable: {ex.Message}");
        }
    }

    await ReportAsync("Event topics", async () =>
    {
        var topics = await client.GetEventTopicsAsync(capabilities);
        if (topics.Length == 0) Console.WriteLine("  No marked topics returned.");
        foreach (var topic in topics) Console.WriteLine($"  {topic}");
    });

    foreach (var profile in profiles)
    {
        var token = profile.Attribute("token")?.Value;
        if (string.IsNullOrWhiteSpace(token))
        {
            Console.Error.WriteLine("Cannot retrieve media URIs: missing profile token.");
            complete = false;
            continue;
        }
        foreach (var snapshot in new[] { false, true })
        {
            await ReportAsync($"{token} {(snapshot ? "snapshot" : "stream")}", async () =>
            {
                var uri = await client.GetMediaUriAsync(capabilities, token, snapshot);
                var redacted = uri.UserInfo.Length + uri.Query.Length + uri.Fragment.Length > 0;
                Console.WriteLine($"  {uri.GetLeftPart(UriPartial.Scheme)}{uri.Authority}{uri.AbsolutePath}" +
                    (redacted ? " (redacted)" : ""));
            });
        }
    }

    var sources = profiles.Elements(OnvifClient.Schema + "VideoSourceConfiguration")
        .Elements(OnvifClient.Schema + "SourceToken").Select(e => e.Value)
        .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToArray();
    if (sources.Length == 0)
    {
        await ReportAsync("Video sources", async () =>
        {
            sources = await client.GetVideoSourcesAsync(capabilities);
            if (sources.Length == 0) throw new InvalidDataException("No source tokens for imaging.");
        });
    }
    foreach (var source in sources)
        await ReportAsync($"Imaging ({source})", async () =>
            PrintSettings(await client.GetImagingSettingsAsync(capabilities, source)));

    foreach (var kind in new[] { "AudioSource", "AudioEncoder", "AudioOutput", "AudioDecoder", "VideoEncoder" })
    {
        await ReportAsync($"{kind} configurations", async () =>
        {
            var configurations = await client.GetConfigurationsAsync(capabilities, kind);
            if (configurations.Length == 0) Console.WriteLine("  None returned.");
            foreach (var configuration in configurations)
            {
                Console.WriteLine($"  {configuration.Attribute("token")?.Value}");
                PrintSettings(configuration);
            }
        });
    }
    return complete ? 0 : 2;
}
catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or XmlException or TaskCanceledException)
{
    Console.Error.WriteLine($"Doorbell request failed: {ex.Message}");
    return 1;
}

static string? ReadEnvValue(string key)
{
    var directory = new DirectoryInfo(Environment.CurrentDirectory);
    var path = Path.Combine(directory.FullName, ".env");
    if (!File.Exists(path) && directory.Parent != null &&
        File.Exists(Path.Combine(directory.FullName, "HomeApp.csproj")))
        path = Path.Combine(directory.Parent.FullName, ".env");

    if (!File.Exists(path)) return null;

    foreach (var line in File.ReadLines(path))
    {
        var separator = line.IndexOf('=');
        if (separator < 0 || line[..separator].Trim() != key) continue;

        var value = line[(separator + 1)..].Trim();
        if (value.StartsWith('"') || value.StartsWith('\''))
        {
            if (value.Length < 2 || value[^1] != value[0])
                throw new InvalidDataException($"Unmatched quote in {key} in .env.");
            value = value[1..^1];
        }
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidDataException($"{key} is empty in .env.");
        return value;
    }
    return null;
}

static void PrintSettings(XElement settings)
{
    foreach (var field in settings.Descendants().Where(e => !e.HasElements && e.Value.Length > 0))
    {
        var path = field.AncestorsAndSelf().TakeWhile(e => e != settings).Reverse().Select(e => e.Name.LocalName);
        Console.WriteLine($"    {string.Join(".", path)}: {field.Value}");
    }
}
