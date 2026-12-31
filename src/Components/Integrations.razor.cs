using Microsoft.AspNetCore.Components;
using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class Integrations
{
    [Parameter] public long? DeviceId { get; set; }
    [Parameter] public bool TccPage { get; set; }
    private static readonly (string Kind, string Title)[] logGroups =
        [("Connection", "Connection history"), ("Motion", "Motion activity"), ("Event", "ONVIF event diagnostics")];
    private List<Device> devices = [];
    private List<DeviceLog> logs = [];
    private List<RecordingAction> actions = [];
    private List<string> eventTopics = [];
    private Dictionary<Guid, RecordingActionBinding> savedTriggers = [];
    private string selectedTopic = "";
    private Guid? selectedActionId;
    private int? actionSeconds;
    private RecordingAction? SelectedAction => actions.Find(action => action.Id == selectedActionId);
    private bool IsSound => SelectedAction?.Kind == RecordingActionKind.PlaySound;
    private bool IsRtsp => device?.Protocol == "RTSP";
    private int personConfidence;
    private bool editingPersonConfidence;
    private int MaxSeconds => IsSound ? RecordingActionBinding.MaxDurationSeconds : RecordingActionBinding.MaxQuietSeconds;
    private Device? device;
    private Device? pendingDeletion;
    private bool editing, hasTccAccount;
    private string protocol = "ONVIF", name = "", address = "", username = "admin", password = "";
    private string? error;
    private string? actionError, actionNotice;
    private long? mainDeviceId;
    private string? mainCameraError;

    protected override void OnInitialized()
    {
        Store.Restored += Reload;
        Store.DevicesChanged += RefreshDevices;
        Store.TccAccountChanged += RefreshDevices;
        Store.DashboardSettingsChanged += RefreshMainCamera;
        try
        {
            devices = Store.List();
            hasTccAccount = Store.HasTccAccount();
            if (TccPage) return;
            if (DeviceId is not long id)
            {
                editing = true;
                return;
            }
            device = devices.SingleOrDefault(d => d.Id == id);
            if (device == null)
            {
                error = "Device not found. Select a saved device or add one.";
                return;
            }
            LoadMainCamera();
            Store.LogsChanged += OnLogsChanged;
            logs = Store.Logs(id);
            savedTriggers = Store.RecordingActionBindings(id).ToDictionary(binding => binding.ActionId);
            eventTopics = IsRtsp ? [RecordingActionBinding.VisionMotion] : Store.ObservedEventTopics(id);
            personConfidence = device.PersonConfidence;
            actions = Store.RecordingActions();
        }
        catch (SqliteException) { error = "Could not load device data. Check database storage."; }
    }

    private void ClearActionFeedback() => actionError = actionNotice = null;

    private void EditPersonConfidence()
    {
        ClearActionFeedback();
        editingPersonConfidence = true;
    }

    private void SavePersonConfidence()
    {
        ClearActionFeedback();
        try
        {
            Store.SavePersonConfidence(device!.Id, personConfidence);
            editingPersonConfidence = false;
            actionNotice = "Person confidence saved for this camera.";
        }
        catch (InvalidDataException ex) { actionError = ex.Message; }
        catch (SqliteException) { actionError = "Could not save person confidence."; }
    }

    private void ResetActionSelection()
    {
        selectedActionId = null;
        LoadTiming();
    }

    private void LoadTiming()
    {
        var binding = selectedActionId is Guid id ? savedTriggers.GetValueOrDefault(id) : null;
        actionSeconds = IsSound ? binding?.DurationSeconds ?? RecordingActionBinding.DefaultDurationSeconds
            : binding?.QuietSeconds ?? RecordingActionBinding.DefaultQuietSeconds;
        ClearActionFeedback();
    }

    private void SaveAction()
    {
        if (!eventTopics.Contains(selectedTopic) || SelectedAction is not { } action)
        {
            ClearActionFeedback();
            actionError = "Choose a listed event and a saved action.";
            return;
        }

        var id = action.Id;
        if (action.Kind == RecordingActionKind.ShowDashboardCamera)
        {
            SaveActions(id, new(id, selectedTopic));
            return;
        }

        if (actionSeconds is not int seconds || seconds < 1 || seconds > MaxSeconds)
        {
            ClearActionFeedback();
            actionError = $"Enter a {(IsSound ? "playback duration" : IsRtsp ? "clip duration" : "quiet time")} from 1 to {MaxSeconds} seconds.";
            return;
        }

        SaveActions(id, IsSound ? new(id, selectedTopic) { DurationSeconds = seconds } : new(id, selectedTopic, seconds));
    }

    private void RemoveAction(Guid id) => SaveActions(id, null);

    private void SaveActions(Guid id, RecordingActionBinding? assignment)
    {
        ClearActionFeedback();
        try
        {
            var bindings = Store.RecordingActionBindings(device!.Id).ToDictionary(binding => binding.ActionId);
            if (assignment == null) bindings.Remove(id);
            else bindings[id] = assignment;
            Store.AssignRecordingActions(device.Id, bindings.Values);
            savedTriggers = bindings;
            if (selectedActionId == id) ResetActionSelection();
            actionNotice = assignment == null ? "Event action removed." : "Event action saved.";
        }
        catch (InvalidDataException ex) { actionError = ex.Message; }
        catch (SqliteException) { actionError = "Could not save action selection. Check database storage."; }
    }

    private void OnLogsChanged(long id)
    {
        if (id != DeviceId) return;
        _ = InvokeAsync(() =>
        {
            if (editing || device == null) return;
            try
            {
                logs = Store.Logs(id);
                if (device?.Protocol == "ONVIF") eventTopics = Store.ObservedEventTopics(id);
            }
            catch (SqliteException) { error = "Could not refresh device logs."; }
            StateHasChanged();
        });
    }

    private List<DeviceLog> LogEntries(string kind) => logs.Where(entry => entry.Kind == kind).ToList();

    private void Clear(string kind)
    {
        try { Store.Clear(device!.Id, kind); }
        catch (SqliteException) { error = "Could not clear device logs."; }
    }

    private void ChangeProtocol()
    {
        if (protocol == "TCC")
        {
            password = "";
            Navigation.NavigateTo("/integrations/tcc", forceLoad: true);
            return;
        }
        username = protocol == "ONVIF" ? "admin" : "";
        address = password = "";
    }

    private void Edit()
    {
        editing = true;
        protocol = device!.Protocol;
        name = device.Name;
        address = device.Endpoint.AbsoluteUri;
        username = device.Username;
    }

    private void Save()
    {
        try
        {
            var id = Store.Save(device, name, device?.Protocol ?? protocol, address, username, password);
            password = "";
            Navigation.NavigateTo($"/integrations/{id}", forceLoad: true);
        }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (System.Security.Cryptography.CryptographicException) { error = "Could not protect the password. Check the key directory."; }
        catch (SqliteException) { error = "Could not save this device. Check database storage."; }
    }

    private void BeginDelete()
    {
        error = null;
        pendingDeletion = device;
    }

    private void CancelDelete()
    {
        pendingDeletion = null;
        error = null;
    }

    private void LoadMainCamera()
    {
        if (device == null) return;
        try { mainDeviceId = Store.GetDashboardSettings().MainDeviceId; }
        catch (InvalidDataException ex) { mainCameraError = ex.Message; }
        catch (SqliteException) { mainCameraError = "Could not load the main camera. Check database storage."; }
    }

    private void RefreshMainCamera() => _ = InvokeAsync(() =>
    {
        mainCameraError = null;
        LoadMainCamera();
        StateHasChanged();
    });

    private void SetMainCamera()
    {
        mainCameraError = null;
        try { Store.SetMainDevice(device!.Id); }
        catch (InvalidDataException ex) { mainCameraError = ex.Message; }
        catch (SqliteException) { mainCameraError = "Could not save the main camera. Check database storage."; }
    }

    private void Delete(Device candidate)
    {
        try
        {
            Store.Delete(candidate);
            Navigation.NavigateTo("/integrations/device", forceLoad: true);
        }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (SqliteException) { error = "Could not delete this device. Check database storage."; }
    }

    private void RefreshDevices() => _ = InvokeAsync(() =>
    {
        try
        {
            devices = Store.List();
            hasTccAccount = Store.HasTccAccount();
            if (device != null && !devices.Any(item => item.Id == device.Id))
            {
                device = pendingDeletion = null;
                editing = false;
                password = "";
                error = "This device was deleted. Select a saved device or add one.";
            }
        }
        catch (SqliteException) { error = "Could not refresh the device list. Check database storage."; }
        StateHasChanged();
    });

    private void Reload() => _ = InvokeAsync(() => Navigation.NavigateTo("/integrations/device", forceLoad: true));

    public void Dispose()
    {
        Store.Restored -= Reload;
        Store.DevicesChanged -= RefreshDevices;
        Store.TccAccountChanged -= RefreshDevices;
        Store.DashboardSettingsChanged -= RefreshMainCamera;
        Store.LogsChanged -= OnLogsChanged;
    }
}
