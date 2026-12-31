using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.WebUtilities;

namespace HomeApp;

internal sealed class Configuration : IConfiguration
{
    internal static readonly TimeSpan DefaultWeatherCacheDuration = TimeSpan.FromMinutes(30);
    private const int MaxWeatherCacheMinutes = (int)((uint.MaxValue - 1) / 60_000);
    private const int MaxAuthSessionHours = (int)(long.MaxValue / TimeSpan.TicksPerHour);

    internal static async Task<Configuration> LoadAsync(string[] args)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 64 * 1024
        };
        return await LoadAsync(FindEnvFile(), Environment.GetEnvironmentVariable, client, args);
    }

    internal static async Task<Configuration> LoadAsync(string envPath,
        Func<string, string?> readEnvironment, HttpClient client, string[]? args = null)
    {
        int? portOverride = args switch
        {
            null or [] => null,
            ["--port", var port] => ParsePort(port, "--port"),
            [var option] when option.StartsWith("--port=", StringComparison.Ordinal) =>
                ParsePort(option["--port=".Length..], "--port"),
            _ => throw new InvalidDataException("The only supported command-line option is --port <port>.")
        };
        var envLines = new Lazy<string[]>(() => File.Exists(envPath) ? File.ReadAllLines(envPath) : []);
        var location = readEnvironment("CONFIG_FILE") ?? ReadEnvValue(envLines.Value, "CONFIG_FILE");
        var remote = string.IsNullOrWhiteSpace(location) ? null : await ReadRemoteSettingsAsync(client, location);
        return new Configuration(envLines, readEnvironment, remote, portOverride);
    }

    private Configuration(Lazy<string[]> envLines,
        Func<string, string?> readEnvironment, Dictionary<string, string>? remote, int? portOverride)
    {
        string? ReadSetting(string key)
        {
            var value = readEnvironment(key);
            if (value is not null) return value;

            var localValue = ReadEnvValue(envLines.Value, key);
            if (localValue is not null)
                return key is "HOMEAPP_AUTH_PIN" or "HOMEAPP_AUTH_SESSION_HOURS" or "HOMEAPP_TRUSTED_PROXY_IP" ||
                    key.StartsWith("HOMEAPP_MAINTENANCE_", StringComparison.Ordinal) ||
                    !string.IsNullOrWhiteSpace(localValue) ? localValue : null;

            return remote?.GetValueOrDefault(key);
        }

        DashboardHost = ReadSetting("HOMEAPP_DASHBOARD_HOST")?.Trim();
        if (!string.IsNullOrEmpty(DashboardHost) &&
            Uri.CheckHostName(DashboardHost) is not (UriHostNameType.Dns or UriHostNameType.IPv4))
            throw new InvalidDataException("Set HOMEAPP_DASHBOARD_HOST to a single hostname or IPv4 address without a scheme, port, or path.");

        if (ReadSetting("HOMEAPP_TRUSTED_PROXY_IP")?.Trim() is { Length: > 0 } proxy)
        {
            if (!IPAddress.TryParse(proxy, out var address))
                throw new InvalidDataException("Set HOMEAPP_TRUSTED_PROXY_IP to a single IPv4 or IPv6 address, or leave it empty.");
            TrustedProxyIp = address;
        }

        DashboardBindAll = string.Equals(ReadSetting("HOMEAPP_DASHBOARD_BIND_ALL"),
            "true", StringComparison.OrdinalIgnoreCase);
        DashboardPort = portOverride ?? (ReadSetting("PORT") is { } port ? ParsePort(port, "PORT") : 5180);
        var pin = ReadSetting("HOMEAPP_AUTH_PIN");
        if (!string.IsNullOrEmpty(pin))
        {
            if (!PinAuthentication.IsPin(pin))
                throw new InvalidDataException("Set HOMEAPP_AUTH_PIN to 4–6 ASCII digits, or leave it empty.");
            AuthPin = pin;
            if (ReadSetting("HOMEAPP_AUTH_SESSION_HOURS") is { } hours)
            {
                if (!int.TryParse(hours, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                    value is < 1 or > MaxAuthSessionHours)
                    throw new InvalidDataException($"Set HOMEAPP_AUTH_SESSION_HOURS to a whole number from 1 to {MaxAuthSessionHours}.");
                AuthSessionLifetime = TimeSpan.FromHours(value);
            }
        }
        WeatherCacheDuration = ReadSetting("HOMEAPP_WEATHER_CACHE_MINUTES") is { } weatherCacheMinutes
            ? ParseWeatherCacheDuration(weatherCacheMinutes)
            : DefaultWeatherCacheDuration;
        Maintenance = new(
            HomeMaintenanceSettings.ParseBaseUrl(ReadSetting("HOMEAPP_MAINTENANCE_BASE_URL"), "HOMEAPP_MAINTENANCE_BASE_URL"),
            HomeMaintenanceSettings.ParseKey(ReadSetting("HOMEAPP_MAINTENANCE_INTEGRATION_KEY"), "HOMEAPP_MAINTENANCE_INTEGRATION_KEY"),
            ReadSetting("HOMEAPP_MAINTENANCE_POLL_MINUTES") is { } pollMinutes
                ? HomeMaintenanceSettings.ParsePollMinutes(pollMinutes, "HOMEAPP_MAINTENANCE_POLL_MINUTES")
                : HomeMaintenanceSettings.DefaultPollMinutes);

        DataRoot = ReadSetting("HOMEAPP_DATA_ROOT") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify), "HomeApp");
        if (!Path.IsPathFullyQualified(DataRoot))
            throw new InvalidDataException("Set HOMEAPP_DATA_ROOT to an absolute directory.");
    }

    public bool DashboardBindAll { get; }
    public string? DashboardHost { get; }
    internal IPAddress? TrustedProxyIp { get; }
    internal int DashboardPort { get; }
    internal string? AuthPin { get; }
    internal TimeSpan AuthSessionLifetime { get; } = TimeSpan.FromHours(24);
    internal TimeSpan WeatherCacheDuration { get; }
    internal HomeMaintenanceSettings Maintenance { get; }
    public string DataRoot { get; }

    private static TimeSpan ParseWeatherCacheDuration(string value)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ||
            minutes is < 1 or > MaxWeatherCacheMinutes)
            throw new InvalidDataException($"Set HOMEAPP_WEATHER_CACHE_MINUTES to a whole number from 1 to {MaxWeatherCacheMinutes}.");
        return TimeSpan.FromMinutes(minutes);
    }

    private static int ParsePort(string value, string setting)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            port is < 1 or > 65535)
            throw new InvalidDataException($"Set {setting} to a port number from 1 to 65535.");
        return port;
    }

    private static async Task<Dictionary<string, string>> ReadRemoteSettingsAsync(HttpClient client, string location)
    {
        if (!Uri.TryCreate(location.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.HostNameType != UriHostNameType.Dns || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            !uri.AbsolutePath.Trim('/').Contains('/') ||
            !QueryHelpers.ParseQuery(uri.Query).TryGetValue("sig", out var signature) ||
            signature.Count != 1 || string.IsNullOrWhiteSpace(signature[0]))
            throw new InvalidDataException("Set CONFIG_FILE to a full HTTPS Blob SAS URL for the configuration file.");

        try
        {
            using var response = await client.GetAsync(uri);
            if (!response.IsSuccessStatusCode)
                throw new InvalidDataException($"CONFIG_FILE returned HTTP {(int)response.StatusCode}. Check the blob path and SAS read access.");

            var settings = new Dictionary<string, string>(StringComparer.Ordinal);
            using var reader = new StringReader(await response.Content.ReadAsStringAsync());
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
                var separator = line.IndexOf('=');
                var key = separator < 0 ? "" : line[..separator].Trim();
                if (key.Length == 0 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ||
                    !TryUnquote(line[(separator + 1)..].Trim(), out var value) ||
                    !settings.TryAdd(key, value))
                    throw new InvalidDataException("CONFIG_FILE must contain valid .env entries with unique keys and matching quotes.");
            }
            return settings;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new InvalidDataException("Could not retrieve CONFIG_FILE. Check connectivity and ensure the file is at most 64 KiB.");
        }
    }

    private static string FindEnvFile()
    {
        var directory = new DirectoryInfo(Environment.CurrentDirectory);
        var path = Path.Combine(directory.FullName, ".env");
        if (!File.Exists(path) && directory.Parent != null &&
            File.Exists(Path.Combine(directory.FullName, "HomeApp.csproj")))
            path = Path.Combine(directory.Parent.FullName, ".env");

        return path;
    }

    private static string? ReadEnvValue(string[] lines, string key)
    {
        foreach (var line in lines)
        {
            var separator = line.IndexOf('=');
            if (separator < 0 || line[..separator].Trim() != key) continue;

            if (!TryUnquote(line[(separator + 1)..].Trim(), out var value))
                throw new InvalidDataException($"Unmatched quote in {key} in .env.");
            return value;
        }
        return null;
    }

    private static bool TryUnquote(string input, out string value)
    {
        value = input;
        if (!input.StartsWith('"') && !input.StartsWith('\'')) return true;
        if (input.Length < 2 || input[^1] != input[0]) return false;
        value = input[1..^1];
        return true;
    }
}
