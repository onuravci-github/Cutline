using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Creaps.Updates;

namespace VideoEditor;

#if !MAC   // the Mac version of this class is Mac\MacUpdates.cs; the card below is shared
/// In-app updates (CreapsInstaller\docs\INTEGRATION.md, section 6). The app only checks and asks;
/// downloading, verifying and installing is done by CreapsSetup.exe. The CLI never calls this.
public static class Updates
{
    /// The installed copy (CreapsSetup.json next to the exe), or null for a dev build: then the UI is hidden.
    public static readonly InstalledApp Installed = UpdateCheck.FindInstalled(AppContext.BaseDirectory);

    static Updates()
    {
        // tests: a local fake GitHub (only http://localhost is accepted by UpdateCheck); the installer reads the same variable
        var api = Environment.GetEnvironmentVariable("CREAPS_GITHUB_API");
        if (!string.IsNullOrEmpty(api)) { UpdateCheck.ApiBase = api; UpdateCheck.DownloadBase = api; }
    }

    public static string CurrentVersion => Installed?.Version ?? typeof(Updates).Assembly.GetName().Version?.ToString(3) ?? "0.0.1";

    internal static void Log(string s)
    {
        try { Directory.CreateDirectory(AppPaths.Temp); File.AppendAllText(Path.Combine(AppPaths.Temp, "updates.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s + Environment.NewLine); } catch { }
    }

    public static Task<UpdateInfo> CheckAsync() => Task.Run(() =>
    {
        var info = UpdateCheck.CheckLatest(Installed);
        Log($"check {Installed?.UpdateRepo} {CurrentVersion}: {info.Status} {info.Version} {info.Message}");
        return info;
    });

    /// Automatic check a few seconds after start: at most once a day, quiet on any error, honours "Skip this version"
    public static async Task AutoCheck(Window owner)
    {
        var s = AppSettings.Cur;
        if (Installed == null || !UpdateCheck.ShouldCheckAutomatically(s.LastUpdateCheckUtc, s.CheckForUpdatesAutomatically)) return;
        await Task.Delay(TimeSpan.FromSeconds(6));
        if (NotifyGate.QuietReason(out var why)) { Log("automatic check postponed: " + why); return; }   // fullscreen / Do Not Disturb: next start
        UpdateInfo info;
        try { info = await CheckAsync(); } catch (Exception e) { Log("check failed: " + e.Message); return; }
        AppSettings.Cur.LastUpdateCheckUtc = DateTime.UtcNow; AppSettings.Cur.Save();
        if (info.Status == UpdateStatus.Available && info.Version != AppSettings.Cur.SkippedUpdateVersion) UpdateToast.Show(info);
    }

    /// "Check for updates" button: always checks; the result goes to toast (up to date / could not check) or the notification
    public static async Task ManualCheck(Action<string> toast)
    {
        if (Installed == null) return;
        UpdateInfo info;
        try { info = await CheckAsync(); } catch (Exception e) { Log("check failed: " + e.Message); toast(Loc.T("update.failed")); return; }
        AppSettings.Cur.LastUpdateCheckUtc = DateTime.UtcNow; AppSettings.Cur.Save();
        switch (info.Status)
        {
            case UpdateStatus.Available: UpdateToast.Show(info); break;
            case UpdateStatus.UpToDate: toast(Loc.F("update.up_to_date", CurrentVersion)); break;
            default: toast(Loc.T("update.failed")); break;
        }
    }

    public static bool Launch(string version)
    {
        bool ok = UpdateCheck.LaunchUpdate(Installed, version, true);
        Log($"launch update {version}: {ok}");
        return ok;
    }
}
#endif

/// "Cutline 0.0.2 is ready": What's new (release notes in the UI language), Update / Later / Skip this version.
/// Same card as the export notification; never takes focus.
public sealed class UpdateToast : Window
{
    static UpdateToast _open;
    readonly UpdateInfo _info;
    readonly TranslateTransform _slide = new(0, 24);
    readonly Grid _root;
    public event Action<string> Failed;

    static Brush R(string key, string fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallback));
    static bool Motion => SystemParameters.ClientAreaAnimation;

    public UpdateToast(UpdateInfo info)
    {
        _info = info;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Topmost = true; ShowInTaskbar = false; ShowActivated = false; ResizeMode = ResizeMode.NoResize; Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Segoe UI"); FontSize = Fs(12.5);
        Title = Loc.F("update.ready_title", "Cutline", info.Version);
        UseLayoutRounding = true; TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Brush accent = R("Accent", "#7B6CFF"), text = R("Text", "#E7E9EE"), dim = R("TextDim", "#8C93A0");

        var head = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(ExportToast.AppIcon(36));
        var titles = new StackPanel { Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = Loc.F("update.ready_title", "Cutline", info.Version), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = text });
        titles.Children.Add(new TextBlock { Text = Loc.F("update.installed_version", Updates.CurrentVersion), FontSize = Fs(11), Foreground = dim, Margin = new Thickness(0, 1, 0, 0) });
        Grid.SetColumn(titles, 1); head.Children.Add(titles);
        var close = ExportToast.IconButton("\uE711", Loc.T("update.later"), dim);
        close.Click += (s, e) => Dismiss();
        Grid.SetColumn(close, 2); close.VerticalAlignment = VerticalAlignment.Top; close.Margin = new Thickness(0, -4, -6, 0);
        head.Children.Add(close);

        var notes = Clean(info.Notes(Loc.Lang));
        var whatsNew = new StackPanel();
        whatsNew.Children.Add(new TextBlock { Text = Loc.T("update.whats_new"), FontSize = Fs(11.5), FontWeight = FontWeights.SemiBold, Foreground = dim, Margin = new Thickness(0, 0, 0, 5) });
        whatsNew.Children.Add(new ScrollViewer
        {
            MaxHeight = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
            Content = new TextBlock { Text = notes.Length > 0 ? notes : Loc.T("update.no_notes"), TextWrapping = TextWrapping.Wrap, Foreground = text, LineHeight = 18 },
        });
        var notesCard = new Border { Background = R("Bg3", "#282C35"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9, 12, 10), Child = whatsNew };

        var actions = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        var update = ExportToast.ActionButton(Loc.T("update.update"), "\uE896", true, accent);
        update.Click += (s, e) =>
        {
            if (Updates.Launch(_info.Version)) Dismiss();
            else Failed?.Invoke(Loc.T("update.launch_failed"));
        };
        var later = ExportToast.ActionButton(Loc.T("update.later"), "\uE823", false, accent);
        later.Click += (s, e) => Dismiss();
        var skip = ExportToast.ActionButton(Loc.T("update.skip"), "\uE8D8", false, accent);
        skip.Click += (s, e) => { AppSettings.Cur.SkippedUpdateVersion = _info.Version; AppSettings.Cur.Save(); Dismiss(); };
        actions.Children.Add(update); actions.Children.Add(later); actions.Children.Add(skip);

        var stack = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
        stack.Children.Add(head); stack.Children.Add(notesCard); stack.Children.Add(actions);
        var card = new Border
        {
            Width = 400, Background = R("Bg2", "#1D2027"), BorderBrush = R("Bg4", "#333844"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Child = stack,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = 0.45, Color = Colors.Black },
        };
        _root = new Grid { Margin = new Thickness(20, 16, 20, 24), RenderTransform = _slide };
        _root.Children.Add(card);
        Content = _root;
        SourceInitialized += (s, e) => NoActivate();
        Loaded += (s, e) => { Place(); Appear(); };
    }

    /// Release notes as plain text: headings without '#', list items with bullets, no Markdown emphasis
    static string Clean(string md)
    {
        var lines = (md ?? "").Replace("\r", "").Split('\n').Select(l =>
        {
            var t = l.TrimEnd();
            t = Regex.Replace(t, @"^\s*#{1,6}\s*", "");
            t = Regex.Replace(t, @"^\s*[-*]\s+", "• ");
            t = Regex.Replace(t, @"\*\*(.+?)\*\*|__(.+?)__", "$1$2");
            t = Regex.Replace(t, @"`([^`]*)`", "$1");
            t = Regex.Replace(t, @"\[([^\]]+)\]\([^)]+\)", "$1");
            return t;
        });
        return Regex.Replace(string.Join("\n", lines).Trim(), @"\n{3,}", "\n\n");
    }

#if MAC
    void NoActivate() => FitToContent();
#else
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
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
#endif

    void Place()
    {
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - ActualWidth;
        Top = wa.Bottom - ActualHeight;
    }

    void Appear()
    {
        if (!Motion) { _slide.Y = 0; return; }
        Opacity = 0;
        BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(240)));
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(360)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    bool _closing;
    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        if (!Motion) { Close(); return; }
        var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        a.Completed += (s, e) => Close();
        BeginAnimation(OpacityProperty, a);
    }

    /// One update notification at a time (it stays until the user answers)
    public static UpdateToast Show(UpdateInfo info)
    {
        _open?.Close();
        var t = new UpdateToast(info);
        _open = t;
        t.Closed += (s, e) => { if (_open == t) _open = null; };
        t.Show();
        return t;
    }

    /// Visual for tests (rendered without showing the window)
    public FrameworkElement Visual => _root;
    public void ClickUpdate() { if (Updates.Launch(_info.Version)) Dismiss(); }
}
