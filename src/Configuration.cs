using System.Net;
using Microsoft.AspNetCore.WebUtilities;

namespace HomeApp;

internal sealed class Configuration : IConfiguration
{
    internal static async Task<Configuration> LoadAsync(Uri? simulatorEndpoint, bool dashboard)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 64 * 1024
        };
        return await LoadAsync(simulatorEndpoint, dashboard, FindEnvFile(), Environment.GetEnvironmentVariable, client);
    }

    internal static async Task<Configuration> LoadAsync(Uri? simulatorEndpoint, bool dashboard, string envPath,
        Func<string, string?> readEnvironment, HttpClient client)
    {
        var envLines = new Lazy<string[]>(() => File.Exists(envPath) ? File.ReadAllLines(envPath) : []);
        var location = readEnvironment("CONFIG_FILE") ?? ReadEnvValue(envLines.Value, "CONFIG_FILE", false);
        var remote = string.IsNullOrWhiteSpace(location) ? null : await ReadRemoteSettingsAsync(client, location);
        return new Configuration(simulatorEndpoint, dashboard, envLines, readEnvironment, remote);
    }

    internal Configuration(Uri? simulatorEndpoint, bool dashboard, string envPath, Func<string, string?> readEnvironment)
        : this(simulatorEndpoint, dashboard,
            new Lazy<string[]>(() => File.Exists(envPath) ? File.ReadAllLines(envPath) : []), readEnvironment, null)
    {
    }

    private Configuration(Uri? simulatorEndpoint, bool dashboard, Lazy<string[]> envLines,
        Func<string, string?> readEnvironment, Dictionary<string, string>? remote)
    {
        string? ReadSetting(string key, bool requireNonBlank = false)
        {
            var value = readEnvironment(key);
            if (value is not null && (!requireNonBlank || !string.IsNullOrWhiteSpace(value)))
                return value;

            var localValue = ReadEnvValue(envLines.Value, key, requireNonBlank);
            if (localValue is not null)
                return string.IsNullOrWhiteSpace(localValue) ? null : localValue;

            return remote?.GetValueOrDefault(key);
        }

        DoorbellEndpoint = simulatorEndpoint ?? ReadDoorbellEndpoint(ReadSetting("DEVICE_IP", requireNonBlank: true));
        if (DoorbellEndpoint is not null)
        {
            var password = ReadSetting("HOMEAPP_DOORBELL_PASSWORD");
            if (simulatorEndpoint is null && string.IsNullOrWhiteSpace(password))
                password = ReadSetting("VERIFICATION_CODE", requireNonBlank: true);
            DoorbellPassword = password;
        }

        DashboardHost = ReadSetting("HOMEAPP_DASHBOARD_HOST")?.Trim();
        if (dashboard && !string.IsNullOrEmpty(DashboardHost) &&
            Uri.CheckHostName(DashboardHost) is not (UriHostNameType.Dns or UriHostNameType.IPv4))
            throw new InvalidDataException("Set HOMEAPP_DASHBOARD_HOST to a single hostname or IPv4 address without a scheme, port, or path.");

        DashboardBindAll = string.Equals(ReadSetting("HOMEAPP_DASHBOARD_BIND_ALL"),
            "true", StringComparison.OrdinalIgnoreCase);
        DataRoot = dashboard ? ReadSetting("HOMEAPP_DATA_ROOT") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify), "HomeApp") : "";
        if (dashboard && !Path.IsPathFullyQualified(DataRoot))
            throw new InvalidDataException("Set HOMEAPP_DATA_ROOT to an absolute directory.");
        RecordingsRoot = DoorbellEndpoint?.IsLoopback == true ? Path.Combine(Path.GetTempPath(), "HomeAppSimulator") :
            ReadSetting("HOMEAPP_RECORDINGS_ROOT") ??
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos, Environment.SpecialFolderOption.DoNotVerify);
        BlobSasUri = dashboard ? ReadBlobSasUri(ReadSetting("HOMEAPP_BLOB_SAS_URL")) : null;
    }

    /// <inheritdoc/>
    public Uri? DoorbellEndpoint { get; }
    public string? DoorbellPassword { get; }
    public bool DashboardBindAll { get; }
    public string? DashboardHost { get; }
    public string RecordingsRoot { get; }
    public string DataRoot { get; }
    public Uri? BlobSasUri { get; }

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

    private static Uri? ReadBlobSasUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        if (Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.HostNameType == UriHostNameType.Dns && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
            uri.AbsolutePath.Trim('/') is { Length: > 0 } container && !container.Contains('/'))
        {
            var query = QueryHelpers.ParseQuery(uri.Query);
            if (query.TryGetValue("sr", out var resource) && resource.Count == 1 && resource[0] == "c" &&
                query.TryGetValue("sig", out var signature) && signature.Count == 1 && !string.IsNullOrWhiteSpace(signature[0]))
                return uri;
        }

        throw new InvalidDataException("Set HOMEAPP_BLOB_SAS_URL to a full HTTPS Blob container SAS URL, or unset it for local-only recording.");
    }

    private static Uri? ReadDoorbellEndpoint(string? deviceIp)
    {
        if (string.IsNullOrWhiteSpace(deviceIp)) return null;

        if (!IPAddress.TryParse(deviceIp, out var address))
            throw new InvalidDataException("Set DEVICE_IP to a valid IP address in the environment, .env, or CONFIG_FILE.");

        return new UriBuilder(Uri.UriSchemeHttp, address.ToString()) { Path = "/onvif/device_service" }.Uri;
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

    private static string? ReadEnvValue(string[] lines, string key, bool requireNonBlank)
    {
        foreach (var line in lines)
        {
            var separator = line.IndexOf('=');
            if (separator < 0 || line[..separator].Trim() != key) continue;

            if (!TryUnquote(line[(separator + 1)..].Trim(), out var value))
                throw new InvalidDataException($"Unmatched quote in {key} in .env.");
            if (!string.IsNullOrWhiteSpace(value))
                return value;
            if (requireNonBlank)
                throw new InvalidDataException($"{key} is empty in .env.");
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
