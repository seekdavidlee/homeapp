using Microsoft.AspNetCore.Components;
using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class VisionPreferences
{
    [Parameter] public string? SavedUrl { get; set; }
    [Parameter] public EventCallback<string> ConnectionSaved { get; set; }
    [Parameter] public EventCallback SetupCanceled { get; set; }

    private bool Configured => !string.IsNullOrEmpty(SavedUrl);
    private string url = "", token = "";
    private bool testing, editing;
    private string? error, notice;

    private void Edit()
    {
        url = SavedUrl ?? "";
        error = notice = null;
        editing = true;
    }

    private Task Cancel()
    {
        token = "";
        error = notice = null;
        editing = false;
        return Configured ? Task.CompletedTask : SetupCanceled.InvokeAsync();
    }

    private async Task SaveConnection()
    {
        error = notice = null;
        string savedUrl;
        try
        {
            savedUrl = Store.SaveVision(url, token);
        }
        catch (InvalidDataException ex) { error = ex.Message; return; }
        catch (System.Security.Cryptography.CryptographicException) { error = "Could not protect the Vision token."; return; }
        catch (SqliteException) { error = "Could not save Vision settings."; return; }

        token = "";
        editing = false;
        notice = "Vision connection saved.";
        await ConnectionSaved.InvokeAsync(savedUrl);
    }

    private async Task Test()
    {
        error = notice = null;
        testing = true;
        try
        {
            await Store.Vision().TestAsync();
            notice = "Vision authenticated and model ready.";
        }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (OperationCanceledException) { error = "Vision connection timed out."; }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        { error = "Vision rejected the token."; }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or
            System.Security.Cryptography.CryptographicException or SqliteException)
        { error = "Vision connection failed. Check the saved URL, token and service."; }
        finally { testing = false; }
    }
}
