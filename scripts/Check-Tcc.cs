#!/usr/bin/env dotnet
#:include ../src/TccClient.cs
using System.Globalization;
using System.Net;
using System.Text.Json;
using HomeApp;

const string userVariable = "HOMEAPP_TCC_USERNAME";
const string passwordVariable = "HOMEAPP_TCC_PASSWORD";
var username = Environment.GetEnvironmentVariable(userVariable);
var password = Environment.GetEnvironmentVariable(passwordVariable);
if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
{
    Console.Error.WriteLine($"Set both {userVariable} and {passwordVariable} before running the probe.");
    return 2;
}

using var client = new TccClient(TccClient.CreateHttpClient());
try
{
    var devices = await client.ReadAsync(username, password, DateTimeOffset.Now, CancellationToken.None);
    Console.WriteLine($"Discovered {devices.Count} thermostat(s).");
    foreach (var device in devices)
    {
        var name = JsonSerializer.Serialize(device.Name, TccJson.Default.String);
        if (device.Reading is { } reading)
            Console.WriteLine($"{name}: {reading.Temperature.ToString(CultureInfo.InvariantCulture)} \u00b0{reading.Unit}");
        else
            Console.Error.WriteLine($"{name}: no current indoor reading with a recognized unit.");
    }

    if (devices.Count < 2 || devices.Any(device => device.Reading is null))
    {
        Console.Error.WriteLine("The probe requires current readings from at least two thermostats and no unavailable devices.");
        return 1;
    }

    Console.WriteLine("Compare these names, indoor temperatures, and units with the TCC portal.");
    return 0;
}
catch (Exception exception) when (TccClient.IsReadFailure(exception))
{
    var reason = exception switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "TCC rate-limited the request; wait before trying again",
        HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
        HttpRequestException or IOException => "connection failed",
        OperationCanceledException => "request timed out",
        _ => "unexpected portal response; check your sign-in",
    };
    Console.Error.WriteLine($"Could not read TCC: {reason}.");
    return 1;
}
