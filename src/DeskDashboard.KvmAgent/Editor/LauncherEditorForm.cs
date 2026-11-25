using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Actions;
using DeskDashboard.KvmAgent.Launchers;
using DeskDashboard.KvmAgent.Panels;

namespace DeskDashboard.KvmAgent.Editor;

/// <summary>
/// "Launchers &amp; Panels…" from the tray (plan/05-kvm-agent.md § Program launchers; mockup 10-agent-editor): the PC's
/// own launcher list. Add by browsing for an exe or .lnk, picking a Start-menu app, or typing a link; edit name,
/// arguments, "if running" and panel vs. More; reorder (the order is the panel's order); test; save to launchers.json
/// (the agent pushes the new list to the Pi). The Panels page (<see cref="PanelsPage"/>, Phase 5) edits panels.json.
/// </summary>
internal sealed class LauncherEditorForm : Form
{
    private readonly LauncherStore _store;
    private readonly ShellLauncher _shell;
    private readonly List<Launcher> _items;
    private readonly ImageList _icons = new() { ImageSize = new Size(32, 32), ColorDepth = ColorDepth.Depth32Bit };

    // No column headers: WinForms' dark mode draws them blank, and the rows explain themselves.
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Dock = DockStyle.Fill, HeaderStyle = ColumnHeaderStyle.None };
    private readonly TextBox _name = new() { Dock = DockStyle.Top };
    private readonly TextBox _target = new() { Dock = DockStyle.Fill };
    private readonly TextBox _arguments = new() { Dock = DockStyle.Top };
    private readonly ComboBox _ifRunning = new() { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox _onPanel = new() { Text = "Show on the panel (otherwise only under \"More\")", AutoSize = true, Dock = DockStyle.Top };
    private readonly TextBox _icon = new() { Dock = DockStyle.Fill, PlaceholderText = "The target's own icon" };
    private readonly Label _id = new() { AutoSize = true, Dock = DockStyle.Top, ForeColor = SystemColors.GrayText };
    private readonly Label _status = new() { AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 8, 0, 0) };
    private readonly Panel _props = new() { Dock = DockStyle.Fill, Padding = new Padding(14) };
    private readonly PanelStore? _panelStore;
    private readonly PanelsPage? _panels;
    private readonly IntegrationsPage? _integrations;
    private Control _launchersPage = null!;
    private ListBox _nav = null!;
    private bool _loading;
    private bool _dirty;

    public LauncherEditorForm(LauncherStore store, ShellLauncher shell, string machineName, PanelStore? panels = null, ActionRunner? runner = null,
        DeskDashboard.KvmAgent.Integrations.IntegrationSettingsStore? integrations = null)
    {
        _store = store;
        _shell = shell;
        _items = [.. store.Launchers];
        _panelStore = panels;
        if (panels is not null)
        {
            _panels = new PanelsPage(panels, runner) { Visible = false };
            _panels.Status += (text, warn) => SetStatus(text, warn);
            panels.Changed += OnPanelStoreChanged;
        }
        if (integrations is not null)
        {
            _integrations = new IntegrationsPage(integrations) { Visible = false };
            _integrations.Status += (text, warn) => SetStatus(text, warn);
        }
        Text = $"Launchers & Panels ({machineName})";
        Size = new Size(1240, 720);
        MinimumSize = new Size(900, 480);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.75f);
        KeyPreview = true;

        Controls.Add(BuildBody());
        Controls.Add(BuildBottomBar());
        Fill();
        Select(_items.Count > 0 ? 0 : -1);

        KeyDown += (_, e) => { if (e.Control && e.KeyCode == Keys.S) { Save(); e.Handled = true; } };
        FormClosing += OnClosing;
        _store.Changed += OnStoreChanged;
    }

    // ---- Layout ---------------------------------------------------------------------------------------------

    private Control BuildBody()
    {
        var outer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        outer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 360));
        _launchersPage = body;

        var nav = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None, ItemHeight = 28, DrawMode = DrawMode.OwnerDrawFixed };
        nav.Items.Add("Launchers");
        if (_panels is not null) nav.Items.Add("Panels");
        if (_integrations is not null) nav.Items.Add("Integrations");
        nav.SelectedIndex = 0;
        nav.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            e.DrawBackground();
            TextRenderer.DrawText(e.Graphics, nav.Items[e.Index].ToString(), e.Font, e.Bounds, e.ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        };
        nav.SelectedIndexChanged += (_, _) => ShowPage(nav.SelectedItem as string ?? "Launchers");
        _nav = nav;
        outer.Controls.Add(nav, 0, 0);
        var host = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
        host.Controls.Add(body);
        if (_panels is not null) host.Controls.Add(_panels);
        if (_integrations is not null) host.Controls.Add(_integrations);
        outer.Controls.Add(host, 1, 0);

        var center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, 6) };
        toolbar.Controls.AddRange([
            Button("Add program…", AddProgram), Button("Add app…", AddApp), Button("Add link…", AddLink),
            Button("Remove", Remove), Button("Move up", () => MoveSelected(-1)), Button("Move down", () => MoveSelected(1)), Button("Test", Test),
        ]);
        _list.Columns.Add("Name", 200);
        _list.Columns.Add("Where", 70);
        _list.Columns.Add("Target", 400);
        _list.SmallImageList = _icons;
        _list.SelectedIndexChanged += (_, _) => ShowProps();
        _list.DoubleClick += (_, _) => Test();
        var hint = new Label { Dock = DockStyle.Bottom, AutoSize = false, Height = 44, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 6, 0, 0),
            Text = "The order here is the order on the panel. The Pi only ever sees the names and icons, and asks for a launcher by its id." };
        center.Controls.Add(_list);
        center.Controls.Add(toolbar);
        center.Controls.Add(hint);
        body.Controls.Add(center, 0, 0);

        _ifRunning.Items.AddRange(["Launch another", "Bring it to the front", "Do nothing"]);
        var props = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, GrowStyle = TableLayoutPanelGrowStyle.AddRows };
        props.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        props.Controls.Add(Caption("Name"));
        props.Controls.Add(_name);
        props.Controls.Add(Caption("Target: a program, shortcut, folder, link or shell:AppsFolder\\… app"));
        props.Controls.Add(WithButton(_target, "Browse…", BrowseTarget));
        props.Controls.Add(Caption("Arguments"));
        props.Controls.Add(_arguments);
        props.Controls.Add(Caption("If it's already running"));
        props.Controls.Add(_ifRunning);
        props.Controls.Add(Spacer());
        props.Controls.Add(_onPanel);
        props.Controls.Add(Caption("Icon"));
        props.Controls.Add(WithButton(_icon, "Browse…", BrowseIcon, "Clear", () => _icon.Text = ""));
        props.Controls.Add(Spacer());
        props.Controls.Add(_id);
        foreach (Control c in props.Controls) c.Dock = DockStyle.Fill;
        _props.Controls.Add(props);
        body.Controls.Add(_props, 1, 0);

        _name.TextChanged += (_, _) => Edit(l => l with { Name = _name.Text });
        _target.TextChanged += (_, _) => Edit(l => l with { Target = _target.Text });
        _arguments.TextChanged += (_, _) => Edit(l => l with { Arguments = string.IsNullOrWhiteSpace(_arguments.Text) ? null : _arguments.Text });
        _ifRunning.SelectedIndexChanged += (_, _) => Edit(l => l with { IfRunning = (IfRunning)Math.Max(0, _ifRunning.SelectedIndex) });
        _onPanel.CheckedChanged += (_, _) => Edit(l => l with { OnPanel = _onPanel.Checked });
        _icon.TextChanged += (_, _) => Edit(l => l with { Icon = string.IsNullOrWhiteSpace(_icon.Text) ? null : _icon.Text });
        return outer;
    }

    /// <summary>Selects a page: "launchers", "panels" or "integrations" (the new window opens these until they're ported).</summary>
    public void SelectPage(string page) => _nav.SelectedItem = page switch
    {
        "panels" when _panels is not null => "Panels",
        "integrations" when _integrations is not null => "Integrations",
        _ => "Launchers",
    };

    /// <summary>Opens on the Panels page ("KvmAgent editor panels").</summary>
    public void ShowPanelsPage()
    {
        if (_panels is not null) _nav.SelectedItem = "Panels";
    }

    private void ShowPage(string page)
    {
        var panels = page == "Panels" && _panels is not null;
        var integrations = page == "Integrations" && _integrations is not null;
        _launchersPage.Visible = !panels && !integrations;
        if (_panels is not null) _panels.Visible = panels;
        if (_integrations is not null) _integrations.Visible = integrations;
        if (integrations) { SetStatus("Slack and Claude Code on this PC: changes save as you make them"); return; }
        if (!panels) { SetStatus(_store.Path); return; }
        if (_panelStore!.LastError is { } error) SetStatus($"{PanelStore.FileName} wasn't loaded: {error}", warn: true);
        else SetStatus(_panelStore.Path);
    }

    private Control BuildBottomBar()
    {
        var bar = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 48, ColumnCount = 3, Padding = new Padding(10, 6, 10, 6) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.Controls.Add(_status, 0, 0);
        bar.Controls.Add(Button("Revert", Revert), 1, 0);
        var save = Button("Save", Save);
        save.Font = new Font(Font, FontStyle.Bold);
        bar.Controls.Add(save, 2, 0);
        SetStatus($"{_store.Path}");
        return bar;
    }

    private static Button Button(string text, Action onClick)
    {
        var b = new Button { Text = text, AutoSize = true, Height = 30, Margin = new Padding(0, 0, 6, 0) };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 10, 0, 3) };

    private static Control Spacer() => new Panel { Height = 10 };

    private static Control WithButton(TextBox box, string text, Action onClick, string? text2 = null, Action? onClick2 = null)
    {
        var row = new TableLayoutPanel { ColumnCount = text2 is null ? 2 : 3, Height = 34, Dock = DockStyle.Top, Margin = new Padding(0) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        if (text2 is not null) row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(box, 0, 0);
        row.Controls.Add(Button(text, onClick), 1, 0);
        if (text2 is not null) row.Controls.Add(Button(text2, onClick2!), 2, 0);
        return row;
    }

    // ---- List ----------------------------------------------------------------------------------------------

    private int SelectedIndex => _list.SelectedIndices.Count == 1 ? _list.SelectedIndices[0] : -1;

    private void Fill()
    {
        var keep = SelectedIndex;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var l in _items) _list.Items.Add(Row(l));
        _list.EndUpdate();
        if (keep >= 0 && keep < _items.Count) Select(keep);
    }

    private ListViewItem Row(Launcher l) =>
        new([l.Name, l.OnPanel ? "Panel" : "More", $"{l.Target} {l.Arguments}".Trim()]) { ImageKey = IconFor(l) };

    private string IconFor(Launcher l)
    {
        var key = IconExtractor.Key(l);
        if (_icons.Images.ContainsKey(key)) return key;
        if (IconExtractor.Extract(l) is { } png)
        {
            using var ms = new MemoryStream(png);
            _icons.Images.Add(key, Image.FromStream(ms));
        }
        return key;
    }

    private void Select(int index)
    {
        _list.SelectedIndices.Clear();
        if (index >= 0 && index < _list.Items.Count)
        {
            _list.Items[index].Selected = true;
            _list.Items[index].EnsureVisible();
        }
        ShowProps();
    }

    private void ShowProps()
    {
        var i = SelectedIndex;
        _props.Enabled = i >= 0;
        _loading = true;
        var l = i >= 0 ? _items[i] : null;
        _name.Text = l?.Name ?? "";
        _target.Text = l?.Target ?? "";
        _arguments.Text = l?.Arguments ?? "";
        _ifRunning.SelectedIndex = (int)(l?.IfRunning ?? IfRunning.Launch);
        _onPanel.Checked = l?.OnPanel ?? true;
        _icon.Text = l?.Icon ?? "";
        _id.Text = l is null ? "" : $"Id: {l.Id} (what the panel sends)";
        _loading = false;
    }

    private void Edit(Func<Launcher, Launcher> change)
    {
        var i = SelectedIndex;
        if (_loading || i < 0) return;
        _items[i] = change(_items[i]);
        _list.Items[i].SubItems[0].Text = _items[i].Name;
        _list.Items[i].SubItems[1].Text = _items[i].OnPanel ? "Panel" : "More";
        _list.Items[i].SubItems[2].Text = $"{_items[i].Target} {_items[i].Arguments}".Trim();
        MarkDirty();
    }

    private void Add(string name, string target)
    {
        var launcher = new Launcher { Id = LauncherStore.NewId(name, _items.Select(l => l.Id)), Name = name, Target = target };
        _items.Add(launcher);
        _list.Items.Add(Row(launcher));
        Select(_items.Count - 1);
        MarkDirty();
        _name.Focus();
        _name.SelectAll();
    }

    private void AddProgram()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Add a program or shortcut",
            Filter = "Programs and shortcuts (*.exe;*.lnk)|*.exe;*.lnk|All files (*.*)|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            DereferenceLinks = false,
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) Add(Path.GetFileNameWithoutExtension(dlg.FileName), dlg.FileName);
    }

    private void AddApp()
    {
        using var picker = new AppPickerForm();
        if (picker.ShowDialog(this) == DialogResult.OK && picker.Selected is { } app) Add(app.Name, app.Target);
    }

    private void AddLink()
    {
        var url = Prompt("Add a link", "A web address or app link, such as https://… or zoommtg://…");
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) { SetStatus("That isn't a full address (include https:// or the app's scheme).", warn: true); return; }
        Add(uri.Host is { Length: > 0 } host ? host : uri.Scheme, uri.OriginalString);
    }

    private void Remove()
    {
        var i = SelectedIndex;
        if (i < 0) return;
        _items.RemoveAt(i);
        _list.Items.RemoveAt(i);
        Select(Math.Min(i, _items.Count - 1));
        MarkDirty();
    }

    private void MoveSelected(int by)
    {
        var i = SelectedIndex;
        var j = i + by;
        if (i < 0 || j < 0 || j >= _items.Count) return;
        (_items[i], _items[j]) = (_items[j], _items[i]);
        Fill();
        Select(j);
        MarkDirty();
    }

    private void Test()
    {
        var i = SelectedIndex;
        if (i < 0) return;
        var r = _shell.Run(_items[i]);
        SetStatus(r.Ok ? $"Test: {r.Message ?? $"launched {_items[i].Name}"}" : $"Test: {r.Outcome}: {r.Message}", warn: !r.Ok);
    }

    private void BrowseTarget()
    {
        using var dlg = new OpenFileDialog { Filter = "Programs and shortcuts (*.exe;*.lnk)|*.exe;*.lnk|All files (*.*)|*.*", DereferenceLinks = false };
        if (dlg.ShowDialog(this) == DialogResult.OK) _target.Text = dlg.FileName;
    }

    private void BrowseIcon()
    {
        using var dlg = new OpenFileDialog { Filter = "Images (*.png;*.ico;*.jpg)|*.png;*.ico;*.jpg" };
        if (dlg.ShowDialog(this) == DialogResult.OK) _icon.Text = dlg.FileName;
    }

    // ---- Save ----------------------------------------------------------------------------------------------

    private void MarkDirty()
    {
        _dirty = true;
        SetStatus("Unsaved changes (Ctrl+S saves)");
    }

    /// <summary>Saves whichever pages have changes; the panels page reports its own status.</summary>
    private void Save()
    {
        if (_panels is { Dirty: true } && !_panels.Save()) return;
        if (_dirty) SaveLaunchers();
    }

    private void SaveLaunchers()
    {
        if (LauncherStore.Validate(_items) is { } problem)
        {
            SetStatus(problem, warn: true);
            return;
        }
        try
        {
            _store.Save(_items);
            _dirty = false;
            Fill(); // refresh icons for edited targets
            SetStatus($"Saved {_items.Count} launcher(s) to {LauncherStore.FileName} · sent to the Pi");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatus($"Couldn't save: {ex.Message}", warn: true);
        }
    }

    private void Revert()
    {
        if (_panels is { Visible: true })
        {
            _panels.Revert();
            SetStatus("Reverted to the saved profiles");
            return;
        }
        _items.Clear();
        _items.AddRange(_store.Launchers);
        _dirty = false;
        Fill();
        Select(_items.Count > 0 ? 0 : -1);
        SetStatus("Reverted to the saved list");
    }

    /// <summary>launchers.json changed on disk (a hand edit): take it if nothing here is unsaved.</summary>
    private void OnStoreChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            if (_dirty) { SetStatus($"{LauncherStore.FileName} changed on disk; Revert to load it, or Save to keep yours.", warn: true); return; }
            if (_store.Launchers.SequenceEqual(_items)) return;
            Revert();
        });
    }

    private void OnPanelStoreChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() => _panels?.OnStoreChanged());
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        var panelsDirty = _panels?.Dirty == true;
        if (!_dirty && !panelsDirty) return;
        var what = _dirty && panelsDirty ? "the launchers and panels" : _dirty ? "the launchers" : "the panels";
        var answer = MessageBox.Show(this, $"Save your changes to {what}?", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer == DialogResult.Cancel) { e.Cancel = true; return; }
        if (answer == DialogResult.Yes)
        {
            Save();
            if (_dirty || _panels?.Dirty == true) e.Cancel = true; // a save failed: stay open to show why
        }
    }

    private void SetStatus(string text, bool warn = false)
    {
        _status.Text = text;
        _status.ForeColor = warn ? Color.FromArgb(0xE0, 0x6C, 0x00) : SystemColors.GrayText;
    }

    private string? Prompt(string title, string caption)
    {
        using var form = new Form { Text = title, Size = new Size(520, 170), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = Font };
        var label = new Label { Text = caption, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10, 10, 10, 6) };
        var box = new TextBox { Dock = DockStyle.Top, Margin = new Padding(10) };
        var ok = new Button { Text = "Add", DialogResult = DialogResult.OK, Width = 90 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 44, Padding = new Padding(6) };
        buttons.Controls.AddRange([cancel, ok]);
        var boxPanel = new Panel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(10, 0, 10, 0) };
        boxPanel.Controls.Add(box);
        form.Controls.Add(boxPanel);
        form.Controls.Add(label);
        form.Controls.Add(buttons);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        return form.ShowDialog(this) == DialogResult.OK ? box.Text : null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _store.Changed -= OnStoreChanged;
            if (_panelStore is not null) _panelStore.Changed -= OnPanelStoreChanged;
            _icons.Dispose();
        }
        base.Dispose(disposing);
    }
}
