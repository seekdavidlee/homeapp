namespace HomeApp;

internal sealed class HomeMaintenanceSettings(Uri? baseUrl = null, string? integrationKey = null,
    int pollMinutes = HomeMaintenanceSettings.DefaultPollMinutes)
{
    internal const int DefaultPollMinutes = 15;
    internal Uri? BaseUrl { get; } = baseUrl;
    internal string? IntegrationKey { get; } = integrationKey;
    internal int PollMinutes { get; } = pollMinutes;
}
