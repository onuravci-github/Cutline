using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace VideoEditor;

/// DD2: small slider (the inline Speed / Volume in the timeline toolbar). Draws itself: track, fill, tick lines with tiny
/// labels below, thumb. Value ↔ position mapping comes from outside (speed: log2, volume: linear). Snaps to ticks (Alt: off), double click = Reset.
/// Mouse events go to methods taking Point + ModifierKeys (tests call them directly): PointerDown / PointerMove / PointerUp, WheelStep.
public sealed class MiniSlider : DrawnElement
{
    public double Min, Max;                                  // position units
    public Func<double, double> ToPos = v => v, FromPos = p => p;
    public Func<double, double> Round = v => v;
    public double[] Ticks = Array.Empty<double>();           // tick lines (values)
    public string[] TickLabels;                              // labels under the ticks (null: none)
    public double[] Magnets = Array.Empty<double>();         // magnetic ticks
    public double SnapPx = 6;
    public double? Value;                                    // null: mixed (different values in a multi-selection)
    public bool ShowLabels = true;
    public bool Dim;                                         // muted: dimmed fill
    public bool Dragging { get; private set; }
    public event Action Began;
    public event Action<double> Changing;
    public event Action<double> Ended;
    public event Action ResetRequested;

    const double Pad = 7;
    static readonly Brush TrackBg = Fr(new SolidColorBrush(Color.FromRgb(0x28, 0x2C, 0x35)));
    static readonly Brush FillBr = Fr(new SolidColorBrush(Color.FromRgb(0x7B, 0x6C, 0xFF)));
    static readonly Brush FillDim = Fr(new SolidColorBrush(Color.FromRgb(0x4A, 0x4F, 0x5C)));
    static readonly Brush TickBr = Fr(new SolidColorBrush(Color.FromRgb(0x5D, 0x64, 0x70)));
    static readonly Brush LabelBr = Fr(new SolidColorBrush(Color.FromRgb(0x7A, 0x81, 0x8E)));
    static readonly Brush ThumbBr = Fr(new SolidColorBrush(Colors.White));
    static readonly Pen ThumbPen = Fr(new Pen(Fr(new SolidColorBrush(Color.FromRgb(0x7B, 0x6C, 0xFF))), 2));
    static readonly Pen MixedPen = Fr(new Pen(Fr(new SolidColorBrush(Color.FromRgb(0x8C, 0x93, 0xA0))), 1.5));
    static readonly Typeface Face = new("Segoe UI");

    public MiniSlider() { Cursor = PressCursor; Focusable = false; SnapsToDevicePixels = true; }

    double TrackY => ShowLabels ? Sz(10, 8) : ActualHeight / 2;
    double W => Math.Max(10, ActualWidth - 2 * Pad);

    /// x position of a value in the drawing (out-of-range values at the edge)
    public double XOf(double v) => Pad + (Math.Clamp(ToPos(v), Min, Max) - Min) / (Max - Min) * W;

    /// value at point x (snap: magnetic ticks)
    public double ValueAt(Point p, bool snap)
    {
        if (snap)
            foreach (var m in Magnets)
                if (Math.Abs(XOf(m) - p.X) <= SnapPx) return m;
        double pos = Min + Math.Clamp((p.X - Pad) / W, 0, 1) * (Max - Min);
        return Round(FromPos(pos));
    }

    public void PointerDown(Point p, ModifierKeys mods, int clicks = 1)
    {
        if (!IsEnabled) return;
        if (clicks >= 2) { Dragging = false; ResetRequested?.Invoke(); return; }
        Dragging = true;
        Began?.Invoke();
        PointerMove(p, mods);
    }

    public void PointerMove(Point p, ModifierKeys mods)
    {
        if (!Dragging) return;
        double v = ValueAt(p, (mods & ModifierKeys.Alt) == 0);
        if (Value.HasValue && Math.Abs(Value.Value - v) < 1e-9) return;
        Value = v;
        InvalidateVisual();
        Changing?.Invoke(v);
    }

    public void PointerUp(Point p, ModifierKeys mods)
    {
        if (!Dragging) return;
        PointerMove(p, mods);
        Dragging = false;
        InvalidateVisual();
        Ended?.Invoke(Value ?? 0);
    }

