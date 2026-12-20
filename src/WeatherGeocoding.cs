using System.Text.Json.Serialization;

namespace HomeApp;

internal sealed class WeatherGeocoding(HttpClient client)
{
    internal async Task<WeatherLocation[]> FindAsync(string zip, CancellationToken cancellationToken)
    {
        if (!WeatherPreferences.ValidZip(zip))
            throw new InvalidDataException("Enter a five-digit US ZIP code.");

        var response = await client.GetFromJsonAsync<LookupResponse>(
            $"v1/search?name={zip}&countryCode=US&count=100", cancellationToken)
            ?? throw new InvalidDataException("Open-Meteo did not return a ZIP lookup response. Try again.");
        var matches = (response.Results ?? [])
            .Where(item => item.CountryCode == "US" && item.Postcodes?.Contains(zip) == true)
            .ToArray();
        if (matches.Length == 0)
            throw new InvalidDataException("No US location was found for this ZIP code. Check the ZIP and try again.");

        var locations = matches.Select(item =>
            new WeatherLocation(item.Name ?? "", item.Admin1 ?? "", item.Latitude ?? double.NaN,
                item.Longitude ?? double.NaN, item.Timezone ?? "")).Distinct().ToArray();
        if (locations.Any(location => !location.IsValid))
            throw new InvalidDataException("Open-Meteo returned incomplete location details for this ZIP code. Try another ZIP code.");
        return locations;
    }

    private sealed record LookupResponse(LookupResult[]? Results);

    private sealed record LookupResult(string? Name, string? Admin1, double? Latitude, double? Longitude,
        string? Timezone, string[]? Postcodes, [property: JsonPropertyName("country_code")] string? CountryCode);
}
