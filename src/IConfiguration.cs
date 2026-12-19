namespace HomeApp;

internal interface IConfiguration
{
    /// <summary>Gets the ONVIF endpoint for the CLI report.</summary>
    Uri? DoorbellEndpoint { get; }
    string? DoorbellPassword { get; }
    bool DashboardBindAll { get; }
    string? DashboardHost { get; }
    string DataRoot { get; }
}
