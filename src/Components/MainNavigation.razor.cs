using Microsoft.AspNetCore.Components;

namespace HomeApp;

public partial class MainNavigation
{
    [Parameter, EditorRequired] public string Current { get; set; } = "";
    [Parameter] public RenderFragment? ChildContent { get; set; }
    [Parameter] public bool ChildPageSelected { get; set; }
}
