using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class HomeMaintenancePreferences
{
    private readonly CancellationTokenSource lifetime = new();
    private bool loaded, hasKey, removeKey, testing;
    private string? address, key, error, notice;
    private string interval = "";
    private int keyInputVersion;

    protected override void OnInitialized()
    {
        try { Load(); }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException)
        {
            error = "Could not load Home Maintenance settings. Check database storage.";
        }
    }

    private void Load()
    {
        var (baseUrl, configured, pollMinutes) = Store.GetHomeMaintenancePreferences(Configuration.Maintenance);
        address = baseUrl?.AbsoluteUri;
        hasKey = configured;
        interval = pollMinutes.ToString(CultureInfo.InvariantCulture);
        loaded = true;
    }

    private void CaptureKey(ChangeEventArgs args)
    {
        key = args.Value as string;
        ClearFeedback();
    }

    private void ClearFeedback() => error = notice = null;

    private async Task TestConnectionAsync()
    {
        if (testing || removeKey) return;
        ClearFeedback();
        testing = true;
        var cancellationToken = lifetime.Token;
        try
        {
            var (checkedCount, total) = await MaintenanceFeed.CheckConnectionAsync(address, key, cancellationToken);
            notice = $"Connection successful. The Activities response is valid. Records checked: {checkedCount}; total reported: {total}.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (OperationCanceledException) { error = "The Home Maintenance request timed out."; }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (JsonException) { error = "The Activities API did not return valid Activities JSON."; }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            error = "Home Maintenance rejected the key. Check that it has Activities read access.";
        }
        catch (HttpRequestException ex) when (ex.StatusCode is { } status)
        {
            error = $"The Activities API returned HTTP {(int)status}. Check the base URL and API availability.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            error = "Could not reach the Activities API. Check the HTTPS URL, certificate trust, and network.";
        }
        catch (Exception ex) when (ex is SqliteException or CryptographicException)
        {
            error = "Could not read the saved integration key. Check database storage and protection keys.";
        }
        finally { testing = false; }
    }

    private void Save()
    {
        if (testing) return;
        ClearFeedback();
        try
        {
            Store.SaveHomeMaintenancePreferences(Configuration.Maintenance, address, key, interval, removeKey);
            Load();
            removeKey = false;
            notice = "Home Maintenance settings saved.";
        }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (Exception ex) when (ex is SqliteException or CryptographicException)
        {
            error = "Could not save Home Maintenance settings. Check database storage.";
        }
        finally
        {
            key = null;
            keyInputVersion++;
        }
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
