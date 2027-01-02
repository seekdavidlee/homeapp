using HomeApp;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
builder.WebHost.ConfigureKestrel(options =>
{
    if (configuration.DashboardBindAll)
        options.ListenAnyIP(configuration.DashboardPort);
    else
        options.ListenLocalhost(configuration.DashboardPort);
});
await using var app = Program.BuildApp(builder, configuration);
await app.RunAsync();
return 0;

internal partial class Program
{
    internal static WebApplication BuildApp(WebApplicationBuilder builder, Configuration configuration)
    {
        builder.Services.AddSingleton<HomeApp.IConfiguration>(configuration);
        builder.Services.AddSingleton(configuration);
        var dataRoot = configuration.DataRoot;
        Directory.CreateDirectory(dataRoot);
        var protection = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(dataRoot, "keys")),
            options => options.SetApplicationName("HomeApp.Integrations"));
        if (configuration.AuthPin is not null)
        {
            var sessionProtection = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(dataRoot, "keys")),
                options => options.SetApplicationName("HomeApp.Authentication"));
            builder.Services.AddSingleton<IDataProtectionProvider>(new PinBlazorProtection(sessionProtection));
            PinAuthentication.AddServices(builder.Services);
        }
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
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddHttpClient(nameof(HomeMaintenanceFeed), client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            client.MaxResponseContentBufferSize = 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ActivityHeadersPropagator = null
        }).RemoveAllLoggers();
        builder.Services.AddSingleton(provider => new HomeMaintenanceFeed(devices, configuration.Maintenance,
            provider.GetRequiredService<IHttpClientFactory>(), provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<HomeMaintenanceFeed>>()));
        builder.Services.AddHostedService(provider => provider.GetRequiredService<HomeMaintenanceFeed>());
        builder.Services.AddHttpClient(nameof(HomeEnergyFeed), client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            client.MaxResponseContentBufferSize = 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ActivityHeadersPropagator = null
        }).RemoveAllLoggers();
        builder.Services.AddSingleton<HomeEnergyFeed>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<HomeEnergyFeed>());
        builder.Services.AddSingleton<DashboardCalendarPrivacy>();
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
        builder.Services.AddSingleton(provider => new WeatherForecast(provider.GetRequiredService<IHttpClientFactory>(),
            provider.GetRequiredService<TimeProvider>(), configuration.WeatherCacheDuration));
        builder.Services.AddHttpClient(nameof(WeatherForecast), client =>
        {
            client.BaseAddress = new Uri("https://api.open-meteo.com/");
            client.Timeout = TimeSpan.FromSeconds(10);
        }).RemoveAllLoggers();
        builder.WebHost.UseStaticWebAssets();
        builder.Services.AddRazorComponents().AddInteractiveServerComponents(options =>
            options.DisconnectedCircuitRetentionPeriod = TimeSpan.FromSeconds(10));
        // The framework's forwarding environment switch must not widen HomeApp's proxy trust.
        builder.Services.PostConfigure<ForwardedHeadersOptions>(options =>
        {
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            options.ForwardedHeaders = ForwardedHeaders.None;
            options.ForwardLimit = 1;
            if (configuration.TrustedProxyIp is { } proxy)
            {
                options.KnownProxies.Add(proxy);
                options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
            }
        });
        var app = builder.Build();
        if (configuration.TrustedProxyIp is not null)
            app.UseForwardedHeaders();
        app.UseRouting();
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            var host = request.Host.Host;
            var allowedHost = host is "localhost" or "127.0.0.1" or "::1" or "[::1]" ||
                string.Equals(host, configuration.DashboardHost, StringComparison.OrdinalIgnoreCase);
            if (!allowedHost ||
                (request.Headers.TryGetValue("Origin", out var origin) && origin != $"{request.Scheme}://{request.Host}"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            context.Response.Headers["X-Frame-Options"] = "DENY";
            await next();
        });
        if (configuration.AuthPin is not null)
        {
            app.UseAuthentication();
            var pinAuthentication = app.Services.GetRequiredService<PinAuthentication>();
            app.Use(pinAuthentication.GateAsync);
            PinAuthentication.Map(app);
        }
        app.UseAntiforgery();
        app.MapStaticAssets();
        app.MapGet("/classic.wav", () => Results.File(DoorbellChime.Melody, "audio/wav"));
        app.MapGet("/recordings/thumbnail/{session}", (HttpContext context, RecordingMedia media, string session) =>
            media.StreamAsync(context, session));
        app.MapGet("/recordings/video/{session}/{part:int}", (HttpContext context, RecordingMedia media, string session, int part) =>
            media.StreamAsync(context, session, part));
        app.MapRazorComponents<HomeApp.App>().AddInteractiveServerRenderMode();
        return app;
    }
}
