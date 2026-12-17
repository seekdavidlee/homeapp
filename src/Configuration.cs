using System.Net;
using Microsoft.AspNetCore.WebUtilities;

namespace HomeApp;

internal sealed class Configuration : IConfiguration
{
    public Configuration(Uri? simulatorEndpoint, bool dashboard)
    {
        var password = Environment.GetEnvironmentVariable("HOMEAPP_DOORBELL_PASSWORD");
        DoorbellEndpoint = simulatorEndpoint ?? ReadDoorbellEndpoint();
        if (simulatorEndpoint is null && string.IsNullOrWhiteSpace(password))
        {
            password = Environment.GetEnvironmentVariable("VERIFICATION_CODE");
            if (string.IsNullOrWhiteSpace(password))
                password = ReadEnvValue("VERIFICATION_CODE");
        }
        DoorbellPassword = password;

        DashboardHost = Environment.GetEnvironmentVariable("HOMEAPP_DASHBOARD_HOST")?.Trim();
        if (dashboard && !string.IsNullOrEmpty(DashboardHost) &&
            Uri.CheckHostName(DashboardHost) is not (UriHostNameType.Dns or UriHostNameType.IPv4))
            throw new InvalidDataException("Set HOMEAPP_DASHBOARD_HOST to a single hostname or IPv4 address without a scheme, port, or path.");

        DashboardBindAll = string.Equals(Environment.GetEnvironmentVariable("HOMEAPP_DASHBOARD_BIND_ALL"),
            "true", StringComparison.OrdinalIgnoreCase);
        RecordingsRoot = DoorbellEndpoint.IsLoopback ? Path.Combine(Path.GetTempPath(), "HomeAppSimulator") :
            Environment.GetEnvironmentVariable("HOMEAPP_RECORDINGS_ROOT") ??
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos, Environment.SpecialFolderOption.DoNotVerify);
        BlobSasUri = dashboard ? ReadBlobSasUri() : null;
    }

    public Uri DoorbellEndpoint { get; }
    public string? DoorbellPassword { get; }
    public bool DashboardBindAll { get; }
    public string? DashboardHost { get; }
    public string RecordingsRoot { get; }
    public Uri? BlobSasUri { get; }

    private static Uri? ReadBlobSasUri()
    {
        var value = Environment.GetEnvironmentVariable("HOMEAPP_BLOB_SAS_URL");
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

    private static Uri ReadDoorbellEndpoint()
    {
        var deviceIp = Environment.GetEnvironmentVariable("DEVICE_IP");
        if (string.IsNullOrWhiteSpace(deviceIp))
            deviceIp = ReadEnvValue("DEVICE_IP");
        if (!IPAddress.TryParse(deviceIp, out var address))
            throw new InvalidDataException("Set DEVICE_IP to a valid IP address in the environment or .env.");

        return new UriBuilder(Uri.UriSchemeHttp, address.ToString()) { Path = "/onvif/device_service" }.Uri;
    }

    private static string? ReadEnvValue(string key)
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
}
