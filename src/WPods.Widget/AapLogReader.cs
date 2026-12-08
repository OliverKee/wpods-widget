using System.Globalization;
using System.IO;
using System.Text;

namespace WPods.Widget;

public enum ListeningMode
{
    Unknown = 0,
    Off = 1,
    NoiseCancellation = 2,
    Transparency = 3,
    Adaptive = 4,
}

/// <summary>Stale = the component stopped reporting (e.g. closed case); Percent is then the last known level.</summary>
public readonly record struct BatteryLevel(int? Percent, bool Charging, bool Stale);

/// <summary>AirPods state rebuilt from the lines of the WPods diagnostic log.</summary>
public sealed class PodsState
{
    private const int HeartHistoryLength = 60;
    private const byte RightComponent = 0x02;
    private const byte LeftComponent = 0x04;
    private const byte CaseComponent = 0x08;

    private readonly List<int> _heartHistory = [];

    public bool Connected { get; private set; }
    public string? Name { get; private set; }
    public BatteryLevel Left { get; private set; }
    public BatteryLevel Right { get; private set; }
    public BatteryLevel Case { get; private set; }
    /// <summary>Average of the buds that report a level, rounded; null when neither does.</summary>
    public int? BudsAverage => (Left.Percent, Right.Percent) switch
    {
        (int left, int right) => (int)Math.Round((left + right) / 2.0, MidpointRounding.AwayFromZero),
        (int left, null) => left,
        (null, int right) => right,
        _ => null,
    };
    /// <summary>The emptier bud, so an average cannot hide one that is about to run out.</summary>
    public int? BudsLowest => (Left.Percent, Right.Percent) switch
    {
        (int left, int right) => Math.Min(left, right),
        _ => Left.Percent ?? Right.Percent,
    };
    public ListeningMode Mode { get; private set; }
    public int? HeartBpm { get; private set; }
    /// <summary>Local time of the last heart-rate reading, as stamped in the log.</summary>
    public DateTime HeartAt { get; private set; }
    public IReadOnlyList<int> HeartHistory => _heartHistory;

    public void Reset()
    {
        Connected = false;
        Name = null;
        Left = Right = Case = default;
        Mode = ListeningMode.Unknown;
        ClearHeart();
    }

    /// <summary>Applies one log line; returns true when the state changed.</summary>
    public bool Apply(string line)
    {
        // "2026-12-08 10:46:26.577 [19] RX aap: 0400..."
        if (line.Length < 30 || line[24] != '[')
        {
            return false;
        }
        int bracket = line.IndexOf("] ", 24, StringComparison.Ordinal);
        if (bracket < 0)
        {
            return false;
        }
        ReadOnlySpan<char> body = line.AsSpan(bracket + 2);

        if (body.StartsWith("RX aap: "))
        {
            byte[] packet;
            try
            {
                packet = Convert.FromHexString(body[8..].Trim());
            }
            catch (FormatException)
            {
                return false;
            }
            return ApplyPacket(packet, ParseTime(line));
        }
        if (body.StartsWith("INFO app: start "))
        {
            Reset();
            return true;
        }
        if (body.StartsWith("INFO ui: session ") && !body.StartsWith("INFO ui: session status "))
        {
            int arrow = body.IndexOf(" -> ");
            if (arrow < 0)
            {
                return false;
            }
            Reset();
            Connected = !body[(arrow + 4)..].Trim().SequenceEqual("none");
            return true;
        }
        if (body.StartsWith("INFO aap: heart rate ") && body.EndsWith("-> Off"))
        {
            ClearHeart();
            return true;
        }
        return false;
    }

