using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace WPods.Widget;

public partial class MainWindow : Window
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "WPodsWidget";
    // Ring centre line is 58 px across and 6 px thick; dash lengths are in units of the thickness.
    private const double RingUnits = Math.PI * 58 / 6;
    // Compact gauges are three quarters of a circle long. Battery: centre line 62 px across, 4 px thick. Volume,
    // around it: 73 px across, 3 px thick.
    private const double CompactUnits = Math.PI * 62 / 4 * 0.75;
    private const double CompactVolumeUnits = Math.PI * 73 / 3 * 0.75;
    private const double FullWidth = 300;
    private const double CompactWidth = 80;
    private static readonly TimeSpan HeartFreshFor = TimeSpan.FromSeconds(6);
    // The AirPods confirm a new mode in about a second, and the log shows it up to a second after that.
    private static readonly TimeSpan SwitchConfirmTimeout = TimeSpan.FromSeconds(4);
    private static readonly string SettingsPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WPodsWidget", "settings.json");

    private static readonly Brush Green = Frozen("#4ADE80");
    private static readonly Brush Red = Frozen("#F87171");
    private static readonly Brush Dim = Frozen("#64748B");
    private static readonly Brush Muted = Frozen("#94A3B8");
    private static readonly Brush Text = Frozen("#F8FAFC");
    private static readonly Brush PillOn = Frozen("#2563EB");
    private static readonly Brush PillOff = Frozen("#1F2937");

    private readonly PodsState _state = new();
    private readonly LogTailer _tailer;
    private readonly VolumeReader _volumeReader = new();
    private VolumeLevel? _volume;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int _tick;
    private bool _wpodsRunning;
    private IReadOnlyDictionary<ListeningMode, Shortcut> _shortcuts = new Dictionary<ListeningMode, Shortcut>();
    // Mode a click asked for and the log has not confirmed yet; it counts as the current one until the deadline.
    private ListeningMode _requestedMode;
    private DateTime _requestedUntil;
    private bool _compact;
    // Off: toggling the view moves the window into the nearest screen corner. On: it stays where it is.
    private bool _freePlacement;
    // No usable saved position: the window goes to the corner of the primary screen once it is shown.
    private bool _snapOnLoad;
    // True while SetCompact resizes the window, so the resize is not also treated as the card growing. Starts true
    // for the same reason: the first render sizes the card.
    private bool _switchingView = true;
    // Height the window had when its position was saved; 0 when unknown.
    private double _savedHeight;

    public MainWindow()
    {
        InitializeComponent();
        _tailer = new LogTailer(LogTailer.DefaultPath, _state);
        CompactTrack.StrokeDashArray = [CompactUnits, 100];
        CompactVolumeTrack.StrokeDashArray = [CompactVolumeUnits, 100];
        RestorePosition();
        AutostartItem.IsChecked = IsAutostartOn();
        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            Refresh();
            UpdateLayout();
            if (_snapOnLoad)
            {
                SnapToCorner(ScreenCorner.BottomRight);
            }
            else if (_savedHeight > 0 && InLowerHalf())
            {
                // The heart-rate row may differ from when the position was saved: keep the bottom edge where it was.
                Top += _savedHeight - ActualHeight;
            }
            _switchingView = false;
            _timer.Start();
        };
        SizeChanged += OnSizeChanged;
        Closing += (_, _) => SavePosition();
    }

    private void Refresh()
    {
        // The process check is the only way to notice WPods being closed: it logs nothing on exit.
        if (_tick++ % 6 == 0)
        {
            _wpodsRunning = Process.GetProcessesByName("WPods").Length > 0;
            _shortcuts = ModeSwitcher.LoadShortcuts(ModeSwitcher.SettingsPath);
        }
        _tailer.Poll();
        // The device is looked up again every few seconds; in between only its level is read.
        _volume = _wpodsRunning && _state.Connected ? _volumeReader.Read(_state.Name, reselect: _tick % 6 == 1) : null;
        Render();
    }

    private void Render()
    {
        bool live = _wpodsRunning && _state.Connected;

        NameText.Text = _state.Name ?? "AirPods";
        StatusText.Text = live ? "● Connected" : "● Not connected";
        StatusText.Foreground = live ? Green : Muted;
        LiveText.Text = live ? "LIVE" : "OFFLINE";
        SourceText.Text = _tailer.FileFound ? "Source: WPods" : "WPods log not found";

        SetRing(LeftRing, LeftText, _state.Left, live);
        SetRing(RightRing, RightText, _state.Right, live);
        SetRing(CaseRing, CaseText, _state.Case, live);

        bool heartOn = live && _state.HeartBpm is not null && DateTime.Now - _state.HeartAt < HeartFreshFor;
        HeartPanel.Visibility = heartOn ? Visibility.Visible : Visibility.Collapsed;
        if (heartOn)
        {
            HeartText.Text = _state.HeartBpm.ToString();
            DrawHeartLine();
        }

        VolumePanel.Visibility = _volume is null ? Visibility.Collapsed : Visibility.Visible;
        if (_volume is { } volume)
        {
            VolumeText.Text = volume.Muted ? "Muted" : volume.Percent + " %";
            VolumeText.Foreground = volume.Muted ? Muted : Text;
            VolumeFill.Background = volume.Muted ? Dim : Text;
            VolumeFillColumn.Width = new GridLength(volume.Percent, GridUnitType.Star);
            VolumeRestColumn.Width = new GridLength(100 - volume.Percent, GridUnitType.Star);
        }

        ListeningMode mode = live ? _state.Mode : ListeningMode.Unknown;
        SetPill(AncPill, ListeningMode.NoiseCancellation, mode, live);
        SetPill(AdaptivePill, ListeningMode.Adaptive, mode, live);
        SetPill(TransparencyPill, ListeningMode.Transparency, mode, live);
        ModeOffText.Visibility = mode == ListeningMode.Off ? Visibility.Visible : Visibility.Collapsed;

        RenderCompact(live, heartOn, mode);
    }

    private void RenderCompact(bool live, bool heartOn, ListeningMode mode)
    {
        int? average = live ? _state.BudsAverage : null;
        CompactRing.Visibility = average > 0 ? Visibility.Visible : Visibility.Hidden;
        CompactRing.StrokeDashArray = [(average ?? 0) / 100.0 * CompactUnits, 100];
        CompactRing.Stroke = _state.BudsLowest <= 20 ? Red : Green;
        CompactBattery.Text = average is null ? "–" : (_state.Left.Charging || _state.Right.Charging ? "⚡" : "") + average + "%";
        CompactBattery.Foreground = average is null ? Muted : Text;
        CompactBattery.FontSize = heartOn ? 15 : 18;

        CompactVolumeTrack.Visibility = _volume is null ? Visibility.Hidden : Visibility.Visible;
        CompactVolumeRing.Visibility = _volume is { Percent: > 0 } ? Visibility.Visible : Visibility.Hidden;
        if (_volume is { } volume)
        {
            CompactVolumeRing.StrokeDashArray = [volume.Percent / 100.0 * CompactVolumeUnits, 100];
            CompactVolumeRing.Stroke = volume.Muted ? Dim : Text;
        }

        CompactHeart.Visibility = heartOn ? Visibility.Visible : Visibility.Collapsed;
        CompactHeartText.Text = _state.HeartBpm?.ToString() ?? "–";

        CompactModeText.Text = mode switch
        {
            ListeningMode.NoiseCancellation => "ANC",
            ListeningMode.Adaptive => "ADP",
            ListeningMode.Transparency => "TRN",
            ListeningMode.Off => "OFF",
            _ => "–",
        };
        bool on = mode is ListeningMode.NoiseCancellation or ListeningMode.Adaptive or ListeningMode.Transparency;
        bool canSwitch = live && ModeSwitcher.NextMode(mode, _shortcuts.Keys) is not null;
        CompactModePill.Background = on ? PillOn : PillOff;
        CompactModePill.Cursor = canSwitch ? Cursors.Hand : null;
        CompactModePill.ToolTip = canSwitch ? "Switch mode" : live ? "Set shortcuts in WPods (Keyboard shortcuts)" : null;
    }

    private void SetPill(Border pill, ListeningMode mode, ListeningMode current, bool live)
    {
        bool bound = _shortcuts.ContainsKey(mode);
        pill.Tag = mode;
        pill.Background = mode == current ? PillOn : PillOff;
        pill.Cursor = live && bound && mode != current ? Cursors.Hand : null;
        pill.ToolTip = bound ? null : "Set a shortcut in WPods (Keyboard shortcuts)";
    }

    // ---- Volume: all handled on mouse down so the click does not start a window drag ----

    private const int VolumeWheelStep = 2;
    private int _wheelDelta;

    private void OnVolumeSliderDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        VolumeSlider.CaptureMouse();
        SetVolume(VolumeReader.PercentAt(e.GetPosition(VolumeSlider).X, VolumeSlider.ActualWidth));
    }

    private void OnVolumeSliderMove(object sender, MouseEventArgs e)
    {
        if (VolumeSlider.IsMouseCaptured)
        {
            SetVolume(VolumeReader.PercentAt(e.GetPosition(VolumeSlider).X, VolumeSlider.ActualWidth));
        }
    }

    private void OnVolumeSliderUp(object sender, MouseButtonEventArgs e) => VolumeSlider.ReleaseMouseCapture();

    private void OnVolumeWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        // One step per wheel notch (120): touchpads and smooth wheels send many smaller deltas.
        _wheelDelta += e.Delta;
        int notches = _wheelDelta / 120;
        _wheelDelta -= notches * 120;
        if (notches != 0 && _volume is { } volume)
        {
            SetVolume(volume.Percent + (notches * VolumeWheelStep));
        }
    }

    private void OnVolumeMuteClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_volume is { } volume && _volumeReader.SetMuted(!volume.Muted))
        {
            _volume = volume with { Muted = !volume.Muted };
            Render();
        }
    }

    private void SetVolume(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (_volume is not null && _volumeReader.SetLevel(percent))
        {
            // Shown at once; the next poll confirms it from Windows.
            _volume = new VolumeLevel(percent, Muted: false);
            Render();
        }
    }

    // Both handled on mouse down so the click does not start a window drag.
    private void OnModeClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is Border { Tag: ListeningMode mode })
        {
            SwitchTo(_ => mode);
        }
    }

    private void OnCompactModeClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SwitchTo(current => ModeSwitcher.NextMode(current, _shortcuts.Keys));
    }

    /// <summary>Presses the hotkey of the mode <paramref name="pick"/> chooses from the current one.</summary>
    private void SwitchTo(Func<ListeningMode, ListeningMode?> pick)
    {
        if (!_wpodsRunning || !_state.Connected)
        {
            return;
        }
        if (_requestedMode == _state.Mode || DateTime.UtcNow >= _requestedUntil)
        {
            _requestedMode = ListeningMode.Unknown;
        }
        ListeningMode current = _requestedMode != ListeningMode.Unknown ? _requestedMode : _state.Mode;
        _shortcuts = ModeSwitcher.LoadShortcuts(ModeSwitcher.SettingsPath);
        // Pressing the hotkey of the mode that is already on would make WPods switch away from it.
        if (pick(current) is { } mode && mode != current
            && _shortcuts.TryGetValue(mode, out Shortcut shortcut)
            && ModeSwitcher.Press(shortcut))
        {
            _requestedMode = mode;
            _requestedUntil = DateTime.UtcNow + SwitchConfirmTimeout;
        }
    }

    private static void SetRing(Ellipse ring, TextBlock text, BatteryLevel battery, bool live)
    {
        if (!live || battery.Percent is not int percent)
        {
            ring.Visibility = Visibility.Hidden;
            text.Text = "–";
            text.Foreground = Muted;
            return;
        }
        ring.Visibility = percent > 0 ? Visibility.Visible : Visibility.Hidden;
        ring.StrokeDashArray = [percent / 100.0 * RingUnits, 100];
        ring.Stroke = battery.Stale ? Dim : percent <= 20 ? Red : Green;
        text.Text = (battery.Charging ? "⚡" : "") + percent + "%";
        text.Foreground = battery.Stale ? Muted : Text;
    }

    private void DrawHeartLine()
    {
        IReadOnlyList<int> history = _state.HeartHistory;
        var points = new PointCollection(history.Count);
        if (history.Count >= 2)
        {
            double width = HeartCanvas.Width;
            double height = HeartCanvas.Height;
            int min = history.Min() - 3;
            int max = history.Max() + 3;
            for (int i = 0; i < history.Count; i++)
            {
                double x = width * i / (history.Count - 1);
                double y = height - (height * (history[i] - min) / (max - min));
                points.Add(new Point(x, y));
            }
        }
        HeartLine.Points = points;
    }

    // ---- Window: drag, menu, position, autostart ----

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (_compact && e.ClickCount == 2)
        {
            SetCompact(false);
            SavePosition();
        }
        else if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
            SavePosition();
        }
    }

    private void OnMenuButton(object sender, RoutedEventArgs e)
    {
        Menu.PlacementTarget = (Button)sender;
        Menu.IsOpen = true;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnMinimizeButton(object sender, RoutedEventArgs e)
    {
        SetCompact(true);
        SavePosition();
    }

    private void OnFreeToggle(object sender, RoutedEventArgs e)
    {
        _freePlacement = FreeItem.IsChecked;
        SavePosition();
    }

    private void OnCompactToggle(object sender, RoutedEventArgs e)
    {
        SetCompact(CompactItem.IsChecked);
        SavePosition();
    }

    /// <summary>
    /// Switches between the full card and the compact gauge. The window then goes into the corner of its screen that
    /// it is nearest to or, with free placement, keeps its own corner on that side where it was.
    /// </summary>
    private void SetCompact(bool compact)
    {
        // Taken before the resize: the window keeps its top-left corner while it changes size.
        ScreenCorner corner = TryGetScreenRects(out _, out PixelRect before, out PixelRect screen)
            ? CornerPlacement.Nearest(before, screen)
            : ScreenCorner.BottomRight;
        bool wasSwitching = _switchingView;
        _switchingView = true;
        _compact = compact;
        CompactItem.IsChecked = compact;
        FullView.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactView.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        Width = compact ? CompactWidth : FullWidth;
        // Before the window is shown there is nothing to place, and the saved position is applied right after.
        if (IsLoaded)
        {
            UpdateLayout();
            if (_freePlacement)
            {
                KeepCorner(corner, before);
            }
            else
            {
                SnapToCorner(corner);
            }
        }
        _switchingView = wasSwitching;
    }

    /// <summary>Moves the resized window so that its given corner is back where it was before the resize.</summary>
    private void KeepCorner(ScreenCorner corner, PixelRect before)
    {
        if (!TryGetScreenRects(out IntPtr handle, out PixelRect window, out _))
        {
            return;
        }
        (int x, int y) = CornerPlacement.Anchored(corner, before, window.Width, window.Height);
        SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    /// <summary>Moves the window into the given corner of the work area of its screen.</summary>
    private void SnapToCorner(ScreenCorner corner)
    {
        if (!TryGetScreenRects(out IntPtr handle, out PixelRect window, out PixelRect work))
        {
            return;
        }
        // Win32 pixels throughout: WPF's own units differ between screens with different scaling.
        double scale = window.Width / Width;
        (int x, int y) = CornerPlacement.Position(
            corner, window.Width, window.Height, work, (int)Math.Round(CornerMargin * scale), (int)Math.Round(TopCornerMargin * scale));
        SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    // The card changes height when the heart-rate row comes and goes. Near a bottom corner it grows upwards, so a
    // card sitting in that corner stays on screen.
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // The window has already grown downwards, so its top is still where it was.
        if (IsLoaded && !_switchingView && e.HeightChanged && InLowerHalf())
        {
            Top += e.PreviousSize.Height - e.NewSize.Height;
        }
    }

    private bool InLowerHalf() =>
        TryGetScreenRects(out _, out PixelRect window, out PixelRect work) && CornerPlacement.IsBottom(CornerPlacement.Nearest(window, work));

    private bool TryGetScreenRects(out IntPtr handle, out PixelRect window, out PixelRect work)
    {
        window = default;
        work = default;
        handle = new WindowInteropHelper(this).Handle;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out NativeRect rect)
            || !GetMonitorInfo(MonitorFromWindow(handle, MonitorDefaultToNearest), ref info))
        {
            return false;
        }
        window = new PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
        work = new PixelRect(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
        return true;
    }

    private const double CornerMargin = 16;
    // Title bars of maximized apps are up to 48 px tall (Teams, Office); the widget sits just below them.
    private const double TopCornerMargin = 56;
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    private void OnAutostartToggle(object sender, RoutedEventArgs e)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key is null)
        {
            return;
        }
        if (AutostartItem.IsChecked && Environment.ProcessPath is { } exe)
        {
            key.SetValue(RunValue, $"\"{exe}\"");
        }
        else
        {
            key.DeleteValue(RunValue, throwOnMissingValue: false);
        }
        AutostartItem.IsChecked = IsAutostartOn();
    }

    private static bool IsAutostartOn()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is not null;
    }

    private sealed record WindowPosition(double Left, double Top, bool Compact = false, double Height = 0, bool Free = false);

    private void RestorePosition()
    {
        // Rough spot near the bottom-right corner; the exact corner is set once the window has a height.
        Rect work = SystemParameters.WorkArea;
        Left = work.Right - Width - CornerMargin;
        Top = work.Bottom - 380;
        WindowPosition? restored = null;
        try
        {
            // The preference applies even when the saved position is no longer on any screen.
            WindowPosition? saved = File.Exists(SettingsPath) ? JsonSerializer.Deserialize<WindowPosition>(File.ReadAllText(SettingsPath)) : null;
            _freePlacement = saved?.Free ?? false;
            FreeItem.IsChecked = _freePlacement;
            if (saved is not null
                && saved.Left >= SystemParameters.VirtualScreenLeft
                && saved.Top >= SystemParameters.VirtualScreenTop
                && saved.Left + (saved.Compact ? CompactWidth : FullWidth) <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth
                && saved.Top + 60 <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight)
            {
                restored = saved;
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Unreadable settings: keep the default corner.
        }
        if (restored is null)
        {
            _snapOnLoad = true;
            return;
        }
        // Left was saved for the width of the view that was showing.
        if (restored.Compact)
        {
            SetCompact(true);
        }
        Left = restored.Left;
        Top = restored.Top;
        _savedHeight = restored.Height;
    }

    private void SavePosition()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new WindowPosition(Left, Top, _compact, ActualHeight, _freePlacement)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Position is a convenience; losing it is harmless.
        }
    }

    private static Brush Frozen(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
