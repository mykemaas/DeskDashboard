using System.Security.Claims;
using System.Threading.RateLimiting;
using DeskDashboard.Admin.Auth;
using DeskDashboard.Admin.Components;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Core.Kvm;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MudBlazor.Services;

namespace DeskDashboard.Admin;

/// <summary>Wires the admin site into the App's Kestrel host (plan/10-web-admin.md).</summary>
public static class AdminHosting
{
    private const string LoginLimiter = "admin-login";

    public static IServiceCollection AddDeskDashAdmin(this IServiceCollection services)
    {
        services.AddRazorComponents().AddInteractiveServerComponents();
        services.AddMudServices();
        services.AddSingleton<AdminAccount>();
        services.AddSingleton<Kvm.AgentPackage>();

        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(o =>
            {
                o.Cookie.Name = "deskdash.admin";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Strict;
                o.LoginPath = "/login";
                o.LogoutPath = "/account/logout";
                // A long sliding session, so you aren't asked to sign in again constantly (plan/10 § Security).
                o.ExpireTimeSpan = TimeSpan.FromDays(30);
                o.SlidingExpiration = true;
            });
        services.AddAuthorization();
        services.AddCascadingAuthenticationState();

        // 5 login attempts per minute per client address.
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(LoginLimiter, http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        return services;
    }

    /// <summary>Call after routing and before mapping endpoints.</summary>
    public static WebApplication UseDeskDashAdmin(this WebApplication app)
    {
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.UseAntiforgery();
        return app;
    }

    public static WebApplication MapDeskDashAdmin(this WebApplication app)
    {
        app.MapStaticAssets();
        app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

        app.MapAdminAccount();

        // The agent's appsettings.json for one PC (admin KVM page). Admin cookie only: it contains the PC's token.
        app.MapGet("/admin/kvm/agent-config/{machineId}", (string machineId, IOptionsMonitor<KvmOptions> kvm, ISystemStatus system) =>
        {
            var machine = kvm.CurrentValue.Machines.FirstOrDefault(m => string.Equals(m.Id, machineId, StringComparison.OrdinalIgnoreCase));
            if (machine is null) return Results.NotFound();
            if (string.IsNullOrEmpty(machine.Token))
                return Results.Problem("Generate a token for this PC first.", statusCode: StatusCodes.Status409Conflict);
            var s = system.Read();
            var url = s.IPv4 is { } ip ? $"http://{ip}" : $"http://{s.HostName}.local";
            return Results.File(System.Text.Encoding.UTF8.GetBytes(AgentConfigFile.Build(machine, url)), "application/json",
                AgentConfigFile.FileName(machine));
        }).RequireAuthorization();

        // The agent package for one PC: exe, install script and that PC's config (with its token). Admin cookie only.
        app.MapGet("/admin/kvm/agent-package/{machineId}", async (string machineId, IOptionsMonitor<KvmOptions> kvm, ISystemStatus system,
            Kvm.AgentPackage package, HttpContext http) =>
        {
            var machine = kvm.CurrentValue.Machines.FirstOrDefault(m => string.Equals(m.Id, machineId, StringComparison.OrdinalIgnoreCase));
            if (machine is null) return Results.NotFound();
            if (string.IsNullOrEmpty(machine.Token))
                return Results.Problem("Generate a token for this PC first.", statusCode: StatusCodes.Status409Conflict);
            if (!package.IsAvailable)
                return Results.Problem("The agent isn't on this machine. deploy.ps1 builds it into the Pi's install.", statusCode: StatusCodes.Status404NotFound);
            var s = system.Read();
            var zip = await package.BuildAsync(machine, s.IPv4 is { } ip ? $"http://{ip}" : $"http://{s.HostName}.local", http.RequestAborted);
            http.Response.RegisterForDispose(new TempFile(zip));
            return Results.File(zip, "application/zip", Kvm.AgentPackage.FileName(machine));
        }).RequireAuthorization();


        return app;
    }

    /// <summary>The account endpoints: first-run setup, login (rate-limited), logout. Separate so they can be tested alone.</summary>
    public static IEndpointRouteBuilder MapAdminAccount(this IEndpointRouteBuilder app)
    {
        var account = app.MapGroup("/account");

        account.MapPost("/setup", async ([FromForm] string password, [FromForm] string confirm, AdminAccount admin, HttpContext http) =>
        {
            var error = await admin.SetInitialPasswordAsync(password, confirm, http.RequestAborted);
            if (error is not null)
                return Results.Redirect($"/setup?error={Uri.EscapeDataString(error)}");
            await SignInAsync(http);
            return Results.Redirect("/");
        });

        account.MapPost("/login", async ([FromForm] string password, [FromForm] string? returnUrl, AdminAccount admin, HttpContext http) =>
        {
            if (!await admin.HasPasswordAsync(http.RequestAborted))
                return Results.Redirect("/setup");
            if (!await admin.VerifyAsync(password, http.RequestAborted))
                return Results.Redirect($"/login?error=1{(returnUrl is { Length: > 0 } ? "&returnUrl=" + Uri.EscapeDataString(returnUrl) : "")}");
            await SignInAsync(http);
            return Results.LocalRedirect(IsLocal(returnUrl) ? returnUrl! : "/");
        }).RequireRateLimiting(LoginLimiter);

        account.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect("/login");
        });
        return app;
    }

    private static Task SignInAsync(HttpContext http) => http.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], CookieAuthenticationDefaults.AuthenticationScheme)),
        new AuthenticationProperties { IsPersistent = true });

    private static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal);
}

/// <summary>Deletes a temp file once the response that sent it is done.</summary>
internal sealed class TempFile(string path) : IDisposable
{
    public void Dispose()
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