    private bool ApplyPacket(ReadOnlySpan<byte> p, DateTime time)
    {
        if (p.Length < 7 || p[0] != 0x04 || p[1] != 0x00 || p[2] != 0x04 || p[3] != 0x00 || p[5] != 0x00)
        {
            return false;
        }
        // Any device packet means a session is up, even if its start was cut from the log.
        Connected = true;
        switch (p[4])
        {
            case 0x04:
                return ApplyBattery(p);
            case 0x09:
                if (p.Length < 8 || p[6] != 0x0D || p[7] is < 1 or > 4)
                {
                    return false;
                }
                Mode = (ListeningMode)p[7];
                return true;
            case 0x17:
                if (!TryParseHeartRate(p, out int bpm))
                {
                    return false;
                }
                HeartBpm = bpm;
                HeartAt = time;
                _heartHistory.Add(bpm);
                if (_heartHistory.Count > HeartHistoryLength)
                {
                    _heartHistory.RemoveAt(0);
                }
                return true;
            case 0x1D:
                return ApplyName(p);
            default:
                return false;
        }
    }

    // 04 00 04 00 04 00, count, then count x (component, 01, level, status, 01).
    private bool ApplyBattery(ReadOnlySpan<byte> p)
    {
        int count = p[6];
        for (int i = 0; i < count; i++)
        {
            int offset = 7 + (i * 5);
            if (offset + 4 >= p.Length)
            {
                break;
            }
            byte level = p[offset + 2];
            byte status = p[offset + 3];
            switch (p[offset])
            {
                case LeftComponent:
                    Left = Next(Left, level, status);
                    break;
                case RightComponent:
                    Right = Next(Right, level, status);
                    break;
                case CaseComponent:
                    Case = Next(Case, level, status);
                    break;
            }
        }
        return true;
    }

    // Level FF = absent; status 04 = not reporting (level meaningless); 01/05 = charging.
    private static BatteryLevel Next(BatteryLevel previous, byte level, byte status)
    {
        if (level == 0xFF)
        {
            return default;
        }
        if (status == 0x04)
        {
            return previous with { Charging = false, Stale = true };
        }
        return new BatteryLevel(Math.Min((int)level, 100), status is 0x01 or 0x05, Stale: false);
    }

    // 0x1D device info: 11 bytes of header, then null-terminated strings starting with the name.
    private bool ApplyName(ReadOnlySpan<byte> p)
    {
        if (p.Length < 13)
        {
            return false;
        }
        ReadOnlySpan<byte> rest = p[11..];
        int end = rest.IndexOf((byte)0);
        if (end <= 0)
        {
            return false;
        }
        Name = Encoding.UTF8.GetString(rest[..end]);
        return true;
    }

    private void ClearHeart()
    {
        HeartBpm = null;
        HeartAt = default;
        _heartHistory.Clear();
    }

