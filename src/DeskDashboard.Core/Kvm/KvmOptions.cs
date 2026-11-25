using System.ComponentModel.DataAnnotations;

namespace DeskDashboard.Core.Kvm;

/// <summary>The <c>Kvm</c> settings section (plan/04-widgets.md § KVM, plan/09 § Software).</summary>
public sealed class KvmOptions
{
    public const string SectionName = "Kvm";

    /// <summary>A PC with no report for this long (and no hub connection) is offline.</summary>
    [Range(15, 600)]
    public int StaleAfterSeconds { get; set; } = 45;

    /// <summary>The PCs on the KVM, in display order. Declared here so the inference rule knows the full set.</summary>
    public List<KvmMachine> Machines { get; set; } = [];

    public KvmSwitchOptions Switch { get; set; } = new();
}

public sealed class KvmMachine
{
    /// <summary>The agent's <c>MachineId</c>: "home" or "work".</summary>
    public string Id { get; set; } = "";

    public string DisplayName { get; set; } = "";

    /// <summary>"#4FC3F7". The panel uses its own tokens for the default ids; this is for the admin site and new ids.</summary>
    public string Accent { get; set; } = "#4FC3F7";

    /// <summary>The KVM port the PC is plugged into (1 or 2).</summary>
    public int Port { get; set; }

    /// <summary>The agent's bearer token (generated in the admin site). Empty = this PC's agent can't connect yet.</summary>
    public string Token { get; set; } = "";

    /// <summary>A new agent token: 32 random bytes, base64url (43 characters).</summary>
    public static string NewToken() =>
        Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>The GPIO button press (plan/09 § Closed-loop switching; Phase 0.7 values).</summary>
public sealed class KvmSwitchOptions
{
    public int GpioPin { get; set; } = 17;

    [Range(50, 1000)]
    public int PulseMilliseconds { get; set; } = 200;

    /// <summary>Minimum time between presses. Phase 0.7: presses 2.3 s apart were unreliable.</summary>
    [Range(1000, 10000)]
    public int LockoutMilliseconds { get; set; } = 3000;

    /// <summary>How long to wait for an agent to confirm a switch. A PC sees its USB change 2.5–3 s after a press; Phase 3.10 measured confirmations of 3.8–5.0 s (median 4.1), so 8 s leaves room for a slow Wi-Fi moment.</summary>
    [Range(2, 30)]
    public int ConfirmSeconds { get; set; } = 8;

    [Range(1, 3)]
    public int MaxPulses { get; set; } = 2;
}