    /// Wheel: to the next / previous tick (dir > 0: up)
    public void WheelStep(int dir)
    {
        if (!IsEnabled || Ticks.Length == 0) return;
        double cur = Value ?? Ticks[Ticks.Length / 2];
        double? to = dir > 0 ? Ticks.Where(t => t > cur + 1e-6).Cast<double?>().FirstOrDefault() : Ticks.Where(t => t < cur - 1e-6).Cast<double?>().LastOrDefault();
        if (!to.HasValue) return;
        Began?.Invoke();
        Value = to; InvalidateVisual();
        Changing?.Invoke(to.Value);
        Ended?.Invoke(to.Value);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ClickCount < 2) CaptureMouse();
        PointerDown(e.GetPosition(this), Keyboard.Modifiers, e.ClickCount);
    }
    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) PointerMove(e.GetPosition(this), Keyboard.Modifiers); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var p = e.GetPosition(this);
        ReleaseMouseCapture();
        PointerUp(p, Keyboard.Modifiers);
        e.Handled = true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e) { if (Dragging) { Dragging = false; InvalidateVisual(); Ended?.Invoke(Value ?? 0); } }
    protected override void OnMouseWheel(MouseWheelEventArgs e) { e.Handled = true; int n = WheelSteps(e.Delta); for (int i = Math.Abs(n); i > 0; i--) WheelStep(Math.Sign(n)); }

    protected override Size MeasureOverride(Size s) => new(double.IsInfinity(s.Width) ? 100 : s.Width, ShowLabels ? 30 : 18);

    /// DD fix 2: tick label size (was 9: unreadable)
    public static readonly double LabelSize = Fs(10.5);

    protected override void OnRender(DrawingContext dc)
    {
        double y = TrackY, w = W;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));   // clickable everywhere
        dc.DrawRoundedRectangle(TrackBg, null, new Rect(Pad, y - 2, w, 4), 2, 2);
        if (Value.HasValue)
        {
            double x = XOf(Value.Value);
            if (x > Pad + 0.5) dc.DrawRoundedRectangle(Dim ? FillDim : FillBr, null, new Rect(Pad, y - 2, x - Pad, 4), 2, 2);
        }
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int i = 0; i < Ticks.Length; i++)
        {
            double x = XOf(Ticks[i]);
            dc.DrawRectangle(TickBr, null, new Rect(Math.Round(x) - 0.5, y - 5, 1, 10));
            if (!ShowLabels || TickLabels == null || i >= TickLabels.Length || string.IsNullOrEmpty(TickLabels[i])) continue;
            var ft = new FormattedText(TickLabels[i], CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, LabelSize, LabelBr, ppd);
            double lx = Math.Clamp(x - ft.Width / 2, 0, Math.Max(0, ActualWidth - ft.Width));
            dc.DrawText(ft, new Point(lx, y + 4));
        }
        if (Value.HasValue)
        {
            double x = XOf(Value.Value);
            dc.DrawEllipse(ThumbBr, Dragging ? ThumbPen : null, new Point(x, y), Dragging ? 6.5 : 5.5, Dragging ? 6.5 : 5.5);
        }
        else
        {
            // mixed value: hollow ring in the middle
            dc.DrawEllipse(null, MixedPen, new Point(Pad + w / 2, y), 5, 5);
        }
    }
}

/// DD2 — timeline toolbar: inline Speed and Volume (like CapCut; the "Speed ▾ / Volume ▾" drop-downs are gone) and cutting tools
/// for a layer on an upper track (Reverse, Freeze, Crop, Split from the toolbar apply to the selected layer).
/// - Target (colored chip beside it): selected part(s), video layer(s) or music; without a selection the part under the playhead (dashed chip).
///   If text / image / subtitle is selected the controls are dimmed and the tooltip says why. Different values in a multi-selection show "—".
/// - Speed: 0.25 · 0.5 · 1 · 2 · 4 (logarithmic, magnetic ticks), click the value = type, double click = 1×. A drag is one undo step.
/// - Volume: speaker = mute / unmute, slider 0–300% (tick at 100%), double click = 100%.
/// - Two-way sync with the inspector: values refresh via UpdateInspHeader → UpdateTlInline; the slider calls the inspector's methods
///   (SetSegsSpeed / SetLayersSpeed / SetSegsVolume / SetSegsMute / SetLayersMute / music PMp3Vol).
public partial class MainWindow
{
    MiniSlider _tlSpeed, _tlVol;
    Border _tlTarget;
    TextBlock _tlTargetText, _tlSpeedIcon, _tlMuteIcon, _tlSpeedValText, _tlVolValText, _tlSpeedName, _tlVolName;
    Button _tlSpeedVal, _tlVolVal, _tlMute;
    TextBox _tlSpeedEdit, _tlVolEdit;
    FrameworkElement _tlSpeedGrp, _tlVolGrp;
    StackPanel _tlRoot;
    TlTarget _tlCur;
    string _tlMoveSig;
    int _tlLevel = -1;
    bool _tlLaying;
    readonly Dictionary<FrameworkElement, string> _tlTips = new();
    List<(OverlayLayer L, double End, double Speed, List<LayerKey> Keys)> _tlLayerOrig;

    static readonly double[] TlSpeedTicks = { 0.25, 0.5, 1, 2, 4 };
    static readonly Color TlSegColor = Color.FromRgb(0x9C, 0x90, 0xFF), TlLayerColor = Color.FromRgb(0x5A, 0xB8, 0xFF), TlMusicColor = Color.FromRgb(0x3D, 0xDC, 0x97);

    /// Target of the inline controls
    sealed class TlTarget
    {
        public string Kind = "none";            // seg | layer | music | none
        public List<int> Segs = new();
        public List<OverlayLayer> Vids = new();
        public string Label = "", Tip = "";
        public bool Auto, CanSpeed, CanAudio;
        public string SpeedTip, AudioTip;
        public Color Color = Color.FromRgb(0x8C, 0x93, 0xA0);
    }

