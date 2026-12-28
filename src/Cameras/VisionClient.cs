using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HomeApp;

internal sealed record VisionDetection(string Label, [property: JsonRequired] double Confidence, double[] Box);

internal sealed class VisionClient(Uri endpoint, string token)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private sealed record Result(VisionDetection[] Detections, [property: JsonRequired] double InferenceMs);
    private sealed record Ready(string Model);
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { MaxResponseContentBufferSize = 64 * 1024, Timeout = TimeSpan.FromSeconds(5) };

    internal static Uri Endpoint(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.AbsolutePath != "/" || !(uri.Scheme == "https" ||
                uri.Scheme == "http" && (uri.IsLoopback || uri.Host == "homeapp-vision" || IsPrivateIPv4(uri))))
            throw new InvalidDataException("Use an HTTPS origin, http://homeapp-vision:8000, or HTTP with a loopback or private IPv4 address.");
        return uri;
    }

    private static bool IsPrivateIPv4(Uri uri) =>
        uri.HostNameType == UriHostNameType.IPv4 && IPAddress.TryParse(uri.Host, out var address) &&
        address.GetAddressBytes() is [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _];

    private async Task<byte[]> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await Http.SendAsync(request, cancellation);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentType?.MediaType != "application/json")
            throw new InvalidDataException("Expected JSON from Vision.");
        return await response.Content.ReadAsByteArrayAsync(cancellation);
    }

    internal async Task TestAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, "ready"));
        var data = await SendAsync(request, CancellationToken.None);
        if (JsonSerializer.Deserialize<Ready>(data, Json)?.Model != "yolox_tiny")
            throw new InvalidDataException("Unexpected Vision model.");
    }

    internal async Task<VisionDetection[]> DetectAsync(byte[] jpeg, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "detect"));
        request.Content = new ByteArrayContent(jpeg);
        request.Content.Headers.ContentType = new("image/jpeg");
        return Parse(await SendAsync(request, cancellation));
    }

    internal static VisionDetection[] Parse(byte[] data)
    {
        var result = JsonSerializer.Deserialize<Result>(data, Json);
        if (result?.Detections is not { Length: <= 100 } detections ||
            !double.IsFinite(result.InferenceMs) || result.InferenceMs < 0 ||
            detections.Any(d => d == null || string.IsNullOrWhiteSpace(d.Label) ||
                !double.IsFinite(d.Confidence) || d.Confidence is < 0 or > 1 ||
                d.Box is not [var left, var top, var right, var bottom] ||
                d.Box.Any(n => !double.IsFinite(n) || n < 0) || left >= right || top >= bottom))
            throw new InvalidDataException("Invalid Vision response.");
        return detections;
    }
}
