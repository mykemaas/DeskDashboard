using System.Text.Json.Nodes;
using DeskDashboard.Core.Settings;
using Microsoft.AspNetCore.Identity;

namespace DeskDashboard.Admin.Auth;

/// <summary>The <c>Admin</c> settings section. Only the hash is stored (plan/10-web-admin.md § Security).</summary>
public sealed class AdminSettings
{
    public const string SectionName = "Admin";

    /// <summary>ASP.NET Core <see cref="PasswordHasher{TUser}"/> hash (PBKDF2), or null before first-run setup.</summary>
    public string? PasswordHash { get; set; }
}

/// <summary>
/// The single admin password: set once on first run, then checked at login. Reads <c>settings.json</c> directly
/// (not IConfiguration) so a password set a moment ago is seen at once, without waiting for the file watcher.
/// </summary>
public sealed class AdminAccount(SettingsStore store)
{
    public const int MinimumLength = 8;
    private static readonly PasswordHasher<string> Hasher = new();
    private const string User = "admin";

    public async Task<bool> HasPasswordAsync(CancellationToken ct = default) =>
        await ReadHashAsync(ct) is { Length: > 0 };

    /// <summary>Sets the first password. Fails if one exists already (changing it is a separate, signed-in action).</summary>
    public async Task<string?> SetInitialPasswordAsync(string password, string confirm, CancellationToken ct = default)
    {
        if (await HasPasswordAsync(ct)) return "A password is already set.";
        return await SavePasswordAsync(password, confirm, ct);
    }

    /// <summary>Changes the password (signed-in users only; the caller checks).</summary>
    public async Task<string?> ChangePasswordAsync(string current, string password, string confirm, CancellationToken ct = default)
    {
        if (!await VerifyAsync(current, ct)) return "The current password is wrong.";
        return await SavePasswordAsync(password, confirm, ct);
    }

    public async Task<bool> VerifyAsync(string password, CancellationToken ct = default)
    {
        if (await ReadHashAsync(ct) is not { Length: > 0 } hash || string.IsNullOrEmpty(password)) return false;
        return Hasher.VerifyHashedPassword(User, hash, password) != PasswordVerificationResult.Failed;
    }

    /// <summary>Returns an error message, or null when saved.</summary>
    private async Task<string?> SavePasswordAsync(string password, string confirm, CancellationToken ct)
    {
        if (password.Length < MinimumLength) return $"Use at least {MinimumLength} characters.";
        if (password != confirm) return "The passwords don't match.";
        var result = await store.SaveSectionAsync(AdminSettings.SectionName,
            new AdminSettings { PasswordHash = Hasher.HashPassword(User, password) }, ct);
        return result.Saved ? null : string.Join(" ", result.Errors.Select(e => e.ErrorMessage));
    }

    private async Task<string?> ReadHashAsync(CancellationToken ct)
    {
        var root = await store.ReadAsync(ct);
        return (root[AdminSettings.SectionName] as JsonObject)?[nameof(AdminSettings.PasswordHash)]?.GetValue<string>();
    }
}
