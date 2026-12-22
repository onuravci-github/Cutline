using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Creaps.Updates;

namespace VideoEditor;

/// Settings > General > "Creaps" row: open / install Creaps Hub, send feedback (mail draft) and the
/// "Buy me a coffee" button (hidden while CreapsLinks.CoffeeEnabled is false).
public partial class MainWindow
{
#if !MAC
    bool _hubBusy;
    int _hubPct = -1;
    Button _hubBtn;   // the Hub button on the settings page that is shown now (updated live while installing)
#endif

#if LOCAL_TESTS
    /// tests: show the coffee button even while it is switched off
    static bool CoffeePreview => Environment.GetEnvironmentVariable("CREAPS_COFFEE_PREVIEW") == "1";
#else
    static bool CoffeePreview => false;
#endif

    UIElement CreapsRow()
    {
        var wp = new WrapPanel { Orientation = Orientation.Horizontal };
#if !MAC   // Creaps Hub is a Windows program
        _hubBtn = new Button { Height = 30, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 6), ToolTip = Loc.T("creaps.hub_tip") };
        UpdateHubButton();
        _hubBtn.Click += (o, a) =>
        {
            if (_hubBusy) return;
            if (CreapsLinks.HubInstalled) { if (!CreapsLinks.OpenHub()) Toast(Loc.T("creaps.hub_open_failed")); }
            else InstallHub();
        };
        wp.Children.Add(_hubBtn);
#endif

        var mail = new Button { Height = 30, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 6), Content = GlyphText("\uE715", Loc.T("creaps.feedback"), null), ToolTip = Loc.F("creaps.feedback_tip", CreapsLinks.FeedbackAddress) };
        mail.Click += (o, a) => SendFeedback();
        wp.Children.Add(mail);

        if (CreapsLinks.CoffeeEnabled || CoffeePreview) wp.Children.Add(CoffeeButton());
        return wp;
    }

    StackPanel GlyphText(string glyph, string text, Brush glyphBrush)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var g = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0) };
        if (glyphBrush != null) g.Foreground = glyphBrush;
        sp.Children.Add(g);
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

#if !MAC
    void UpdateHubButton()
    {
        if (_hubBtn == null) return;
        string text = _hubBusy ? (_hubPct >= 0 ? Loc.F("creaps.hub_installing_pct", _hubPct) : Loc.T("creaps.hub_installing"))
                    : CreapsLinks.HubInstalled ? Loc.T("creaps.hub_open") : Loc.T("creaps.hub_install");
        _hubBtn.Content = GlyphText(_hubBusy ? "\uE896" : "\uF0E2", text, null);   // Download / GridView
        _hubBtn.IsEnabled = !_hubBusy;
    }

    async void InstallHub()
    {
        if (_hubBusy) return;
        _hubBusy = true; _hubPct = -1; UpdateHubButton();
        string ua = "Creaps-Cutline/" + Updates.CurrentVersion;
        Updates.Log("hub install: start");
        string err;
        try
        {
            err = await Task.Run(() => CreapsLinks.InstallHub(ua, (got, total) =>
            {
                if (total <= 0) return;
                int p = (int)(got * 100 / total);
                Dispatcher.BeginInvoke(() => { if (_hubBusy && p != _hubPct) { _hubPct = p; UpdateHubButton(); } });
            }, null));
        }
        catch (Exception ex) { err = ex.Message; }
        _hubBusy = false; _hubPct = -1;
        UpdateHubButton();
        if (err == null) { Updates.Log("hub install: ok"); Toast(Loc.T("creaps.hub_installed")); }
        else { Updates.Log("hub install failed: " + err); Toast(Loc.T("creaps.hub_failed")); }
    }

#endif

    void SendFeedback()
    {
        string ver = Updates.CurrentVersion;
#if MAC
        MacNative.Open(CreapsLinks.FeedbackMailto("Cutline", ver, Loc.IsTr).Replace(Uri.EscapeDataString("Windows:   " + CreapsLinks.WindowsText()), Uri.EscapeDataString("macOS:     " + Environment.OSVersion.Version)));
#else
        bool ok = CreapsLinks.HasMailApp()
            ? CreapsLinks.OpenUrl(CreapsLinks.FeedbackMailto("Cutline", ver, Loc.IsTr))
            : CreapsLinks.OpenUrl(CreapsLinks.FeedbackGmailUrl("Cutline", ver, Loc.IsTr));
        if (!ok) Toast(Loc.F("creaps.feedback_failed", CreapsLinks.FeedbackAddress));
#endif
    }

    /// small warm pill: cup glyph + "Buy me a coffee"; opens CreapsLinks.CoffeeUrl
    FrameworkElement CoffeeButton()
    {
        var warm = Color.FromRgb(0xFF, 0xB5, 0x47);   // the palette's "Io" amber
        Brush Tint(byte a) { var b = new SolidColorBrush(Color.FromArgb(a, warm.R, warm.G, warm.B)); b.Freeze(); return b; }
        Brush idle = Tint(0x1E), hover = Tint(0x36), line = Tint(0x5A), ink = Tint(0xFF);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = "\uEC32", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 13, Foreground = ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0) });   // Cafe
        row.Children.Add(new TextBlock { Text = Loc.T("creaps.coffee"), FontSize = Fs(12.5), FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Text"), VerticalAlignment = VerticalAlignment.Center });
        var pill = new Border
        {
            Height = 30, Background = idle, BorderBrush = line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(15),
            Padding = new Thickness(12, 0, 14, 0), Margin = new Thickness(0, 0, 8, 6), Cursor = PressCursor, Child = row, ToolTip = Loc.T("creaps.coffee_tip"),
        };
        pill.MouseEnter += (o, a) => pill.Background = hover;
        pill.MouseLeave += (o, a) => pill.Background = idle;
        pill.MouseLeftButtonUp += (o, a) => { a.Handled = true; if (!string.IsNullOrEmpty(CreapsLinks.CoffeeUrl)) CreapsLinks.OpenUrl(CreapsLinks.CoffeeUrl); };
        return pill;
    }
}
