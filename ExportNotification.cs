using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;
using SPath = System.Windows.Shapes.Path;

namespace VideoEditor;

/// When Cutline may pop up a notification outside its window: the setting is on, Windows is not in
/// Do Not Disturb / Focus Assist, and no fullscreen app, game or presentation is running.
public static class NotifyGate
{
#if MAC
    /// macOS doesn't tell apps whether a Focus is on; the card is silent and never takes the keyboard
    public static bool QuietReason(out string why) { why = null; return false; }
    public static bool CanPopUp() => AppSettings.Cur.Notifications;
}
#else
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("ntdll.dll")] static extern int NtQueryWnfStateData(ref ulong stateName, IntPtr typeId, IntPtr explicitScope, out uint changeStamp, out int buffer, ref uint bufferSize);

    const int QUNS_ACCEPTS_NOTIFICATIONS = 5, QUNS_APP = 7;
    // WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED: 0 = off, 1 = priority only, 2 = alarms only (Focus Assist / Do Not Disturb)
    const ulong WnfQuietHours = 0x0D83063EA3BF1C75;

    /// Test hook: CUTLINE_NOTIFY_FORCE=1 ignores quiet hours / fullscreen (the setting still applies)
    static bool Forced => Environment.GetEnvironmentVariable("CUTLINE_NOTIFY_FORCE") == "1";

    public static bool QuietReason(out string why)
    {
        why = null;
        try
        {
            if (SHQueryUserNotificationState(out int st) == 0 && st != QUNS_ACCEPTS_NOTIFICATIONS && st != QUNS_APP)
            { why = "notification state " + st; return true; }   // fullscreen, D3D game, presentation, quiet time
        }
        catch { }
        try
        {
            ulong name = WnfQuietHours; uint size = 4;
            if (NtQueryWnfStateData(ref name, IntPtr.Zero, IntPtr.Zero, out _, out int focus, ref size) == 0 && focus != 0)
            { why = "focus assist " + focus; return true; }
        }
        catch { }
        return false;
    }

    public static bool CanPopUp() => AppSettings.Cur.Notifications && (Forced || !QuietReason(out _));
}
#endif

/// "Export finished" notification: bottom-right of the active monitor, film-strip thumbnail, duration and size,
/// Open / Show in folder. Never takes focus, not in the taskbar or Alt+Tab, stacks, hover pauses the timer.
public sealed class ExportToast : Window
{
    static readonly List<ExportToast> Open = new();
    readonly string _path;
    readonly Grid _root;
    readonly TranslateTransform _slide = new(0, 24);
    readonly Image _thumb = new() { Stretch = Stretch.UniformToFill };
    readonly Border _timeBar;
    readonly DispatcherTimer _timer = new();
    DateTime _until;
    TimeSpan _left = TimeSpan.FromSeconds(9);
    const double Life = 9;   // seconds (has actions)

