using System.Security.Cryptography;
using Microsoft.AspNetCore.Components;
using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class TccAccountPreferences
{
    private string username = "", password = "";
    private string? error, notice;
    private bool loaded, hasAccount, confirmRemoval, disposed;
    private object usernameVersion = new(), passwordVersion = new();

    protected override void OnInitialized()
    {
        Store.TccAccountChanged += Refresh;
        Load();
    }

    private void Load()
    {
        try
        {
            hasAccount = Store.HasTccAccount();
            if (!hasAccount) confirmRemoval = false;
            loaded = true;
        }
        catch (SqliteException)
        {
            error = "Could not load the TCC account. Check database storage.";
            loaded = false;
        }
    }

    private void CaptureUsername(ChangeEventArgs args) => username = args.Value as string ?? "";
    private void CapturePassword(ChangeEventArgs args) => password = args.Value as string ?? "";
    private void ConfirmRemoval(bool show) => confirmRemoval = show;

    private void Save()
    {
        error = notice = null;
        try
        {
            Store.SaveTccAccount(username, password);
            confirmRemoval = false;
            notice = "TCC credentials saved. HomeApp will check for thermostats now.";
        }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (SqliteException) { error = "Could not save the TCC account. Check database storage."; }
        catch (CryptographicException) { error = "Could not protect the TCC credentials. Check the key directory."; }
        finally { ClearInputs(); }
    }

    private void Remove()
    {
        error = notice = null;
        try
        {
            Store.RemoveTccAccount();
            notice = "TCC account removed.";
        }
        catch (SqliteException) { error = "Could not remove the TCC account. Check database storage."; }
        finally { ClearInputs(); }
    }

    private void ClearInputs()
    {
        username = password = "";
        usernameVersion = new();
        passwordVersion = new();
    }

    private void Refresh() => _ = InvokeAsync(() =>
    {
        if (disposed) return;
        Load();
        StateHasChanged();
    });

    public void Dispose()
    {
        disposed = true;
        Store.TccAccountChanged -= Refresh;
    }
}
