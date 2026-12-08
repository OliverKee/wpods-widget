using System.Runtime.InteropServices;

namespace WPods.Widget;

public readonly record struct VolumeLevel(int Percent, bool Muted);

/// <summary>An active Windows playback device: its endpoint id and the name shown in the sound settings.</summary>
public readonly record struct AudioEndpoint(string Id, string Name);

/// <summary>Reads the Windows volume of the AirPods' playback device (Core Audio, no WPods involved).</summary>
public sealed class VolumeReader
{
    private IAudioEndpointVolume? _volume;

    /// <summary>
    /// The playback device that belongs to the AirPods: one whose name contains <paramref name="podsName"/> (or
    /// "AirPods" while the name is unknown), the default device first when it is one of them. Null when there is none.
    /// </summary>
    public static string? PickEndpoint(IReadOnlyList<AudioEndpoint> endpoints, string? defaultId, string? podsName)
    {
        string wanted = string.IsNullOrWhiteSpace(podsName) ? "AirPods" : podsName;
        string? first = null;
        foreach (AudioEndpoint endpoint in endpoints)
        {
            if (!endpoint.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (endpoint.Id == defaultId)
            {
                return endpoint.Id;
            }
            first ??= endpoint.Id;
        }
        return first;
    }

    /// <summary>
    /// Current volume of the AirPods' playback device, or null when they are not a playback device right now.
    /// <paramref name="reselect"/> looks the device up again; otherwise the one found last time is read.
    /// </summary>
    public VolumeLevel? Read(string? podsName, bool reselect)
    {
        try
        {
            if (reselect || _volume is null)
            {
                _volume = Find(podsName);
            }
            if (_volume is null
                || _volume.GetMasterVolumeLevelScalar(out float level) != 0
                || _volume.GetMute(out bool muted) != 0)
            {
                _volume = null;
                return null;
            }
            return new VolumeLevel((int)Math.Round(Math.Clamp(level, 0f, 1f) * 100), muted);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            // The device went away between two reads, or audio is unavailable in this session.
            _volume = null;
            return null;
        }
    }

    /// <summary>The level a click or drag at <paramref name="x"/> on a slider of the given width means.</summary>
    public static int PercentAt(double x, double width) =>
        width <= 0 ? 0 : (int)Math.Round(Math.Clamp(x / width, 0, 1) * 100);

    /// <summary>
    /// Sets the level of the device read last, turning mute off as the Windows slider does; false when there is no
    /// device or it refused.
    /// </summary>
    public bool SetLevel(int percent)
    {
        try
        {
            Guid context = Guid.Empty;
            return _volume is not null
                && _volume.SetMasterVolumeLevelScalar(Math.Clamp(percent, 0, 100) / 100f, ref context) == 0
                && _volume.SetMute(false, ref context) >= 0;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            _volume = null;
            return false;
        }
    }

    /// <summary>Mutes or unmutes the device read last; false when there is no device or it refused.</summary>
    public bool SetMuted(bool muted)
    {
        try
        {
            Guid context = Guid.Empty;
            // S_FALSE (1) means it already was in that state.
            return _volume is not null && _volume.SetMute(muted, ref context) >= 0;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            _volume = null;
            return false;
        }
    }

    private static IAudioEndpointVolume? Find(string? podsName)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        if (enumerator.EnumAudioEndpoints(DataFlowRender, DeviceStateActive, out IMMDeviceCollection collection) != 0
            || collection.GetCount(out int count) != 0)
        {
            return null;
        }
        var devices = new Dictionary<string, IMMDevice>();
        var endpoints = new List<AudioEndpoint>();
        for (int i = 0; i < count; i++)
        {
            if (collection.Item(i, out IMMDevice device) == 0 && device.GetId(out string id) == 0 && NameOf(device) is { } name)
            {
                devices[id] = device;
                endpoints.Add(new AudioEndpoint(id, name));
            }
        }
        string? defaultId = enumerator.GetDefaultAudioEndpoint(DataFlowRender, RoleMultimedia, out IMMDevice defaultDevice) == 0
            && defaultDevice.GetId(out string found) == 0 ? found : null;
        if (PickEndpoint(endpoints, defaultId, podsName) is not { } picked)
        {
            return null;
        }
        Guid iid = typeof(IAudioEndpointVolume).GUID;
        return devices[picked].Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object volume) == 0 ? (IAudioEndpointVolume)volume : null;
    }

    private static string? NameOf(IMMDevice device)
    {
        if (device.OpenPropertyStore(StgmRead, out IPropertyStore store) != 0)
        {
            return null;
        }
        PropertyKey key = FriendlyName;
        if (store.GetValue(ref key, out PropVariant value) != 0)
        {
            return null;
        }
        try
        {
            return value.Type == VtLpwstr ? Marshal.PtrToStringUni(value.Pointer) : null;
        }
        finally
        {
            PropVariantClear(ref value);
        }
    }

    // ---- Core Audio interop: only the members used here, in vtable order ----

    private const int DataFlowRender = 0;
    private const int RoleMultimedia = 1;
    private const int DeviceStateActive = 1;
    private const int ClsCtxAll = 23;
    private const int StgmRead = 0;
    private const ushort VtLpwstr = 31;
    private static readonly PropertyKey FriendlyName = new() { FormatId = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), PropertyId = 14 };

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out int count);

        [PreserveSig]
        int Item(int index, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int context, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);

        [PreserveSig]
        int OpenPropertyStore(int access, out IPropertyStore store);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out int count);

        [PreserveSig]
        int GetAt(int index, out PropertyKey key);

        [PreserveSig]
        int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig]
        int RegisterControlChangeNotify(IntPtr notify);

        [PreserveSig]
        int UnregisterControlChangeNotify(IntPtr notify);

        [PreserveSig]
        int GetChannelCount(out int count);

        [PreserveSig]
        int SetMasterVolumeLevel(float level, ref Guid context);

        [PreserveSig]
        int SetMasterVolumeLevelScalar(float level, ref Guid context);

        [PreserveSig]
        int GetMasterVolumeLevel(out float level);

        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float level);

        [PreserveSig]
        int SetChannelVolumeLevel(int channel, float level, ref Guid context);

        [PreserveSig]
        int SetChannelVolumeLevelScalar(int channel, float level, ref Guid context);

        [PreserveSig]
        int GetChannelVolumeLevel(int channel, out float level);

        [PreserveSig]
        int GetChannelVolumeLevelScalar(int channel, out float level);

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public int PropertyId;
    }

    // PROPVARIANT: type at 0, value at 8; padded to its native size.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)]
        public ushort Type;
        [FieldOffset(8)]
        public IntPtr Pointer;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);
}
