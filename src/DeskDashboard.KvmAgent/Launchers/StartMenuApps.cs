namespace DeskDashboard.KvmAgent.Launchers;

/// <summary>An app from the Start menu's list (<c>shell:AppsFolder</c>), desktop and Store apps alike.</summary>
public sealed record StartMenuApp(string Name, string Target);

public static class StartMenuApps
{
    /// <summary>
    /// The Start menu's apps: <c>shell:AppsFolder</c>, whose items' Path is an AUMID or a known-folder path. Must run on
    /// an STA thread (the UI thread): it enumerates through the Shell.Application COM object.
    /// </summary>
    public static List<StartMenuApp> Enumerate()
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
}
