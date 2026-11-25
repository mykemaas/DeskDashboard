using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using DeskDashboard.Core.Kvm;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace DeskDashboard.App.Kvm;

/// <summary>
/// Agents authenticate with <c>Authorization: Bearer &lt;token&gt;</c>, one token per machine
/// (<see cref="KvmMachine.Token"/>), so the token says which PC is calling (plan/phases/phase-3-kvm.md § 3.3).
/// </summary>
public sealed class AgentTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptionsMonitor<KvmOptions> kvm)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "AgentToken";
    public const string MachineClaim = "machine";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = BearerToken(Request);
        if (token is null) return Task.FromResult(AuthenticateResult.NoResult());

        var machine = Match(kvm.CurrentValue, token);
        if (machine is null) return Task.FromResult(AuthenticateResult.Fail("Unknown agent token."));

        var identity = new ClaimsIdentity(
            [new Claim(MachineClaim, machine.Id), new Claim(ClaimTypes.Name, machine.Id)], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }

    /// <summary>The bearer token from the header, or from <c>access_token</c> on the hub (SignalR's WebSocket fallback).</summary>
    public static string? BearerToken(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return header["Bearer ".Length..].Trim() is { Length: > 0 } t ? t : null;
        if (request.Path.StartsWithSegments("/hubs") && request.Query["access_token"].ToString() is { Length: > 0 } q)
            return q;
        return null;
    }

    /// <summary>The machine whose token matches, compared in constant time. Machines without a token never match.</summary>
    public static KvmMachine? Match(KvmOptions options, string token)
    {
        var presented = Encoding.UTF8.GetBytes(token);
        KvmMachine? found = null;
        foreach (var m in options.Machines)
        {
            if (string.IsNullOrEmpty(m.Token)) continue;
            if (CryptographicOperations.FixedTimeEquals(presented, Encoding.UTF8.GetBytes(m.Token))) found ??= m;
        }
        return found;
    }
}

public static class ClaimsPrincipalExtensions
{
    /// <summary>The calling agent's machine id, or null for an admin (cookie) caller.</summary>
    public static string? AgentMachineId(this ClaimsPrincipal user) => user.FindFirst(AgentTokenHandler.MachineClaim)?.Value;
}
