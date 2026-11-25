using System.Runtime.InteropServices;
using System.Text;

namespace DeskDashboard.App.Screen;

/// <summary>
/// Switches the HDMI connector's DPMS property from inside the Avalonia process (from the Phase 0.6 spike).
/// Avalonia 12.1.6 has no public DPMS API, and setting a connector property needs the DRM master fd,
/// which Avalonia holds. That fd is in this process, so we find it under /proc/self/fd and call libdrm on it.
/// </summary>
internal static class Dpms
{
    public const ulong On = 0, Off = 3;
    private const uint DRM_MODE_OBJECT_CONNECTOR = 0xc0c0c0c0;
    private const uint DRM_MODE_CONNECTOR_HDMIA = 11;
    private const int DRM_MODE_CONNECTED = 1;

    /// <summary>Sets DPMS on the connected HDMI-A connector. Returns whether it worked and a line for the log.</summary>
    public static (bool Ok, string Message) Set(string card, ulong value)
    {
        // Resolve symlinks (e.g. /dev/dri/by-path/platform-gpu-card -> ../card0): /proc/self/fd shows the real node.
        var target = File.ResolveLinkTarget(card, returnFinalTarget: true)?.FullName ?? Path.GetFullPath(card);
        var fds = Directory.GetFiles("/proc/self/fd")
            .Select(f => (fd: int.TryParse(Path.GetFileName(f), out var n) ? n : -1, link: new FileInfo(f).LinkTarget))
            .Where(x => x.fd >= 0 && x.link == target)
            .Select(x => x.fd)
            .ToList();
        if (fds.Count == 0)
            return (false, $"no open fd for {target}");

        var tried = new List<string>();
        foreach (var fd in fds)
        {
            var (connector, prop, error) = FindDpms(fd);
            if (error is not null) { tried.Add($"fd {fd}: {error}"); continue; }
            var rc = drmModeConnectorSetProperty(fd, connector, prop, value);
            if (rc == 0)
                return (true, $"DPMS {(value == On ? "on" : "off")} via fd {fd} (connector {connector}, prop {prop})");
            tried.Add($"fd {fd}: drmModeConnectorSetProperty = {rc}");
        }
        return (false, "DPMS failed: " + string.Join("; ", tried));
    }

    private static (uint connector, uint prop, string? error) FindDpms(int fd)
    {
        var res = drmModeGetResources(fd);
        if (res == 0) return (0, 0, "drmModeGetResources failed");
        try
        {
            // drmModeRes (64-bit): count_connectors at 32, connectors* at 40
            var count = Marshal.ReadInt32(res, 32);
            var ids = Marshal.ReadIntPtr(res, 40);
            for (var i = 0; i < count; i++)
            {
                var id = (uint)Marshal.ReadInt32(ids, i * 4);
                var conn = drmModeGetConnector(fd, id);
                if (conn == 0) continue;
                // drmModeConnector: connector_type at 8, connection at 16
                var type = (uint)Marshal.ReadInt32(conn, 8);
                var connection = Marshal.ReadInt32(conn, 16);
                drmModeFreeConnector(conn);
                if (type != DRM_MODE_CONNECTOR_HDMIA || connection != DRM_MODE_CONNECTED) continue;

                var prop = FindProperty(fd, id, "DPMS");
                return prop == 0 ? (id, 0, "connector has no DPMS property") : (id, prop, null);
            }
            return (0, 0, "no connected HDMI-A connector");
        }
        finally { drmModeFreeResources(res); }
    }

    private static uint FindProperty(int fd, uint objectId, string name)
    {
        var props = drmModeObjectGetProperties(fd, objectId, DRM_MODE_OBJECT_CONNECTOR);
        if (props == 0) return 0;
        try
        {
            // drmModeObjectProperties: count_props at 0, props* at 8
            var count = Marshal.ReadInt32(props, 0);
            var ids = Marshal.ReadIntPtr(props, 8);
            for (var i = 0; i < count; i++)
            {
                var id = (uint)Marshal.ReadInt32(ids, i * 4);
                var p = drmModeGetProperty(fd, id);
                if (p == 0) continue;
                // drmModePropertyRes: name[32] at 8
                var bytes = new byte[32];
                Marshal.Copy(p + 8, bytes, 0, 32);
                drmModeFreeProperty(p);
                if (Encoding.ASCII.GetString(bytes).TrimEnd('\0') == name) return id;
            }
            return 0;
        }
        finally { drmModeFreeObjectProperties(props); }
    }

    private const string Lib = "libdrm.so.2";
    [DllImport(Lib)] private static extern nint drmModeGetResources(int fd);
    [DllImport(Lib)] private static extern void drmModeFreeResources(nint res);
    [DllImport(Lib)] private static extern nint drmModeGetConnector(int fd, uint connectorId);
    [DllImport(Lib)] private static extern void drmModeFreeConnector(nint connector);
    [DllImport(Lib)] private static extern nint drmModeObjectGetProperties(int fd, uint objectId, uint objectType);
    [DllImport(Lib)] private static extern void drmModeFreeObjectProperties(nint props);
    [DllImport(Lib)] private static extern nint drmModeGetProperty(int fd, uint propertyId);
    [DllImport(Lib)] private static extern void drmModeFreeProperty(nint prop);
    [DllImport(Lib)] private static extern int drmModeConnectorSetProperty(int fd, uint connectorId, uint propertyId, ulong value);
}
