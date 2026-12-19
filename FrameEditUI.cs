using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace VideoEditor;

/// DD1 — direct editing WITH THE MOUSE in the preview (like CapCut).
/// Around the image of the selected main-track clip, the SAME frame as for layers (PreviewUI: _selBox, corner handles, rotate handle,
/// snap guides): drag = move (SegView.X/Y), corner = proportional scale (Zoom), top handle = free angle (SegView.Angle; Shift 15°).
/// A floating toolbar next to the frame (_frameBar): 90° left / right, mirror, fit / fill, crop, reset (for layers too).
/// DD fix 1: the bar never covers the handles (ChooseFrameBarRect: below, above, right / left as two vertical columns, the preview's edges).
/// Crop mode (_fc): crops the image of the selected clip or image / video layer (SegView.Crop*, OverlayLayer.Crop*); Enter / Done applies,
/// Esc cancels. Mouse events come from the single entry point in PreviewUI (PreviewPointerDown/Move/Up) with Point + ModifierKeys: tests call them directly.
/// Preview = export: placement lives in one place (ClipFrame.Rect / VisRect / Graph; Clips.ApplyClipFrame uses the same math).
public partial class MainWindow
{
    // ================================================================ main-track clip: coordinates
    /// Stabilization's 3% zoom in the preview (ToolsUI)
    double StabZ => VideoHost.RenderTransform is ScaleTransform st ? st.ScaleX : 1;
    bool HostFlipH => ChkFlipH.IsChecked == true;
    bool HostFlipV => ChkFlipV.IsChecked == true;
    bool HostMirrored => HostFlipH ^ HostFlipV;

    /// VideoHost point (the clip's output frame, unrotated) → OuterHost (stage canvas). Accounts for whole-video rotation / mirroring and the canvas position.
    Point HostToOuter(Point p)
    {
        double W = VideoHost.Width, H = VideoHost.Height, z = StabZ;
        double x = (p.X - W / 2) * z, y = (p.Y - H / 2) * z;
        if (HostFlipH) x = -x;
        if (HostFlipV) y = -y;
        double a = _rot * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        var o = _cropEdit ? new Point() : LayerCanvasRect().TopLeft;
        return new Point(x * c - y * s + FullW / 2 - o.X, x * s + y * c + FullH / 2 - o.Y);
    }

