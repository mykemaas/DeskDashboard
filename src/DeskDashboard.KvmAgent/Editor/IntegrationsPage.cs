using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Integrations;

namespace DeskDashboard.KvmAgent.Editor;

/// <summary>
/// The editor's Integrations page (plan/12-slack.md § Configuration, plan/13 § Choosing the mode): what this PC tells
/// the Pi about Slack, and Claude Code's Connect / Disconnect. Settings save as you change them (integrations.json);
/// Connect and Disconnect edit ~/.claude/settings.json at once, with a backup.
/// </summary>
internal sealed class IntegrationsPage : UserControl
{
    private static readonly (string Label, ClaudeMode? Mode)[] Modes =
    [
        ("Detect (claude auth status)", null), ("Subscription (session and week)", ClaudeMode.Subscription),
        ("Gateway spend limit", ClaudeMode.GatewaySpend), ("API key: spend vs. budget", ClaudeMode.ApiSpend), ("Bedrock / Vertex / Foundry", ClaudeMode.CloudSpend),
    ];

    private readonly IntegrationSettingsStore _store;
    private readonly ClaudeConnector _connector = new();
    private readonly CheckBox _slackOn = new() { Text = "Show this PC's Slack notifications on the panel", AutoSize = true };
    private readonly CheckBox _preview = new() { Text = "Include the message text (first 120 characters)", AutoSize = true };
    private readonly Dictionary<SlackKind, CheckBox> _kinds = new()
    {
        [SlackKind.DirectMessage] = new() { Text = "Direct messages", AutoSize = true },
        [SlackKind.Mention] = new() { Text = "Mentions", AutoSize = true },
        [SlackKind.Thread] = new() { Text = "Thread replies", AutoSize = true },
        [SlackKind.Keyword] = new() { Text = "Keywords and other channel alerts", AutoSize = true },
    };
    private readonly Label _claudeState = new() { AutoSize = true, MaximumSize = new Size(760, 0) };
    private readonly Button _connect = new() { Text = "Connect", AutoSize = true, Height = 30 };
    private readonly Button _disconnect = new() { Text = "Disconnect", AutoSize = true, Height = 30 };
    private readonly CheckBox _telemetry = new() { Text = "Also send Claude Code's cost events to the agent (OpenTelemetry, localhost only)", AutoSize = true };
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    private readonly NumericUpDown _budget = new() { Minimum = 0, Maximum = 100000, DecimalPlaces = 0, Width = 100 };
    private bool _loading;

    public IntegrationsPage(IntegrationSettingsStore store)
    {
        _store = store;
        Dock = DockStyle.Fill;
        AutoScroll = true;
        Padding = new Padding(16, 12, 16, 12);
        foreach (var (label, _) in Modes) _mode.Items.Add(label);

        var flow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        flow.Controls.Add(Heading("Slack"));
        flow.Controls.Add(Note("Read from the notifications Slack shows on this PC (Windows' notification store). The Pi keeps them in memory only."));
        flow.Controls.Add(_slackOn);
        flow.Controls.Add(_preview);
        flow.Controls.Add(Note("Notify about:"));
        foreach (var k in _kinds.Values) { k.Margin = new Padding(20, 2, 0, 2); flow.Controls.Add(k); }

        flow.Controls.Add(Heading("Claude Code"));
        flow.Controls.Add(_claudeState);
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange([_connect, _disconnect]);
        flow.Controls.Add(buttons);
        flow.Controls.Add(Note("Connect sets Claude Code's status line to the agent's relay (your own status line keeps running behind it) and backs up settings.json first. Disconnect puts it back."));
        flow.Controls.Add(_telemetry);
        var mode = new FlowLayoutPanel { AutoSize = true };
        mode.Controls.AddRange([new Label { Text = "Usage shown as:", AutoSize = true, Padding = new Padding(0, 6, 6, 0) }, _mode]);
        flow.Controls.Add(mode);
        var budget = new FlowLayoutPanel { AutoSize = true };
        budget.Controls.AddRange([new Label { Text = "Monthly budget (API spend) $", AutoSize = true, Padding = new Padding(0, 6, 4, 0) }, _budget,
            new Label { Text = "0 = none. Yours to set: the Console's real limits can't be read.", AutoSize = true, ForeColor = SystemColors.GrayText, Padding = new Padding(8, 6, 0, 0) }]);
        flow.Controls.Add(budget);
        Controls.Add(flow);

        Load_();
        _slackOn.CheckedChanged += (_, _) => Save(s => s with { Slack = s.Slack with { Enabled = _slackOn.Checked } });
        _preview.CheckedChanged += (_, _) => Save(s => s with { Slack = s.Slack with { ShowPreview = _preview.Checked } });
        foreach (var (kind, box) in _kinds)
            box.CheckedChanged += (_, _) => Save(s => s with { Slack = s.Slack with { Kinds = [.. _kinds.Where(k => k.Value.Checked).Select(k => k.Key)] } });
        _telemetry.CheckedChanged += (_, _) => Save(s => s with { Claude = s.Claude with { Telemetry = _telemetry.Checked } });
        _mode.SelectedIndexChanged += (_, _) => Save(s => s with { Claude = s.Claude with { Mode = Modes[Math.Max(0, _mode.SelectedIndex)].Mode } });
        _budget.ValueChanged += (_, _) => Save(s => s with { Claude = s.Claude with { MonthlyBudgetUsd = _budget.Value == 0 ? null : _budget.Value } });
        _connect.Click += (_, _) => Connect(connect: true);
        _disconnect.Click += (_, _) => Connect(connect: false);
        _store.Changed += OnStoreChanged;
    }

