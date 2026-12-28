using System.Security.Cryptography;
using Microsoft.AspNetCore.Components;
using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class DashboardCalendarPreferences
{
    private bool enabled, loaded, hasFeed, removeFeed;
    private bool? visibilityOverride;
    private string? address, error, notice;
    private int addressInputVersion;
    private string duration = "", scheduledStart = "";
    private string? privacyError;
    private bool disposed;

    private bool ShowOnDashboard
    {
        get => visibilityOverride ?? (enabled || (!hasFeed && !string.IsNullOrWhiteSpace(address)));
        set => visibilityOverride = value;
    }

    protected override void OnInitialized()
    {
        Privacy.Changed += OnPrivacyChanged;
        try
        {
            (enabled, hasFeed) = Store.GetDashboardCalendarPreferences();
            loaded = true;
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException)
        {
            error = "Could not load calendar preferences. Check database storage.";
        }
    }

    private void CaptureAddress(ChangeEventArgs args) => address = args.Value as string;
    private void CaptureDuration(ChangeEventArgs args) => duration = args.Value as string ?? string.Empty;
    private void CaptureScheduledStart(ChangeEventArgs args) => scheduledStart = args.Value as string ?? string.Empty;

    private string FormatLocal(DateTimeOffset utc)
    {
        var local = TimeZoneInfo.ConvertTime(utc, Privacy.TimeZone);
        return $"{local:g} ({local:zzz})";
    }

    private void StartPrivacy(bool scheduled) => ChangePrivacy(() => Privacy.Start(duration, scheduled ? scheduledStart : null));

    private void CancelPrivacy(CalendarPrivacyWindow window) => ChangePrivacy(() => Privacy.Cancel(window));

    private void ChangePrivacy(Action change)
    {
        privacyError = null;
        try { change(); }
        catch (InvalidDataException ex) { privacyError = ex.Message; }
        catch (SqliteException) { privacyError = "Could not save the privacy timer. Check database storage."; }
    }

    private void OnPrivacyChanged() => _ = InvokeAsync(() =>
    {
        if (!disposed) StateHasChanged();
    });

    public void Dispose()
    {
        disposed = true;
        Privacy.Changed -= OnPrivacyChanged;
    }

    private void Save()
    {
        error = notice = null;
        try
        {
            Store.SaveDashboardCalendarPreferences(ShowOnDashboard, address, removeFeed);
            (enabled, hasFeed) = Store.GetDashboardCalendarPreferences();
            visibilityOverride = null;
            removeFeed = false;
            notice = "Calendar preferences saved.";
        }
        catch (InvalidDataException ex)
        {
            error = ex.Message;
        }
        catch (Exception ex) when (ex is SqliteException or CryptographicException)
        {
            error = "Could not save calendar preferences. Check database storage.";
        }
        finally
        {
            address = null;
            addressInputVersion++;
        }
    }
}