    private static DateTime ParseTime(string line) =>
        DateTime.TryParseExact(line.AsSpan(0, 23), "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime time)
            ? time
            : default;

    // ---- Heart rate: 0x17 frame with a protobuf payload ----
    // The decoding rules below are derived from the heart-rate parser in WPods
    // (https://github.com/FPNDev/wpods), which is licensed under GPL-3.0.

    private const int MaxDepth = 4;

    private static bool TryParseHeartRate(ReadOnlySpan<byte> p, out int bpm)
    {
        bpm = 0;
        if (p.Length < 12 || p[8] != 0x10 || p[9] != 0x00)
        {
            return false;
        }
        int length = p[10] | (p[11] << 8);
        if (length > p.Length - 12)
        {
            return false;
        }
        ReadOnlySpan<byte> message = p.Slice(12, length);
        ulong logType = 0;
        int pos = 0;
        while (ReadField(message, ref pos, out int number, out int wire, out ulong scalar, out _))
        {
            if (number == 2 && wire == 0)
            {
                logType = scalar;
                break;
            }
        }
        return logType is 1 or 3 && FindReading(message, 0, out bpm);
    }

    private static bool FindReading(ReadOnlySpan<byte> data, int depth, out int bpm)
    {
        if (data.Length == 18 && IsReading(data, out bpm))
        {
            return true;
        }
        bpm = 0;
        if (depth >= MaxDepth)
        {
            return false;
        }
        int pos = 0;
        while (ReadField(data, ref pos, out _, out int wire, out _, out ReadOnlySpan<byte> bytes))
        {
            if (wire == 2 && FindReading(bytes, depth + 1, out bpm))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsReading(ReadOnlySpan<byte> data, out int bpm)
    {
        bpm = data[1];
        byte confidence = data[2];
        if (bpm is < 30 or > 220 || confidence < 0x80)
        {
            return false;
        }
        byte a = data[15];
        byte b = data[16];
        byte c = data[17];
        return (a == 0x10 && b == 0x00 && c is 0x00 or 0x80)
            || (a == 0x20 && b == 0x00 && c == 0x00)
            || (a == 0x20 && b == 0x80 && c == 0x00)
            || (a == 0x20 && b == 0x02 && c == 0x80)
            || (a == 0x20 && b == 0x82 && c == 0x80);
    }

    private static bool ReadField(ReadOnlySpan<byte> data, ref int pos, out int number, out int wire, out ulong scalar, out ReadOnlySpan<byte> bytes)
    {
        number = 0;
        wire = 0;
        scalar = 0;
        bytes = default;
        if (pos >= data.Length || !ReadVarint(data, ref pos, out ulong key))
        {
            return false;
        }
        number = (int)Math.Min(key >> 3, int.MaxValue);
        wire = (int)(key & 7);
        if (number == 0)
        {
            return false;
        }
        switch (wire)
        {
            case 0:
                return ReadVarint(data, ref pos, out scalar);
            case 2:
                if (!ReadVarint(data, ref pos, out ulong length) || length > (ulong)(data.Length - pos))
                {
                    return false;
                }
                bytes = data.Slice(pos, (int)length);
                pos += (int)length;
                return true;
            case 1 or 5:
                int size = wire == 1 ? 8 : 4;
                if (data.Length - pos < size)
                {
                    return false;
                }
                bytes = data.Slice(pos, size);
                pos += size;
                return true;
            default:
                return false;
        }
    }

    private static bool ReadVarint(ReadOnlySpan<byte> data, ref int pos, out ulong value)
    {
        value = 0;
        for (int shift = 0; pos < data.Length && shift < 64; shift += 7)
        {
            byte current = data[pos++];
            value |= (ulong)(current & 0x7F) << shift;
            if ((current & 0x80) == 0)
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>Follows the WPods log file and feeds complete lines into a <see cref="PodsState"/>.</summary>
public sealed class LogTailer(string path, PodsState state)
{
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _pending = new();
    private long _position;

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WPods", "logs", "wpods.log");

    public bool FileFound { get; private set; }

    /// <summary>Reads whatever was appended since the last call; returns true when the state changed.</summary>
    public bool Poll()
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            FileFound = true;
            bool changed = false;
            if (stream.Length < _position)
            {
                // WPods cut the oldest part of the log (or started a new one): read it again from the top.
                _position = 0;
                _pending.Clear();
                _decoder.Reset();
                state.Reset();
                changed = true;
            }
            stream.Seek(_position, SeekOrigin.Begin);
            byte[] buffer = new byte[64 * 1024];
            char[] chars = new char[Encoding.UTF8.GetMaxCharCount(buffer.Length)];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                _position += read;
                _pending.Append(chars, 0, _decoder.GetChars(buffer, 0, read, chars, 0));
                changed |= DrainLines();
            }
            return changed;
        }
        catch (IOException)
        {
            FileFound = File.Exists(path);
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool DrainLines()
    {
        string text = _pending.ToString();
        int lastBreak = text.LastIndexOf('\n');
        if (lastBreak < 0)
        {
            return false;
        }
        _pending.Clear();
        _pending.Append(text, lastBreak + 1, text.Length - lastBreak - 1);
        bool changed = false;
        foreach (string line in text[..lastBreak].Split('\n'))
        {
            changed |= state.Apply(line.TrimEnd('\r'));
        }
        return changed;
    }
}