    static Brush R(string key, string fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallback));
    static SolidColorBrush H(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
    static bool Motion => SystemParameters.ClientAreaAnimation;

    /// info: output media (may be null); the thumbnail is loaded in the background
    public ExportToast(string outPath, MediaInfo info, long bytes)
    {
        _path = outPath;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize; Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Segoe UI"); FontSize = Fs(12.5);
        Title = Loc.T("notify.export.title");
        UseLayoutRounding = true; TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        Brush accent = R("Accent", "#7B6CFF"), text = R("Text", "#E7E9EE"), dim = R("TextDim", "#8C93A0");
        bool audioOnly = info != null && !info.HasVideo || string.Equals(Path.GetExtension(outPath), ".mp3", StringComparison.OrdinalIgnoreCase);

        // ---- header: clapperboard + title + close
        var head = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(AppIcon());
        var titles = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = Loc.T("notify.export.title"), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = text });
        titles.Children.Add(new TextBlock { Text = "Cutline", FontSize = Fs(11), Foreground = dim, Margin = new Thickness(0, 1, 0, 0) });
        Grid.SetColumn(titles, 1); head.Children.Add(titles);
        var close = IconButton("\uE711", Loc.T("common.close"), dim);
        close.Click += (s, e) => { e.Handled = true; Dismiss(); };
        Grid.SetColumn(close, 2); close.VerticalAlignment = VerticalAlignment.Top; close.Margin = new Thickness(0, -4, -6, 0);
        head.Children.Add(close);

        // ---- body: film strip with the thumbnail + file details
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        string dur = info != null && info.Duration > 0 ? Short(info.Duration) : null;
        body.Children.Add(FilmStrip(audioOnly, dur, accent));

        var details = new StackPanel { Margin = new Thickness(12, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        details.Children.Add(new TextBlock { Text = Path.GetFileName(outPath), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = text, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = outPath });
        var meta = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        if (dur != null) meta.Children.Add(Chip("\uE916", dur));
        if (bytes > 0) meta.Children.Add(Chip("\uE7B8", TimeFmt.Size(bytes)));
        if (info != null && info.HasVideo && info.Width > 0) meta.Children.Add(Chip("\uE7F4", $"{info.Width}×{info.Height}"));
        details.Children.Add(meta);
        details.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(Path.GetDirectoryName(outPath)) is { Length: > 0 } dn ? dn : Path.GetDirectoryName(outPath),
            FontSize = Fs(11), Foreground = dim, Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(details, 1); body.Children.Add(details);

        // ---- actions
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        var open = ActionButton(Loc.T("notify.export.open"), "\uE768", true, accent);
        open.Click += (s, e) => { e.Handled = true; OpenFile(); };
        var folder = ActionButton(Loc.T("notify.export.show_in_folder"), "\uE8B7", false, accent);
        folder.Click += (s, e) => { e.Handled = true; ShowInFolder(); };
        actions.Children.Add(open); actions.Children.Add(folder);

        var stack = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
        stack.Children.Add(head); stack.Children.Add(body); stack.Children.Add(actions);

        // remaining-time line at the bottom (pauses on hover)
        _timeBar = new Border { Height = 2.5, Background = accent, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(1.5), Opacity = 0.85 };
        var inner = new Grid();
        inner.Children.Add(stack);
        inner.Children.Add(_timeBar);

        var card = new Border
        {
            Width = 380, Background = R("Bg2", "#1D2027"), BorderBrush = R("Bg4", "#333844"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Child = inner, Cursor = Cursors.Hand,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = 0.45, Color = Colors.Black },
        };
        inner.Clip = null;
        card.Loaded += (s, e) => inner.Clip = new RectangleGeometry(new Rect(0, 0, card.ActualWidth - 2, card.ActualHeight - 2), 13, 13);
        card.MouseLeftButtonUp += (s, e) => { if (!e.Handled) OpenFile(); };
        card.ToolTip = Loc.T("notify.export.click_tip");

        _root = new Grid { Margin = new Thickness(20, 16, 20, 24), RenderTransform = _slide };
        _root.Children.Add(card);
        Content = _root;
        _timeBar.Loaded += (s, e) => _timeBar.Width = card.ActualWidth;

        MouseEnter += (s, e) => Pause(true);
        MouseLeave += (s, e) => Pause(false);
        _timer.Tick += (s, e) => Tick();
        _timer.Interval = TimeSpan.FromMilliseconds(50);
        SourceInitialized += (s, e) => NoActivate();
        Loaded += (s, e) => { Place(); Appear(); };
        if (!audioOnly) _ = LoadThumb(outPath, info);
    }

    /// 0:24, 3:05, 1:02:03 (rounded to seconds)
    static string Short(double sec)
    {
        var t = TimeSpan.FromSeconds(Math.Max(1, Math.Round(sec)));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    // ================================================================ parts
    /// The app icon (timeline clips cut by the playhead), as in the title bar
    public static FrameworkElement AppIcon(double size = 32)
    {
        var img = new Image { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        try { img.Source = AppPicture(); } catch { }
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

#if MAC
    static BitmapSource AppPicture() => new(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Cutline/Assets/Cutline-512.png")));
#else
    static BitmapSource AppPicture() => new BitmapImage(new Uri("pack://application:,,,/Assets/Cutline-512.png"));
#endif

    FrameworkElement FilmStrip(bool audioOnly, string dur, Brush accent)
    {
        const double W = 132, Hh = 74;   // 16:9-ish frame
        var strip = new Grid { Width = W + 16, Height = Hh + 22 };
        strip.Children.Add(new Border { Background = H("#0B0C0F"), CornerRadius = new CornerRadius(6) });
        // sprocket holes along the top and bottom edge
        foreach (var top in new[] { true, false })
        {
            var holes = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom, Margin = new Thickness(0, top ? 3.5 : 0, 0, top ? 0 : 3.5) };
            for (int i = 0; i < 10; i++) holes.Children.Add(new Border { Width = 8, Height = 4, CornerRadius = new CornerRadius(1.2), Background = H("#3A3F4B"), Margin = new Thickness(3, 0, 3, 0) });
            strip.Children.Add(holes);
        }
        var frame = new Border { Width = W, Height = Hh, CornerRadius = new CornerRadius(3), ClipToBounds = true, Background = H("#22262E") };
        var fg = new Grid();
        if (audioOnly)
        {
            fg.Background = new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#2A2552"), (Color)ColorConverter.ConvertFromString("#123328"), 35).AsBrush();
            fg.Children.Add(new TextBlock { Text = "\uEC4F", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 30, Foreground = R("Music", "#3DDC97"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        }
        else
        {
            fg.Children.Add(new TextBlock { Text = "\uE714", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 24, Foreground = H("#4A505C"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            fg.Children.Add(_thumb);
            // play mark
            var play = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = H("#99000000"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            play.Child = new TextBlock { Text = "\uF5B0", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = Fs(11), Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
            fg.Children.Add(play);
        }
        if (dur != null)
            fg.Children.Add(new Border
            {
                Background = H("#CC000000"), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 1, 4, 1.5), Margin = new Thickness(0, 0, 4, 4),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Child = new TextBlock { Text = dur, FontSize = Fs(10.5), FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
            });
        frame.Child = fg;
        strip.Children.Add(frame);
        return strip;
    }

    static FrameworkElement Chip(string glyph, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = Fs(11), Foreground = R("TextDim", "#8C93A0"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
        sp.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = R("Text", "#E7E9EE"), VerticalAlignment = VerticalAlignment.Center });
        return new Border { Background = R("Bg3", "#282C35"), CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 3, 8, 4), Margin = new Thickness(0, 0, 6, 4), Child = sp };
    }

    internal static Button ActionButton(string text, string glyph, bool primary, Brush accent)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) });
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = sp, Cursor = PressCursor, Focusable = false, FontSize = Fs(12.5), FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, 0, 8, 0) };
        Brush bg = primary ? accent : R("Bg3", "#282C35"), hover = primary ? R("AccentHover", "#9084FF") : R("Bg4", "#333844");
#if MAC
        b.Style = (Style)Application.Current.FindResource("ToastButton"); b.Background = bg;
#else
        var t = new ControlTemplate(typeof(Button));
        var f = new FrameworkElementFactory(typeof(Border), "bd");
        f.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        f.SetValue(Border.BackgroundProperty, bg);
        f.SetValue(Border.PaddingProperty, new Thickness(13, 6, 14, 7));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        f.AppendChild(cp);
        t.VisualTree = f;
        var tr = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        tr.Setters.Add(new Setter(Border.BackgroundProperty, hover, "bd"));
        t.Triggers.Add(tr);
        b.Template = t;
#endif
        b.Foreground = primary ? Brushes.White : R("Text", "#E7E9EE");
        return b;
    }

    internal static Button IconButton(string glyph, string tip, Brush fg)
    {
        var b = new Button { Width = Hit(26), Height = Hit(26), Focusable = false, Cursor = PressCursor, ToolTip = tip, Foreground = fg };
#if MAC
        b.Style = (Style)Application.Current.FindResource("IconButton"); b.FontSize = Fs(10); b.Content = glyph;
#else
        var t = new ControlTemplate(typeof(Button));
        var f = new FrameworkElementFactory(typeof(Border), "bd");
        f.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        f.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var tb = new FrameworkElementFactory(typeof(TextBlock));
        tb.SetValue(TextBlock.TextProperty, glyph);
        tb.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"));
        tb.SetValue(TextBlock.FontSizeProperty, 10.0);
        tb.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        tb.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        f.AppendChild(tb);
        t.VisualTree = f;
        var tr = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        tr.Setters.Add(new Setter(Border.BackgroundProperty, R("Bg4", "#333844"), "bd"));
        t.Triggers.Add(tr);
        b.Template = t;
#endif
        return b;
    }

    async Task LoadThumb(string path, MediaInfo info)
    {
        if (FF.FFmpeg == null) return;
        var png = Path.Combine(AppPaths.Temp, "notify_" + Guid.NewGuid().ToString("N")[..8] + ".png");
        try
        {
            Directory.CreateDirectory(AppPaths.Temp);
            double at = info != null && info.Duration > 0 ? Math.Min(1.5, info.Duration * 0.3) : 0;
            var r = await FF.Run(new List<string> { "-hide_banner", "-loglevel", "error", "-ss", TimeFmt.F(at), "-i", path, "-frames:v", "1", "-vf", "scale=396:-2", "-y", png }, 0, null, CancellationToken.None, low: true);
            if (r.code != 0 || !File.Exists(png)) return;
            _thumb.Source = Picture(File.ReadAllBytes(png));
            if (Motion) _thumb.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        }
        catch { }
        finally { try { File.Delete(png); } catch { } }
    }

    /// Test hook: wait until the thumbnail is in
    public async Task<bool> WaitThumb(int ms)
    {
        for (int i = 0; i < ms / 50 && _thumb.Source == null; i++) await Task.Delay(50);
        return _thumb.Source != null;
    }

    // ================================================================ actions
    void OpenFile()
    {
        try { OpenFileOrUrl(_path); } catch { }
        Dismiss();
    }

    void ShowInFolder()
    {
        try { Platform.ShowInFolder(_path); } catch { }
        Dismiss();
    }

    // ================================================================ no focus, placement, life
#if MAC
    void NoActivate() => FitToContent();   // ShowActivated = false keeps the focus where it is
    Rect WorkArea() => SystemParameters.WorkArea;
#else
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
    const int GWL_EXSTYLE = -20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80, WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;

    void NoActivate()
    {
        var h = new WindowInteropHelper(this).Handle;
        SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        HwndSource.FromHwnd(h)?.AddHook((IntPtr hw, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == WM_MOUSEACTIVATE) { handled = true; return (IntPtr)MA_NOACTIVATE; }
            return IntPtr.Zero;
        });
    }

    /// Work area of the monitor the user is looking at (foreground window), in this window's DIPs
    Rect WorkArea()
    {
        try
        {
            var mon = MonitorFromWindow(GetForegroundWindow(), 2 /* nearest */);
            var mi = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
            {
                var src = PresentationSource.FromVisual(this);
                var m = src?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                var a = m.Transform(new Point(mi.Work.L, mi.Work.T)); var b = m.Transform(new Point(mi.Work.R, mi.Work.B));
                return new Rect(a, b);
            }
        }
        catch { }
        return SystemParameters.WorkArea;
    }
#endif

    void Place()
    {
        var wa = WorkArea();
        double y = wa.Bottom;
        foreach (var t in Open.TakeWhile(t => t != this)) y -= t.ActualHeight - 26;
        Left = wa.Right - ActualWidth;
        Top = y - ActualHeight;
    }

    void Appear()
    {
        _until = DateTime.UtcNow.AddSeconds(Life);
        _left = TimeSpan.FromSeconds(Life);
        if (Motion)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            Opacity = 0;
            BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(240)));
            _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease });
        }
        else _slide.Y = 0;
        _timer.Start();
    }

    void Pause(bool on)
    {
        if (on) { _left = _until - DateTime.UtcNow; _timer.Stop(); }
        else { _until = DateTime.UtcNow + (_left > TimeSpan.FromSeconds(2.5) ? _left : TimeSpan.FromSeconds(2.5)); _timer.Start(); }
    }

    void Tick()
    {
        var left = _until - DateTime.UtcNow;
        if (_timeBar.Parent is FrameworkElement p && p.ActualWidth > 0) _timeBar.Width = Math.Max(0, p.ActualWidth * left.TotalSeconds / Life);
        if (left <= TimeSpan.Zero) Dismiss();
    }

    bool _closing;
    public void Dismiss()
    {
        if (_closing) return;
        _closing = true; _timer.Stop();
        if (!Motion) { Close(); return; }
        var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        a.Completed += (s, e) => Close();
        BeginAnimation(OpacityProperty, a);
        _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, 40, TimeSpan.FromMilliseconds(200)));
    }

    /// Shows the notification if allowed (setting on, not quiet). Returns the window, or null when it stayed quiet.
    public static async Task<ExportToast> ShowFor(string outPath, bool force = false)
    {
        if (!force && !NotifyGate.CanPopUp()) return null;
        MediaInfo info = null;
        try { info = await FF.Probe(outPath); } catch { }
        long bytes = 0; try { bytes = new FileInfo(outPath).Length; } catch { }
        var t = new ExportToast(outPath, info, bytes);
        Open.Add(t);
        t.Closed += (s, e) => { Open.Remove(t); foreach (var o in Open) o.Place(); };
        t.Show();
        return t;
    }

    /// Visual for tests (rendered without showing the window)
    public FrameworkElement Visual => _root;

    public static void CloseAll() { foreach (var t in Open.ToList()) t.Close(); }
}
