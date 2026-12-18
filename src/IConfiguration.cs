namespace HomeApp;

internal interface IConfiguration
{
    /// <summary>Gets the legacy doorbell endpoint, or null when no device is configured.</summary>
    Uri? DoorbellEndpoint { get; }
    string? DoorbellPassword { get; }
    bool DashboardBindAll { get; }
    string? DashboardHost { get; }
    string RecordingsRoot { get; }
    string DataRoot { get; }
    Uri? BlobSasUri { get; }
}
