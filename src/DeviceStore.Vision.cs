using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed partial class DeviceStore
{
    private readonly IDataProtector visionTokens = protector.CreateProtector("Vision.v1");

    internal string VisionUrl()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Url FROM VisionSettings";
        return command.ExecuteScalar() as string ?? "";
    }

    private VisionClient? ReadVision(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Url, ProtectedToken FROM VisionSettings";
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        var url = reader.GetString(0);
        return new(VisionClient.Endpoint(url), visionTokens.CreateProtector(url).Unprotect(reader.GetString(1)));
    }

    internal VisionClient Vision()
    {
        using var connection = Open();
        return ReadVision(connection) ?? throw new InvalidDataException("Configure Vision first.");
    }

    internal string SaveVision(string url, string token)
    {
        var endpoint = VisionClient.Endpoint(url);
        if (token.Length is < 32 or > 256 || token.Any(c => c is < '!' or > '~'))
            throw new InvalidDataException("Enter a token of 32-256 printable non-space ASCII characters.");
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR REPLACE INTO VisionSettings VALUES(1, $url, $token)";
        command.Parameters.AddWithValue("$url", endpoint.AbsoluteUri);
        command.Parameters.AddWithValue("$token", visionTokens.CreateProtector(endpoint.AbsoluteUri).Protect(token));
        command.ExecuteNonQuery();
        return endpoint.AbsoluteUri;
    }

    internal void SavePersonConfidence(long deviceId, int confidence)
    {
        if (confidence is < 10 or > 100)
            throw new InvalidDataException("Enter a person confidence from 10 to 100%.");
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Devices SET PersonConfidence=$confidence WHERE Id=$device AND Protocol='RTSP'";
        command.Parameters.AddWithValue("$device", deviceId);
        command.Parameters.AddWithValue("$confidence", confidence);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidDataException("Select a saved RTSP camera.");
        DevicesChanged?.Invoke();
    }
}