    /// <summary>A status line for the form's bottom bar (text, warn).</summary>
    public event Action<string, bool>? Status;

    private static Label Heading(string text) => new() { Text = text, AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold), Padding = new Padding(0, 10, 0, 4) };

    private static Label Note(string text) => new() { Text = text, AutoSize = true, MaximumSize = new Size(760, 0), ForeColor = SystemColors.GrayText, Padding = new Padding(0, 2, 0, 4) };

    private void Load_()
    {
        _loading = true;
        var s = _store.Current;
        _slackOn.Checked = s.Slack.Enabled;
        _preview.Checked = s.Slack.ShowPreview;
        foreach (var (kind, box) in _kinds) box.Checked = s.Slack.Kinds.Contains(kind);
        _preview.Enabled = _slackOn.Checked;
        foreach (var box in _kinds.Values) box.Enabled = _slackOn.Checked;
        _telemetry.Checked = s.Claude.Telemetry;
        _mode.SelectedIndex = Math.Max(0, Array.FindIndex(Modes, m => m.Mode == s.Claude.Mode));
        _budget.Value = Math.Clamp(s.Claude.MonthlyBudgetUsd ?? 0, 0, 100000);
        var managed = _connector.ManagedStatusLine;
        _claudeState.Text = managed
            ? "Your organisation's managed settings set Claude Code's status line, so the relay can't be added here. The panel shows cost only (if telemetry is free)."
            : s.Claude.Connected ? "Connected: Claude Code sessions on this PC report to the panel." : "Not connected.";
        _connect.Enabled = !managed && !s.Claude.Connected;
        _disconnect.Enabled = s.Claude.Connected;
        _loading = false;
    }

    private void Save(Func<IntegrationSettings, IntegrationSettings> change)
    {
        if (_loading) return;
        try
        {
            _store.Update(change);
            Status?.Invoke($"Saved to {IntegrationSettingsStore.FileName}", false);
        }
        catch (IOException ex) { Status?.Invoke($"Couldn't save: {ex.Message}", true); }
    }

    private void Connect(bool connect)
    {
        var current = _store.Current.Claude;
        var result = connect
            ? _connector.Connect(current, Path.Combine(AppContext.BaseDirectory, ClaudeConnector.RelayFileName))
            : _connector.Disconnect(current);
        if (result.Ok) Save(s => s with { Claude = result.Settings });
        Status?.Invoke(result.Message, !result.Ok);
        Load_();
    }

    private void OnStoreChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(Load_);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _store.Changed -= OnStoreChanged;
        base.Dispose(disposing);
    }
}
