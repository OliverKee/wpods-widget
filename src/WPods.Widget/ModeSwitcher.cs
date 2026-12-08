using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WPods.Widget;

/// <summary>A WPods hotkey: virtual key plus RegisterHotKey modifier bits (Alt 1, Ctrl 2, Shift 4, Win 8).</summary>
public readonly record struct Shortcut(int Vk, int Mods);

/// <summary>
/// Switches the listening mode by pressing the global hotkey the user bound to it in WPods: its hotkeys are the only
/// way to control WPods from outside.
/// </summary>
public static class ModeSwitcher
{
    private const int ModAlt = 1;
    private const int ModCtrl = 2;
    private const int ModShift = 4;
    private const int ModWin = 8;

    public static string SettingsPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WPods", "settings.json");

    /// <summary>The shortcuts bound to the three switchable modes in the WPods settings file; empty when unreadable.</summary>
    public static IReadOnlyDictionary<ListeningMode, Shortcut> LoadShortcuts(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return ParseShortcuts(reader.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Dictionary<ListeningMode, Shortcut>();
        }
    }

    /// <summary>Reads hotkeys.bindings of a WPods settings.json; missing or malformed entries are left out.</summary>
    public static IReadOnlyDictionary<ListeningMode, Shortcut> ParseShortcuts(string json)
    {
        var shortcuts = new Dictionary<ListeningMode, Shortcut>();
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("hotkeys", out JsonElement hotkeys)
                || hotkeys.ValueKind != JsonValueKind.Object
                || !hotkeys.TryGetProperty("bindings", out JsonElement bindings)
                || bindings.ValueKind != JsonValueKind.Object)
            {
                return shortcuts;
            }
            Add(bindings, "noise.noiseCancellation", ListeningMode.NoiseCancellation, shortcuts);
            Add(bindings, "noise.adaptive", ListeningMode.Adaptive, shortcuts);
            Add(bindings, "noise.transparency", ListeningMode.Transparency, shortcuts);
        }
        catch (JsonException)
        {
            // Caught mid-write or not JSON: no shortcuts this time.
        }
        return shortcuts;
    }

    private static void Add(JsonElement bindings, string action, ListeningMode mode, Dictionary<ListeningMode, Shortcut> shortcuts)
    {
        if (bindings.TryGetProperty(action, out JsonElement value)
            && value.ValueKind == JsonValueKind.Object
            && value.TryGetProperty("vk", out JsonElement vkValue) && vkValue.ValueKind == JsonValueKind.Number && vkValue.TryGetInt32(out int vk)
            && value.TryGetProperty("mods", out JsonElement modsValue) && modsValue.ValueKind == JsonValueKind.Number && modsValue.TryGetInt32(out int mods)
            && vk is > 0 and < 0xFF && mods is >= 0 and <= 0xF)
        {
            shortcuts[mode] = new Shortcut(vk, mods);
        }
    }

    // Order the single button of the compact view steps through.
    private static readonly ListeningMode[] Cycle = [ListeningMode.NoiseCancellation, ListeningMode.Adaptive, ListeningMode.Transparency];

    /// <summary>
    /// The mode after <paramref name="current"/> in the cycle that has a shortcut; null when no other mode has one.
    /// Off and unknown lead to the first one that has.
    /// </summary>
    public static ListeningMode? NextMode(ListeningMode current, IEnumerable<ListeningMode> bound)
    {
        var available = new HashSet<ListeningMode>(bound);
        int start = Array.IndexOf(Cycle, current);
        for (int i = 1; i <= Cycle.Length; i++)
        {
            ListeningMode mode = Cycle[(start + i + Cycle.Length) % Cycle.Length];
            if (mode != current && available.Contains(mode))
            {
                return mode;
            }
        }
        return null;
    }

    /// <summary>The keys of a shortcut in press order: modifiers first, then the key.</summary>
    public static IReadOnlyList<ushort> KeysOf(Shortcut shortcut)
    {
        var keys = new List<ushort>(5);
        if ((shortcut.Mods & ModCtrl) != 0)
        {
            keys.Add(0x11);
        }
        if ((shortcut.Mods & ModAlt) != 0)
        {
            keys.Add(0x12);
        }
        if ((shortcut.Mods & ModShift) != 0)
        {
            keys.Add(0x10);
        }
        if ((shortcut.Mods & ModWin) != 0)
        {
            keys.Add(0x5B);
        }
        keys.Add((ushort)shortcut.Vk);
        return keys;
    }

    /// <summary>Presses and releases the shortcut as keyboard input; false when Windows rejected it.</summary>
    public static bool Press(Shortcut shortcut)
    {
        IReadOnlyList<ushort> keys = KeysOf(shortcut);
        var inputs = new Input[keys.Count * 2];
        for (int i = 0; i < keys.Count; i++)
        {
            inputs[i] = Key(keys[i], up: false);
            inputs[inputs.Length - 1 - i] = Key(keys[i], up: true);
        }
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }

    private static Input Key(ushort vk, bool up) => new()
    {
        Type = 1,
        Data = new InputUnion { Keyboard = new KeyboardInput { Vk = vk, Flags = up ? 2u : 0u } },
    };

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    // The mouse member is unused but gives the union its native size.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInput Mouse;
        [FieldOffset(0)]
        public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint Data;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }
}
