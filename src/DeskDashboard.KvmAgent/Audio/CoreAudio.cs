using System.Runtime.InteropServices;
using DeskDashboard.Contracts;

namespace DeskDashboard.KvmAgent.Audio;

/// <summary>The default output device's volume and mute (plan/05-kvm-agent.md § Volume and mute).</summary>
public interface IAudioEndpoint
{
    AudioStateDto Read();
    void SetVolume(int percent);
    void SetMute(bool muted);

    /// <summary>The volume or mute changed (on the PC or by us), or the default device changed. Any thread.</summary>
    event EventHandler? Changed;
}

/// <summary>
/// Core Audio through a thin COM interop (no NAudio): <c>IMMDeviceEnumerator</c> for the default render endpoint
/// (eRender, eMultimedia), <c>IAudioEndpointVolume</c> for the volume and its change callback, and
/// <c>IMMNotificationClient</c> to follow default-device changes (speakers → headset). Use it from MTA threads
/// (thread-pool threads), not the WinForms UI thread.
/// </summary>
public sealed class CoreAudio : IAudioEndpoint, IDisposable
{
    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly PROPERTYKEY PKEY_Device_FriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    private const int CLSCTX_ALL = 0x17, STGM_READ = 0, VT_LPWSTR = 31;

    private readonly Lock _gate = new();
    private readonly IMMDeviceEnumerator _enumerator;
    private readonly DeviceNotifications _deviceNotifications;
    private readonly VolumeCallback _volumeCallback;
    private IAudioEndpointVolume? _volume;
    private string? _deviceName;
    private Guid _context = Guid.NewGuid();
    private bool _disposed;

    public CoreAudio()
    {
        _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        _volumeCallback = new VolumeCallback(this);
        _deviceNotifications = new DeviceNotifications(this);
        Marshal.ThrowExceptionForHR(_enumerator.RegisterEndpointNotificationCallback(_deviceNotifications));
        AttachDefault();
    }

    public event EventHandler? Changed;

    public AudioStateDto Read()
    {
        lock (_gate)
        {
            if (_volume is null) return new AudioStateDto(0, true, null);
            Marshal.ThrowExceptionForHR(_volume.GetMasterVolumeLevelScalar(out var level));
            Marshal.ThrowExceptionForHR(_volume.GetMute(out var muted));
            return new AudioStateDto((int)Math.Round(level * 100), muted, _deviceName);
        }
    }

    public void SetVolume(int percent)
    {
        lock (_gate)
        {
            if (_volume is null) throw new InvalidOperationException("No audio output device.");
            Marshal.ThrowExceptionForHR(_volume.SetMasterVolumeLevelScalar(Math.Clamp(percent, 0, 100) / 100f, ref _context));
        }
    }

    public void SetMute(bool muted)
    {
        lock (_gate)
        {
            if (_volume is null) throw new InvalidOperationException("No audio output device.");
            Marshal.ThrowExceptionForHR(_volume.SetMute(muted, ref _context));
        }
    }

    /// <summary>(Re)binds to the current default render device and its volume callback.</summary>
    private void AttachDefault()
    {
        lock (_gate)
        {
            if (_disposed) return;
            Detach();
            if (_enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out var device) != 0 || device is null)
                return; // no output device at all (unplugged USB speakers, say)
            try
            {
                var iid = IID_IAudioEndpointVolume;
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, CLSCTX_ALL, 0, out var obj));
                _volume = (IAudioEndpointVolume)obj;
                Marshal.ThrowExceptionForHR(_volume.RegisterControlChangeNotify(_volumeCallback));
                _deviceName = FriendlyName(device);
            }
            finally
            {
                Marshal.ReleaseComObject(device);
            }
        }
    }

    private void Detach()
    {
        if (_volume is null) return;
        try { _volume.UnregisterControlChangeNotify(_volumeCallback); } catch (COMException) { }
        Marshal.ReleaseComObject(_volume);
        _volume = null;
        _deviceName = null;
    }

    private static string? FriendlyName(IMMDevice device)
    {
        if (device.OpenPropertyStore(STGM_READ, out var store) != 0 || store is null) return null;
        try
        {
            var key = PKEY_Device_FriendlyName;
            if (store.GetValue(ref key, out var value) != 0) return null;
            try { return value.vt == VT_LPWSTR ? Marshal.PtrToStringUni(value.pointerValue) : null; }
            finally { PropVariantClear(ref value); }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    private void OnDefaultDeviceChanged()
    {
        // Callbacks mustn't block or call back into Core Audio synchronously: re-attach on the thread pool.
        _ = Task.Run(() =>
        {
            AttachDefault();
            Changed?.Invoke(this, EventArgs.Empty);
        });
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Detach();
            try { _enumerator.UnregisterEndpointNotificationCallback(_deviceNotifications); } catch (COMException) { }
            Marshal.ReleaseComObject(_enumerator);
        }
    }

    // ---- Callbacks ------------------------------------------------------------------------------------------

    [ComVisible(true)]
    private sealed class VolumeCallback(CoreAudio owner) : IAudioEndpointVolumeCallback
    {
        public int OnNotify(nint notifyData)
        {
            owner.Changed?.Invoke(owner, EventArgs.Empty);
            return 0;
        }
    }

    [ComVisible(true)]
    private sealed class DeviceNotifications(CoreAudio owner) : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string deviceId, int newState) => 0;
        public int OnDeviceAdded(string deviceId) => 0;
        public int OnDeviceRemoved(string deviceId) => 0;

        public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId)
        {
            if (flow == EDataFlow.eRender && role == ERole.eMultimedia) owner.OnDefaultDeviceChanged();
            return 0;
        }

        public int OnPropertyValueChanged(string deviceId, PROPERTYKEY key) => 0;
    }

    // ---- COM definitions ------------------------------------------------------------------------------------

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject;

    public enum EDataFlow { eRender, eCapture, eAll }

    public enum ERole { eConsole, eMultimedia, eCommunications }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROPERTYKEY(Guid fmtid, int pid)
    {
        public Guid fmtid = fmtid;
        public int pid = pid;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public nint pointerValue;
        [FieldOffset(8)] public long padding1;
        [FieldOffset(16)] public long padding2;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, int stateMask, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore? properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        [PreserveSig] int GetVolumeStepInfo(out uint step, out uint stepCount);
        [PreserveSig] int VolumeStepUp(ref Guid eventContext);
        [PreserveSig] int VolumeStepDown(ref Guid eventContext);
        [PreserveSig] int QueryHardwareSupport(out uint hardwareSupportMask);
        [PreserveSig] int GetVolumeRange(out float minDb, out float maxDb, out float incrementDb);
    }

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(nint notifyData);
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int newState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDefaultDeviceChanged(EDataFlow flow, ERole role, [MarshalAs(UnmanagedType.LPWStr)] string? defaultDeviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, PROPERTYKEY key);
    }
}
