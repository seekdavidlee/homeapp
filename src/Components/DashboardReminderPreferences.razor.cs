using Microsoft.Data.Sqlite;

namespace HomeApp;

public partial class DashboardReminderPreferences
{
    private enum Frequency { Weekly, Monthly }

    private List<DashboardReminder> reminders = [];
    private Guid? editingId;
    private string name = "";
    private DayOfWeek weekday = DayOfWeek.Monday;
    private int ordinal = 1;
    private Frequency frequency;
    private bool loaded;
    private string? error, notice;

    protected override void OnInitialized() => Load();

    private void Load()
    {
        try
        {
            reminders = Store.ListDashboardReminders();
            loaded = true;
        }
        catch (SqliteException)
        {
            loaded = false;
            error = "Could not load reminders. Check database storage.";
        }
    }

    private void Edit(DashboardReminder reminder)
    {
        error = notice = null;
        editingId = reminder.Id;
        name = reminder.Name;
        weekday = reminder.Weekday;
        frequency = reminder.MonthOrdinal.HasValue ? Frequency.Monthly : Frequency.Weekly;
        ordinal = reminder.MonthOrdinal ?? 1;
    }

    private void CancelEdit()
    {
        error = notice = null;
        editingId = null;
        name = "";
        weekday = DayOfWeek.Monday;
        frequency = Frequency.Weekly;
        ordinal = 1;
    }

    private void Save()
    {
        error = notice = null;
        try
        {
            Store.SaveDashboardReminder(editingId, name, weekday, frequency == Frequency.Monthly ? ordinal : null);
            CancelEdit();
            notice = "Reminder saved.";
            Load();
        }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (SqliteException) { error = "Could not save the reminder. Check database storage."; }
    }

    private void Remove(DashboardReminder reminder)
    {
        error = notice = null;
        try
        {
            Store.DeleteDashboardReminder(reminder.Id);
            if (editingId == reminder.Id) CancelEdit();
            notice = "Reminder removed.";
            Load();
        }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (SqliteException) { error = "Could not remove the reminder. Check database storage."; }
    }
}
