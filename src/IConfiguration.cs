namespace HomeApp;

internal interface IConfiguration
{
    Uri DoorbellEndpoint { get; }
    string? DoorbellPassword { get; }
    bool DashboardBindAll { get; }
    string? DashboardHost { get; }
    string RecordingsRoot { get; }
    Uri? BlobSasUri { get; }
}
