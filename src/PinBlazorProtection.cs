using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.SignalR;

namespace HomeApp;

internal sealed class PinBlazorProtection(IDataProtectionProvider provider) : IDataProtectionProvider
{
    private static readonly AsyncLocal<string?> Scope = new();

    internal static IDisposable Enter(ClaimsPrincipal? user)
    {
        var scope = new ProtectionScope(Scope.Value);
        Scope.Value = user?.FindFirstValue(PinAuthentication.SessionClaim) ?? "public";
        return scope;
    }

    public IDataProtector CreateProtector(string purpose)
    {
        var protector = provider.CreateProtector(purpose);
        // Blazor endpoints share a hub. Bind its .NET 10 descriptors, circuit IDs and state to
        // the issuing session so the public hub cannot load or reconnect a private circuit.
        return purpose is "Microsoft.AspNetCore.Components.ComponentDescriptorSerializer,V1" or
            "Microsoft.AspNetCore.Components.Server.CircuitIdFactory,V1" or
            "Microsoft.AspNetCore.Components.Server.State" ? new ScopedProtector(protector) : protector;
    }

    private sealed class ScopedProtector(IDataProtector protector) : IDataProtector
    {
        private IDataProtector Current => protector.CreateProtector("HomeApp.PinBlazor.v1", Scope.Value ?? "detached");
        public IDataProtector CreateProtector(string purpose) => new ScopedProtector(protector.CreateProtector(purpose));
        public byte[] Protect(byte[] plaintext) => Current.Protect(plaintext);
        public byte[] Unprotect(byte[] protectedData) => Current.Unprotect(protectedData);
    }

    private sealed class ProtectionScope(string? previous) : IDisposable
    {
        public void Dispose() => Scope.Value = previous;
    }
}

internal sealed class PinBlazorHubFilter(PinAuthentication authentication) : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocation,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        if (!authentication.IsCurrent(invocation.Context.User))
        {
            invocation.Context.Abort();
            throw new HubException("PIN session has expired.");
        }

        using var scope = PinBlazorProtection.Enter(invocation.Context.User);
        return await next(invocation);
    }
}
