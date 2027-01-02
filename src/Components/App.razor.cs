using Microsoft.AspNetCore.Components;

namespace HomeApp;

public partial class App
{
    [CascadingParameter] private HttpContext Context { get; set; } = default!;
    private bool IntegrationsPage => Context.Request.Path.StartsWithSegments("/integrations");
    private bool HomeMaintenancePage =>
        string.Equals(Context.Request.Path.Value?.TrimEnd('/'), "/integrations", StringComparison.OrdinalIgnoreCase) ||
        Context.Request.Path.StartsWithSegments("/integrations/home-maint");
    private bool HomeEnergyPage => Context.Request.Path.StartsWithSegments("/integrations/home-energy");
    private bool DatabasePage => Context.Request.Path.StartsWithSegments("/database");
    private bool ActionsPage => Context.Request.Path.StartsWithSegments("/actions");
    private bool RecordingsPage => Context.Request.Path.StartsWithSegments("/recordings");
    private Guid? RecordingActionId => Guid.TryParse(Context.Request.RouteValues["RecordingActionId"]?.ToString(), out var id) ? id : null;
    private int RecordingPage => int.TryParse(Context.Request.Query["page"], out var page) && page > 0 ? page - 1 : 0;
    private string? RecordingSessionId => Context.Request.Query["session"].FirstOrDefault();
    private int? RecordingPartNumber => int.TryParse(Context.Request.Query["part"], out var part) && part > 0 ? part : null;
    private bool SettingsPage => Context.Request.Path.StartsWithSegments("/settings");
    private bool WeatherPage => Context.Request.Path.StartsWithSegments("/settings/weather");
    private bool RemindersPage => Context.Request.Path.StartsWithSegments("/reminders");
    private bool CalendarPage => Context.Request.Path.StartsWithSegments("/calendar");
    private bool TilesOnlyPage => Context.Request.Path.StartsWithSegments("/dashboard");
    private long? DeviceId => Context.Request.RouteValues["DeviceId"] is { } id
        ? Convert.ToInt64(id, System.Globalization.CultureInfo.InvariantCulture) : null;
}
