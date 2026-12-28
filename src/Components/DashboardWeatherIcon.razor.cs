using Microsoft.AspNetCore.Components;

namespace HomeApp;

public partial class DashboardWeatherIcon
{
    [Parameter] public int? Code { get; set; }
    [Parameter] public string? Label { get; set; }
}
