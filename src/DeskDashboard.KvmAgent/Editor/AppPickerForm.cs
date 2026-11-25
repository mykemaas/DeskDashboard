using DeskDashboard.KvmAgent.Launchers;

namespace DeskDashboard.KvmAgent.Editor;

/// <summary>An app from the Start menu's list (<c>shell:AppsFolder</c>), desktop and Store apps alike.</summary>
public sealed record StartMenuApp(string Name, string Target);

/// <summary>
/// Picks an app from the Start menu's list, with a filter box. Icons load a few at a time after the window opens, so
/// a long list shows at once. Must run on the UI (STA) thread: it enumerates through the Shell.Application COM object.
/// </summary>
internal sealed class AppPickerForm : Form
{
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.None, Dock = DockStyle.Fill };
    private readonly TextBox _filter = new() { Dock = DockStyle.Top, PlaceholderText = "Filter" };
    private readonly ImageList _images = new() { ImageSize = new Size(24, 24), ColorDepth = ColorDepth.Depth32Bit };
    private readonly System.Windows.Forms.Timer _iconTimer = new() { Interval = 30 };
    private readonly List<StartMenuApp> _apps;
    private readonly Queue<ListViewItem> _pendingIcons = new();

    public AppPickerForm()
    {
        Text = "Add an app from the Start menu";
        Size = new Size(520, 640);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        _list.Columns.Add("App", 460);
        _list.SmallImageList = _images;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 44, Padding = new Padding(6) };
        var add = new Button { Text = "Add", DialogResult = DialogResult.OK, Width = 90 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
        buttons.Controls.AddRange([cancel, add]);
        Controls.Add(_list);
        Controls.Add(_filter);
        Controls.Add(buttons);
        AcceptButton = add;
        CancelButton = cancel;

        _apps = Enumerate();
        _filter.TextChanged += (_, _) => Fill();
        _list.DoubleClick += (_, _) => { if (Selected is not null) { DialogResult = DialogResult.OK; Close(); } };
        _iconTimer.Tick += (_, _) => LoadSomeIcons();
        Fill();
        _iconTimer.Start();
    }

    public StartMenuApp? Selected => _list.SelectedItems.Count == 1 ? (StartMenuApp)_list.SelectedItems[0].Tag! : null;

    private void Fill()
    {
        var words = _filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _list.BeginUpdate();
        _list.Items.Clear();
        _pendingIcons.Clear();
        foreach (var app in _apps.Where(a => words.All(w => a.Name.Contains(w, StringComparison.OrdinalIgnoreCase))))
        {
            var item = new ListViewItem(app.Name) { Tag = app, ImageKey = app.Target };
            _list.Items.Add(item);
            if (!_images.Images.ContainsKey(app.Target)) _pendingIcons.Enqueue(item);
        }
        _list.EndUpdate();
        if (_list.Items.Count > 0) _list.Items[0].Selected = true;
    }

    private void LoadSomeIcons()
    {
        for (var i = 0; i < 4 && _pendingIcons.Count > 0; i++)
        {
            var item = _pendingIcons.Dequeue();
            var app = (StartMenuApp)item.Tag!;
            if (_images.Images.ContainsKey(app.Target)) continue;
            var png = IconExtractor.Extract(new Launcher { Id = "x", Name = app.Name, Target = app.Target });
            if (png is null) continue;
            using var ms = new MemoryStream(png);
            _images.Images.Add(app.Target, Image.FromStream(ms));
            item.ImageKey = app.Target; // re-assign so the list redraws it
        }
        if (_pendingIcons.Count == 0) _iconTimer.Stop();
    }

    /// <summary>The Start menu's apps: <c>shell:AppsFolder</c>, whose items' Path is an AUMID or a known-folder path.</summary>
    internal static List<StartMenuApp> Enumerate()
    {
        var apps = new List<StartMenuApp>();
        var type = Type.GetTypeFromProgID("Shell.Application");
        if (type is null) return apps;
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            foreach (dynamic item in folder.Items())
            {
                string name = item.Name;
                string path = item.Path;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(path))
                    apps.Add(new StartMenuApp(name, $@"shell:AppsFolder\{path}"));
            }
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
        return apps.DistinctBy(a => a.Target).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _iconTimer.Dispose();
            _images.Dispose();
        }
        base.Dispose(disposing);
    }
}
