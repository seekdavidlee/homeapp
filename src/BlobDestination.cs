using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace HomeApp;

internal static class BlobDestination
{
    internal static string ContainerIdentity(Uri sas) => sas.GetLeftPart(UriPartial.Path).TrimEnd('/');

    internal static bool CanRead(Uri sas) =>
        !QueryHelpers.ParseQuery(sas.Query).TryGetValue("sp", out var permissions) ||
        (permissions.Count == 1 && permissions[0]?.Contains('r') == true);

    internal static Uri ContainerSas(string url, bool requireContainerScope = false)
    {
        if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
            uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
            Regex.IsMatch(uri.Host, @"^[a-z0-9]{3,24}\.blob\.core\.windows\.net$") &&
            Regex.IsMatch(uri.AbsolutePath, @"^/[a-z0-9][a-z0-9-]{1,61}[a-z0-9]/?$"))
        {
            var query = QueryHelpers.ParseQuery(uri.Query);
            if (query.TryGetValue("sig", out var signature) && signature.Count == 1 &&
                !string.IsNullOrWhiteSpace(signature[0]) &&
                (!requireContainerScope || (query.TryGetValue("sr", out var resource) && resource.Count == 1 && resource[0] == "c")))
                return uri;
        }
        throw new InvalidDataException("Use a full HTTPS Azure Blob container SAS URL with a signature.");
    }

    internal static string Prefix(string? value)
    {
        var prefix = (value ?? "").Trim().Trim('/');
        if (prefix.Length == 0) return "";
        var segments = prefix.Split('/');
        if (prefix.Length > 512 || segments.Length > 50 || segments.Any(segment =>
            string.IsNullOrWhiteSpace(segment) || segment.EndsWith('.') ||
            segment.Any(c => char.IsControl(c) || c == '\\')))
            throw new InvalidDataException("Enter a folder prefix of up to 512 characters and 50 levels, without empty segments, backslashes, or trailing dots.");
        return prefix + "/";
    }
}
