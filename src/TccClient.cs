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
    private bool signedIn;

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

    internal async Task<IReadOnlyList<TccDeviceReading>> ReadAsync(string username, string password, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!signedIn)
            await SignInAsync(username, password, now, cancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, "Location/GetLocationListData?page=1&filter=");
        using var response = await SendAsync(request, cancellationToken);
        Location[] locations;
        try
        {
            locations = await ReadJsonAsync(response, TccJson.Default.LocationArray, cancellationToken);
        }
        catch (JsonException)
        {
            // An expired session can return the sign-in page with HTTP 200.
            signedIn = false;
            throw;
        }
        var devices = locations.SelectMany(location => location?.Devices ?? throw new JsonException()).ToArray();
        if (devices.Any(device => device is null || device.DeviceID <= 0 || string.IsNullOrWhiteSpace(device.Name)))
            throw new JsonException();
        signedIn = true;

        var results = new List<TccDeviceReading>();
        foreach (var device in devices.DistinctBy(device => device.DeviceID))
        {
            var reading = await ReadDeviceAsync(device.DeviceID, cancellationToken);
            results.Add(new(device.DeviceID, device.Name!, reading));
        }
        return results;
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
        if (login.Headers.Location?.OriginalString.Contains("/Error/TooManyAttempts", StringComparison.OrdinalIgnoreCase) == true)
            throw new HttpRequestException("TCC rate-limited sign-in.", null, HttpStatusCode.TooManyRequests);

        // Discovery verifies access; a login redirect alone does not.
        if (login.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.SeeOther))
            login.EnsureSuccessStatusCode();
    }

    private async Task<TccReading?> ReadDeviceAsync(long id, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"Device/CheckDataSession/{id}");
            using var response = await SendAsync(request, cancellationToken);
            var status = await ReadJsonAsync(response, TccJson.Default.DeviceStatus, cancellationToken);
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
                return new(temperature, data.DisplayUnits, humidity, mode, activity);
            }
        }
        catch (Exception ex) when (IsReadFailure(ex) && !cancellationToken.IsCancellationRequested)
        {
            // The caller reports an unavailable device without exposing the upstream response.
        }
        return null;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        var response = await client.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode) return response;

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ||
                (int)response.StatusCode is >= 300 and < 400)
                signedIn = false;
            throw new HttpRequestException("TCC data request failed.", null, response.StatusCode);
        }
    }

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
