using Microsoft.AspNetCore.Components;

namespace HomeApp;

public partial class SignIn
{
    [Parameter] public string ReturnUrl { get; set; } = "/";
    [Parameter] public string? Error { get; set; }
}
