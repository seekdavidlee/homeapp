namespace HomeApp;

internal interface IConfiguration
{
    bool DashboardBindAll { get; }
    string? DashboardHost { get; }
    string DataRoot { get; }
}
