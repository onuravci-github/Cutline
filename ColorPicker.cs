using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Media.Effects;

namespace VideoEditor;

/// Illustrator-style color picker: saturation/value square + hue strip + hex + eyedropper
public class ColorPickerPopup
{
    public event Action<Color> Changed;
    public event Action EyedropperRequested;

    readonly Popup _pop;
    readonly Rectangle _hueFill;
    readonly Ellipse _svMark;
    readonly Border _hueMark, _preview;
    readonly TextBox _hex;
    readonly Grid _sv, _hue;
    double _h, _s, _v;
    bool _sync;
    const double SW = 232, SH = 150, HH = 14;

    public ColorPickerPopup(UIElement target, Color start)
    {
        (_h, _s, _v) = ToHsv(start);

        // saturation / value square
        _hueFill = new Rectangle();
        var white = new Rectangle { Fill = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0).AsBrush() };
        var black = new Rectangle { Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90).AsBrush() };
        _svMark = new Ellipse { Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 0, Opacity = 0.8 } };
        _sv = new Grid { Width = SW, Height = SH, Cursor = Cursors.Cross, ClipToBounds = true, Children = { _hueFill, white, black, _svMark } };
        _sv.MouseLeftButtonDown += (s, e) => { _sv.CaptureMouse(); SvAt(e.GetPosition(_sv)); };
        _sv.MouseMove += (s, e) => { if (_sv.IsMouseCaptured) SvAt(e.GetPosition(_sv)); };
        _sv.MouseLeftButtonUp += (s, e) => _sv.ReleaseMouseCapture();

        // hue strip
        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(FromHsv(i * 60 % 360, 1, 1), i / 6.0));
        _hueMark = new Border { Width = 6, Height = HH + 4, CornerRadius = new CornerRadius(3), BorderBrush = Brushes.White, BorderThickness = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, -2, 0, -2), IsHitTestVisible = false };
        _hue = new Grid { Width = SW, Height = HH, Cursor = Cursors.Hand, Margin = new Thickness(0, 12, 0, 0), Children = { new Border { CornerRadius = new CornerRadius(7), Background = rainbow.AsBrush() }, _hueMark } };
        _hue.MouseLeftButtonDown += (s, e) => { _hue.CaptureMouse(); HueAt(e.GetPosition(_hue)); };
        _hue.MouseMove += (s, e) => { if (_hue.IsMouseCaptured) HueAt(e.GetPosition(_hue)); };
        _hue.MouseLeftButtonUp += (s, e) => _hue.ReleaseMouseCapture();

        // bottom row
        _preview = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(6), BorderBrush = (Brush)Application.Current.FindResource("Bg4"), BorderThickness = new Thickness(1) };
        _hex = new TextBox { Width = 92, Height = 30, FontFamily = new FontFamily("Consolas"), Margin = new Thickness(8, 0, 8, 0) };
        _hex.KeyDown += (s, e) => { if (e.Key == Key.Enter) CommitHex(); };
        _hex.LostKeyboardFocus += (s, e) => CommitHex();
        var drop = new Button { Content = "", FontFamily = new FontFamily("Segoe MDL2 Assets"), Width = 34, Height = 30, Padding = new Thickness(0), ToolTip = Loc.T("insp.color.eyedropper_tip") };
        drop.Click += (s, e) => { _pop.IsOpen = false; EyedropperRequested?.Invoke(); };
        var ok = new Button { Content = Loc.T("common.ok"), Height = 30, Margin = new Thickness(8, 0, 0, 0), Style = (Style)Application.Current.FindResource("AccentButton") };
        ok.Click += (s, e) => _pop.IsOpen = false;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), Children = { _preview, _hex, drop, ok } };

        var body = new StackPanel { Children = { new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = _sv }, _hue, row } };
        _pop = new Popup
        {
            PlacementTarget = target, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade, VerticalOffset = 6,
            Child = new Border
            {
                Background = (Brush)Application.Current.FindResource("Bg2"), BorderBrush = (Brush)Application.Current.FindResource("Bg4"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(12), Child = body,
                Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.5 },
            },
        };
        Refresh(false);
    }

    public void Open() => _pop.IsOpen = true;

    void SvAt(Point p)
    {
        _s = Math.Clamp(p.X / SW, 0, 1);
        _v = 1 - Math.Clamp(p.Y / SH, 0, 1);
        Refresh(true);
    }

    void HueAt(Point p)
    {
        _h = Math.Clamp(p.X / SW, 0, 1) * 359.9;
        Refresh(true);
    }

    void CommitHex()
    {
        if (_sync) return;
        try
        {
            var t = _hex.Text.Trim(); if (!t.StartsWith("#")) t = "#" + t;
            var c = (Color)ColorConverter.ConvertFromString(t); c = Rgb(c.R, c.G, c.B);
            (_h, _s, _v) = ToHsv(c);
            Refresh(true);
        }
        catch { Refresh(false); }
    }

    void Refresh(bool raise)
    {
        var c = FromHsv(_h, _s, _v);
        _hueFill.Fill = new SolidColorBrush(FromHsv(_h, 1, 1));
        _svMark.Margin = new Thickness(_s * SW - 7, (1 - _v) * SH - 7, 0, 0);
        _hueMark.Margin = new Thickness(_h / 360 * SW - 3, -2, 0, -2);
        _preview.Background = new SolidColorBrush(c);
        _sync = true;
        if (!_hex.IsKeyboardFocused) _hex.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        _sync = false;
        if (raise) Changed?.Invoke(c);
    }

    public static (double h, double s, double v) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = 0;
        if (d > 1e-9)
        {
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
        }
        if (h < 0) h += 360;
        return (h, max <= 0 ? 0 : d / max, max);
    }

    public static Color FromHsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = (h % 360) switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}
