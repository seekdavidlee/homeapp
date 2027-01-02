using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class HomeEnergyPreferences
{
    private readonly CancellationTokenSource lifetime = new();
    private bool loaded, hasKey, removeKey, testing, enabled;
    private Uri? savedUrl;
    private string? address, key, error, notice;
    private string interval = "";
    private int keyInputVersion;

    protected override void OnInitialized()
    {
        try { Load(); }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException)
        {
            error = "Could not load Home Energy settings. Check database storage.";
        }
    }

    private void Load()
    {
        var preferences = Store.GetHomeEnergyPreferences();
        savedUrl = preferences.BaseUrl;
        address = savedUrl?.AbsoluteUri;
        hasKey = preferences.HasKey;
        enabled = preferences.Enabled;
        interval = preferences.PollMinutes.ToString(CultureInfo.InvariantCulture);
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
        var token = lifetime.Token;
        try
        {
            await Feed.TestAndEnableAsync(address, key, interval, token);
            ClearKey();
            Load();
            notice = "Connection successful. Settings saved and Home Energy polling enabled.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (OperationCanceledException) { error = "The Home Energy request timed out."; }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (JsonException) { error = "Home Energy did not return valid dashboard JSON."; }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            error = "Home Energy rejected the key. Check that it is valid and not revoked.";
        }
        catch (HttpRequestException ex) when (ex.StatusCode is { } status)
        {
            error = $"Home Energy returned HTTP {(int)status}. Check the base URL and API availability.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            error = "Could not reach Home Energy. Check the HTTPS URL, certificate trust, and network.";
        }
        catch (Exception ex) when (ex is SqliteException or CryptographicException)
        {
            error = "Could not read or save Home Energy settings. Check database storage and protection keys.";
        }
        finally { testing = false; }
    }

    private void Save()
    {
        if (testing) return;
        ClearFeedback();
        try
        {
            Store.SaveHomeEnergyPreferences(address, key, interval, enabled && !removeKey, removeKey);
            Load();
            removeKey = false;
            notice = "Home Energy settings saved.";
        }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (Exception ex) when (ex is SqliteException or CryptographicException)
        {
            error = "Could not save Home Energy settings. Check database storage and protection keys.";
        }
        finally { ClearKey(); }
    }

    private void ClearKey()
    {
        key = null;
        keyInputVersion++;
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