    void InitTlInline()
    {
        var icons = (FontFamily)FindResource("Icons");
        var dim = (Brush)FindResource("TextDim");
        // target chip
        // fixed width: the sliders should not jump when the target changes
        _tlTargetText = new TextBlock { FontSize = Fs(11.5), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _tlTarget = new Border { Width = 100, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 3), Margin = new Thickness(0, 0, 10, 0), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Child = _tlTargetText };
        ToolTipService.SetShowOnDisabled(_tlTarget, true);

        // speed
        _tlSpeedIcon = new TextBlock { Text = "\uEC4A", FontFamily = icons, FontSize = 14, Foreground = dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) };
        // DD fix 2: short name beside the icon (wide window; dropped in a narrow window)
        _tlSpeedName = new TextBlock { Text = Loc.T("tl.inline.speed"), FontSize = 12, Foreground = dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 6, 1) };
        _tlSpeed = new MiniSlider
        {
            Width = 112, Height = 28, VerticalAlignment = VerticalAlignment.Center,
            Min = -2, Max = 2, ToPos = v => Math.Log2(Math.Max(0.01, v)), FromPos = p => Math.Pow(2, p),
            Round = v => v < 1 ? Math.Round(v, 2) : Math.Round(v * 20) / 20,
            Ticks = TlSpeedTicks, Magnets = TlSpeedTicks, TickLabels = new[] { "¼", "½", "1", "2", "4" },
        };
        _tlSpeed.Began += TlSpeedBegin;
        _tlSpeed.Changing += v => TlSpeedChange(v, true);
        _tlSpeed.Ended += TlSpeedEnd;
        _tlSpeed.ResetRequested += () => SetTlSpeed(1);
        (_tlSpeedVal, _tlSpeedValText, _tlSpeedEdit) = TlValueBox(true);
        var sg = new StackPanel { Orientation = Orientation.Horizontal, Children = { _tlSpeedIcon, _tlSpeedName, _tlSpeed, TlValueHost(_tlSpeedVal, _tlSpeedEdit) } };
        _tlSpeedGrp = sg;
        ToolTipService.SetShowOnDisabled(sg, true);

        // volume
        _tlMuteIcon = new TextBlock { Text = "\uE767", FontFamily = icons, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        _tlMute = new Button { Style = (Style)FindResource("IconButton"), Content = _tlMuteIcon, Width = 28, Height = 28, Padding = new Thickness(0), ToolTip = Loc.F("tl.inline.mute_toggle", KeyOf("mute")) };
        _tlMute.Click += (s, e) => ToggleTlMute();
        _tlVol = new MiniSlider
        {
            Width = 96, Height = 28, VerticalAlignment = VerticalAlignment.Center,
            Min = 0, Max = 3, Round = v => Math.Round(v * 100) / 100,
            Ticks = new[] { 0.0, 1, 2, 3 }, Magnets = new[] { 1.0 }, TickLabels = new[] { "0", "100", "", "300" },
        };
        _tlVol.Began += TlVolBegin;
        _tlVol.Changing += v => TlVolChange(v, true);
        _tlVol.Ended += TlVolEnd;
        _tlVol.ResetRequested += () => SetTlVolume(1);
        (_tlVolVal, _tlVolValText, _tlVolEdit) = TlValueBox(false);
        _tlVolName = new TextBlock { Text = Loc.T("tl.inline.volume"), FontSize = 12, Foreground = dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 1) };
        var vg = new StackPanel { Orientation = Orientation.Horizontal, Children = { _tlMute, _tlVolName, _tlVol, TlValueHost(_tlVolVal, _tlVolEdit) } };
        _tlVolGrp = vg;
        ToolTipService.SetShowOnDisabled(vg, true);

        var sep = new Border { Width = 1, Height = 16, Background = (Brush)FindResource("Bg3"), Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        _tlRoot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { _tlTarget, sg, sep, vg } };
        TlInlineHost.Child = _tlRoot;

        // default tooltips of the toolbar buttons (change with the selection)
        foreach (var b in new FrameworkElement[] { BtnTlSplit, BtnReverse, BtnFreeze, TglCrop }) _tlTips[b] = b.ToolTip as string;
        BtnFreeze.Click -= FreezeClick; BtnFreeze.Click += FreezeClick;
        TlBar.SizeChanged += (s, e) => LayoutTlBar();
        RangeTools.IsVisibleChanged += (s, e) => Dispatcher.BeginInvoke(LayoutTlBar, DispatcherPriority.Loaded);
        UpdateTlInline();
    }

    /// Value label (click = type) and the text box that replaces it
    (Button, TextBlock, TextBox) TlValueBox(bool speed)
    {
        var tx = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        var b = new Button { Style = (Style)FindResource("GhostButton"), Content = tx, Width = 46, Height = Hit(24), Padding = new Thickness(0), Margin = new Thickness(2, 0, 0, 0), ToolTip = speed ? Loc.T("tl.inline.speed_box_tip") : Loc.T("tl.inline.vol_box_tip") };
        var tb = new TextBox { Width = 46, Height = Hit(24), FontSize = 12, Padding = new Thickness(2, 0, 2, 0), Margin = new Thickness(2, 0, 0, 0), Visibility = Visibility.Collapsed, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        b.Click += (s, e) => BeginTlEdit(speed);
        tb.KeyDown += (s, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; CommitTlText(speed, tb.Text); }
            else if (e.Key == Key.Escape) { e.Handled = true; EndTlEdit(speed); }
        };
        tb.LostKeyboardFocus += (s, e) => { if (tb.Visibility == Visibility.Visible) EndTlEdit(speed); };
        return (b, tx, tb);
    }

    static Grid TlValueHost(Button b, TextBox tb) => new() { VerticalAlignment = VerticalAlignment.Center, Children = { b, tb } };

    void BeginTlEdit(bool speed)
    {
        var (b, tb, tx) = speed ? (_tlSpeedVal, _tlSpeedEdit, _tlSpeedValText) : (_tlVolVal, _tlVolEdit, _tlVolValText);
        if (!b.IsEnabled) return;
        tb.Text = tx.Text == "—" || tx.Text == Loc.T("tl.muted") ? "" : tx.Text.Replace("×", "").Replace("%", "");
        b.Visibility = Visibility.Collapsed; tb.Visibility = Visibility.Visible;
        tb.Focus(); tb.SelectAll();
    }

    void EndTlEdit(bool speed)
    {
        var (b, tb) = speed ? (_tlSpeedVal, _tlSpeedEdit) : (_tlVolVal, _tlVolEdit);
        tb.Visibility = Visibility.Collapsed; b.Visibility = Visibility.Visible;
        if (tb.IsKeyboardFocusWithin) Keyboard.ClearFocus();
    }

    /// Typed value: speed "0.5", "0,5", "2x", "2×"; volume "150", "150%" (legacy "%150" too)
    bool CommitTlText(bool speed, string text)
    {
        EndTlEdit(speed);
        string t = (text ?? "").Trim().Replace("×", "").Replace("x", "").Replace("X", "").Replace("%", "").Replace(',', '.').Trim();
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || double.IsNaN(v)) { if (t.Length > 0) Toast(speed ? Loc.T("tl.inline.speed_nan") : Loc.T("tl.inline.vol_nan")); return false; }
        if (speed) SetTlSpeed(Math.Clamp(v, SegOps.MinSpeed, SegOps.MaxSpeed));
        else SetTlVolume(Math.Clamp(v / 100, 0, FFPlayer.MaxVolume));
        return true;
    }

    // ================================================================ target
    TlTarget TlTargetNow()
    {
        var t = new TlTarget();
        if (!_loaded) { t.Tip = Loc.T("tl.inline.open_video_first"); return t; }
        switch (_selKind)
        {
            case SelKind.Seg when SelectedSegs().Count > 0:
                t.Kind = "seg"; t.Segs = SelectedSegs();
                t.Label = t.Segs.Count == 1 ? Loc.F("tl.inline.seg_n", t.Segs[0] + 1) : Loc.F("tl.inline.segs_n", t.Segs.Count);
                t.Tip = t.Segs.Count == 1 ? Loc.F("tl.inline.selected_seg", Path.GetFileName(ClipOfSeg(t.Segs[0])?.Path ?? ""), t.Segs[0] + 1) : Loc.F("tl.inline.selected_segs", t.Segs.Count);
                t.Color = TlSegColor;
                break;
            case SelKind.Layer when _selLayers.Count > 0:
            {
                var sel = SelectedLayers();
                t.Vids = sel.Where(l => l.Kind == LayerKind.Video).ToList();
                if (t.Vids.Count > 0)
                {
                    t.Kind = "layer";
                    t.Label = t.Vids.Count == 1 ? Path.GetFileNameWithoutExtension(t.Vids[0].VideoPath ?? t.Vids[0].Name) : Loc.F("tl.inline.n_videos", t.Vids.Count);
                    t.Tip = t.Vids.Count == 1 ? Loc.F("tl.inline.video_layer_tip", Tracks.Name(Math.Max(0, t.Vids[0].Track)), Path.GetFileName(t.Vids[0].VideoPath ?? "")) : Loc.F("tl.inline.n_video_layers", t.Vids.Count);
                    t.Color = TlLayerColor;
                }
                else
                {
                    var L = _selLayer ?? sel[0];
                    t.Label = TlKindName(L.Kind, false);
                    t.Tip = Loc.F("tl.inline.layer_no_speed_audio", TlKindName(L.Kind, true));
                }
                break;
            }
            case SelKind.Music when _mp3Path != null:
                t.Kind = "music"; t.Label = Loc.T("tl.kind.music"); t.Tip = Loc.T("tl.track.music") + " · " + Path.GetFileName(_mp3Path); t.Color = TlMusicColor;
                break;
            case SelKind.Sub:
                t.Label = Loc.T("tl.kind.subtitle"); t.Tip = Loc.T("tl.inline.sub_no_speed_audio");
                break;
            default:
            {
                int i = SegOps.IndexAt(_segs, _pos);
                if (i >= 0)
                {
                    t.Kind = "seg"; t.Auto = true; t.Segs = new List<int> { i };
                    t.Label = Loc.F("tl.inline.seg_n", i + 1); t.Color = TlSegColor;
                    t.Tip = Loc.F("tl.inline.auto_seg_tip", i + 1, Path.GetFileName(ClipOfSeg(i)?.Path ?? ""));
                }
                else t.Tip = Loc.T("tl.inline.click_clip");
                break;
            }
        }
        switch (t.Kind)
        {
            case "seg":
                t.CanSpeed = t.CanAudio = !MainLocked;
                if (MainLocked) t.SpeedTip = t.AudioTip = Loc.T("sel.v1_locked");
                break;
            case "layer":
                bool locked = t.Vids.All(LayerLocked);
                t.CanSpeed = !locked;
                t.CanAudio = !locked && t.Vids.Any(v => v.HasAudio);
                if (locked) t.SpeedTip = t.AudioTip = Loc.F("tl.track_locked", Tracks.Name(t.Vids[0].Track));
                else if (!t.CanAudio) t.AudioTip = Loc.T("tl.inline.video_no_audio");
                break;
            case "music":
                t.CanAudio = true; t.SpeedTip = Loc.T("tl.inline.music_no_speed");
                break;
            default:
                t.SpeedTip = t.AudioTip = t.Tip;
                break;
        }
        return t;
    }

    /// Display name of a layer kind (in the current language): cap = capitalized ("Image"), else lowercase ("image")
    static string TlKindName(LayerKind k, bool cap) => Loc.T((cap ? "tl.kindcap." : "tl.kind.") + (k switch
    {
        LayerKind.Image => "image", LayerKind.Shape => "shape", LayerKind.Template => "template", _ => "text",
    }));

    /// Every frame of the playhead: without a selection the target part, with a layer selected the Split / Freeze state may change (rebuilds only on change)
    void UpdateTlInlineIfMoved()
    {
        if (_tlRoot == null) return;
        string sig = TlMoveSig();
        if (sig != _tlMoveSig) UpdateTlInline();
    }

    string TlMoveSig()
    {
        double o = OutNow;
        return _selKind switch
        {
            SelKind.None => "n" + SegOps.IndexAt(_segs, _pos),
            SelKind.Layer => "l" + string.Join(",", _selLayers.Select(L => o > L.Start + 0.05 && o < L.End - 0.05 ? 1 : 0)),
            SelKind.Seg => "s" + (SegOps.IndexAt(_segs, _pos) >= 0),
            _ => _selKind.ToString(),
        };
    }

    /// Sets up the inline Speed / Volume and toolbar buttons for the selection (cheap; does not touch a slider being dragged)
    void UpdateTlInline()
    {
        if (_tlRoot == null) return;
        _tlMoveSig = TlMoveSig();
        var t = TlTargetNow();
        _tlCur = t;
        var c = t.Color;
        bool any = t.Kind != "none";
        _tlTargetText.Text = string.IsNullOrEmpty(t.Label) ? Loc.T("tl.inline.no_selection") : t.Label;
        _tlTargetText.Foreground = any ? new SolidColorBrush(c) : (Brush)FindResource("TextFaint");
        _tlTarget.Background = any && !t.Auto ? new SolidColorBrush(Color.FromArgb(0x30, c.R, c.G, c.B)) : Brushes.Transparent;
        _tlTarget.BorderBrush = any ? new SolidColorBrush(Color.FromArgb(t.Auto ? (byte)0x70 : (byte)0xA0, c.R, c.G, c.B)) : (Brush)FindResource("Bg3");
        _tlTarget.ToolTip = t.Tip;
        _tlTarget.Visibility = _tlLevel >= 4 ? Visibility.Collapsed : Visibility.Visible;

        // speed
        _tlSpeedGrp.IsEnabled = t.CanSpeed;
        _tlSpeedGrp.Opacity = t.CanSpeed ? 1 : 0.38;
        _tlSpeedGrp.ToolTip = t.CanSpeed ? Loc.F("tl.inline.speed_tip", t.Label) : t.SpeedTip;
        double? sp = null;
        if (t.Kind == "seg") { var vs = t.Segs.Select(i => SegOps.SpeedOf(_segs[i], _g)).ToList(); sp = vs.All(v => Math.Abs(v - vs[0]) < 1e-6) ? vs[0] : null; }
        else if (t.Kind == "layer") { var vs = t.Vids.Select(LayerLink.SpeedOf).ToList(); sp = vs.All(v => Math.Abs(v - vs[0]) < 1e-6) ? vs[0] : null; }
        else sp = 1;
        if (!_tlSpeed.Dragging) { _tlSpeed.Value = t.CanSpeed || t.Kind is "seg" or "layer" ? sp : 1; _tlSpeed.InvalidateVisual(); }
        _tlSpeedValText.Text = t.Kind is not ("seg" or "layer") ? "—" : sp.HasValue ? Sx(sp.Value) : "—";
        _tlSpeedValText.Foreground = (Brush)FindResource(sp.HasValue && Math.Abs(sp.Value - 1) > 1e-6 && t.CanSpeed ? "Accent" : "Text");
        _tlSpeedIcon.Foreground = (Brush)FindResource(sp.HasValue && Math.Abs(sp.Value - 1) > 1e-6 && t.CanSpeed ? "Accent" : "TextDim");

        // volume
        bool? muted = null; double? vol = null;
        switch (t.Kind)
        {
            case "seg":
            {
                var ms = t.Segs.Select(i => _segs[i].Mute).Distinct().ToList();
                muted = ms.Count == 1 ? ms[0] : null;
                var vs = t.Segs.Select(i => _segs[i].Volume ?? _g.Volume).ToList();
                vol = vs.All(v => Math.Abs(v - vs[0]) < 1e-6) ? vs[0] : null;
                break;
            }
            case "layer":
            {
                var a = t.Vids.Where(v => v.HasAudio).ToList();
                if (a.Count == 0) { muted = false; vol = 1; break; }
                var ms = a.Select(v => v.Mute).Distinct().ToList();
                muted = ms.Count == 1 ? ms[0] : null;
                vol = a.All(v => Math.Abs(v.Volume - a[0].Volume) < 1e-6) ? a[0].Volume : null;
                break;
            }
            case "music": muted = MusicMuted; vol = PMp3Vol.Value; break;
            default: muted = false; vol = 1; break;
        }
        _tlVolGrp.IsEnabled = t.CanAudio;
        _tlVolGrp.Opacity = t.CanAudio ? 1 : 0.38;
        _tlVolGrp.ToolTip = t.CanAudio ? Loc.F("tl.inline.vol_tip", t.Label) : t.AudioTip;
        if (!_tlVol.Dragging) { _tlVol.Value = vol; _tlVol.Dim = muted == true; _tlVol.InvalidateVisual(); }
        _tlVolValText.Text = muted == true ? Loc.T("tl.muted") : vol.HasValue ? Loc.F("tl.pct", vol.Value * 100) : "—";
        _tlVolValText.Foreground = (Brush)FindResource(muted == true && t.CanAudio ? "Danger" : "Text");
        _tlMuteIcon.Text = muted == true ? "\uE74F" : "\uE767";
        _tlMuteIcon.Foreground = (Brush)FindResource(muted == true && t.CanAudio ? "Danger" : muted == null ? "Io" : "Text");
        _tlMute.ToolTip = muted == true ? Loc.F("tl.inline.unmute_key", KeyOf("mute")) : muted == null ? Loc.F("tl.inline.partly_muted", KeyOf("mute")) : Loc.F("tl.inline.mute_key", KeyOf("mute"));

        UpdateTlButtons(t);
        // when the target text changes (width) the toolbar is refitted
        string ls = _tlTargetText.Text + "|" + RangeTools.Visibility;
        if (ls != _tlLayoutSig) { _tlLayoutSig = ls; LayoutTlBar(); }
    }
    string _tlLayoutSig;

    /// Reverse / Freeze / Crop / Split: if not applicable to the selection, dimmed + tooltip says why
    void UpdateTlButtons(TlTarget t)
    {
        void Set(FrameworkElement b, bool en, string tip)
        {
            if (b.IsEnabled != en) b.IsEnabled = en;
            if (b is ToggleButton) b.Opacity = en ? 1 : 0.4;   // no dimmed look in the Chip style
            string want = tip ?? (_tlTips.TryGetValue(b, out var d) ? d : null);
            if (!Equals(b.ToolTip, want)) b.ToolTip = want;
        }
        bool loaded = _loaded;
        if (_selKind == SelKind.Layer && _selLayers.Count > 0)
        {
            var sel = SelectedLayers();
            var vids = sel.Where(l => l.Kind == LayerKind.Video).ToList();
            double o = OutNow;
            bool inside = sel.Any(L => o > L.Start + 0.05 && o < L.End - 0.05);
            var L0 = _selLayer ?? sel[0];
            string kindName = TlKindName(L0.Kind, true);
            Set(BtnTlSplit, loaded && inside, inside ? Loc.F("tl.btn.split_layer", KeyOf("split")) : Loc.T("tl.btn.playhead_not_on_layer"));
            Set(BtnReverse, loaded && vids.Count > 0, vids.Count > 0 ? (vids.All(v => v.Reverse) ? Loc.T("tl.btn.reverse_off") : Loc.T("tl.btn.reverse_on")) : Loc.F("tl.btn.no_reverse_kind", kindName));
            bool fr = L0.Kind == LayerKind.Video && o > L0.Start + 0.02 && o < LayerLink.ShownEnd(L0) - 0.02;
            Set(BtnFreeze, loaded && fr, L0.Kind != LayerKind.Video ? Loc.F("tl.btn.no_freeze_kind", kindName) : fr ? Loc.T("tl.btn.freeze") : Loc.T("tl.btn.playhead_not_on_video_layer"));
            Set(TglCrop, loaded && (L0.Maskable || TglCrop.IsChecked == true), L0.Maskable ? Loc.F("tl.btn.crop", KeyOf("crop")) : Loc.F("tl.btn.no_crop_kind", kindName));
            return;
        }
        bool music = _selKind == SelKind.Music, sub = _selKind == SelKind.Sub;
        string why = music ? Loc.T("tl.btn.music_selected_why") : sub ? Loc.T("tl.btn.sub_selected_why") : null;
        Set(BtnTlSplit, loaded, null);
        Set(BtnReverse, loaded && why == null, why);
        Set(BtnFreeze, loaded && why == null && (_info?.HasVideo ?? true), why);
        Set(TglCrop, loaded, null);
    }

    // ================================================================ speed
    /// Drag start: without a selection the part under the playhead gets selected; the layers' initial state is stored (lossless during the drag)
    void TlSpeedBegin()
    {
        _tlLayerOrig = null;
        var t = TlTargetNow();
        if (t.Kind == "seg" && t.Auto) { EditTargets(Loc.T("tl.what.speed")); t = TlTargetNow(); }
        _tlCur = t;
        if (t.Kind == "layer") _tlLayerOrig = t.Vids.Select(L => (L, L.End, L.Speed, L.Keys?.Select(k => k.Clone()).ToList())).ToList();
        UndoActionDone();   // new drag, new step
    }

    void TlSpeedChange(double v, bool quiet)
    {
        var t = _tlCur;
        if (t == null || !t.CanSpeed) return;
        v = SegOps.ClampSpeed(v);
        if (t.Kind == "seg") SetSegsSpeed(t.Segs, v, quiet);
        else if (t.Kind == "layer")
        {
            if (_tlLayerOrig != null)
                foreach (var (L, end, s0, keys) in _tlLayerOrig) { L.End = end; L.Speed = s0; if (keys != null) L.Keys = keys.Select(k => k.Clone()).ToList(); }
            SetLayersSpeed(t.Vids, v, quiet);
        }
        _tlSpeedValText.Text = Sx(v);
    }

    void TlSpeedEnd(double v)
    {
        var t = _tlCur;
        _tlLayerOrig = null;
        if (t == null || !t.CanSpeed) { UpdateTlInline(); return; }
        if (t.Kind == "seg") Toast(Loc.F("tl.inline.speed_done_seg", t.Label, Sx(SegOps.ClampSpeed(v)), TimeFmt.Fmt(OutTotal)));
        else if (t.Kind == "layer") Toast(Loc.F("tl.inline.speed_done_layer", t.Label, Sx(SegOps.ClampSpeed(v)), t.Vids[0].End - t.Vids[0].Start));
        UndoActionDone();
        UpdateTlInline();
    }

    /// One-off speed (typed value, double click, test): one undo step
    void SetTlSpeed(double v)
    {
        TlSpeedBegin();
        TlSpeedChange(v, false);
        _tlLayerOrig = null;
        UndoActionDone();
        UpdateTlInline();
    }

    // ================================================================ volume
    void TlVolBegin()
    {
        var t = TlTargetNow();
        if (t.Kind == "seg" && t.Auto) { EditTargets(Loc.T("tl.what.volume")); t = TlTargetNow(); }
        _tlCur = t;
        UndoActionDone();
    }

    void TlVolChange(double v, bool quiet)
    {
        var t = _tlCur;
        if (t == null || !t.CanAudio) return;
        v = Math.Clamp(v, 0, FFPlayer.MaxVolume);
        switch (t.Kind)
        {
            case "seg": SetSegsVolume(t.Segs, Math.Abs(v - _g.Volume) < 1e-9 ? null : v, quiet); break;
            case "layer": SetLayersVolumeLevel(t.Vids, v, quiet); break;
            case "music":
                PushUndo(Loc.T("tl.undo.music_volume"), "mp3vol");
                PMp3Vol.Value = v;
                if (MusicMuted) ToggleTrack(Tracks.Music, "mute");   // sliding removes the mute
                if (_insp == InspKind.Music) UpdateMusicValues();
                UpdateInspHeader();
                if (!quiet) Toast(Loc.F("tl.music_volume_pct", v * 100));
                break;
        }
        _tlVolValText.Text = Loc.F("tl.pct", v * 100);
    }

    void TlVolEnd(double v)
    {
        var t = _tlCur;
        if (t != null && t.CanAudio) Toast(Loc.F("tl.inline.target_volume", t.Label, Math.Clamp(v, 0, FFPlayer.MaxVolume) * 100));
        UndoActionDone();
        UpdateTlInline();
    }

    void SetTlVolume(double v)
    {
        TlVolBegin();
        TlVolChange(v, false);
        UndoActionDone();
        UpdateTlInline();
    }

    /// Speaker: mute / unmute the target (part, video layer, music). One undo step.
    void ToggleTlMute()
    {
        var t = TlTargetNow();
        if (!t.CanAudio) { Toast(t.AudioTip ?? t.Tip); return; }
        if (t.Kind == "seg" && t.Auto) { EditTargets(Loc.T("tl.what.mute")); t = TlTargetNow(); }
        switch (t.Kind)
        {
            case "seg": SetSegsMute(t.Segs, !t.Segs.All(i => _segs[i].Mute)); break;
            case "layer": { var a = t.Vids.Where(v => v.HasAudio).ToList(); SetLayersMute(a, !a.All(v => v.Mute)); break; }
            case "music": ToggleTrack(Tracks.Music, "mute"); Toast(MusicMuted ? Loc.T("tl.music_muted") : Loc.T("tl.music_unmuted")); SyncInspector(); break;
        }
        UndoActionDone();
        UpdateTlInline();
    }

    /// Volume of video layers (slider: removes the mute, 0% is allowed). quiet: a drag is one step, no notification.
    void SetLayersVolumeLevel(List<OverlayLayer> vids, double v, bool quiet)
    {
        vids = vids.Where(x => x.Kind == LayerKind.Video && x.HasAudio && _layers.Contains(x) && !LayerLocked(x)).ToList();
        if (vids.Count == 0) return;
        v = Math.Clamp(v, 0, FFPlayer.MaxVolume);
        if (vids.All(x => !x.Mute && Math.Abs(x.Volume - v) < 1e-6)) return;
        PushUndo(Loc.T("tl.undo.layer_volume"), quiet ? ("layvol", string.Join(",", vids.Select(l => _layers.IndexOf(l)))) : null);
        foreach (var x in vids) { x.Volume = v; x.Mute = false; }
        LayerAudioChanged(vids);
        if (!quiet) Toast(Loc.F("tl.layer_volume_pct", v * 100));
    }

    // ================================================================ toolbar fitting
    /// Make the toolbar fit a narrow window (1280×720): first the duration text shortens, then the sliders narrow, then the left buttons'
    /// labels drop (icons stay), finally the target chip and duration are hidden. No scaling.
    void LayoutTlBar()
    {
        if (_tlLaying || _tlRoot == null || TlBar.ActualWidth <= 0) return;
        _tlLaying = true;
        try
        {
            int level = 0;
            _tlNeedLog = "";
            for (; level <= 4; level++)
            {
                ApplyTlLevel(level);
                double need = TlNeedWidth();
                _tlNeedLog += $" {level}:{need:0}";
                if (need <= TlBar.ActualWidth) break;
            }
            if (level > 4) level = 4;
            ApplyTlLevel(level);
        }
        finally { _tlLaying = false; }
    }

    /// Unshrunk width of the toolbar's three sections (+ gaps). Measured by hand: first all children's measure is invalidated
    /// (otherwise WPF returns the stale cached measure), then measured at unlimited width.
    double TlNeedWidth()
    {
        double w = 0;
        foreach (var el in new FrameworkElement[] { TlLeft, TlRight, _tlRoot })
        {
            InvalidateTree(el);
            el.Measure(new Size(double.PositiveInfinity, 34));
            w += el.DesiredSize.Width;
        }
        return w + 12 + 4;   // TlInlineHost margin (8 + 4) + safety

        static void InvalidateTree(DependencyObject d)
        {
            if (d is UIElement u) u.InvalidateMeasure();
            for (int i = 0, n = VisualTreeHelper.GetChildrenCount(d); i < n; i++) InvalidateTree(VisualTreeHelper.GetChild(d, i));
        }
    }

    void ApplyTlLevel(int level)
    {
        bool changed = level != _tlLevel;
        _tlLevel = level;
        if (!changed) return;
        UpdateOutDur();   // 1: short duration text
        ZoomSlider.Width = level >= 1 ? 72 : 110;
        _tlSpeed.Width = level >= 2 ? 88 : 112;   // 2: sliders narrow
        _tlVol.Width = level >= 2 ? 76 : 96;
        // DD fix 2: the "Speed" / "Volume" names drop at level 2 (icon and tooltip stay)
        _tlSpeedName.Visibility = _tlVolName.Visibility = level >= 2 ? Visibility.Collapsed : Visibility.Visible;
        // 3: the left buttons' labels drop (icon stays; the tooltip says the name)
        foreach (var tb in TlButtonLabels()) tb.Visibility = level >= 3 ? Visibility.Collapsed : Visibility.Visible;
        _tlTarget.Visibility = level >= 4 ? Visibility.Collapsed : Visibility.Visible;
        OutDurText.Visibility = level >= 4 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// Labels of the left tool buttons (Split, Delete, Reverse, Freeze, Crop, Link, range buttons); icons and Magnet stay
    IEnumerable<TextBlock> TlButtonLabels()
    {
        var icons = (FontFamily)FindResource("Icons");
        IEnumerable<UIElement> Kids(Panel p) => p.Children.Cast<UIElement>().SelectMany(c => c is Panel sp && c != (UIElement)TlLeft ? Kids(sp) : new[] { c });
        foreach (var el in Kids(TlLeft))
            if (el is ContentControl { Content: StackPanel sp } cc && cc != TglSnap)
                foreach (var tb in sp.Children.OfType<TextBlock>())
                    if (tb.FontFamily != icons) yield return tb;
    }

    /// Test / ui-shot: toolbar level and sizes
    string TlBarInfo() => $"level {_tlLevel} · bar {TlBar.ActualWidth:0} · left {TlLeft.ActualWidth:0} · middle {_tlRoot?.ActualWidth:0} · right {TlRight.ActualWidth:0} · needed{_tlNeedLog}";
    string _tlNeedLog = "";

    // ================================================================ layer on an upper track: reverse, freeze
    /// Reverse / un-reverse video layers (in export; one undo step)
    void SetLayersReverse(List<OverlayLayer> list, bool on)
    {
        var vids = list.Where(L => L.Kind == LayerKind.Video && _layers.Contains(L) && L.Reverse != on).ToList();
        if (vids.Count == 0) return;
        var locked = vids.Where(LayerLocked).ToList();
        vids = vids.Except(locked).ToList();
        if (vids.Count == 0) { Toast(Loc.F("tl.track_locked", Tracks.Name(locked[0].Track))); return; }
        PushUndo(vids.Count == 1 ? (on ? Loc.T("tl.undo.layer_reversed") : Loc.T("tl.undo.layer_unreversed")) : Loc.F(on ? "tl.undo.layers_reversed" : "tl.undo.layers_unreversed", vids.Count));
        foreach (var L in vids) L.Reverse = on;
        RefreshLayerBars(); UpdateExportOnlyBadge(); UpdateTitle(); UpdateExportNote(); UpdateInspHeader();
        if (_insp == InspKind.Layer && _selLayer != null && vids.Contains(_selLayer) && CurInspTab is "speed" or "basic") BuildEditor();
        Toast(on ? Loc.T("tl.reverse_on_toast") : Loc.T("tl.reverse_off_toast"));
    }

    async void FreezeClick(object s, RoutedEventArgs e) => await FreezeTarget();

    /// Toolbar Freeze: the selected video layer's frame (same track), otherwise the frame on the main track
    async Task FreezeTarget()
    {
        if (!_loaded) return;
        if (_selKind == SelKind.Layer && _selLayers.Count > 0)
        {
            var L = _selLayer ?? SelectedLayers()[0];
            if (L.Kind != LayerKind.Video) { Toast(Loc.T("tl.freeze.only_video_main")); return; }
            await FreezeLayerFrame(L);
            return;
        }
        if (_selKind is SelKind.Music or SelKind.Sub) { Toast(Loc.T("tl.freeze.only_seg_video")); return; }
        await FreezeFrame();
    }

    /// The video layer's frame at the playhead: inserted as an image layer on the same track, same place and size as the layer
    /// (the layer is split; the right piece and later layers on the track shift by seconds, not past the end of the video). The image is written
    /// as PNG to the "Frozen frames" folder next to the project (tl.freeze.folder; the layer's color is baked in). One undo step.
    async Task<OverlayLayer> FreezeLayerFrame(OverlayLayer L, double seconds = 2)
    {
        if (L == null || L.Kind != LayerKind.Video || !_layers.Contains(L)) return null;
        if (LayerLocked(L)) { Toast(Loc.F("tl.track_locked_freeze", Tracks.Name(L.Track))); return null; }
        if (string.IsNullOrEmpty(L.VideoPath) || !File.Exists(L.VideoPath)) { Toast(Loc.T("sel.layer_video_missing")); return null; }
        double o = OutNow, shown = LayerLink.ShownEnd(L);
        if (o < L.Start + 0.02 || o > shown - 0.02) { Toast(Loc.T("tl.btn.playhead_not_on_video_layer")); return null; }
        Pause();
        string dir = Path.Combine(_projPath != null ? Path.GetDirectoryName(_projPath) : ProjDir, Loc.T("tl.freeze.folder"));
        string png = LayerLink.FreezePngPath(L, o, dir);
        BusyShow(Loc.T("tl.freeze.busy"), true);
        try
        {
            Directory.CreateDirectory(dir);
            // the frame on screen at that moment: the last frame with timestamp ≤ srcT (as in export; -ss gives the first ≥ frame)
            double fps = _vinfo.TryGetValue(L.VideoPath, out var vi) && vi?.Fps > 1 ? vi.Fps : 30;
            var args = LayerLink.FreezeFrameArgs(L, o, fps, png);   // shared code: cutline-cli layer-freeze does the same
            var r = await FF.Run(args, 0, null, CancellationToken.None);
            if (r.code != 0 || !File.Exists(png)) throw new Exception(string.IsNullOrWhiteSpace(r.err) ? Loc.T("tl.freeze.grab_failed") : r.err);
        }
        catch (Exception ex) { BusyHide(); await Ask(Loc.T("tl.freeze.failed"), ex.Message, Loc.T("common.ok"), null); return null; }
        BusyHide();
        if (!_layers.Contains(L)) return null;
        double tot = OutTotal;
        // what shifts: the layer's right piece (from o) and later layers on the same track; not past the end of the last video
        double d = LayerLink.FreezeRoom(_layers, L, o, seconds, tot);
        if (d < 0.1) { Toast(Loc.T("tl.freeze.no_room")); return null; }
        PushUndo(Loc.T("tl.undo.layer_frame_frozen"));
        var img = LayerLink.Freeze(_layers, L, o, d, tot, png, SplitLayer);
        AssignTracks();
        RebuildVisuals(); CleanupPlayers();
        RefreshLayerRows(); RefreshLayerBars(); UpdateOverlays(); UpdateVideoLayers();
        SelectLayer(img, false);
        Toast(Loc.F("tl.freeze.done", d));
        return img;
    }
}
