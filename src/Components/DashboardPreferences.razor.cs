using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class DashboardPreferences
{
    private int? rotationSeconds;
    private bool loaded;
    private string? error, notice;

    protected override void OnInitialized()
    {
        try
        {
            rotationSeconds = Store.GetDashboardSettings().RotationSeconds;
            loaded = true;
        }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (SqliteException) { error = "Could not load dashboard settings. Check database storage."; }
    }

    private void ClearFeedback() => error = notice = null;

    private void Save()
    {
        ClearFeedback();
        if (rotationSeconds is not int seconds)
        {
            error = "Enter a whole number of seconds.";
            return;
        }

        try
        {
            Store.SetRotationSeconds(seconds);
            notice = "Camera rotation interval saved.";
        }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (SqliteException) { error = "Could not save dashboard settings. Check database storage."; }
    }
}
