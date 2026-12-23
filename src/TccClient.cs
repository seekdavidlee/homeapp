using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace HomeApp;

internal enum TccMode { EmergencyHeat, Heat, Off, Cool, Auto }
internal enum TccActivity { Neither, Heating, Cooling }

internal sealed record TccReading(double Temperature, string Unit, double? Humidity = null,
    TccMode? Mode = null, TccActivity? Activity = null);
internal sealed record TccDeviceReading(long Id, string Name, TccReading? Reading);

internal sealed class TccClient(HttpClient client) : IDisposable
{
    private const int MaxRetries = 3;
    private static readonly TimeSpan RateLimitDelay = TimeSpan.FromSeconds(10);
    private enum SessionState { SignedOut, Unverified, Verified }
    private SessionState session;

    internal static HttpClient CreateHttpClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ActivityHeadersPropagator = null,
    })
    {
        BaseAddress = new Uri("https://www.mytotalconnectcomfort.com/portal/"),
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 1024 * 1024,
    };

    internal async Task<IReadOnlyList<TccDeviceReading>> ReadAsync(string username, string password, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        Dictionary<long, TccDeviceReading>? results = null;
        var pending = new HashSet<long>();
        var rateLimited = false;
        for (var attempt = 0; ; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(rateLimited ? RateLimitDelay : TimeSpan.FromSeconds(1 << (attempt - 1)), clock, cancellationToken);
            rateLimited = false;
            cancellationToken.ThrowIfCancellationRequested();

            if (results is null || session != SessionState.Verified)
            {
                try
                {
                    var devices = await DiscoverAsync(username, password, clock.GetLocalNow(), cancellationToken);
                    if (results is null)
                    {
                        results = devices.DistinctBy(device => device.DeviceID)
                            .ToDictionary(device => device.DeviceID, device => new TccDeviceReading(device.DeviceID, device.Name!, null));
                        pending.UnionWith(results.Keys);
                    }
                }
                catch (Exception ex) when (IsReadFailure(ex) && !cancellationToken.IsCancellationRequested)
                {
                    if (attempt < MaxRetries && IsRetryable(ex)) continue;
                    if (results is null) throw;
                    return results.Values.ToArray();
                }
            }

            foreach (var id in pending.ToArray())
            {
                try
                {
                    var (reading, retry) = await ReadDeviceAsync(id, cancellationToken);
                    results[id] = results[id] with { Reading = reading };
                    if (!retry) pending.Remove(id);
                }
                catch (Exception ex) when (IsReadFailure(ex) && !cancellationToken.IsCancellationRequested)
                {
                    if (ex is DataRateLimitException)
                    {
                        rateLimited = true;
                        continue;
                    }
                    if (ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests })
                        return results.Values.ToArray();
                    if (!IsRetryable(ex)) pending.Remove(id);
                }
            }

            if (pending.Count == 0 || attempt == MaxRetries)
                return results.Values.ToArray();
        }
    }

    private async Task<Device[]> DiscoverAsync(string username, string password, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var hadSession = session == SessionState.Verified;
        if (session == SessionState.SignedOut)
        {
            await SignInAsync(username, password, now, cancellationToken);
            session = SessionState.Unverified;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "Location/GetLocationListData?page=1&filter=");
        using var response = await SendAsync(request, hadSession, cancellationToken);
        Location[] locations;
        try
        {
            locations = await ReadJsonAsync(response, TccJson.Default.LocationArray, cancellationToken);
        }
        catch (JsonException ex)
        {
            // An expired session can return the sign-in page with HTTP 200.
            throw AuthenticationFailure(hadSession, ex);
        }
        var devices = locations.SelectMany(location => location?.Devices ?? throw new JsonException()).ToArray();
        if (devices.Any(device => device is null || device.DeviceID <= 0 || string.IsNullOrWhiteSpace(device.Name)))
            throw new JsonException();
        session = SessionState.Verified;
        return devices;
    }

    private async Task SignInAsync(string username, string password, DateTimeOffset now, CancellationToken cancellationToken)
    {
        using var landing = await client.GetAsync("", cancellationToken);
        landing.EnsureSuccessStatusCode();

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = username,
            ["Password"] = password,
            ["RememberMe"] = "false",
            ["timeOffset"] = (-now.Offset.TotalMinutes).ToString(CultureInfo.InvariantCulture),
        });
        using var login = await client.PostAsync("", form, cancellationToken);
        if (IsSignInRateLimitRedirect(login))
            throw new HttpRequestException("TCC rate-limited sign-in.", null, HttpStatusCode.TooManyRequests);

        // Discovery verifies access; a login redirect alone does not.
        if (login.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.SeeOther))
            login.EnsureSuccessStatusCode();
    }

    private async Task<(TccReading? Reading, bool Retry)> ReadDeviceAsync(long id, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"Device/CheckDataSession/{id}");
        using var response = await SendAsync(request, true, cancellationToken);
        var status = await ReadJsonAsync(response, TccJson.Default.DeviceStatus, cancellationToken);
        if (IsFlag(status.DeviceLive, false) || IsFlag(status.CommunicationLost, true))
            return (null, true);

        if (IsFlag(status.Success, true) &&
            IsFlag(status.DeviceLive, true) &&
            IsFlag(status.CommunicationLost, false) &&
            status.LatestData?.UiData is { DispTemperature: double temperature, DisplayUnits: "F" or "C" } data &&
            double.IsFinite(temperature))
        {
            var humidity = IsFlag(data.IndoorHumiditySensorAvailable, true) &&
                IsFlag(data.IndoorHumiditySensorNotFault, true) &&
                ReadNumber(data.IndoorHumidity) is >= 0 and <= 100 and var percent ? percent : (double?)null;
            var mode = ReadNumber(data.SystemSwitchPosition) switch
            {
                0 => TccMode.EmergencyHeat,
                1 => TccMode.Heat,
                2 => TccMode.Off,
                3 => TccMode.Cool,
                4 or 5 => TccMode.Auto,
                _ => (TccMode?)null,
            };
            var activity = ReadNumber(data.EquipmentOutputStatus) switch
            {
                0 => TccActivity.Neither,
                1 => TccActivity.Heating,
                2 => TccActivity.Cooling,
                _ => (TccActivity?)null,
            };
            return (new(temperature, data.DisplayUnits, humidity, mode, activity), false);
        }
        return (null, false);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, bool canReauthenticate,
        CancellationToken cancellationToken)
    {
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        var response = await client.SendAsync(request, cancellationToken);
        var status = response.StatusCode;
        var needsSignIn = status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ||
            (int)status is >= 300 and < 400 ||
            (response.IsSuccessStatusCode && string.Equals(response.Content.Headers.ContentType?.MediaType,
                "text/html", StringComparison.OrdinalIgnoreCase));
        if (response.IsSuccessStatusCode && !needsSignIn) return response;

        using (response)
        {
            if (IsSignInRateLimitRedirect(response))
                throw new HttpRequestException("TCC rate-limited the data request.", null, HttpStatusCode.TooManyRequests);
            if (status == HttpStatusCode.TooManyRequests) throw new DataRateLimitException();
            if (needsSignIn) throw AuthenticationFailure(canReauthenticate);
            throw new HttpRequestException("TCC data request failed.", null, status);
        }
    }

    private static bool IsSignInRateLimitRedirect(HttpResponseMessage response) =>
        response.Headers.Location?.OriginalString.Contains("/Error/TooManyAttempts", StringComparison.OrdinalIgnoreCase) == true;

    private sealed class DataRateLimitException() :
        HttpRequestException("TCC rate-limited the data request.", null, HttpStatusCode.TooManyRequests);

    private HttpRequestException AuthenticationFailure(bool canReauthenticate, Exception? inner = null)
    {
        session = SessionState.SignedOut;
        return canReauthenticate
            ? new("TCC session expired.", inner)
            : new("TCC sign-in was not accepted.", inner, HttpStatusCode.Unauthorized);
    }

    private static bool IsRetryable(Exception exception) => exception switch
    {
        HttpRequestException ex => ex.StatusCode is null or HttpStatusCode.RequestTimeout || (int?)ex.StatusCode is >= 500 and < 600,
        IOException or OperationCanceledException => true,
        _ => false,
    };

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonSerializer.DeserializeAsync(stream, typeInfo, cancellationToken) ?? throw new JsonException();
    }

    internal static bool IsReadFailure(Exception exception) =>
        exception is HttpRequestException or IOException or OperationCanceledException or JsonException;

    private static bool IsFlag(JsonElement value, bool expected) =>
        value.ValueKind == (expected ? JsonValueKind.True : JsonValueKind.False) ||
        (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number == (expected ? 1 : 0));

    private static double? ReadNumber(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetDouble(out var number) => number,
        JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture,
            out var number) => number,
        _ => null,
    };

    public void Dispose() => client.Dispose();

    internal sealed record Location(Device[]? Devices);
    internal sealed record Device(long DeviceID, string? Name);
    internal sealed record DeviceStatus(
        [property: JsonPropertyName("success")] JsonElement Success,
        [property: JsonPropertyName("deviceLive")] JsonElement DeviceLive,
        [property: JsonPropertyName("communicationLost")] JsonElement CommunicationLost,
        [property: JsonPropertyName("latestData")] LatestData? LatestData);
    internal sealed record LatestData([property: JsonPropertyName("uiData")] UiData? UiData);
    internal sealed record UiData(double? DispTemperature, string? DisplayUnits, JsonElement IndoorHumidity,
        JsonElement IndoorHumiditySensorAvailable, JsonElement IndoorHumiditySensorNotFault,
        JsonElement SystemSwitchPosition, JsonElement EquipmentOutputStatus);
}

[JsonSourceGenerationOptions(NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(TccClient.Location[]))]
[JsonSerializable(typeof(TccClient.DeviceStatus))]
[JsonSerializable(typeof(string))]
internal partial class TccJson : JsonSerializerContext;
