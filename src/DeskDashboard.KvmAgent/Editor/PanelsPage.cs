using System.Text.Json;
using System.Text.Json.Nodes;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Actions;
using DeskDashboard.KvmAgent.Launchers;
using DeskDashboard.KvmAgent.Panels;

namespace DeskDashboard.KvmAgent.Editor;

/// <summary>
/// The editor's Panels page (plan/11-context-panels.md § Configuring panels on each PC): the PC's context profiles.
/// Add a blank profile, one made from a running app, or a starter template; edit the match rule and the buttons
/// (group, label, icon, action, focus options, confirm, toggle, style); record keys; test a button against whatever
/// app is in front after a 3 s countdown. Saves panels.json; the agent pushes the active profile to the Pi.
/// </summary>
internal sealed class PanelsPage : UserControl
{
    private static readonly string[] ActionTypes = ["Keys", "Chat", "Text", "Launch", "Url", "Volume", "Mute", "Multi"];

    private readonly PanelStore _store;
    private readonly ActionRunner? _runner;
    private readonly List<PanelProfile> _profiles;

    private readonly ListView _profileList = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Dock = DockStyle.Fill, HeaderStyle = ColumnHeaderStyle.None };
    private readonly TextBox _name = new();
    private readonly Label _id = new() { AutoSize = true, ForeColor = SystemColors.GrayText };
    private readonly TextBox _process = new() { PlaceholderText = "Zoom.exe" };
    private readonly TextBox _title = new() { PlaceholderText = "Any title (a regex, e.g. ^Zoom Meeting)" };
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox _mic = new() { Text = "Only while it's using the microphone (in a call)", AutoSize = true };
    private readonly NumericUpDown _priority = new() { Minimum = 0, Maximum = 1000, Width = 80 };
    private readonly CheckBox _game = new() { Text = "Game: send keys as scan codes", AutoSize = true };
    private readonly TextBox _note = new() { PlaceholderText = "e.g. Cheats disable achievements" };
    private readonly TextBox _hint = new() { PlaceholderText = "e.g. Camera briefly focuses Teams" };

    // No column headers: WinForms' dark mode draws them blank (as on the Launchers page).
    private readonly ListView _buttonList = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Dock = DockStyle.Fill, HeaderStyle = ColumnHeaderStyle.None };
    private readonly ComboBox _group = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly TextBox _label = new();
    private readonly TextBox _icon = new() { PlaceholderText = "mic-off, an emoji, or a .png" };
    private readonly ComboBox _actionType = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _actionValue = new();
    private readonly CheckBox _focus = new() { Text = "Bring the app to the front first", AutoSize = true };
    private readonly CheckBox _restore = new() { Text = "…then give focus back", AutoSize = true };
    private readonly CheckBox _confirm = new() { Text = "Confirm (tap twice)", AutoSize = true };
    private readonly CheckBox _toggle = new() { Text = "Toggle (badge)", AutoSize = true };
    private readonly ComboBox _style = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _buttonId = new() { AutoSize = true, ForeColor = SystemColors.GrayText };

    private readonly Control _profileProps;
    private readonly Control _buttonArea;
    private readonly Control _buttonProps;
    private bool _loading;

    /// <summary>The page's buttons, flattened: each with its group (tab) name.</summary>
    private List<(string Group, PanelButton Button)> _buttons = [];

    public PanelsPage(PanelStore store, ActionRunner? runner)
    {
        _store = store;
        _runner = runner;
        _profiles = [.. store.Profiles];
        Dock = DockStyle.Fill;

        _mode.Items.AddRange(["While it's in front (Foreground)", "While a window exists (WindowExists)"]);
        _actionType.Items.AddRange(ActionTypes);
        _style.Items.AddRange(Enum.GetNames<PanelButtonStyle>());

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 310));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.Controls.Add(BuildProfileColumn(), 0, 0);

        var right = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, Padding = new Padding(6, 0, 0, 0) };
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _profileProps = BuildProfileProps();
        right.Controls.Add(_profileProps, 0, 0);
        var buttons = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));
        _buttonArea = BuildButtonList();
        _buttonProps = BuildButtonProps();
        buttons.Controls.Add(_buttonArea, 0, 0);
        buttons.Controls.Add(_buttonProps, 1, 0);
        right.Controls.Add(buttons, 0, 1);
        grid.Controls.Add(right, 1, 0);
        Controls.Add(grid);

        FillProfiles();
        SelectProfile(_profiles.Count > 0 ? 0 : -1);
    }

    public bool Dirty { get; private set; }

    /// <summary>A status line for the form's bottom bar (text, warn).</summary>
    public event Action<string, bool>? Status;

    // ---- Layout ---------------------------------------------------------------------------------------------

    private Control BuildProfileColumn()
    {
        var col = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 10, 4, 10) };
        var add = Btn("Add ▾", () => { });
        var menu = new ContextMenuStrip();
        menu.Items.Add("Blank profile", null, (_, _) => AddProfile(new PanelProfile { Name = "New profile", Match = new PanelMatch { Process = "" } }));
        menu.Items.Add("From a running app…", null, (_, _) => AddFromRunningApp());
        menu.Items.Add(new ToolStripSeparator());
        foreach (var t in PanelTemplates.All)
            menu.Items.Add($"Template: {t.Name}", null, (_, _) => AddProfile(t));
        add.Click += (_, _) => menu.Show(add, new Point(0, add.Height));
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, 6) };
        toolbar.Controls.AddRange([add, Btn("Remove", RemoveProfile), Btn("Up", () => MoveProfile(-1)), Btn("Down", () => MoveProfile(1))]);
        _profileList.Columns.Add("Profile", 280);
        _profileList.SelectedIndexChanged += (_, _) => ShowProfile();
        var hint = new Label { Dock = DockStyle.Bottom, Height = 64, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 6, 0, 0),
            Text = "Matching happens on this PC. The Pi only sees the active profile's labels and icons." };
        col.Controls.Add(_profileList);
        col.Controls.Add(toolbar);
        col.Controls.Add(hint);
        return col;
    }

    private Control BuildProfileProps()
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(4, 10, 4, 4) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        void Row(string a, Control ca, string b, Control cb)
        {
            t.Controls.Add(Cap(a));
            ca.Dock = DockStyle.Fill;
            t.Controls.Add(ca);
            t.Controls.Add(Cap(b));
            cb.Dock = DockStyle.Fill;
            t.Controls.Add(cb);
        }
        Row("Name", _name, "Process", WithButton(_process, "Pick…", PickProcess));
        Row("Window title", _title, "Active", _mode);
        var flags = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
        flags.Controls.AddRange([_mic, _game]);
        var prio = new FlowLayoutPanel { AutoSize = true };
        prio.Controls.AddRange([_priority, new Label { Text = "higher wins when several match", AutoSize = true, ForeColor = SystemColors.GrayText, Padding = new Padding(4, 6, 0, 0) }]);
        Row("Priority", prio, "", flags);
        Row("Header note", _note, "Hint", _hint);
        t.Controls.Add(_id);
        t.SetColumnSpan(_id, 4);

        _name.TextChanged += (_, _) => EditProfile(p => p with { Name = _name.Text });
        _process.TextChanged += (_, _) => EditProfile(p => p with { Match = p.Match with { Process = _process.Text.Trim() } });
        _title.TextChanged += (_, _) => EditProfile(p => p with { Match = p.Match with { WindowTitle = Null(_title.Text) } });
        _mode.SelectedIndexChanged += (_, _) => EditProfile(p => p with { Match = p.Match with { Mode = (MatchMode)Math.Max(0, _mode.SelectedIndex) } });
        _mic.CheckedChanged += (_, _) => EditProfile(p => p with { Match = p.Match with { MicInUse = _mic.Checked } });
        _priority.ValueChanged += (_, _) => EditProfile(p => p with { Priority = (int)_priority.Value });
        _game.CheckedChanged += (_, _) => EditProfile(p => p with { Game = _game.Checked });
        _note.TextChanged += (_, _) => EditProfile(p => p with { HeaderNote = Null(_note.Text) });
        _hint.TextChanged += (_, _) => EditProfile(p => p with { Hint = Null(_hint.Text) });
        return t;
    }

    private Control BuildButtonList()
    {
        var p = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4, 6, 6, 10) };
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, 6) };
        toolbar.Controls.AddRange([Btn("Add button", AddButton), Btn("Remove", RemoveButton), Btn("Up", () => MoveButton(-1)), Btn("Down", () => MoveButton(1)), Btn("Test in 3 s", TestButton)]);
        _buttonList.Columns.Add("Tab", 80);
        _buttonList.Columns.Add("Label", 140);
        _buttonList.Columns.Add("Action", 220);
        _buttonList.SelectedIndexChanged += (_, _) => ShowButton();
        p.Controls.Add(_buttonList);
        p.Controls.Add(toolbar);
        return p;
    }

    private Control BuildButtonProps()
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, GrowStyle = TableLayoutPanelGrowStyle.AddRows, Padding = new Padding(4, 6, 10, 4), AutoScroll = true };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Add(Control c) { c.Dock = DockStyle.Fill; t.Controls.Add(c); }
        Add(Cap("Tab (leave empty for a single page)"));
        Add(_group);
        Add(Cap("Label"));
        Add(_label);
        Add(Cap("Icon"));
        Add(WithButton(_icon, "PNG…", BrowseIcon));
        Add(Cap("Action"));
        var action = new TableLayoutPanel { ColumnCount = 3, Height = 32, Margin = new Padding(0) };
        action.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        action.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        action.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _actionType.Dock = DockStyle.Fill;
        _actionValue.Dock = DockStyle.Fill;
        action.Controls.Add(_actionType, 0, 0);
        action.Controls.Add(_actionValue, 1, 0);
        action.Controls.Add(Btn("Record…", RecordKeys), 2, 0);
        Add(action);
        Add(_focus);
        Add(_restore);
        var flags = new FlowLayoutPanel { AutoSize = true };
        flags.Controls.AddRange([_confirm, _toggle]);
        Add(flags);
        Add(Cap("Style"));
        Add(_style);
        Add(_buttonId);

        _group.TextChanged += (_, _) => EditButton((g, b) => (_group.Text.Trim(), b));
        _label.TextChanged += (_, _) => EditButton((g, b) => (g, b with { Label = _label.Text }));
        _icon.TextChanged += (_, _) => EditButton((g, b) => (g, b with { Icon = Null(_icon.Text) }));
        _actionType.SelectedIndexChanged += (_, _) => { EditAction(); UpdateActionControls(); };
        _actionValue.TextChanged += (_, _) => EditAction();
        _focus.CheckedChanged += (_, _) => { EditAction(); _restore.Enabled = _focus.Checked; };
        _restore.CheckedChanged += (_, _) => EditAction();
        _confirm.CheckedChanged += (_, _) => EditButton((g, b) => (g, b with { Confirm = _confirm.Checked }));
        _toggle.CheckedChanged += (_, _) => EditButton((g, b) => (g, b with { Toggle = _toggle.Checked }));
        _style.SelectedIndexChanged += (_, _) => EditButton((g, b) => (g, b with { Style = (PanelButtonStyle)Math.Max(0, _style.SelectedIndex) }));
        return t;
    }

    private static Button Btn(string text, Action onClick)
    {
        var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Height = 30, Padding = new Padding(8, 0, 8, 0), Margin = new Padding(0, 0, 6, 0) };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Label Cap(string text) => new() { Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 8, 4, 2) };

    private static Control WithButton(TextBox box, string text, Action onClick)
    {
        var row = new TableLayoutPanel { ColumnCount = 2, Height = 32, Margin = new Padding(0) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        box.Dock = DockStyle.Fill;
        row.Controls.Add(box, 0, 0);
        row.Controls.Add(Btn(text, onClick), 1, 0);
        return row;
    }

    private static string? Null(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

    // ---- Profiles -------------------------------------------------------------------------------------------

    private int ProfileIndex => _profileList.SelectedIndices.Count == 1 ? _profileList.SelectedIndices[0] : -1;

    private PanelProfile? Profile => ProfileIndex >= 0 ? _profiles[ProfileIndex] : null;

    private static string ProfileRow(PanelProfile p) => $"{p.Name}  ·  {(p.Match.Process.Length > 0 ? p.Match.Process : "no process")}";

    private void FillProfiles()
    {
        _profileList.BeginUpdate();
        _profileList.Items.Clear();
        foreach (var p in _profiles) _profileList.Items.Add(ProfileRow(p));
        _profileList.EndUpdate();
    }

    private void SelectProfile(int index)
    {
        _profileList.SelectedIndices.Clear();
        if (index >= 0 && index < _profileList.Items.Count) _profileList.Items[index].Selected = true;
        ShowProfile();
    }

    private void ShowProfile()
    {
        var p = Profile;
        _profileProps.Enabled = _buttonArea.Enabled = p is not null;
        _loading = true;
        _name.Text = p?.Name ?? "";
        _id.Text = p is null ? "" : $"Id: {p.Id}";
        _process.Text = p?.Match.Process ?? "";
        _title.Text = p?.Match.WindowTitle ?? "";
        _mode.SelectedIndex = (int)(p?.Match.Mode ?? MatchMode.Foreground);
        _mic.Checked = p?.Match.MicInUse ?? false;
        _priority.Value = Math.Clamp(p?.Priority ?? 50, 0, 1000);
        _game.Checked = p?.Game ?? false;
        _note.Text = p?.HeaderNote ?? "";
        _hint.Text = p?.Hint ?? "";
        _buttons = p is null ? [] : [.. p.AllGroups.SelectMany(g => g.Buttons.Select(b => (g.Name, b)))];
        _loading = false;
        FillButtons();
        SelectButton(_buttons.Count > 0 ? 0 : -1);
    }

    private void EditProfile(Func<PanelProfile, PanelProfile> change)
    {
        var i = ProfileIndex;
        if (_loading || i < 0) return;
        _profiles[i] = change(_profiles[i]);
        _profileList.Items[i].Text = ProfileRow(_profiles[i]);
        MarkDirty();
    }

    private void AddProfile(PanelProfile p)
    {
        var id = LauncherStore.NewId(p.Id.Length > 0 ? p.Id : p.Name, _profiles.Select(x => x.Id));
        // A deep copy, so editing never changes the template.
        var copy = JsonSerializer.Deserialize<PanelProfile>(JsonSerializer.Serialize(p, LauncherStore.Json), LauncherStore.Json)! with { Id = id };
        _profiles.Add(copy);
        _profileList.Items.Add(ProfileRow(copy));
        SelectProfile(_profiles.Count - 1);
        MarkDirty();
    }

    private void AddFromRunningApp()
    {
        if (PickWindow() is not { } w) return;
        AddProfile(new PanelProfile
        {
            Name = Path.GetFileNameWithoutExtension(w.Process),
            Match = new PanelMatch { Process = w.Process, Mode = MatchMode.Foreground },
        });
    }

    private void PickProcess()
    {
        if (PickWindow() is { } w) _process.Text = w.Process;
    }

    private WindowInfo? PickWindow()
    {
        var (windows, _) = new Win32WindowSystem().Scan();
        var own = Environment.ProcessId;
        var items = windows.Where(w => w.ProcessId != own && w.Title.Length > 0)
            .OrderBy(w => w.Process, StringComparer.OrdinalIgnoreCase).ToList();
        using var form = new Form { Text = "Pick a running app", Size = new Size(640, 460), StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false, Font = Font };
        var list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        foreach (var w in items) list.Items.Add($"{w.Process}  —  {w.Title}");
        var ok = new Button { Text = "Use it", DialogResult = DialogResult.OK, Width = 90 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 44, Padding = new Padding(6) };
        bar.Controls.AddRange([cancel, ok]);
        form.Controls.Add(list);
        form.Controls.Add(bar);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        list.DoubleClick += (_, _) => { form.DialogResult = DialogResult.OK; };
        return form.ShowDialog(this) == DialogResult.OK && list.SelectedIndex >= 0 ? items[list.SelectedIndex] : null;
    }

    private void RemoveProfile()
    {
        var i = ProfileIndex;
        if (i < 0) return;
        _profiles.RemoveAt(i);
        _profileList.Items.RemoveAt(i);
        SelectProfile(Math.Min(i, _profiles.Count - 1));
        MarkDirty();
    }

    private void MoveProfile(int by)
    {
        var i = ProfileIndex;
        var j = i + by;
        if (i < 0 || j < 0 || j >= _profiles.Count) return;
        (_profiles[i], _profiles[j]) = (_profiles[j], _profiles[i]);
        FillProfiles();
        SelectProfile(j);
        MarkDirty();
    }

    // ---- Buttons --------------------------------------------------------------------------------------------

    private int ButtonIndex => _buttonList.SelectedIndices.Count == 1 ? _buttonList.SelectedIndices[0] : -1;

    private static string Describe(JsonObject? action)
    {
        if (action is null) return "(none)";
        var (type, value) = TypeAndValue(action);
        var focus = action["Focus"]?.GetValue<string>() is "Profile" ? " · focus" : "";
        return $"{type}: {value}{focus}";
    }

    private static (string Type, string Value) TypeAndValue(JsonObject action)
    {
        foreach (var (key, node) in action)
        {
            if (!Enum.TryParse<ActionKind>(key, ignoreCase: true, out var kind)) continue;
            return (kind.ToString(), kind == ActionKind.Multi ? $"{(node as JsonArray)?.Count ?? 0} steps (edit panels.json)" : node?.ToString() ?? "");
        }
        return ("Keys", "");
    }

    private ListViewItem ButtonRow((string Group, PanelButton Button) b) => new([b.Group, b.Button.Label, Describe(b.Button.Action)]);

    private void FillButtons()
    {
        _buttonList.BeginUpdate();
        _buttonList.Items.Clear();
        foreach (var b in _buttons) _buttonList.Items.Add(ButtonRow(b));
        _buttonList.EndUpdate();
        _group.Items.Clear();
        _group.Items.AddRange([.. _buttons.Select(b => b.Group).Where(g => g.Length > 0).Distinct()]);
    }

    private void SelectButton(int index)
    {
        _buttonList.SelectedIndices.Clear();
        if (index >= 0 && index < _buttonList.Items.Count)
        {
            _buttonList.Items[index].Selected = true;
            _buttonList.Items[index].EnsureVisible();
        }
        ShowButton();
    }

    private void ShowButton()
    {
        var i = ButtonIndex;
        _buttonProps.Enabled = i >= 0;
        _loading = true;
        var (group, b) = i >= 0 ? _buttons[i] : ("", new PanelButton());
        _group.Text = group;
        _label.Text = b.Label;
        _icon.Text = b.Icon ?? "";
        var (type, value) = b.Action is null ? ("Keys", "") : TypeAndValue(b.Action);
        _actionType.SelectedIndex = Math.Max(0, Array.IndexOf(ActionTypes, type));
        _actionValue.Text = value;
        _focus.Checked = b.Action?["Focus"]?.GetValue<string>() is "Profile";
        _restore.Checked = b.Action?["RestoreFocus"]?.GetValue<bool>() == true;
        _restore.Enabled = _focus.Checked;
        _confirm.Checked = b.Confirm;
        _toggle.Checked = b.Toggle;
        _style.SelectedIndex = (int)b.Style;
        _buttonId.Text = i >= 0 ? $"Id: {b.Id} (what the panel sends)" : "";
        _loading = false;
        UpdateActionControls();
    }

    private void UpdateActionControls()
    {
        var type = _actionType.SelectedItem as string;
        _actionValue.Enabled = type != "Multi";
        _actionValue.PlaceholderText = type switch
        {
            "Keys" => "Ctrl+Shift+M, or a sequence: Ctrl+K, S",
            "Chat" => "Typed after Enter, then Enter (cheat codes)",
            "Text" => "Typed as is",
            "Launch" => "A launcher id from the Launchers page",
            "Url" => "https://…",
            "Volume" => "40, +5 or -5",
            "Mute" => "toggle, on or off",
            _ => "",
        };
    }

    private void EditButton(Func<string, PanelButton, (string, PanelButton)> change)
    {
        var i = ButtonIndex;
        if (_loading || i < 0) return;
        _buttons[i] = change(_buttons[i].Group, _buttons[i].Button);
        var row = ButtonRow(_buttons[i]);
        for (var c = 0; c < row.SubItems.Count; c++) _buttonList.Items[i].SubItems[c].Text = row.SubItems[c].Text;
        WriteButtonsToProfile();
    }

    /// <summary>Rebuilds the selected button's action JSON from the controls, keeping any other options (DelayMs, …).</summary>
    private void EditAction() => EditButton((g, b) =>
    {
        var type = _actionType.SelectedItem as string ?? "Keys";
        var action = b.Action?.DeepClone() as JsonObject ?? [];
        if (type == "Multi") return (g, b); // edited in panels.json
        foreach (var key in action.Select(p => p.Key).Where(k => Enum.TryParse<ActionKind>(k, true, out _)).ToList()) action.Remove(key);
        action[type] = _actionValue.Text;
        if (_focus.Checked) action["Focus"] = "Profile"; else action.Remove("Focus");
        if (_focus.Checked && _restore.Checked) action["RestoreFocus"] = true; else action.Remove("RestoreFocus");
        // Keep the type key first, as written by hand.
        var ordered = new JsonObject { [type] = action[type]!.DeepClone() };
        foreach (var (k, v) in action) if (k != type) ordered[k] = v?.DeepClone();
        return (g, b with { Action = ordered });
    });

    private void WriteButtonsToProfile()
    {
        EditProfile(p =>
        {
            var named = _buttons.Any(b => b.Group.Length > 0);
            if (!named) return p with { Buttons = [.. _buttons.Select(b => b.Button)], Groups = null };
            var groups = _buttons.GroupBy(b => b.Group.Length > 0 ? b.Group : "More")
                .Select(g => new PanelGroup { Name = g.Key, Buttons = [.. g.Select(b => b.Button)] }).ToList();
            return p with { Buttons = null, Groups = groups };
        });
    }

    private void AddButton()
    {
        if (Profile is null) return;
        var id = LauncherStore.NewId("button", _buttons.Select(b => b.Button.Id));
        var group = ButtonIndex >= 0 ? _buttons[ButtonIndex].Group : "";
        _buttons.Add((group, new PanelButton { Id = id, Label = "New button", Action = new JsonObject { ["Keys"] = "" } }));
        WriteButtonsToProfile();
        FillButtons();
        SelectButton(_buttons.Count - 1);
        _label.Focus();
        _label.SelectAll();
    }

    private void RemoveButton()
    {
        var i = ButtonIndex;
        if (i < 0) return;
        _buttons.RemoveAt(i);
        WriteButtonsToProfile();
        FillButtons();
        SelectButton(Math.Min(i, _buttons.Count - 1));
    }

    private void MoveButton(int by)
    {
        var i = ButtonIndex;
        var j = i + by;
        if (i < 0 || j < 0 || j >= _buttons.Count) return;
        (_buttons[i], _buttons[j]) = (_buttons[j], _buttons[i]);
        WriteButtonsToProfile();
        FillButtons();
        SelectButton(j);
    }

    private void BrowseIcon()
    {
        using var dlg = new OpenFileDialog { Filter = "PNG images (*.png)|*.png", InitialDirectory = _store.Directory_ };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        // Inside the config folder: store it relative ("custom:x.png"), so the folder can move.
        var rel = Path.GetRelativePath(_store.Directory_, dlg.FileName);
        _icon.Text = rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? dlg.FileName : "custom:" + rel;
    }

    private void RecordKeys()
    {
        using var rec = new KeyRecorderForm { Font = Font };
        if (rec.ShowDialog(this) != DialogResult.OK || rec.Chord is null) return;
        if (_actionType.SelectedItem as string != "Keys") _actionType.SelectedItem = "Keys";
        _actionValue.Text = rec.Chord;
    }

    /// <summary>Runs the selected button's action after 3 s, so you can switch to the app. Focus options aren't applied here.</summary>
    private async void TestButton()
    {
        var i = ButtonIndex;
        if (i < 0 || _runner is null || Profile is not { } profile) return;
        var b = _buttons[i].Button;
        if (b.Action is null) return;
        var (action, error) = AgentAction.Parse(JsonSerializer.SerializeToElement(b.Action));
        if (action is null) { Status?.Invoke($"Test: {error}", true); return; }
        if (profile.Game) action = action.WithScanCodes();
        for (var s = 3; s > 0; s--)
        {
            Status?.Invoke($"Test \"{b.Label}\" in {s}… switch to the app now", false);
            await Task.Delay(1000);
        }
        var r = await _runner.RunAsync(action);
        Status?.Invoke(r.Ok ? $"Test \"{b.Label}\": sent" : $"Test \"{b.Label}\": {r.Outcome} {r.Message}", !r.Ok);
    }

    // ---- Save -----------------------------------------------------------------------------------------------

    private void MarkDirty()
    {
        Dirty = true;
        Status?.Invoke("Unsaved changes (Ctrl+S saves)", false);
    }

    public bool Save()
    {
        try
        {
            _store.Save(_profiles);
            Dirty = false;
            Status?.Invoke($"Saved {_profiles.Count} profile(s) to {PanelStore.FileName}", false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status?.Invoke($"Couldn't save: {ex.Message}", true);
            return false;
        }
    }

    public void Revert()
    {
        _profiles.Clear();
        _profiles.AddRange(_store.Profiles);
        Dirty = false;
        FillProfiles();
        SelectProfile(_profiles.Count > 0 ? 0 : -1);
    }

    /// <summary>panels.json changed on disk: take it unless something here is unsaved.</summary>
    public void OnStoreChanged()
    {
        if (Dirty) { Status?.Invoke($"{PanelStore.FileName} changed on disk; Revert to load it, or Save to keep yours.", true); return; }
        Revert();
    }
}

/// <summary>Press a key combination; it's captured as "Ctrl+Shift+M" (the Keys action's format).</summary>
internal sealed class KeyRecorderForm : Form
{
    private readonly Label _shown = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 16f) };

    public KeyRecorderForm()
    {
        Text = "Record keys";
        Size = new Size(420, 200);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        _shown.Text = "Press the keys…";
        var hint = new Label { Dock = DockStyle.Bottom, Height = 40, ForeColor = SystemColors.GrayText, TextAlign = ContentAlignment.MiddleCenter,
            Text = "Esc cancels. Win combos can't be recorded; type them (e.g. Win+Alt+K)." };
        Controls.Add(_shown);
        Controls.Add(hint);
    }

    public string? Chord { get; private set; }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        if (key == Keys.Escape && (keyData & Keys.Modifiers) == 0) { DialogResult = DialogResult.Cancel; return true; }
        if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin or Keys.None)
        {
            _shown.Text = Format(keyData & Keys.Modifiers, null) + "…";
            return true;
        }
        Chord = Format(keyData & Keys.Modifiers, key);
        _shown.Text = Chord;
        DialogResult = DialogResult.OK;
        return true;
    }

    internal static string Format(Keys modifiers, Keys? key)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(Keys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(Keys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(Keys.Shift)) parts.Add("Shift");
        if (key is { } k)
        {
            parts.Add(k switch
            {
                >= Keys.D0 and <= Keys.D9 => ((char)('0' + (k - Keys.D0))).ToString(),
                Keys.Return => "Enter",
                Keys.Escape => "Esc",
                _ => k.ToString(),
            });
        }
        return string.Join("+", parts);
    }
}
