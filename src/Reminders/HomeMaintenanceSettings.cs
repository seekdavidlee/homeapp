using System.Globalization;

namespace HomeApp;

internal sealed class HomeMaintenanceSettings(Uri? baseUrl = null, string? integrationKey = null,
    int pollMinutes = HomeMaintenanceSettings.DefaultPollMinutes)
{
    internal const int DefaultPollMinutes = 15;
    internal Uri? BaseUrl { get; } = baseUrl;
    internal string? IntegrationKey { get; } = integrationKey;
    internal int PollMinutes { get; } = pollMinutes;

    internal static Uri? ParseBaseUrl(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            url.Host.Length == 0 || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0)
            throw new InvalidDataException($"{label} must be an HTTPS base URL without credentials, a query, or a fragment.");
        return new Uri(url.AbsoluteUri.TrimEnd('/') + "/");
    }

    internal static string? ParseKey(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Any(c => c is < '!' or > '~'))
            throw new InvalidDataException($"{label} cannot contain whitespace or control characters.");
        return value;
    }

    internal static int ParsePollMinutes(string value, string label)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ||
            minutes is < 1 or > 120)
            throw new InvalidDataException($"{label} must be a whole number from 1 to 120.");
        return minutes;
    }
}
