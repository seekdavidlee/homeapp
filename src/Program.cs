using System.Text;
using System.Xml;
using System.Xml.Linq;
using HomeApp;
using Microsoft.AspNetCore.DataProtection;

Uri? simulatorEndpoint = null;
var dashboard = args.Length == 0 || args is ["--dashboard", ..];
if (args is ["--dashboard", ..]) args = args[1..];
else if (args is ["--report"]) args = [];
if (args is [var simulator] && Uri.TryCreate(simulator, UriKind.Absolute, out var local)
    && local.IsLoopback && local.Scheme == Uri.UriSchemeHttp)
    simulatorEndpoint = local;
else if (args.Length > 0)
{
    Console.Error.WriteLine("Usage: HomeApp | HomeApp --report | HomeApp [--dashboard] <loopback HTTP simulator URL>");
    return 1;
}
HomeApp.IConfiguration configuration;
try
{
    configuration = await Configuration.LoadAsync(simulatorEndpoint, dashboard);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
{
    Console.Error.WriteLine($"Cannot load HomeApp configuration: {ex.Message}");
    return 1;
}
var endpoint = configuration.DoorbellEndpoint;
var password = configuration.DoorbellPassword;
if (endpoint is not null && string.IsNullOrWhiteSpace(password) && !Console.IsInputRedirected)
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

if (endpoint is not null && string.IsNullOrWhiteSpace(password))
{
    Console.Error.WriteLine("Enter a verification code, or set HOMEAPP_DOORBELL_PASSWORD or VERIFICATION_CODE in the environment, .env, or CONFIG_FILE.");
    return 1;
}

if (dashboard)
{
    var builder = WebApplication.CreateBuilder();
    builder.Services.AddSingleton(configuration);
    var dataRoot = configuration.DataRoot;
    Directory.CreateDirectory(dataRoot);
    var protection = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(dataRoot, "keys")),
        options => options.SetApplicationName("HomeApp.Integrations"));
    var devices = new DeviceStore(Path.Combine(dataRoot, "devices.db"), protection.CreateProtector("DevicePassword.v1"));
    devices.Initialize();
    builder.Services.AddSingleton(devices);
    builder.Services.AddSingleton(provider => new DatabaseBackups(devices, dataRoot,
        protection.CreateProtector("DatabaseBackups.v1"), provider.GetRequiredService<ILogger<DatabaseBackups>>()));
    builder.Services.AddHostedService(provider => provider.GetRequiredService<DatabaseBackups>());
    builder.Services.AddSingleton<DeviceMonitoring>();
    builder.Services.AddHostedService(provider => provider.GetRequiredService<DeviceMonitoring>());
    builder.Services.AddHostedService<RecordingActionUploads>();
    builder.WebHost.UseStaticWebAssets();
    builder.WebHost.ConfigureKestrel(options =>
    {
        if (configuration.DashboardBindAll)
            options.ListenAnyIP(5180);
        else
            options.ListenLocalhost(5180);
    });
    if (endpoint is not null && password is not null)
    {
        builder.Services.AddSingleton(_ => new OnvifClient(endpoint, "admin", password));
        builder.Services.AddSingleton<HomeApp.DoorbellMonitor>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<HomeApp.DoorbellMonitor>());
        builder.Services.AddSingleton(provider => new HomeApp.MotionRecorder(
            provider.GetRequiredService<OnvifClient>(), provider.GetRequiredService<HomeApp.DoorbellMonitor>(),
            provider.GetRequiredService<ILogger<HomeApp.MotionRecorder>>(),
            configuration.RecordingsRoot, configuration.BlobSasUri != null));
        builder.Services.AddHostedService(provider => provider.GetRequiredService<HomeApp.MotionRecorder>());
        if (configuration.BlobSasUri is { } blobSasUri)
            builder.Services.AddSingleton<IRecordingUploadClient>(_ => new AzureBlobRecordingClient(blobSasUri));
        builder.Services.AddSingleton(provider => new BlobRecordingUploader(
            provider.GetRequiredService<MotionRecorder>().Folder, provider.GetRequiredService<ILogger<BlobRecordingUploader>>(),
            provider.GetService<IRecordingUploadClient>()));
        builder.Services.AddHostedService(provider => provider.GetRequiredService<BlobRecordingUploader>());
    }
    builder.Services.AddRazorComponents().AddInteractiveServerComponents(options =>
        options.DisconnectedCircuitRetentionPeriod = TimeSpan.FromSeconds(10));
    var app = builder.Build();
    app.Use(async (context, next) =>
    {
        var request = context.Request;
        var host = request.Host.Host;
        var allowedHost = host is "localhost" or "127.0.0.1" or "::1" or "[::1]" ||
            string.Equals(host, configuration.DashboardHost, StringComparison.OrdinalIgnoreCase);
        if (!allowedHost ||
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
    app.MapGet("/classic.wav", () => Results.File(DoorbellChime.Melody, "audio/wav"));
    app.MapRazorComponents<HomeApp.App>().AddInteractiveServerRenderMode();
    await app.RunAsync();
    return 0;
}

if (endpoint is null || password is null)
{
    Console.Error.WriteLine("Cannot load HomeApp configuration: Set DEVICE_IP to a valid IP address in the environment, .env, or CONFIG_FILE.");
    return 1;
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

static void PrintSettings(XElement settings)
{
    foreach (var field in settings.Descendants().Where(e => !e.HasElements && e.Value.Length > 0))
    {
        var path = field.AncestorsAndSelf().TakeWhile(e => e != settings).Reverse().Select(e => e.Name.LocalName);
        Console.WriteLine($"    {string.Join(".", path)}: {field.Value}");
    }
}
