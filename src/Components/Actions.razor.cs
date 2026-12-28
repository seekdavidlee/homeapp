using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class Actions
{
    private List<RecordingAction> actions = [];
    private static readonly Dictionary<string, string> sounds = new()
    {
        ["classic"] = "Classic ding-dong",
        ["doorbell"] = "Doorbell by frosty ham (CC0)"
    };
    private RecordingActionKind kind;
    private string NamePlaceholder => kind switch
    {
        RecordingActionKind.PlaySound => "Front door chime",
        RecordingActionKind.ShowDashboardCamera => "Show front door camera",
        _ => "Front door archive"
    };
    private int? dashboardSeconds;
    private string soundKey = "classic";
    private int volume = 80;
    private Guid? selected;
    private bool editing;
    private bool showVisionSetup;
    private string? visionUrl, visionLoadError;
    private string VisionSetupLabel => visionUrl switch
    {
        null => "Vision setup unavailable",
        "" => "Set up HomeApp Vision",
        _ => "HomeApp Vision already configured"
    };
    private string name = "", sas = "", prefix = "";
    private string? error, notice;

    protected override void OnInitialized()
    {
        Load();
        try { visionUrl = Store.VisionUrl(); }
        catch (SqliteException) { visionLoadError = "Could not load Vision settings."; }
    }

    private void ToggleVisionSetup() => showVisionSetup = !showVisionSetup;

    private void OnVisionSaved(string savedUrl)
    {
        visionUrl = savedUrl;
        showVisionSetup = false;
    }

    private void Load()
    {
        try { actions = Store.RecordingActions(); }
        catch (SqliteException) { error = "Could not load actions. Check database storage."; }
    }

    private void Add(RecordingActionKind actionKind)
    {
        Cancel();
        showVisionSetup = false;
        kind = actionKind;
        soundKey = "classic";
        volume = 80;
        dashboardSeconds = RecordingAction.DefaultDashboardSeconds;
        editing = true;
    }

    private void Edit(RecordingAction action)
    {
        Add(action.Kind);
        dashboardSeconds = action.DashboardSeconds;
        if (action.Sound is { } sound)
        {
            soundKey = sound.Key;
            volume = sound.Volume;
        }
        selected = action.Id;
        name = action.Name;
        prefix = action.Prefix.TrimEnd('/');
    }

    private void Cancel()
    {
        selected = null;
        editing = false;
        name = sas = prefix = "";
        error = notice = null;
    }

    private void Save()
    {
        error = notice = null;
        try
        {
            if (kind == RecordingActionKind.ShowDashboardCamera && dashboardSeconds == null)
                throw new InvalidDataException("Enter a whole number for the dashboard duration.");
            Store.SaveRecordingAction(selected, name, sas, prefix,
                kind == RecordingActionKind.PlaySound ? new BrowserSound(soundKey, volume) : null,
                kind == RecordingActionKind.ShowDashboardCamera ? dashboardSeconds : null);
            Cancel();
            notice = "Action saved.";
            Load();
        }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (System.Security.Cryptography.CryptographicException) { error = "Could not protect the SAS. Check the key directory."; }
        catch (SqliteException) { error = "Could not save this action. Check database storage."; }
    }
}
