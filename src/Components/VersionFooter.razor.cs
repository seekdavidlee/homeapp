using System.Reflection;

namespace HomeApp;

public partial class VersionFooter
{
    private static readonly string Version = typeof(VersionFooter).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? throw new InvalidOperationException("The HomeApp build is missing its informational version.");
}
