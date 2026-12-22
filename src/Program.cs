using HomeApp;
using Microsoft.AspNetCore.DataProtection;

Configuration configuration;
try
{
    configuration = await Configuration.LoadAsync(args);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
{
    Console.Error.WriteLine($"Cannot load HomeApp configuration: {ex.Message}");
    return 1;
}

var builder = WebApplication.CreateBuilder();
builder.Services.AddSingleton<HomeApp.IConfiguration>(configuration);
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
builder.Services.AddSingleton<RecordingActionUploads>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<RecordingActionUploads>());
builder.Services.AddSingleton<RecordingMedia>();
builder.Services.AddHttpClient<WeatherGeocoding>(client =>
{
    client.BaseAddress = new Uri("https://geocoding-api.open-meteo.com/");
    client.Timeout = TimeSpan.FromSeconds(10);
}).RemoveAllLoggers();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient(nameof(DashboardCalendarFeed), client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
    client.MaxResponseContentBufferSize = DashboardCalendarFeed.MaxFeedBytes;
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
    ActivityHeadersPropagator = null
}).RemoveAllLoggers();
builder.Services.AddSingleton(provider => new DashboardCalendarFeed(devices,
    provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(DashboardCalendarFeed)),
    provider.GetRequiredService<TimeProvider>(),
    provider.GetRequiredService<ILogger<DashboardCalendarFeed>>()));
builder.Services.AddHostedService(provider => provider.GetRequiredService<DashboardCalendarFeed>());
builder.Services.AddSingleton(provider => new DashboardThermostatFeed(
    devices, () => new TccClient(TccClient.CreateHttpClient()),
    provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILogger<DashboardThermostatFeed>>()));
builder.Services.AddHostedService(provider => provider.GetRequiredService<DashboardThermostatFeed>());
builder.Services.AddSingleton(provider => new WeatherForecast(provider.GetRequiredService<IHttpClientFactory>(),
    provider.GetRequiredService<TimeProvider>(), configuration.WeatherCacheDuration));
builder.Services.AddHttpClient(nameof(WeatherForecast), client =>
{
    client.BaseAddress = new Uri("https://api.open-meteo.com/");
    client.Timeout = TimeSpan.FromSeconds(10);
}).RemoveAllLoggers();
builder.WebHost.UseStaticWebAssets();
builder.WebHost.ConfigureKestrel(options =>
{
    if (configuration.DashboardBindAll)
        options.ListenAnyIP(configuration.DashboardPort);
    else
        options.ListenLocalhost(configuration.DashboardPort);
});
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
app.MapGet("/recordings/thumbnail/{session}", (HttpContext context, RecordingMedia media, string session) =>
    media.StreamAsync(context, session));
app.MapGet("/recordings/video/{session}/{part:int}", (HttpContext context, RecordingMedia media, string session, int part) =>
    media.StreamAsync(context, session, part));
app.MapRazorComponents<HomeApp.App>().AddInteractiveServerRenderMode();
await app.RunAsync();
return 0;
