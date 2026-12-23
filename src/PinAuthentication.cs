using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.StaticAssets;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;

namespace HomeApp;

internal sealed class PinAuthentication(Configuration configuration, TimeProvider clock, IMemoryCache cache)
{
    internal const string SessionClaim = "homeapp-session";
    internal const string WallHubUrl = "/_blazor?wall=1";
    private const string SignInPath = "/sign-in";
    private static readonly TimeSpan AttemptWindow = TimeSpan.FromMinutes(5);
    private static readonly HashSet<string> DashboardAssets = new(StringComparer.Ordinal)
    {
        "dashboard.css", "sounds.js", "video.js", "doorbell.wav", "pin.js", "_framework/blazor.web.js"
    };
    private readonly object attemptLock = new();
    private readonly Configuration settings = configuration;
    private readonly TimeProvider time = clock;
    private readonly IMemoryCache entries = cache;

    internal static bool IsPin(string value) =>
        value.Length is >= 4 and <= 6 && value.All(char.IsAsciiDigit);

    internal static void AddServices(IServiceCollection services)
    {
        services.AddMemoryCache();
        services.AddSingleton<PinAuthentication>();
        services.AddSignalR(options => options.AddFilter<PinBlazorHubFilter>());
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.Cookie.Name = "HomeApp.Session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.SlidingExpiration = false;
            options.Events.OnValidatePrincipal = context =>
            {
                var auth = context.HttpContext.RequestServices.GetRequiredService<PinAuthentication>();
                // The wall only issues and accepts public Blazor state, even in a signed-in browser.
                if (IsWallPage(context.Request) || IsWallTransport(context.HttpContext) ||
                    auth.GetSession(context.Principal) is null)
                    context.RejectPrincipal();
                return Task.CompletedTask;
            };
        });
    }

    internal static void Map(WebApplication app)
    {
        app.MapGet(SignInPath, (string? returnUrl) => Page(LocalTarget(returnUrl)));
        app.MapPost(SignInPath, SignInAsync);
        app.MapPost("/sign-out", SignOutAsync);
    }

    internal async Task GateAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        var endpoint = context.GetEndpoint();
        var asset = endpoint?.Metadata.GetMetadata<StaticAssetDescriptor>();
        var hub = IsHubTransport(context);
        var publicBlazor = IsWallTransport(context) ||
            (IsBlazorEndpoint(context) && request.Path.Value is "/_blazor/disconnect" or "/_blazor/initializers");
        var wallPage = IsWallPage(request);
        var read = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);
        var publicAsset = asset is not null && DashboardAssets.Contains(
            asset.Properties.FirstOrDefault(property => property.Name == "label")?.Value ?? asset.Route);
        var session = GetSession(context.User);
        if (!publicAsset)
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.CacheControl = "no-store";
                // Load the wall in its own document so it doesn't reuse a private Blazor connection.
                if (wallPage) context.Response.Headers.Remove("blazor-enhanced-nav");
                return Task.CompletedTask;
            });
        if (session is null && !publicBlazor && !publicAsset &&
            !wallPage && !(read && request.Path.Value == "/classic.wav") &&
            !(request.Path == SignInPath && (read || HttpMethods.IsPost(request.Method))))
        {
            if (read && endpoint?.Metadata.GetMetadata<ComponentTypeMetadata>() is not null)
                context.Response.Redirect(QueryHelpers.AddQueryString(SignInPath, "returnUrl", $"{request.Path}{request.QueryString}"));
            else
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        using var protectionScope = PinBlazorProtection.Enter(context.User);
        if (!hub || session is null)
        {
            await next(context);
            return;
        }

        // A connected transport doesn't re-read cookies. End it on expiry or server-side logout.
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        using var abort = session.Revoked.Token.Register(context.Abort);
        var expiration = ExpireTransportAsync(session.Expires, context, lifetime.Token);
        try { await next(context); }
        finally
        {
            await lifetime.CancelAsync();
            await expiration;
        }
    }

    internal static bool IsWallPage(HttpRequest request) =>
        request.Path.Value == "/dashboard" && (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method));

    private static bool IsBlazorEndpoint(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<InteractiveServerRenderMode>() is not null;

    private static bool IsHubTransport(HttpContext context) =>
        IsBlazorEndpoint(context) && context.Request.Path.Value is "/_blazor" or "/_blazor/negotiate";

    private static bool IsWallTransport(HttpContext context) =>
        IsHubTransport(context) && context.Request.Query["wall"] == "1";

    private async Task ExpireTransportAsync(DateTimeOffset expires, HttpContext context, CancellationToken cancellation)
    {
        try
        {
            while (expires - time.GetUtcNow() is { } remaining && remaining > TimeSpan.Zero)
                await Task.Delay(remaining > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : remaining, time, cancellation);
            context.Abort();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    private static async Task<IResult> SignInAsync(HttpContext context, IAntiforgery antiforgery, PinAuthentication auth)
    {
        if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest("Refresh the sign-in page and try again.");
        var form = await context.Request.ReadFormAsync();
        var target = LocalTarget(form["returnUrl"]);
        var pin = form["pin"].ToString();
        var status = auth.CheckAttempt(context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "local", pin);
        if (status == StatusCodes.Status429TooManyRequests)
        {
            context.Response.Headers.RetryAfter = "300";
            return Page(target, "Too many attempts. Wait a few minutes and try again.", status);
        }
        if (status != StatusCodes.Status200OK)
            return Page(target, "Incorrect PIN. Try again.", status);

        var now = auth.time.GetUtcNow();
        var lifetime = auth.settings.AuthSessionLifetime;
        var expires = lifetime >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + lifetime;
        var id = Guid.NewGuid().ToString("N");
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new(ClaimTypes.NameIdentifier, id), new(SessionClaim, id)], CookieAuthenticationDefaults.AuthenticationScheme));
        auth.entries.Set((SessionClaim, id), new Session(expires), expires);
        await context.SignInAsync(principal, new AuthenticationProperties { IsPersistent = true, ExpiresUtc = expires });
        return Results.LocalRedirect(target);
    }

    private static async Task<IResult> SignOutAsync(HttpContext context, IAntiforgery antiforgery, PinAuthentication auth)
    {
        if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest("Refresh the page and try again.");
        if (context.User.FindFirstValue(SessionClaim) is { } id && auth.GetSession(context.User) is { } session)
        {
            auth.entries.Remove((SessionClaim, id));
            await session.Revoked.CancelAsync();
        }
        await context.SignOutAsync();
        return Results.LocalRedirect(SignInPath);
    }

    private Session? GetSession(ClaimsPrincipal? user) =>
        user?.FindFirstValue(SessionClaim) is { } id &&
        entries.Get<Session>((SessionClaim, id)) is { } session && session.Expires > time.GetUtcNow() ? session : null;

    internal bool IsCurrent(ClaimsPrincipal? user) =>
        user?.FindFirstValue(SessionClaim) is null || GetSession(user) is not null;

    private int CheckAttempt(string address, string pin)
    {
        lock (attemptLock)
        {
            var key = ("pin-attempts", address);
            var now = time.GetUtcNow();
            var attempts = entries.Get<Attempts>(key);
            if (attempts is not null && attempts.Until <= now) attempts = null;
            if (attempts is { Count: >= 5 }) return StatusCodes.Status429TooManyRequests;
            if (IsPin(pin) && CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(pin), Encoding.ASCII.GetBytes(settings.AuthPin!)))
            {
                entries.Remove(key);
                return StatusCodes.Status200OK;
            }

            var until = attempts?.Until ?? now + AttemptWindow;
            entries.Set(key, new Attempts((attempts?.Count ?? 0) + 1, until), until);
            return StatusCodes.Status401Unauthorized;
        }
    }

    private static string LocalTarget(string? url) =>
        url is { Length: > 0 } && url[0] == '/' && (url.Length == 1 || url[1] is not ('/' or '\\')) &&
        !url.Any(char.IsControl) ? url : "/";

    private static RazorComponentResult<SignIn> Page(string target, string? error = null, int status = 200) =>
        new(new { ReturnUrl = target, Error = error }) { StatusCode = status };

    private sealed record Attempts(int Count, DateTimeOffset Until);
    private sealed record Session(DateTimeOffset Expires)
    {
        internal CancellationTokenSource Revoked { get; } = new();
    }
}