    /// A displacement in OuterHost → displacement in VideoHost (the clip's frame)
    Vector OuterToHostVec(Vector d)
    {
        double a = -_rot * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a), z = StabZ;
        double x = d.X * c - d.Y * s, y = d.X * s + d.Y * c;
        if (HostFlipH) x = -x;
        if (HostFlipV) y = -y;
        return new Vector(x / z, y / z);
    }

    /// Size of the part's clip and the effective edge mode (same inputs as ClipFrame)
    (double sw, double sh, double W, double H, string mode) ClipDims(int i, SegView v)
    {
        double W = VideoHost.Width, H = VideoHost.Height;
        var c = ClipOfSeg(i);
        double sw = c?.Info?.Width ?? 0, sh = c?.Info?.Height ?? 0;
        if (sw <= 0 || sh <= 0) { sw = W; sh = H; }
        return (sw, sh, W, H, ClipFrame.Mode(v, _clipFill, sw, sh, W, H));
    }

    /// Rotated box of the part's image in the preview (OuterHost): the visible region (full: the uncropped image)
    LGeo? ClipGeo(int i, SegView v, bool full = false)
    {
        if (i < 0 || i >= _segs.Count) return null;
        var (sw, sh, W, H, mode) = ClipDims(i, v);
        if (!(W > 0) || !(H > 0)) return null;
        bool identity = ClipFrame.Identity(v, sw, sh, W, H);
        var r = identity ? (0, 0, (int)W, (int)H) : full ? ClipFrame.Rect(sw, sh, W, H, v, mode) : ClipFrame.VisRect(sw, sh, W, H, v, mode);
        double ang = identity ? 0 : SegView.NormAngle(v?.Angle ?? 0);
        var C = HostToOuter(new Point(r.Item1 + r.Item3 / 2.0, r.Item2 + r.Item4 / 2.0));
        double z = StabZ;
        return new LGeo(C, r.Item3 * z, r.Item4 * z, (HostMirrored ? -ang : ang) + _rot);
    }

    /// Center of the visible region, in the clip's frame (VideoHost)
    Point VisCenterHost(int i, SegView v)
    {
        var (sw, sh, W, H, mode) = ClipDims(i, v);
        var r = ClipFrame.VisRect(sw, sh, W, H, v, mode);
        return new Point(r.x + r.w / 2.0, r.y + r.h / 2.0);
    }

    /// The main-track part whose frame is shown in the preview: selected, and the preview frame is its own (playhead in that part or clip). −1: none
    int FrameClipSeg()
    {
        if (!_loaded || _playing || _cropEdit || _fc != FcKind.None || _selKind != SelKind.Seg) return -1;
        var segs = SelectedSegs();
        if (segs.Count == 0) return -1;
        var fs = FrameSeg();
        int i = fs == null ? -1 : _segs.IndexOf(fs);
        return segs.Contains(i) ? i : -1;
    }

    // ================================================================ main-track clip: dragging (move / scale / rotate)
    enum CfDrag { None, Move, Scale, Rotate }
    CfDrag _cfDrag;
    bool _cfBegun;
    Point _cfP0, _cfC0;
    List<int> _cfSegs = new();
    int _cfSeg = -1;
    SegView _cfV0;
    double _cfD0, _cfA0;
    /// Whose handles these are: 1 layer, 2 main-track clip
    int _handlesFor;

    /// Pressed on the video in the preview (no layer): the part at the playhead is selected and a move starts. false: outside the video (empty)
    bool ClipAtPointerDown(Point p, ModifierKeys mods)
    {
        if (_playing || !_loaded) return false;
        int i = FrameClipSeg();
        if (i < 0)
        {
            int at = SegOps.IndexAt(_segs, _pos);
            var fs = FrameSeg();
            if (at < 0 || fs == null || _segs.IndexOf(fs) != at) return false;
            i = at;
        }
        if (ClipGeo(i, _segs[i].View) is not LGeo g || !g.Contains(p)) return false;
        if (_selKind != SelKind.Seg || !SelectedSegs().Contains(i)) { SelectSegs(new[] { i }, i); UpdateOverlays(); }
        return ClipPointerDown(p, CfDrag.Move, i);
    }

    /// The main-track part visible at point p in the preview (the one at the playhead; −1 if outside the video)
    int PreviewClipAt(Point p)
    {
        if (_playing || !_loaded) return -1;
        int at = SegOps.IndexAt(_segs, _pos);
        var fs = FrameSeg();
        if (at < 0 || fs == null || _segs.IndexOf(fs) != at) return -1;
        return ClipGeo(at, _segs[at].View) is LGeo g && g.Contains(p) ? at : -1;
    }

    /// Starts a drag from the clip's frame (kind: move / corner = scale / rotate). Tests can call it directly.
    bool ClipPointerDown(Point p, CfDrag kind, int i)
    {
        if (i < 0 || i >= _segs.Count || ClipGeo(i, _segs[i].View) is not LGeo g) return false;
        _cfDrag = kind; _cfBegun = false; _cfP0 = p; _cfSeg = i;
        _cfSegs = SelectedSegs();
        if (!_cfSegs.Contains(i)) _cfSegs = new() { i };
        _cfV0 = (_segs[i].View ?? new SegView()).Copy();
        _cfC0 = g.C;
        _cfD0 = Math.Max(1, (p - g.C).Length);
        _cfA0 = Math.Atan2(p.Y - g.C.Y, p.X - g.C.X) * 180 / Math.PI;
        if (kind == CfDrag.Move) PrepareClipSnap(g);
        return true;
    }

    /// Snapping while moving a clip: canvas edges / center (with a canvas with edges also the video area) and visible layers
    void PrepareClipSnap(LGeo g)
    {
        double W = OW, H = OH;
        var xs = new List<double> { 0, W / 2, W }; var ys = new List<double> { 0, H / 2, H };
        if (CanvasOn)
        {
            var v = VideoRect(); var lc = LayerCanvasRect();
            double vx = v.X - lc.X, vy = v.Y - lc.Y;
            xs.AddRange(new[] { vx, vx + v.Width / 2, vx + v.Width }); ys.AddRange(new[] { vy, vy + v.Height / 2, vy + v.Height });
        }
        foreach (var o in _layers)
        {
            if (!_geo.TryGetValue(o, out var lg) || !_vis.TryGetValue(o, out var el) || el.Visibility != Visibility.Visible) continue;
            var b = lg.Bounds;
            xs.Add(b.Left); xs.Add(b.X + b.Width / 2); xs.Add(b.Right);
            ys.Add(b.Top); ys.Add(b.Y + b.Height / 2); ys.Add(b.Bottom);
        }
        _snapCandX = xs.ToArray(); _snapCandY = ys.ToArray();
        var bb = g.Bounds;
        _snapOffX = new[] { bb.Left - g.C.X, 0, bb.Right - g.C.X };
        _snapOffY = new[] { bb.Top - g.C.Y, 0, bb.Bottom - g.C.Y };
    }

    void ClipPointerMove(Point p, ModifierKeys mods)
    {
        if (_cfDrag == CfDrag.None || _cfSeg < 0 || _cfSeg >= _segs.Count) return;
        if (!_cfBegun)
        {
            if (_cfDrag == CfDrag.Move && (p - _cfP0).Length * _pvScale < 2) return;   // just a click: no undo step is opened
            if (MainLocked) { _cfDrag = CfDrag.None; Toast(Loc.T("frame.main_locked")); return; }
            _cfBegun = true;
            string who = SegsWho(_cfSegs);
            PushUndo(Loc.F(_cfDrag switch { CfDrag.Move => "frame.undo_seg_moved", CfDrag.Scale => "frame.undo_seg_scale", _ => "frame.undo_seg_rotated" }, who));
        }
        var v = _cfV0.Copy();
        double W = VideoHost.Width, H = VideoHost.Height;
        string tip;
        switch (_cfDrag)
        {
            case CfDrag.Move:
            {
                var (ex, ey) = SnapLayerCenter(_cfC0.X + (p.X - _cfP0.X), _cfC0.Y + (p.Y - _cfP0.Y), mods);
                var dh = OuterToHostVec(new Vector(ex - _cfC0.X, ey - _cfC0.Y));
                v.X = Math.Clamp(_cfV0.X + dh.X / W, -1, 1);
                v.Y = Math.Clamp(_cfV0.Y + dh.Y / H, -1, 1);
                tip = $"X {v.X * 100:+0;−0;0} · Y {v.Y * 100:+0;−0;0}";
                break;
            }
            case CfDrag.Scale:
            {
                double z = Math.Clamp(_cfV0.Zoom * (p - _cfC0).Length / _cfD0, 0.1, 5);
                if (mods.HasFlag(ModifierKeys.Shift)) z = Math.Clamp(Math.Round(z * 20) / 20, 0.1, 5);   // 5% steps
                else if (Math.Abs(z - 1) < 0.015) z = 1;                                                  // slight snap to 100%
                v.Zoom = z;
                KeepVisCenter(_cfSeg, _cfV0, v);
                tip = Loc.F("frame.tip_pct", z * 100);
                break;
            }
            default:
            {
                double a = Math.Atan2(p.Y - _cfC0.Y, p.X - _cfC0.X) * 180 / Math.PI, d = a - _cfA0;
                if (HostMirrored) d = -d;
                int r90 = SegView.NormRot(v.Rot);
                double tot = r90 + _cfV0.Angle + d;
                if (mods.HasFlag(ModifierKeys.Shift)) tot = Math.Round(tot / 15) * 15;
                else if (!mods.HasFlag(ModifierKeys.Alt)) { double n = Math.Round(tot / 90) * 90; if (Math.Abs(tot - n) < 3) tot = n; }   // snaps to 0 / 90 / 180
                v.Angle = Math.Round(SegView.NormAngle(tot - r90), 2);
                if (Math.Abs(v.Angle) < 1e-9) v.Angle = 0;
                tip = $"{SegView.NormAngle(r90 + v.Angle):0.#}°";
                break;
            }
        }
        foreach (var k in _cfSegs)
        {
            if (k == _cfSeg) { _segs[k].View = SegView.OrNull(v); continue; }
            var n = (_segs[k].View ?? new SegView()).Copy();
            if (_cfDrag == CfDrag.Rotate) n.Angle = v.Angle;
            else { n.X = v.X; n.Y = v.Y; if (_cfDrag == CfDrag.Scale) n.Zoom = v.Zoom; }
            _segs[k].View = SegView.OrNull(n);
        }
        _frameSig = null; ApplyClipFrame();
        UpdateClipValues();
        UpdateLayerAdorners();
        ShowFrameTip(tip);
    }

    /// On a cropped clip, keep the visible region's center in place when the scale changes (CapCut: scale from the visible box's center)
    void KeepVisCenter(int i, SegView v0, SegView v)
    {
        if (!v.HasCrop) return;
        var c0 = VisCenterHost(i, v0); var c1 = VisCenterHost(i, v);
        double W = Math.Max(1, VideoHost.Width), H = Math.Max(1, VideoHost.Height);
        v.X = Math.Clamp(v.X + (c0.X - c1.X) / W, -1, 1);
        v.Y = Math.Clamp(v.Y + (c0.Y - c1.Y) / H, -1, 1);
    }

    bool ClipPointerUp()
    {
        if (_cfDrag == CfDrag.None) return false;
        bool begun = _cfBegun;
        _cfDrag = CfDrag.None; _cfBegun = false;
        HideGuides(); HideFrameTip();
        if (begun) { UpdateUndoButtons(); UpdateClipValues(); UpdateTitle(); UpdateExportNote(); TL.Refresh(); }
        UpdateOverlays();
        return true;
    }

    // ================================================================ floating toolbar (next to the frame; never covers the handles)
    Border _frameBar, _frameTipB;
    TextBlock _frameTip;
    /// Horizontal layout (below / above the frame) and vertical layout (right / left of it, two columns)
    StackPanel _frameBarSp;
    System.Windows.Controls.Primitives.UniformGrid _frameBarGrid;
    readonly List<UIElement> _fbItems = new();
    bool _frameBarVert;
    Size _fbSizeH, _fbSizeV;
    string _frameBarKey;
    readonly Dictionary<string, Button> _fbBtns = new();
    /// DD fix 1: the bar's last position (Stage coordinates) and whether it touches a handle (tests: FrameBarClearOfHandles)
    Rect _frameBarRect = Rect.Empty;
    bool _frameBarOverlap;

    void InitFrameEdit()
    {
        var host = (Grid)PreviewBorder.Child;
        _frameBarSp = new StackPanel { Orientation = Orientation.Horizontal };
        _frameBarGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        _frameBar = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x1D, 0x20, 0x27)), BorderBrush = (Brush)FindResource("AccentSoft"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(4, 3, 4, 3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed, Child = _frameBarSp, Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = 0.5, Color = Colors.Black },
        };
        // if in the last-resort placement the bar lands on a handle, the handle wins (so it can still be scaled from below)
        _frameBar.PreviewMouseLeftButtonDown += (s, e) =>
        {
            var p = e.GetPosition(OuterHost);
            if (HandleAt(p) >= 0 && PreviewPointerDown(p, Keyboard.Modifiers, e.ClickCount)) { Stage.CaptureMouse(); e.Handled = true; }
        };
        _frameBar.MouseLeftButtonDown += (s, e) => e.Handled = true;   // a click on the bar must not reach the preview (no deselect / no playback)
        _frameBar.MouseLeftButtonUp += (s, e) => e.Handled = true;
        host.Children.Add(_frameBar);
        _frameTip = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
        _frameTipB = new Border
        {
            Background = (Brush)FindResource("Accent"), CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 3, 9, 4), Child = _frameTip, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed,
        };
        host.Children.Add(_frameTipB);
        BuildFcBar();
        BuildOffChip(host);
    }

    // ================================================================ DD fix 2: selected item is outside the playhead
    // Nothing happened for a user who clicked a layer / part and pressed Split (Split dimmed, reason only in the tooltip; no clip frame at all).
    // Now: (1) clicking in the timeline moves the playhead to the click if it was outside (PlayheadIntoSelection), (2) if it is still outside
    // (clicked the ghost in the preview, the playhead moved later…) a chip appears below the preview: "Playhead outside the layer · Bring playhead".
    Border _offChip;
    TextBlock _offChipText;

    void BuildOffChip(Grid host)
    {
        var amber = new SolidColorBrush(Color.FromRgb(0xF5, 0xB0, 0x4C));
        _offChipText = new TextBlock { FontSize = 12.5, Foreground = amber, VerticalAlignment = VerticalAlignment.Center };
        var go = new Border
        {
            Background = (Brush)FindResource("Accent"), CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 3, 9, 4), Margin = new Thickness(10, 0, 0, 0),
            Child = new TextBlock { Text = Loc.T("frame.offchip_go"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
        };
        _offChip = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x2A, 0x21, 0x14)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x90, 0xF5, 0xB0, 0x4C)), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 4, 5, 4), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 12), Cursor = Cursors.Hand, Visibility = Visibility.Collapsed,
            ToolTip = Loc.T("frame.offchip_tip"),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { new TextBlock { Text = "\uE7BA", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 13, Foreground = amber, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) }, _offChipText, go },
            },
        };
        _offChip.MouseLeftButtonDown += (s, e) => { e.Handled = true; OffPlayGo(); };
        _offChip.MouseLeftButtonUp += (s, e) => e.Handled = true;
        host.Children.Add(_offChip);
    }

    /// Output range of the single selected item (layer: its visible duration; part). null: no selection / music / subtitle / multiple parts
    (double a, double b)? SelRangeOut()
    {
        if (!_loaded) return null;
        if (_selKind == SelKind.Layer && _selLayer != null && _layers.Contains(_selLayer)) return (_selLayer.Start, Math.Max(_selLayer.Start, Math.Min(_selLayer.End, LayerLink.ShownEnd(_selLayer))));
        if (_selKind == SelKind.Seg && _sel >= 0 && _sel < _segs.Count) return SegOutRange(_sel);
        return null;
    }

    /// Whether the playhead is over the selected item (by Split's rule: 0.05 s inside the edge). True if nothing is selected.
    bool PlayheadInSelection()
    {
        if (SelRangeOut() is not (double a, double b)) return true;
        double o = OutNow, e = Math.Min(0.05, (b - a) / 4);
        return o > a + e && o < b - e;
    }

    /// An item was clicked in the timeline (t: source second): if the playhead is outside the item it moves to the click (kept inside the item).
    /// Does nothing while playing or during Ctrl / Shift multi-selection.
    void PlayheadIntoSelection(double t, ModifierKeys mods)
    {
        if (!_loaded || _playing || (mods & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;
        if (SelRangeOut() is not (double a, double b) || PlayheadInSelection()) return;
        double e = Math.Min(0.06, (b - a) / 2);
        double o = Math.Clamp(SrcToOut(t), a + e, b - e);
        Seek(SegOps.SrcTime(_segs, o, _g, true));
        UpdateTlInline(); UpdateOverlays();
    }

    /// "Bring playhead": moves the playhead to the middle of the selected item
    void OffPlayGo()
    {
        if (SelRangeOut() is not (double a, double b)) return;
        if (_playing) Pause();
        Seek(SegOps.SrcTime(_segs, (a + b) / 2, _g, true));
        UpdateTlInline(); UpdateOverlays();
    }

    /// Every frame (UpdateOverlays): show / hide the chip
    void UpdateOffChip()
    {
        if (_offChip == null) return;
        // only while the selected item is not visible in the preview (layer: ghost; part: no frame). A playhead at a cut point (after a split, the start
        // of the right part) does not count as "outside": the item is visible there
        bool off = false;
        if (_selKind == SelKind.Layer && _selLayer != null && _layers.Contains(_selLayer))
        {
            double o = OutNow;
            off = LayerShown(_selLayer) && (o < _selLayer.Start - 1e-3 || o > LayerLink.ShownEnd(_selLayer) + 1e-3);
        }
        else if (_selKind == SelKind.Seg && _sel >= 0 && _sel < _segs.Count) off = FrameClipSeg() < 0;
        bool show = off && _loaded && !_playing && !_cropEdit && _fc == FcKind.None && _dragL == null && _cfDrag == CfDrag.None;
        if (show)
        {
            string t = _selKind == SelKind.Layer ? Loc.T("frame.offchip_layer") : _selSegs.Count > 1 ? Loc.T("frame.offchip_segs") : Loc.F("frame.offchip_seg", _sel + 1);
            if (_offChipText.Text != t) _offChipText.Text = t;
        }
        var v = show ? Visibility.Visible : Visibility.Collapsed;
        if (_offChip.Visibility != v) _offChip.Visibility = v;
    }

    /// The chip's box in the preview (Stage); empty if hidden (the bar is not placed over it)
    Rect OffChipRect()
    {
        if (_offChip == null || _offChip.Visibility != Visibility.Visible) return Rect.Empty;
        _offChip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var d = _offChip.DesiredSize;
        double sw = Stage.ActualWidth, sh = Stage.ActualHeight;
        return new Rect((sw - d.Width) / 2, sh - 12 - d.Height, d.Width, d.Height);
    }

    /// Bar button: icon + short name below it (DD fix 1: mirroring has its name too)
    Button FbCap(string key, string glyph, string cap, string tip, Action a, Transform iconXf = null)
    {
        var ic = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center };
        if (iconXf != null) { ic.RenderTransformOrigin = new Point(0.5, 0.5); ic.RenderTransform = iconXf; }
        var b = new Button
        {
            Style = (Style)FindResource("GhostButton"), Height = 42, MinWidth = 44, Padding = new Thickness(6, 0, 6, 0), ToolTip = tip, Focusable = false, Margin = new Thickness(1),
            Foreground = (Brush)FindResource("Text"), HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = new StackPanel { Children = { ic, new TextBlock { Text = cap, FontSize = 10.5, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center } } },
        };
        b.Click += (s, e) => { a(); e.Handled = true; };
        _fbBtns[key] = b;
        return b;
    }

    UIElement FbSep() => new Border { Width = 1, Height = 28, Background = (Brush)FindResource("Bg4"), Margin = new Thickness(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center };

    /// Bar contents: clip (rotate, mirror, fit / fill, crop, reset) or layer (rotate; for image / video fit / fill, crop; reset)
    void BuildFrameBar(string key, OverlayLayer L)
    {
        if (_frameBarKey == key) return;
        _frameBarKey = key;
        _fbItems.Clear(); _fbBtns.Clear();
        var mirror = new ScaleTransform(-1, 1);
        if (L == null)
        {
            _fbItems.Add(FbCap("rotl", "\uE7AD", Loc.T("frame.rot_left"), Loc.T("frame.rot_left_fb_tip"), () => RotateSegs(SelectedSegs(), -90), mirror));
            _fbItems.Add(FbCap("rotr", "\uE7AD", Loc.T("frame.rot_right"), Loc.T("frame.rot_right_fb_tip"), () => RotateSegs(SelectedSegs(), 90)));
            _fbItems.Add(FbCap("fliph", "\uE8AB", Loc.T("frame.flip_h"), Loc.T("frame.flip_h_tip"), () => FlipSegs(SelectedSegs(), true)));
            _fbItems.Add(FbCap("flipv", "\uE8AB", Loc.T("frame.flip_v"), Loc.T("frame.flip_v_tip"), () => FlipSegs(SelectedSegs(), false), new RotateTransform(90)));
            _fbItems.Add(FbSep());
            // DD fix 2: same name as the edge row in Basic (Fill / Black edges / Blurred edges): the bar applies the project's edge choice
            string edge = FitEdge == "black" ? Loc.T("frame.fill.black") : Loc.T("frame.fill.blur");
            _fbItems.Add(FbCap("fit", "\uE9A6", edge, Loc.F("frame.fit_clip_tip", edge), () => FitSegs(SelectedSegs(), false)));
            _fbItems.Add(FbCap("fill", "\uE740", Loc.T("frame.fill.crop"), Loc.T("frame.fill_clip_tip"), () => FitSegs(SelectedSegs(), true)));
            _fbItems.Add(FbSep());
            _fbItems.Add(FbCap("crop", "\uE7A8", Loc.T("frame.crop"), Loc.F("frame.crop_clip_tip", KeyOf("crop")), () => TglCrop.IsChecked = true));
            _fbItems.Add(FbCap("reset", "\uE72C", Loc.T("common.reset"), Loc.T("frame.reset_clip_fb_tip"), () => ResetSegsView(SelectedSegs())));
        }
        else
        {
            _fbItems.Add(FbCap("rotl", "\uE7AD", Loc.T("frame.rot_left"), Loc.T("frame.rot_left_fb_tip"), () => RotateLayers90(-90), mirror));
            _fbItems.Add(FbCap("rotr", "\uE7AD", Loc.T("frame.rot_right"), Loc.T("frame.rot_right_fb_tip"), () => RotateLayers90(90)));
            if (L.Maskable)
            {
                _fbItems.Add(FbSep());
                _fbItems.Add(FbCap("fit", "\uE9A6", Loc.T("frame.fit_layer"), Loc.T("frame.fit_layer_tip"), () => { if (_selLayer != null) FitLayerToCanvas(_selLayer, false); }));
                _fbItems.Add(FbCap("fill", "\uE740", Loc.T("frame.fill.crop"), Loc.T("frame.fill_layer_tip"), () => { if (_selLayer != null) FitLayerToCanvas(_selLayer, true); }));
                _fbItems.Add(FbSep());
                _fbItems.Add(FbCap("crop", "\uE7A8", Loc.T("frame.crop"), Loc.F("frame.crop_layer_tip", KeyOf("crop")), () => TglCrop.IsChecked = true));
            }
            _fbItems.Add(FbCap("reset", "\uE72C", Loc.T("common.reset"), Loc.T("frame.reset_layer_fb_tip"), () => { if (_selLayer != null) ResetLayerTransform(_selLayer); }));
        }
        _fbSizeV = MeasureFrameBar(true);
        _fbSizeH = MeasureFrameBar(false);
    }

    /// Lays the buttons out horizontally (one row with separators) or vertically (two columns, no separators)
    void LayoutFrameBar(bool vert)
    {
        _frameBarSp.Children.Clear(); _frameBarGrid.Children.Clear();
        foreach (var e in _fbItems)
            if (!vert) _frameBarSp.Children.Add(e);
            else if (e is Button) _frameBarGrid.Children.Add(e);
        _frameBar.Child = vert ? _frameBarGrid : _frameBarSp;
        _frameBarVert = vert;
    }

    /// The bar's size in that layout (including border and padding)
    Size MeasureFrameBar(bool vert)
    {
        LayoutFrameBar(vert);
        var p = (UIElement)_frameBar.Child;
        p.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var pad = _frameBar.Padding; var bt = _frameBar.BorderThickness;
        return new Size(Math.Ceiling(p.DesiredSize.Width + pad.Left + pad.Right + bt.Left + bt.Right), Math.Ceiling(p.DesiredSize.Height + pad.Top + pad.Bottom + bt.Top + bt.Bottom));
    }

    /// On-screen (Stage) boxes of the handles: 4 corners + rotate, with grab margin
    List<Rect> FrameHandleRects()
    {
        var l = new List<Rect>();
        if (!_handlesShown) return l;
        double s = _pvScale;
        for (int i = 0; i < 5; i++)
        {
            var p = new Point(_pvOrigin.X + _handlePts[i].X * s, _pvOrigin.Y + _handlePts[i].Y * s);
            double r = i == 4 ? 15 : 12;
            l.Add(new Rect(p.X - r, p.Y - r, 2 * r, 2 * r));
        }
        return l;
    }

    /// Test: the bar is visible and touches no handle
    bool FrameBarClearOfHandles() => _frameBar != null && _frameBar.Visibility == Visibility.Visible && !_frameBarRect.IsEmpty
        && FrameHandleRects().All(h => !h.IntersectsWith(_frameBarRect));

    /// DD fix 1: the bar's position. In order: below the frame, above it (horizontal), right, left (vertical, two columns), the preview's bottom / top edge,
    /// right / left edge. The first candidate that fits the preview and touches no handle; if none, the one covering least (the handle still grabs: InitFrameEdit).
    static (Rect r, bool vert, bool overlap) ChooseFrameBarRect(Rect fr, List<Rect> handles, Size h, Size v, double sw, double sh)
    {
        const double M = 6, G = 14;
        double cx = (fr.Left + fr.Right) / 2, cy = (fr.Top + fr.Bottom) / 2;
        double CX(double w) => Math.Clamp(cx - w / 2, M, Math.Max(M, sw - w - M));
        double CY(double hh) => Math.Clamp(cy - hh / 2, M, Math.Max(M, sh - hh - M));
        var c = new List<(Rect r, bool vert)>
        {
            (new Rect(CX(h.Width), fr.Bottom + G, h.Width, h.Height), false),
            (new Rect(CX(h.Width), fr.Top - h.Height - 40, h.Width, h.Height), false),   // above the rotate handle too
            (new Rect(fr.Right + G, CY(v.Height), v.Width, v.Height), true),
            (new Rect(fr.Left - G - v.Width, CY(v.Height), v.Width, v.Height), true),
            (new Rect(CX(h.Width), sh - h.Height - M, h.Width, h.Height), false),
            (new Rect(CX(h.Width), M, h.Width, h.Height), false),
            (new Rect(sw - v.Width - M, CY(v.Height), v.Width, v.Height), true),
            (new Rect(M, CY(v.Height), v.Width, v.Height), true),
            (new Rect(M, sh - h.Height - M, h.Width, h.Height), false),
            (new Rect(Math.Max(M, sw - h.Width - M), sh - h.Height - M, h.Width, h.Height), false),
        };
        bool Fits(Rect r) => r.Left >= M - 0.5 && r.Top >= M - 0.5 && r.Right <= sw - M + 0.5 && r.Bottom <= sh - M + 0.5;
        double Over(Rect r) => handles.Sum(x => { var i = Rect.Intersect(r, x); return i.IsEmpty ? 0 : i.Width * i.Height; });
        foreach (var (r, vt) in c) if (Fits(r) && Over(r) <= 0) return (r, vt, false);
        var fit = c.Where(x => Fits(x.r)).ToList();
        var best = (fit.Count > 0 ? fit : c.Take(1)).OrderBy(x => Over(x.r)).First();
        return (best.r, best.vert, Over(best.r) > 0);
    }

    /// Places the bar next to the frame (bounding box in OuterHost); never over the handles (if no room, where it covers least)
    void PlaceFrameBar(Rect outerBounds, bool clip, OverlayLayer L)
    {
        if (_frameBar == null) return;
        if (_cfDrag != CfDrag.None || _dragL != null) { _frameBar.Visibility = Visibility.Collapsed; return; }
        BuildFrameBar(clip ? "clip:" + FitEdge : "layer:" + (L?.Maskable == true ? "m" : "t"), clip ? null : L);
        if (clip) MarkFitButtons();
        _frameBar.Visibility = Visibility.Visible;
        double s = _pvScale, sw = Stage.ActualWidth, sh = Stage.ActualHeight;
        var fr = new Rect(new Point(_pvOrigin.X + outerBounds.Left * s, _pvOrigin.Y + outerBounds.Top * s), new Point(_pvOrigin.X + outerBounds.Right * s, _pvOrigin.Y + outerBounds.Bottom * s));
        var avoid = FrameHandleRects();
        if (OffChipRect() is { IsEmpty: false } oc) avoid.Add(oc);   // DD fix 2: does not cover the "Bring playhead" chip either
        var (r, vert, over) = ChooseFrameBarRect(fr, avoid, _fbSizeH, _fbSizeV, sw, sh);
        if (vert != _frameBarVert || _frameBar.Child != (vert ? (UIElement)_frameBarGrid : _frameBarSp)) LayoutFrameBar(vert);
        _frameBar.Margin = new Thickness(r.X, r.Y, 0, 0);
        _frameBarRect = r; _frameBarOverlap = over;
    }

    void MarkFitButtons()
    {
        var segs = SelectedSegs();
        if (segs.Count == 0 || !_fbBtns.TryGetValue("fit", out var fb) || !_fbBtns.TryGetValue("fill", out var fl)) return;
        var modes = segs.Select(FillOfSeg).Distinct().ToList();
        bool plain = segs.All(i => { var v = _segs[i].View; return v == null || (Math.Abs(v.Zoom - 1) < 1e-6 && Math.Abs(v.X) < 1e-6 && Math.Abs(v.Y) < 1e-6); });
        void M(Button b, bool on) { b.Foreground = on ? (Brush)FindResource("AccentHover") : (Brush)FindResource("Text"); b.Background = on ? (Brush)FindResource("AccentSoft") : Brushes.Transparent; }
        M(fl, plain && modes.Count == 1 && modes[0] == "crop");
        M(fb, plain && modes.Count == 1 && modes[0] == FitEdge);
    }

    /// The edge applied by the bar's edge button (the project's choice; blurred if it is fill)
    string FitEdge => _clipFill is "black" or "blur" ? _clipFill : "blur";

    void ShowFrameTip(string t)
    {
        if (_frameTipB == null) return;
        _frameTip.Text = t;
        _frameTipB.Visibility = Visibility.Visible;
        if (_frameBar != null) _frameBar.Visibility = Visibility.Collapsed;
        // below the frame being dragged
        var b = Rect.Empty;
        if (_handlesShown) for (int i = 0; i < 5; i++) b.Union(_handlePts[i]);
        if (b.IsEmpty) return;
        _frameTipB.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double s = _pvScale, w = _frameTipB.DesiredSize.Width - _frameTipB.Margin.Left;
        double x = Math.Clamp(_pvOrigin.X + (b.Left + b.Right) / 2 * s - w / 2, 6, Math.Max(6, Stage.ActualWidth - w - 6));
        double y = Math.Min(_pvOrigin.Y + b.Bottom * s + 14, Stage.ActualHeight - 30);
        _frameTipB.Margin = new Thickness(x, y, 0, 0);
    }

    void HideFrameTip() { if (_frameTipB != null) _frameTipB.Visibility = Visibility.Collapsed; }

    void HideFrameBar() { if (_frameBar != null) _frameBar.Visibility = Visibility.Collapsed; }

    /// Fit (fill: false; blurred / black edges) or Fill (true): scale 100%, centered; angle and crop are kept. Single undo step.
    void FitSegs(List<int> segs, bool fill)
    {
        string f = fill ? "crop" : FitEdge;
        string n = fill ? Loc.T("frame.fill.crop") : f == "black" ? Loc.T("frame.fill.black") : Loc.T("frame.fill.blur");
        SetSegsView(segs, SegsLabel(segs, Loc.T("frame.what.view")) + ": " + Loc.Lower(n), v => { v.Fill = f; v.Zoom = 1; v.X = 0; v.Y = 0; return v; }, null, n);
    }

    /// Rotates the selected layers by 90° (angle −180…180). Single undo step; on a keyframed layer, at the current keyframe.
    void RotateLayers90(int deg)
    {
        var list = SelectedLayers().Where(l => !LayerLocked(l)).ToList();
        if (list.Count == 0) { if (_selLayers.Count > 0) Toast(Loc.T("frame.layer_track_locked")); return; }
        PushUndo(deg < 0 ? Loc.T("frame.undo_layer_rot_left") : Loc.T("frame.undo_layer_rot_right"));
        foreach (var L in list) { L.Rotation = SegView.NormAngle(Math.Round(L.Rotation / 90) * 90 + deg); AutoKey(L); }
        UpdateEditorFields(); UpdateOverlays();
    }

    // ================================================================ crop mode: the clip's or layer's image
    enum FcKind { None, Clip, Layer }
    FcKind _fc;
    List<int> _fcSegs = new();
    int _fcSeg = -1;
    Dictionary<int, SegView> _fcViews0 = new();
    OverlayLayer _fcL, _fcL0;
    /// Crop fractions (in the target's own axes: for a clip the rotated / mirrored image, for a layer the source)
    double _fcl, _fct, _fcr, _fcb;
    double _fcl0, _fct0, _fcr0, _fcb0;
    int _fcDrag = -1;           // 0-7 handle (clockwise from top-left), 8 = move the frame
    Point _fcP0;
    Rect _fcR0;
    Canvas _fcHost;
    Path _fcDim;
    Rectangle _fcFrame;
    readonly Line[] _fcThirds = new Line[4];
    readonly Rectangle[] _fcHandles = new Rectangle[8];
    UIElement _cropBarMain, _fcBarUi;
    TextBlock _fcBarTitle, _fcBarSize;
    bool _fcClipBounds0 = true, _fcCanvasBounds0 = true;

    void BuildFcBar()
    {
        _fcHost = new Canvas { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        _fcDim = new Path { Fill = new SolidColorBrush(Color.FromArgb(0xA8, 0, 0, 0)) };
        _fcFrame = new Rectangle { Stroke = Brushes.White };
        _fcHost.Children.Add(_fcDim);
        _fcHost.Children.Add(_fcFrame);
        for (int i = 0; i < 4; i++) { _fcThirds[i] = new Line { Stroke = new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)) }; _fcHost.Children.Add(_fcThirds[i]); }
        for (int i = 0; i < 8; i++) { _fcHandles[i] = new Rectangle { Fill = Brushes.White, Stroke = (Brush)FindResource("Accent") }; _fcHost.Children.Add(_fcHandles[i]); }
        AdornCanvas.Children.Add(_fcHost);

        var wp = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        _fcBarTitle = new TextBlock { Text = Loc.T("frame.crop"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0) };
        wp.Children.Add(_fcBarTitle);
        _fcBarSize = new TextBlock { Foreground = (Brush)FindResource("TextDim"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        wp.Children.Add(_fcBarSize);
        Button B(string t, string tip, Action a, string style = null)
        {
            var b = new Button { Content = t, Height = 28, FontSize = 12, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 4, 0), ToolTip = tip, Focusable = false };
            if (style != null) b.Style = (Style)FindResource(style);
            b.Click += (s, e) => a();
            wp.Children.Add(b);
            return b;
        }
        B(Loc.T("common.reset"), Loc.T("crop.remove_crop_tip"), () => { _fcl = _fct = _fcr = _fcb = 0; UpdateFcAdorner(); });
        B(Loc.T("common.cancel"), Loc.T("crop.cancel_tip"), () => EndFrameCrop(false));
        B(Loc.T("crop.done"), Loc.T("frame.crop_apply_tip"), () => EndFrameCrop(true), "AccentButton");
        _fcBarUi = wp;
    }

    bool FrameCropTarget => (_selKind == SelKind.Seg && SelectedSegs().Count > 0) || (_selKind == SelKind.Layer && _selLayer != null);

    /// Crop button (toolbar, bar, C): crop mode for the selected main-track clip's image, or the selected image / video layer's image.
    /// true: mode opened (or a notice was shown); false: no target (framing of the whole video)
    bool BeginFrameCrop()
    {
        if (_fc != FcKind.None) return true;
        if (_selKind == SelKind.Layer && _selLayer != null)
        {
            var L = _selLayer;
            if (!L.Maskable) { Toast(Loc.T("frame.crop_text_layer")); return true; }
            if (LayerLocked(L)) { Toast(Loc.F("frame.track_locked", Tracks.Name(L.Track))); return true; }
            if (_playing) Pause();
            _fc = FcKind.Layer; _fcL = L; _fcL0 = L.Clone(); _fcL0.Frame = L.Frame;
            NormalizeLayerAspect(L);
            (_fcl, _fct, _fcr, _fcb) = OverlayRenderer.CropOf(L);
            SetLayerCropKeep(L, 0, 0, 0, 0);   // temporary: uncropped image, visible region in place
            RebuildVisual(L);
        }
        else if (_selKind == SelKind.Seg && SelectedSegs() is { Count: > 0 } segs)
        {
            if (MainLocked) { Toast(Loc.T("frame.main_locked")); return true; }
            if (_playing) Pause();
            int i = FrameClipSeg();
            if (i < 0)
            {
                i = segs.Contains(_sel) ? _sel : segs[0];
                Seek(Math.Min(_segs[i].End - 0.02, _segs[i].Start + 0.02));
            }
            _fc = FcKind.Clip; _fcSeg = i; _fcSegs = segs;
            _fcViews0 = segs.ToDictionary(k => k, k => _segs[k].View);
            (_fcl, _fct, _fcr, _fcb) = ClipFrame.CropOf(_segs[i].View);
            foreach (var k in segs)
            {
                if (_segs[k].View is not { } v) continue;
                var n = v.Copy(); n.CropL = n.CropT = n.CropR = n.CropB = 0;
                _segs[k].View = SegView.OrNull(n);
            }
            // show the whole uncropped clip (the part outside the frame too, under the off-canvas overlay)
            _fcClipBounds0 = VideoFrame.ClipToBounds; _fcCanvasBounds0 = VideoCanvas.ClipToBounds;
            VideoFrame.ClipToBounds = false; VideoCanvas.ClipToBounds = false;
            _frameSig = null; ApplyClipFrame();
        }
        else return false;
        (_fcl0, _fct0, _fcr0, _fcb0) = (_fcl, _fct, _fcr, _fcb);
        _cropBarMain ??= CropBar.Child;
        CropBar.Child = _fcBarUi;
        _fcBarTitle.Text = _fc == FcKind.Clip ? Loc.T("frame.crop_bar_clip") : Loc.T("frame.crop_bar_layer");
        CropBar.Visibility = Visibility.Visible;
        if (TglCrop.IsChecked != true) { _fcSync = true; TglCrop.IsChecked = true; _fcSync = false; }
        HideLayerAdorners();
        UpdateOverlays();
        UpdateFcAdorner();
        return true;
    }
    bool _fcSync;

    /// Leave crop mode: apply = Done / Enter (single undo step), otherwise Esc / Cancel (nothing changes)
    void EndFrameCrop(bool apply)
    {
        if (_fc == FcKind.None) return;
        var kind = _fc;
        var (l, t, r, b) = (_fcl, _fct, _fcr, _fcb);
        bool changed = Math.Abs(l - _fcl0) + Math.Abs(t - _fct0) + Math.Abs(r - _fcr0) + Math.Abs(b - _fcb0) > 1e-6;
        _fc = FcKind.None; _fcDrag = -1;
        _fcHost.Visibility = Visibility.Collapsed;
        CropBar.Visibility = Visibility.Collapsed;
        if (_cropBarMain != null) CropBar.Child = _cropBarMain;
        if (TglCrop.IsChecked == true) { _fcSync = true; TglCrop.IsChecked = false; _fcSync = false; }
        if (kind == FcKind.Clip)
        {
            VideoFrame.ClipToBounds = _fcClipBounds0; VideoCanvas.ClipToBounds = _fcCanvasBounds0;
            foreach (var (k, v) in _fcViews0) if (k < _segs.Count) _segs[k].View = v;
            if (apply && changed)
                SetSegsView(_fcSegs, SegsLabel(_fcSegs, Loc.T("frame.what.view_cropped")), v => { v.CropL = l; v.CropT = t; v.CropR = r; v.CropB = b; return v; }, null,
                    l + t + r + b < 1e-6 ? Loc.T("frame.crop_removed") : Loc.T("frame.clip_cropped"));
            else { _frameSig = null; ApplyClipFrame(); }
        }
        else if (_fcL != null)
        {
            var L = _fcL;
            var f0 = L.Frame;
            L.CopyFrom(_fcL0); L.Frame = f0;
            if (apply && changed && _layers.Contains(L))
            {
                PushUndo(Loc.T("frame.layer_cropped"));
                NormalizeLayerAspect(L);
                SetLayerCropKeep(L, l, t, r, b);
                Toast(l + t + r + b < 1e-6 ? Loc.T("frame.crop_removed") : Loc.T("frame.layer_cropped"));
            }
            if (_layers.Contains(L)) RebuildVisual(L);
            UpdateEditorFields();
        }
        _fcL = null; _fcL0 = null;
        UpdateUndoButtons();
        UpdateOverlays();
    }

    /// In crop mode: the image's uncropped box (OuterHost) and whether the box axes are mirrored relative to the target's axes
    (LGeo g, bool fx, bool fy)? FcGeo()
    {
        if (_fc == FcKind.Clip)
        {
            if (_fcSeg < 0 || _fcSeg >= _segs.Count || ClipGeo(_fcSeg, _segs[_fcSeg].View, true) is not LGeo g) return null;
            return (g, HostFlipH, HostFlipV);
        }
        if (_fc == FcKind.Layer && _fcL != null)
        {
            var L = _fcL;
            var (bw, bh) = OverlayRenderer.BoxSize(L);
            double k = OverlayRenderer.DesignK(OW, OH) * L.Scale;
            var o = LayerOrigin;
            return (new LGeo(new Point(L.X * OW + o.X, L.Y * OH + o.Y), bw * k, bh * k, L.Rotation), false, false);
        }
        return null;
    }

    /// Crop rectangle in the box's local coordinates (0…W, 0…H)
    Rect FcRectLocal(LGeo g, bool fx, bool fy)
    {
        double l = _fcl, t = _fct, r = _fcr, b = _fcb;
        if (fx) (l, r) = (r, l);
        if (fy) (t, b) = (b, t);
        return new Rect(l * g.W, t * g.H, Math.Max(1, g.W * (1 - l - r)), Math.Max(1, g.H * (1 - t - b)));
    }

    static Point ToLocal(LGeo g, Point p)
    {
        var v = p - g.C; double a = -g.Rot * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        return new Point(v.X * c - v.Y * s + g.W / 2, v.X * s + v.Y * c + g.H / 2);
    }

    void SetFcFromLocal(Rect r, LGeo g, bool fx, bool fy)
    {
        double l = r.Left / g.W, t = r.Top / g.H, rr = 1 - r.Right / g.W, b = 1 - r.Bottom / g.H;
        if (fx) (l, rr) = (rr, l);
        if (fy) (t, b) = (b, t);
        static double C(double v) => Math.Abs(v) < 0.002 ? 0 : Math.Clamp(v, 0, 0.95);
        _fcl = C(l); _fct = C(t); _fcr = C(rr); _fcb = C(b);
    }

    void UpdateFcAdorner()
    {
        if (_fcHost == null) return;
        if (_fc == FcKind.None) { _fcHost.Visibility = Visibility.Collapsed; return; }
        // the target was deselected or deleted (timeline click, delete…): the mode closes (canceled if deleted)
        bool gone = _fc == FcKind.Clip ? _fcSeg < 0 || _fcSeg >= _segs.Count : _fcL == null || !_layers.Contains(_fcL);
        bool left = _fc == FcKind.Clip ? _selKind != SelKind.Seg || !SelectedSegs().Contains(_fcSeg) : _selLayer != _fcL;
        if (gone || left) { _fcHost.Visibility = Visibility.Collapsed; bool ap = !gone; Dispatcher.BeginInvoke(() => EndFrameCrop(ap)); return; }
        if (FcGeo() is not { } fg) { _fcHost.Visibility = Visibility.Collapsed; return; }
        var (g, fx, fy) = fg;
        double z = Math.Max(0.01, _pvScale);
        _fcHost.Visibility = Visibility.Visible;
        _fcHost.Width = g.W; _fcHost.Height = g.H;
        Canvas.SetLeft(_fcHost, g.C.X - g.W / 2); Canvas.SetTop(_fcHost, g.C.Y - g.H / 2);
        _fcHost.RenderTransform = new RotateTransform(g.Rot, g.W / 2, g.H / 2);
        var r = FcRectLocal(g, fx, fy);
        var gg = new GeometryGroup { FillRule = FillRule.EvenOdd };
        gg.Children.Add(new RectangleGeometry(new Rect(0, 0, g.W, g.H)));
        gg.Children.Add(new RectangleGeometry(r));
        _fcDim.Data = gg;
        _fcFrame.Width = r.Width; _fcFrame.Height = r.Height; _fcFrame.StrokeThickness = 2 / z;
        Canvas.SetLeft(_fcFrame, r.X); Canvas.SetTop(_fcFrame, r.Y);
        for (int i = 0; i < 2; i++)
        {
            double fxp = r.X + r.Width * (i + 1) / 3, fyp = r.Y + r.Height * (i + 1) / 3;
            var v = _fcThirds[i]; v.X1 = v.X2 = fxp; v.Y1 = r.Top; v.Y2 = r.Bottom; v.StrokeThickness = 1 / z;
            var h = _fcThirds[i + 2]; h.Y1 = h.Y2 = fyp; h.X1 = r.Left; h.X2 = r.Right; h.StrokeThickness = 1 / z;
        }
        double hs = 12 / z;
        var pts = FcHandlePts(r);
        for (int i = 0; i < 8; i++)
        {
            var h = _fcHandles[i];
            h.Width = h.Height = hs; h.StrokeThickness = 1.5 / z;
            Canvas.SetLeft(h, pts[i].X - hs / 2); Canvas.SetTop(h, pts[i].Y - hs / 2);
        }
        // size of the cropped region (in the target's pixels)
        if (_fcBarSize != null)
        {
            double pw, ph;
            if (_fc == FcKind.Clip) { var c = ClipOfSeg(_fcSeg); bool sw90 = SegView.NormRot(_segs[_fcSeg].View?.Rot ?? 0) is 90 or 270; pw = (sw90 ? c?.Info?.Height : c?.Info?.Width) ?? g.W; ph = (sw90 ? c?.Info?.Width : c?.Info?.Height) ?? g.H; }
            else if (_fcL.Kind == LayerKind.Video) { pw = _fcL.VW0; ph = _fcL.VH0; }
            else { var bi = OverlayRenderer.LoadImage(_fcL.ImagePath); pw = bi?.PixelWidth ?? g.W; ph = bi?.PixelHeight ?? g.H; }
            _fcBarSize.Text = $"{pw * (1 - _fcl - _fcr):0}×{ph * (1 - _fct - _fcb):0}";
        }
    }

    /// In crop mode: position in OuterHost of a handle (0-7) or the frame's center (8) (for tests)
    Point FcHandleOuter(int i)
    {
        if (FcGeo() is not { } fg) return default;
        var (g, fx, fy) = fg;
        var r = FcRectLocal(g, fx, fy);
        var lp = i == 8 ? new Point(r.X + r.Width / 2, r.Y + r.Height / 2) : FcHandlePts(r)[i];
        return g.Local(lp.X - g.W / 2, lp.Y - g.H / 2);
    }

    static Point[] FcHandlePts(Rect r) => new Point[]
    {
        r.TopLeft, new(r.X + r.Width / 2, r.Top), r.TopRight, new(r.Right, r.Y + r.Height / 2),
        r.BottomRight, new(r.X + r.Width / 2, r.Bottom), r.BottomLeft, new(r.Left, r.Y + r.Height / 2),
    };

    /// Press in crop mode (p: OuterHost). A handle / the frame's inside is grabbed; outside does nothing (the mode stays open)
    bool FcPointerDown(Point p, ModifierKeys mods)
    {
        if (FcGeo() is not { } fg) return true;
        var (g, fx, fy) = fg;
        var q = ToLocal(g, p);
        var r = FcRectLocal(g, fx, fy);
        double tol = 11 / Math.Max(0.01, _pvScale);
        var pts = FcHandlePts(r);
        int best = -1; double bd = tol;
        for (int i = 0; i < 8; i++) { double d = (q - pts[i]).Length; if (d <= bd) { bd = d; best = i; } }
        if (best < 0 && r.Contains(q)) best = 8;
        _fcDrag = best;
        _fcP0 = q; _fcR0 = r;
        return true;
    }

    void FcPointerMove(Point p, ModifierKeys mods)
    {
        if (_fcDrag < 0 || FcGeo() is not { } fg) return;
        var (g, fx, fy) = fg;
        var q = ToLocal(g, p);
        double dx = q.X - _fcP0.X, dy = q.Y - _fcP0.Y, W = g.W, H = g.H;
        var r0 = _fcR0;
        double minW = W * 0.05, minH = H * 0.05;
        Rect r;
        if (_fcDrag == 8)
        {
            double x = Math.Clamp(r0.X + dx, 0, W - r0.Width), y = Math.Clamp(r0.Y + dy, 0, H - r0.Height);
            r = new Rect(x, y, r0.Width, r0.Height);
        }
        else
        {
            int k = _fcDrag;
            bool L = k is 0 or 6 or 7, R = k is 2 or 3 or 4, T = k is 0 or 1 or 2, B = k is 4 or 5 or 6;
            double x0 = r0.Left, x1 = r0.Right, y0 = r0.Top, y1 = r0.Bottom;
            if (L) x0 = Math.Clamp(x0 + dx, 0, x1 - minW);
            if (R) x1 = Math.Clamp(x1 + dx, x0 + minW, W);
            if (T) y0 = Math.Clamp(y0 + dy, 0, y1 - minH);
            if (B) y1 = Math.Clamp(y1 + dy, y0 + minH, H);
            if (mods.HasFlag(ModifierKeys.Shift) && k is 0 or 2 or 4 or 6)
            {
                // Shift: keep the ratio (from a corner)
                double a = r0.Width / Math.Max(1e-6, r0.Height), w = x1 - x0, h = y1 - y0;
                if (w / h > a) w = h * a; else h = w / a;
                if (L) x0 = x1 - w; else x1 = x0 + w;
                if (T) y0 = y1 - h; else y1 = y0 + h;
            }
            r = new Rect(new Point(x0, y0), new Point(x1, y1));
        }
        SetFcFromLocal(r, g, fx, fy);
        UpdateFcAdorner();
    }

    bool FcPointerUp()
    {
        if (_fcDrag < 0) return _fc != FcKind.None;
        _fcDrag = -1;
        return true;
    }

    // ================================================================ layer crop: the visible region stays in place
    /// Converts a preset layout's box aspect (Aspect: source cropped from the center) into crop fractions; box and visible content stay the same. Crop mode starts with this.
    void NormalizeLayerAspect(OverlayLayer L) => LayerCrop.Normalize(L);   // shared code (EditTools.cs): cutline-cli layer-set --crop does the same

    /// Changes the layer's crop; on-screen content stays in place (the center shifts, size follows the cropped box). Applied to keyframes too.
    /// Aspect must be 0 (NormalizeLayerAspect).
    void SetLayerCropKeep(OverlayLayer L, double nl, double nt, double nr, double nb) => LayerCrop.SetKeep(L, nl, nt, nr, nb, OW, OH);
}
