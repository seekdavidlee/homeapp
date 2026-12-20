using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HomeApp.Tests;

[TestClass]
public sealed class WeatherGeocodingTests
{
    [TestMethod]
    public async Task GivenAmbiguousZip_WhenLookedUp_ReturnsExactUsMatchesForConfirmation()
    {
        using var handler = new LookupHandler("""
            { "results": [
                { "name": "Boston", "admin1": "Massachusetts", "latitude": 42.35843, "longitude": -71.05977,
                  "timezone": "America/New_York", "country_code": "US", "postcodes": ["02108", "02109"] },
                { "name": "Beacon Hill", "admin1": "Massachusetts", "latitude": 42.3588, "longitude": -71.0672,
                  "timezone": "America/New_York", "country_code": "US", "postcodes": ["02108"] },
                { "name": "Wrong ZIP", "country_code": "US", "postcodes": ["02109"] },
                { "name": "Wrong country", "country_code": "CA", "postcodes": ["02108"] }
            ] }
            """);
        using var client = CreateClient(handler);
        var matches = await new WeatherGeocoding(client).FindAsync("02108", CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "Boston", "Beacon Hill" }, matches.Select(match => match.City).ToArray());
        Assert.AreEqual("America/New_York", matches[0].TimeZone);
        StringAssert.Contains(handler.Request!.Query, "name=02108&countryCode=US");
    }

    [TestMethod]
    [DataRow("2108", false, "five-digit")]
    [DataRow("99999", true, "No US location")]
    public async Task GivenInvalidOrMissingZip_WhenLookedUp_ReportsTheReason(string zip, bool sendsRequest, string message)
    {
        using var handler = new LookupHandler("""{ "generationtime_ms": 0.1 }""");
        using var client = CreateClient(handler);
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            new WeatherGeocoding(client).FindAsync(zip, CancellationToken.None));
        StringAssert.Contains(error.Message, message);
        Assert.AreEqual(sendsRequest, handler.Request is not null);
    }

    private static HttpClient CreateClient(LookupHandler handler) =>
        new(handler) { BaseAddress = new Uri("https://geocoding-api.open-meteo.com/") };

    private sealed class LookupHandler(string json) : HttpMessageHandler
    {
        internal Uri? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }
}
