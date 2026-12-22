using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Media.Effects;
using Path = System.Windows.Shapes.Path;

namespace VideoEditor;

/// IP7 — preview stage.
/// Zoom / pan (StageXf instead of a Viewbox), pasteboard outside the canvas (an overflowing layer shows dimmed and can be grabbed), screen-size constant
/// handles (4 corner scale + rotate), snapping guides, hit area = visible content (Alt+click the one below), nudging with arrow keys,
/// layers staying in place in the video content on framing / aspect / smart 9:16 crop.
/// Mouse events only call methods taking Point + ModifierKeys (PreviewPointerDown/Move/Up, SetPreviewZoom): tests call them directly.
public partial class MainWindow
{
    // ================================================================ stage transform
    /// 0 = fit; > 0: zoom (1 = 100%: one canvas pixel = one screen pixel)
    double _pvZoom;
    /// Offset from the centered position (stage units); meaningful only when the canvas is larger than the stage
    Vector _pvPan;
    /// Effective scale (stage units / canvas pixel) and the canvas's top left on the stage. Handle and line thicknesses derive from it (preview-12)
    double _pvScale = 1;
    Point _pvOrigin;
    bool _pvOverflow;          // canvas larger than the stage: pannable
    const double PvMinZoom = 0.1, PvMaxZoom = 8;
    static readonly double[] PvPresets = { 0.25, 0.5, 0.75, 1, 1.5, 2, 4 };

    double DpiScale { get { try { return VisualTreeHelper.GetDpi(this).DpiScaleX; } catch { return 1; } } }
    bool PvFit => _pvZoom <= 0;
    /// Percentage on screen (the real value in fit mode too)
    double PvPercent => _pvScale * DpiScale * 100;
    /// Margin around the canvas in fit mode (~8%): so edge handles and layers overflowing the canvas are visible
    double PvPad => Math.Max(18, Math.Min(Stage.ActualWidth, Stage.ActualHeight) * 0.08);

    // ---- panning (middle button or Space + drag)
    bool _pvPanning, _pvSpace, _pvSpaceUsed;
    Point _pvPanP0;
    Vector _pvPan0;

    // ---- pasteboard overlay, canvas outline, guides, handles (AdornCanvas = OuterHost coordinates)
    Path _pbDim;
    Rectangle _pbFrame;
    Line _guideV, _guideH;
    Rectangle _selBox;
    readonly Ellipse[] _cornerHandles = new Ellipse[4];   // 0 top-left, 1 top-right, 2 bottom-right, 3 bottom-left
    Border _rotHandle;
    Line _rotStem;
    /// On-screen (clamped) handle positions: 0-3 corners, 4 rotate (OuterHost coordinates)
    readonly Point[] _handlePts = new Point[5];
    bool _handlesShown;
    TextBlock _zoomText;
    Button _zoomBtn;

    // ---- layer boxes in the preview (visible content; hit testing and selection box)
    /// Rotated box: center (layer canvas coordinates), width, height, angle
    readonly struct LGeo
    {
        public readonly Point C; public readonly double W, H, Rot;
        public LGeo(Point c, double w, double h, double rot) { C = c; W = w; H = h; Rot = rot; }
        /// tol: minimum half size (so thin text / lines can be grabbed too)
        public bool Contains(Point q, double tol = 0)
        {
            var v = q - C; double r = -Rot * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
            double lx = v.X * c - v.Y * s, ly = v.X * s + v.Y * c;
            return Math.Abs(lx) <= Math.Max(W / 2, tol) && Math.Abs(ly) <= Math.Max(H / 2, tol);
        }
        public Point Corner(int i)
        {
            double sx = i is 1 or 2 ? 1 : -1, sy = i is 2 or 3 ? 1 : -1, r = Rot * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
            double lx = sx * W / 2, ly = sy * H / 2;
            return new Point(C.X + lx * c - ly * s, C.Y + lx * s + ly * c);
        }
        public Point Local(double lx, double ly)
        {
            double r = Rot * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
            return new Point(C.X + lx * c - ly * s, C.Y + lx * s + ly * c);
        }
        /// Axis-aligned bounding box
        public Rect Bounds
        {
            get
            {
                double r = Rot * Math.PI / 180, c = Math.Abs(Math.Cos(r)), s = Math.Abs(Math.Sin(r));
                double hw = (W * c + H * s) / 2, hh = (W * s + H * c) / 2;
                return new Rect(C.X - hw, C.Y - hh, 2 * hw, 2 * hh);
            }
        }
    }
    /// Boxes of visible layers (animated state: clicking), the selected layer's unanimated box (_selGeo: selection box, handles)
    readonly Dictionary<OverlayLayer, LGeo> _geo = new();
    LGeo? _selGeo;
    readonly Dictionary<FrameworkElement, Rect> _contentBox = new();

    // ---- snapping (prepared at drag start)
    double[] _snapCandX, _snapCandY, _snapOffX, _snapOffY;

    static readonly Color GuideColor = Color.FromRgb(0xFF, 0x4F, 0xC8);   // pink guide

    // ================================================================ setup
    void InitPreview()
    {
        Brush Fz(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        _pbDim = new Path { Fill = Fz(Color.FromArgb(0xA6, 0x07, 0x08, 0x0A)), IsHitTestVisible = false };
        _pbFrame = new Rectangle { Stroke = Fz(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), IsHitTestVisible = false };
        AdornCanvas.Children.Insert(0, _pbDim);
        AdornCanvas.Children.Insert(1, _pbFrame);
        var gb = Fz(GuideColor);
        _guideV = new Line { Stroke = gb, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _guideH = new Line { Stroke = gb, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _selBox = new Rectangle { Stroke = (Brush)FindResource("AccentHover"), StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _rotStem = new Line { Stroke = (Brush)FindResource("AccentHover"), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        AdornCanvas.Children.Add(_selBox);
        AdornCanvas.Children.Add(_rotStem);
        Cursor[] cur = { Cursors.SizeNWSE, Cursors.SizeNESW, Cursors.SizeNWSE, Cursors.SizeNESW };
        for (int i = 0; i < 4; i++)
        {
            // no event handler: the Stage handler finds the handle itself (HandleAt); the element is for the cursor and tooltip
            _cornerHandles[i] = new Ellipse { Fill = Brushes.White, Stroke = (Brush)FindResource("Accent"), Cursor = cur[i], Visibility = Visibility.Collapsed, ToolTip = Loc.T("prev.handle.resize") };
            AdornCanvas.Children.Add(_cornerHandles[i]);
        }
        _rotHandle = new Border
        {
            Background = Brushes.White, BorderBrush = (Brush)FindResource("Accent"), Cursor = Cursors.Hand, Visibility = Visibility.Collapsed, ToolTip = Loc.T("prev.handle.rotate"),
            Child = new Viewbox { Child = new TextBlock { Text = "\uE7AD", FontFamily = (FontFamily)FindResource("Icons"), Foreground = (Brush)FindResource("Accent"), Margin = new Thickness(3) } },
        };
        AdornCanvas.Children.Add(_rotHandle);
        AdornCanvas.Children.Add(_guideV);
        AdornCanvas.Children.Add(_guideH);

        Stage.SizeChanged += (s, e) => LayoutStage();
        // layers and handles: one handler, own hit testing (preview-13); a click on empty space bubbles to PreviewBorder (deselect / play)
        Stage.MouseLeftButtonDown += (s, e) =>
        {
            if (!_loaded || _cropEdit || DropZone.Visibility == Visibility.Visible || _pickCb != null) return;
            if (PreviewPointerDown(e.GetPosition(OuterHost), Keyboard.Modifiers, e.ClickCount)) { Stage.CaptureMouse(); e.Handled = true; }
        };
        Stage.MouseMove += (s, e) =>
        {
            if (_pvPanning) { PreviewPanMove(e.GetPosition(Stage)); e.Handled = true; return; }
            if ((_dragL != null || _cfDrag != CfDrag.None || _fcDrag >= 0) && e.LeftButton == MouseButtonState.Pressed) { PreviewPointerMove(e.GetPosition(OuterHost), Keyboard.Modifiers); e.Handled = true; return; }
            if (_cropEdit || !_loaded) return;
            UpdatePreviewCursor(e.GetPosition(OuterHost));
        };
        Stage.MouseLeftButtonUp += (s, e) =>
        {
            if (_pvPanning) { EndPreviewPan(); e.Handled = true; return; }
            if (PreviewPointerUp(e.GetPosition(OuterHost), Keyboard.Modifiers)) e.Handled = true;
            if (Stage.IsMouseCaptured) Stage.ReleaseMouseCapture();
        };
        // right click: the clicked layer's menu (same as on the timeline)
        Stage.MouseRightButtonUp += (s, e) =>
        {
            if (!_loaded || _cropEdit || DropZone.Visibility == Visibility.Visible) return;
            var L = LayerAt(ToLayerCanvas(e.GetPosition(OuterHost)), Keyboard.Modifiers.HasFlag(ModifierKeys.Alt));
            if (L == null)
            {
                // DD1: right click on the video: menu of the part at the playhead (same as on the timeline)
                int i = PreviewClipAt(e.GetPosition(OuterHost));
                if (i >= 0) { ShowSegMenu(_pos, i); e.Handled = true; }
                return;
            }
            if (!_selLayers.Contains(L)) SelectLayer(L, false);
            ShowLayerMenu(_layers.IndexOf(L));
            e.Handled = true;
        };
        Stage.LostMouseCapture += (s, e) => { if (_dragL != null) OverlayPointerUp(); if (_cfDrag != CfDrag.None) ClipPointerUp(); if (_fcDrag >= 0) FcPointerUp(); if (_pvPanning) EndPreviewPan(); };
        // wheel: size over the selected layer (Shift: rotation, Ctrl+Alt: mask); elsewhere pans when zoomed in
        Stage.MouseWheel += (s, e) =>
        {
            if (!_loaded || _cropEdit) return;
            if (PreviewWheel(e.GetPosition(OuterHost), e.GetPosition(Stage), e.Delta, Keyboard.Modifiers)) e.Handled = true;
        };
        // Ctrl + wheel: zoom around the mouse point (tunnel: before the layer's wheel)
        PreviewBorder.PreviewMouseWheel += (s, e) =>
        {
            if (!_loaded || DropZone.Visibility == Visibility.Visible) return;
            var m = Keyboard.Modifiers;
            if (m.HasFlag(ModifierKeys.Control) && !m.HasFlag(ModifierKeys.Alt))
            {
                ZoomPreviewBy(Math.Pow(1.15, e.Delta / 120.0), e.GetPosition(Stage));
                e.Handled = true;
            }
        };
        // middle button + drag: pan; left button + drag with Space held: pan
        PreviewBorder.PreviewMouseDown += (s, e) =>
        {
            if (!_loaded || DropZone.Visibility == Visibility.Visible) return;
            PreviewBorder.Focus();   // arrow keys nudge the selected layer in the preview (preview-10)
            if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && _pvSpace))
            {
                if (e.ChangedButton == MouseButton.Left) _pvSpaceUsed = true;
                BeginPreviewPan(e.GetPosition(Stage));
                Stage.CaptureMouse();
                e.Handled = true;
            }
        };
        PreviewBorder.PreviewMouseUp += (s, e) =>
        {
            if (_pvPanning && (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Left)) { EndPreviewPan(); if (Stage.IsMouseCaptured) Stage.ReleaseMouseCapture(); e.Handled = true; }
        };
        PreviewKeyUp += (s, e) =>
        {
            if (e.Key != Key.Space || !_pvSpace) return;
            _pvSpace = false;
            if (!_pvPanning) UpdatePreviewCursor(Mouse.GetPosition(OuterHost));
            // Space released without dragging: play / pause (Space's own job)
            if (!_pvSpaceUsed && KeyMap.Match(Key.Space, ModifierKeys.None) == "play" && _loaded) TogglePlay();
            e.Handled = true;
        };
        BuildZoomBar();
        InitFrameEdit();   // DD1: clip frame, floating tool strip, clip / layer crop mode (FrameEditUI.cs)
        LayoutStage();
    }

    // ================================================================ zoom bar (below the preview)
    void BuildZoomBar()
    {
        Button Ic(string glyph, string tip, Action a)
        {
            var b = new Button { Style = (Style)FindResource("IconButton"), Content = glyph, Width = 28, Height = 30, FontSize = 12, ToolTip = tip, Focusable = false };
            b.Click += (s, e) => a();
            return b;
        }
        var minus = Ic("\uE71F", Loc.F("prev.zoom_out", KeyOf("pvout")), () => ZoomPreviewStep(-1));
        var plus = Ic("\uE8A3", Loc.F("prev.zoom_in", KeyOf("pvin")), () => ZoomPreviewStep(1));
        // DD fix 1: "Fit" named three different things in three places. Preview zoom is a magnifier + percentage ("38%"); fitting in the menu is "Fit to window"
        _zoomText = new TextBlock { Text = Loc.F("tl.pct", 100), VerticalAlignment = VerticalAlignment.Center, MinWidth = 36, TextAlignment = TextAlignment.Center };
        _zoomBtn = new Button
        {
            Height = 30, Padding = new Thickness(8, 0, 8, 0), Focusable = false,
            ToolTip = Loc.F("prev.zoom_btn_tip", KeyOf("pvfit")),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = "\uE71E", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, Margin = new Thickness(0, 1, 5, 0), VerticalAlignment = VerticalAlignment.Center },
                    _zoomText,
                    new TextBlock { Text = "\uE70D", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 9, Margin = new Thickness(5, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        _zoomBtn.Click += (s, e) => ShowZoomMenu();
        PreviewZoomHost.Children.Add(minus);
        PreviewZoomHost.Children.Add(_zoomBtn);
        PreviewZoomHost.Children.Add(plus);
    }

    void ShowZoomMenu()
    {
        var m = new ContextMenu { PlacementTarget = _zoomBtn, Placement = PlacementMode.Top };
        MenuItem It(string h, string g, bool on, Action a)
        {
            var it = new MenuItem { Header = h, InputGestureText = g ?? "", IsCheckable = true, IsChecked = on };
            it.Click += (s, e) => a();
            m.Items.Add(it);
            return it;
        }
        It(Loc.T("prev.fit_window"), KeyOf("pvfit"), PvFit, () => SetPreviewZoom(0));
        m.Items.Add(new Separator());
        foreach (var z in PvPresets)
        {
            double zz = z;
            It(Loc.F("tl.pct", z * 100), z == 1 ? KeyOf("pv100") : null, !PvFit && Math.Abs(_pvZoom - z) < 0.005, () => SetPreviewZoom(zz));
        }
        OpenMenu(m);
    }

    void UpdateZoomText()
    {
        if (_zoomText == null) return;
        _zoomText.Text = Loc.F("tl.pct", PvPercent);
        if (_zoomBtn != null) _zoomBtn.ToolTip = Loc.F(PvFit ? "prev.zoom_tip_fit" : "prev.zoom_tip", PvPercent, KeyOf("pvfit"));
        LayoutPlayBar();
    }

    // ================================================================ zoom / pan (Point based)
    /// z ≤ 0: fit. z > 0: z·100% (1 = one canvas pixel per screen pixel). at: stage point that stays in place (default the stage center).
    void SetPreviewZoom(double z, Point? at = null)
    {
        if (Stage == null) return;
        if (z <= 0) { _pvZoom = 0; _pvPan = new Vector(); LayoutStage(); return; }
        double sw = Stage.ActualWidth, sh = Stage.ActualHeight, cw = OuterHost.Width, ch = OuterHost.Height;
        z = Math.Clamp(z, PvMinZoom, PvMaxZoom);
        var p = at ?? new Point(sw / 2, sh / 2);
        // the canvas point under p stays under p after zooming
        double s0 = Math.Max(1e-6, _pvScale);
        var q = new Point((p.X - _pvOrigin.X) / s0, (p.Y - _pvOrigin.Y) / s0);
        double s2 = z / DpiScale;
        _pvZoom = z;
        _pvPan = new Vector(p.X - q.X * s2 - (sw - cw * s2) / 2, p.Y - q.Y * s2 - (sh - ch * s2) / 2);
        LayoutStage();
    }

    void ZoomPreviewBy(double factor, Point? at = null) => SetPreviewZoom(Math.Clamp(PvPercent / 100 * factor, PvMinZoom, PvMaxZoom), at);

    /// −/+ buttons and shortcuts: to the next preset percentage
    void ZoomPreviewStep(int dir)
    {
        double cur = PvPercent / 100;
        double next = dir > 0 ? PvPresets.FirstOrDefault(z => z > cur * 1.02) : PvPresets.LastOrDefault(z => z < cur * 0.98);
        if (next <= 0) next = Math.Clamp(cur * (dir > 0 ? 1.5 : 1 / 1.5), PvMinZoom, PvMaxZoom);
        SetPreviewZoom(next);
    }

    /// Lays out the stage: scale, position, pasteboard overlay; then framing handles and layer boxes at the current scale (preview-12)
    void LayoutStage()
    {
        if (Stage == null || StageXf == null) return;
        double sw = Stage.ActualWidth, sh = Stage.ActualHeight, cw = OuterHost.Width, ch = OuterHost.Height;
        if (sw < 4 || sh < 4 || !(cw > 0) || !(ch > 0)) return;
        double pad = PvPad;
        double fit = Math.Max(0.005, Math.Min((sw - 2 * pad) / cw, (sh - 2 * pad) / ch));
        double s = PvFit ? fit : _pvZoom / DpiScale;
        static double Axis(double view, double size, double pad, ref double pan)
        {
            if (size + 2 * pad <= view) { pan = 0; return (view - size) / 2; }
            double t = Math.Clamp((view - size) / 2 + pan, view - size - pad, pad);
            pan = t - (view - size) / 2;
            return t;
        }
        double px = _pvPan.X, py = _pvPan.Y;
        double tx = Axis(sw, cw * s, pad, ref px), ty = Axis(sh, ch * s, pad, ref py);
        _pvPan = new Vector(px, py);
        _pvOverflow = cw * s + 2 * pad > sw + 0.5 || ch * s + 2 * pad > sh + 0.5;
        _pvScale = s; _pvOrigin = new Point(tx, ty);
        StageXf.Matrix = new Matrix(s, 0, 0, s, tx, ty);
        UpdatePasteboard();
        UpdateZoomText();
        UpdateCropAdorner();
        UpdateOverlays();
    }

    /// Visible area of the stage (OuterHost coordinates)
    Rect PvVisibleRect()
    {
        double s = Math.Max(1e-6, _pvScale);
        return new Rect(-_pvOrigin.X / s, -_pvOrigin.Y / s, Math.Max(1, Stage.ActualWidth) / s, Math.Max(1, Stage.ActualHeight) / s);
    }

    /// Outside the canvas: dark semi-transparent overlay (an overflowing layer shows dimmed) and a thin canvas outline (preview-2)
    void UpdatePasteboard()
    {
        if (_pbDim == null) return;
        double s = Math.Max(1e-6, _pvScale), cw = OuterHost.Width, ch = OuterHost.Height;
        var vr = PvVisibleRect(); vr.Inflate(4 / s, 4 / s);
        var gg = new GeometryGroup { FillRule = FillRule.EvenOdd };
        gg.Children.Add(new RectangleGeometry(Rect.Union(vr, new Rect(0, 0, cw, ch))));
        gg.Children.Add(new RectangleGeometry(new Rect(0, 0, cw, ch)));
        gg.Freeze();
        _pbDim.Data = gg;
        _pbFrame.Width = cw + 2 / s; _pbFrame.Height = ch + 2 / s;
        Canvas.SetLeft(_pbFrame, -1 / s); Canvas.SetTop(_pbFrame, -1 / s);
        _pbFrame.StrokeThickness = 1 / s;
    }

    void BeginPreviewPan(Point stagePt)
    {
        _pvPanning = true; _pvPanP0 = stagePt; _pvPan0 = _pvPan;
        Stage.Cursor = Cursors.ScrollAll;
    }

    void PreviewPanMove(Point stagePt)
    {
        if (!_pvPanning) return;
        if (PvFit && _pvOverflow) _pvZoom = PvPercent / 100;   // if it overflows in fit mode too (narrow stage), keep panning persistent
        _pvPan = _pvPan0 + (stagePt - _pvPanP0);
        LayoutStage();
    }

    void EndPreviewPan()
    {
        _pvPanning = false;
        Stage.Cursor = _pvSpace ? Cursors.Hand : null;
    }

    /// Wheel (p: OuterHost, sp: stage). Over the selected layer: size / rotation / mask. Elsewhere when zoomed: vertical (Shift: horizontal) panning.
    bool PreviewWheel(Point p, Point sp, int delta, ModifierKeys mods)
    {
        var q = ToLayerCanvas(p);
        if (_selLayer != null && !_playing && _selGeo is LGeo g && g.Contains(q, 8 / _pvScale))
            return OverlayWheel(_selLayer, delta, mods);
        // DD1: wheel over the selected clip = scale (Shift: angle); consecutive wheel steps are one undo step
        int cs = FrameClipSeg();
        if (cs >= 0 && !_playing && !mods.HasFlag(ModifierKeys.Control) && ClipGeo(cs, _segs[cs].View) is LGeo cg && cg.Contains(p, 8 / _pvScale))
        {
            var segs = SelectedSegs();
            var v0 = (_segs[cs].View ?? new SegView()).Copy();
            if (mods.HasFlag(ModifierKeys.Shift))
            {
                int n = WheelSteps(delta); if (n == 0) return true;
                SetSegsView(segs, SegsLabel(segs, Loc.T("prev.what.angle")), v => { v.Angle = SegView.NormAngle(Math.Round(v0.Angle) + n * 5); return v; }, ("segangle", string.Join(",", segs)));
            }
            else
            {
                double z = Math.Clamp(v0.Zoom * Math.Pow(1.06, delta / 120.0), 0.1, 5);
                var nv = v0.Copy(); nv.Zoom = z; KeepVisCenter(cs, v0, nv);
                SetSegsView(segs, SegsLabel(segs, Loc.T("prev.what.scale")), v => { v.Zoom = nv.Zoom; v.X = nv.X; v.Y = nv.Y; return v; }, ("segzoom", string.Join(",", segs)));
            }
            return true;
        }
        if (!_pvOverflow) return false;
        var d = mods.HasFlag(ModifierKeys.Shift) ? new Vector(delta / 2.0, 0) : new Vector(0, delta / 2.0);
        _pvPan += d;
        LayoutStage();
        return true;
    }

    /// Double click on empty space in the preview: fit when zoomed in. true: handled
    bool PreviewDoubleClickFit()
    {
        if (PvFit) return false;
        SetPreviewZoom(0);
        return true;
    }

    // ================================================================ layer canvas
    /// Top left of the layer canvas inside OuterHost (the rectangle being edited while framing; otherwise 0)
    Vector LayerOrigin => _cropEdit ? (Vector)LayerCanvasRect().TopLeft : new Vector();
    Point ToLayerCanvas(Point pOuter) => pOuter - LayerOrigin;

    /// OverlayCanvas / SubCanvas: position and size of the layer canvas (layers stay in place while framing; preview-4, cut-7)
    void PlaceLayerCanvas()
    {
        if (OverlayCanvas == null) return;
        var o = LayerOrigin;
        double w = OW, h = OH;
        foreach (var c in new FrameworkElement[] { OverlayCanvas, SubCanvas })
        {
            if (Math.Abs(c.Width - w) > 1e-6 || double.IsNaN(c.Width)) c.Width = w;
            if (Math.Abs(c.Height - h) > 1e-6 || double.IsNaN(c.Height)) c.Height = h;
            var m = new Thickness(o.X, o.Y, 0, 0);
            if (c.Margin != m) c.Margin = m;
        }
    }

    /// The layers' canvas, in pixels of the rotated full frame: the rectangle being edited while framing; with smart 9:16 crop on,
    /// the centered 9:16 (export's ReframeW follows the person but layers / subtitles are drawn relative to this canvas; consistency-6); otherwise the framing or full frame.
    /// Canvas with edges (aspect + black / blurred edges): the canvas extends around the video (X, Y can be negative).
    Rect LayerCanvasRect()
    {
        if (_cropEdit)
        {
            // DD1: framing is edited on a canvas with edges too: the canvas surrounds the framing being edited (layers do not jump)
            var cr = CurCropRect();
            if (_canvasA <= 0) return cr;
            var cc = CanvasMap.CanvasSize((int)Math.Round(cr.Width), (int)Math.Round(cr.Height), _canvasA);
            return new Rect(cr.X - cc.x, cr.Y - cc.y, cc.w, cc.h);
        }
        var rf = ReframeRect();
        if (rf.HasValue) return rf.Value;
        var v = VideoRect();
        if (_canvasA > 0)
        {
            var c = CanvasMap.CanvasSize((int)Math.Round(v.Width), (int)Math.Round(v.Height), _canvasA);
            return new Rect(v.X - c.x, v.Y - c.y, c.w, c.h);
        }
        return v;
    }

    /// Visible region of the video (framing or full frame; in pixels of the rotated full frame)
    Rect VideoRect() => _crop ?? new Rect(0, 0, FullW, FullH);

    // ---- canvas with edges (IP7, preview-15): project fields CanvasA / CanvasBg
    double _canvasA;            // canvas aspect (0 = none)
    string _canvasBg = "black"; // black | blur
    Rectangle _canvasBlur;      // blurred edge: an enlarged, blurred copy of the video (VisualBrush), below the video

    bool CanvasOn => _canvasA > 0 && !_cropEdit && !ReframeOn;

    /// Preview of the canvas with edges: outside the video region black or blurred (same placement as export's pad / boxblur)
    void ApplyCanvasVisual(Rect r)
    {
        if (!CanvasOn)
        {
            VideoCanvas.Clip = null; VideoCanvas.Background = null;
            if (_canvasBlur != null) _canvasBlur.Visibility = Visibility.Collapsed;
            return;
        }
        var v = VideoRect();
        var vr = new Rect(v.X - r.X, v.Y - r.Y, v.Width, v.Height);   // the video's place on the canvas
        VideoCanvas.Clip = new RectangleGeometry(vr);
        bool blur = _canvasBg == "blur";
        VideoCanvas.Background = null;
        if (_canvasBlur == null)
        {
            _canvasBlur = new Rectangle { IsHitTestVisible = false, Fill = Brushes.Black };
            OuterHost.Children.Insert(0, _canvasBlur);
        }
        _canvasBlur.Visibility = Visibility.Visible;
        if (blur)
        {
            // the video's visible region is enlarged to fill the canvas, blurred and darkened slightly
            _canvasBlur.Fill = new VisualBrush(VideoCanvas) { Viewbox = vr, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center }.AsBrush();
            _canvasBlur.Effect = new BlurEffect { Radius = Math.Clamp(Math.Min(r.Width, r.Height) / 40, 4, 40) * 2.2, KernelType = KernelType.Gaussian };
            _canvasBlur.Opacity = 0.9;
        }
        else { _canvasBlur.Fill = Brushes.Black; _canvasBlur.Effect = null; _canvasBlur.Opacity = 1; }
    }

    /// Rectangle of the smart 9:16 crop in the preview (centered, fixed). null: off or the video is already narrow
    Rect? ReframeRect()
    {
        if (_ai?.Reframe != true || !_loaded) return null;
        int cw = Headless.ReframeWidth(new ProjectFile { Ai = _ai }, (int)Math.Round(FullW), (int)Math.Round(FullH));
        if (cw <= 0) return null;
        return new Rect(Math.Round((FullW - cw) / 2), 0, cw, FullH);
    }

    bool ReframeOn => ReframeRect().HasValue;

    /// The canvas changed (framing, aspect, smart crop): layers and subtitle size stay in place in the video content (CanvasMap; setting LayersFollowCrop).
    /// Undo: the caller must have taken PushUndo before the change (goes into the same step). Not called on rotation. Returns: number of layers left outside the canvas.
    int RemapForCanvas(Rect o, Rect n)
    {
        if (_undoMute > 0 || !AppSettings.Cur.LayersFollowCrop || o.IsEmpty || n.IsEmpty) return 0;
        if (CanvasMap.Same(o.X, o.Y, o.Width, o.Height, n.X, n.Y, n.Width, n.Height)) return 0;
        int outside = CanvasMap.Layers(_layers, o.X, o.Y, o.Width, o.Height, n.X, n.Y, n.Width, n.Height);
        // subtitles: position by style (bottom / middle / top), size the same in content pixels
        double k = CanvasMap.SizeRatio(o.Width, o.Height, n.Width, n.Height);
        if (Math.Abs(k - 1) > 1e-3 && _subStyle != null)
        {
            _subStyle.Size = Math.Clamp(Math.Round(_subStyle.Size * k, 2), 8, 240);
            if (_subVis != null) _subVis.St = _subStyle;
            _subShownKey = null;
        }
        if (_layers.Count > 0) { RebuildVisuals(); UpdateEditorFields(); }
        return outside;
    }

    /// Number of visible layers falling outside the canvas (center outside)
    int LayersOutsideCanvas() => _layers.Count(L => LayerShown(L) && (L.X < 0 || L.X > 1 || L.Y < 0 || L.Y > 1));

    string OutsideNote(int n) => n > 0 ? " · " + Loc.F(n == 1 ? "prev.outside.one" : "prev.outside.many", n) : "";

    // ================================================================ layer boxes and selection handles
    /// Visible content box of an element (in the element's own coordinates; template margins and transparent edges excluded)
    Rect ContentBox(FrameworkElement el)
    {
        var ds = el.DesiredSize;
        var full = new Rect(0, 0, Math.Max(1, ds.Width), Math.Max(1, ds.Height));
        if (_contentBox.TryGetValue(el, out var r)) return r;
        if (el.RenderSize.Width < 1 || el.RenderSize.Height < 1) return full;   // not laid out yet (next frame)
        try { r = TightBounds(el); } catch { return full; }
        if (r.IsEmpty || double.IsNaN(r.Width) || double.IsInfinity(r.Width) || r.Width < 1 || r.Height < 1) return full;
        r = Rect.Intersect(r, full);
        if (r.IsEmpty || r.Width < 1 || r.Height < 1) return full;
        _contentBox[el] = r;
        return r;
    }

    /// Bounds of the drawn content (excluding blur / glow margins of effects; GetDescendantBounds counts those too): each child's own content box
    static Rect TightBounds(Visual root)
    {
        var acc = Rect.Empty;
        void Walk(Visual v)
        {
            var cb = VisualTreeHelper.GetContentBounds(v);
            if (!cb.IsEmpty) acc = Rect.Union(acc, v == root ? cb : v.TransformToAncestor(root).TransformBounds(cb));
            int n = VisualTreeHelper.GetChildrenCount(v);
            for (int i = 0; i < n; i++) if (VisualTreeHelper.GetChild(v, i) is Visual c) Walk(c);
        }
        Walk(root);
        return acc;
    }

    /// Rotated content box of a layer on the canvas (dx, dy, sc: in / out animation)
    LGeo LayerGeo(FrameworkElement el, OverlayLayer L, double W, double H, double dx, double dy, double sc)
    {
        var ds = el.DesiredSize;
        var rc = ContentBox(el);
        double k = OverlayRenderer.DesignK(W, H) * L.Scale * sc;
        double r = L.Rotation * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
        double ox = (rc.X + rc.Width / 2 - ds.Width / 2) * k, oy = (rc.Y + rc.Height / 2 - ds.Height / 2) * k;
        var C = new Point(L.X * W + dx + ox * c - oy * s, L.Y * H + dy + ox * s + oy * c);
        return new LGeo(C, rc.Width * k, rc.Height * k, L.Rotation);
    }

    void HideLayerAdorners()
    {
        if (_selBox == null) return;
        HideFrameBar();
        _selBox.Visibility = _rotHandle.Visibility = _rotStem.Visibility = Visibility.Collapsed;
        foreach (var h in _cornerHandles) h.Visibility = Visibility.Collapsed;
        _handlesShown = false;
        InfoChip.Opacity = _cropEdit ? 0 : 1;
        if (_dragL == null) HideGuides();
    }

    /// DD fix 2: the rotate handle found no room and was placed inside the frame (test)
    bool _rotInside;

    /// Selection box and handles: constant screen size; visible outside the canvas too; a handle falling outside the visible area is clamped inside (preview-3, consistency-15)
    void UpdateLayerAdorners()
    {
        if (_selBox == null) return;
        if (_fc != FcKind.None) { HideLayerAdorners(); UpdateFcAdorner(); return; }
        // DD1: the same frame on the selected layer or (if no layer is selected) on the selected main-track clip (FrameEditUI.ClipGeo; OuterHost coordinates)
        LGeo g0; Vector o;
        int cs = _selGeo == null ? FrameClipSeg() : -1;
        if (_playing || _cropEdit) { HideLayerAdorners(); return; }
        if (_selGeo is LGeo lg) { g0 = lg; o = LayerOrigin; _handlesFor = 1; }
        else if (cs >= 0 && ClipGeo(cs, _segs[cs].View) is LGeo cg) { g0 = cg; o = new Vector(); _handlesFor = 2; }
        else { HideLayerAdorners(); return; }
        double s = Math.Max(1e-6, _pvScale);
        // UX round 1: frame and handles 6 screen pixels outside the content (so they do not cover small text: "Final" → "ina").
        // DD fix 2: on image / video layers and clips the frame is at the exact edge of the image (corner handles at the content's corners)
        double pad = _handlesFor == 2 || _selLayer?.Maskable == true ? 0 : 12 / s;
        var g = new LGeo(g0.C, g0.W + pad, g0.H + pad, g0.Rot);
        Point A(Point p) => new(p.X + o.X, p.Y + o.Y);
        // selection box (content box, unanimated position)
        _selBox.Width = Math.Max(1 / s, g.W); _selBox.Height = Math.Max(1 / s, g.H);
        _selBox.StrokeThickness = 1.5 / s;
        _selBox.StrokeDashArray = new DoubleCollection { 4, 3 };
        Canvas.SetLeft(_selBox, g.C.X + o.X - _selBox.Width / 2); Canvas.SetTop(_selBox, g.C.Y + o.Y - _selBox.Height / 2);
        _selBox.RenderTransform = new RotateTransform(g.Rot, _selBox.Width / 2, _selBox.Height / 2);
        // visible area (handles are clamped to it)
        double hs = 12 / s, rs = 22 / s;
        // IP9: if the layer is outside the visible area or only an edge of it is visible (zoomed in) handles are not shown: they all got clamped to the same corner and
        // piled up (grabbing gave unexpected scale / rotation). The dashed frame stays; handles return when zooming out or panning.
        var bb = Rect.Empty;
        for (int i = 0; i < 4; i++) bb.Union(A(g0.Corner(i)));
        var seen = Rect.Intersect(bb, PvVisibleRect());
        if (seen.IsEmpty || seen.Width * s < 24 || seen.Height * s < 24)   // visible part smaller than 24 screen pixels
        {
            foreach (var h in _cornerHandles) h.Visibility = Visibility.Collapsed;
            _rotHandle.Visibility = _rotStem.Visibility = Visibility.Collapsed;
            _selBox.Visibility = Visibility.Visible;
            _handlesShown = false;
            HideFrameBar();
            return;
        }
        var vr = PvVisibleRect(); vr.Inflate(-(rs / 2 + 3 / s), -(rs / 2 + 3 / s));
        Point Clamp(Point p) => vr.Width > 0 && vr.Height > 0 ? new Point(Math.Clamp(p.X, vr.Left, vr.Right), Math.Clamp(p.Y, vr.Top, vr.Bottom)) : p;
        for (int i = 0; i < 4; i++)
        {
            var hp = Clamp(A(g.Corner(i)));
            _handlePts[i] = hp;
            var h = _cornerHandles[i];
            h.Width = h.Height = hs; h.StrokeThickness = 2 / s;
            Canvas.SetLeft(h, hp.X - hs / 2); Canvas.SetTop(h, hp.Y - hs / 2);
            h.Visibility = Visibility.Visible;
        }
        // rotate: OUTSIDE the frame (DD fix 2: so it does not cover the content, a face / text). In order: above the top edge's middle, below the bottom edge
        // (CapCut), beside the right and left edges; if none fits in the visible area, as a last resort inside the box (below the top edge)
        double stem = 24 / s;
        Point top = A(g.Local(0, -g.H / 2)), rp = default;
        bool placed = false;
        foreach (var (lx, ly, ex, ey) in new[] { (0.0, -g.H / 2 - stem, 0.0, -g.H / 2), (0.0, g.H / 2 + stem, 0.0, g.H / 2), (g.W / 2 + stem, 0.0, g.W / 2, 0.0), (-g.W / 2 - stem, 0.0, -g.W / 2, 0.0) })
        {
            var cand = A(g.Local(lx, ly));
            if (!vr.Contains(cand)) continue;
            rp = cand; top = A(g.Local(ex, ey)); placed = true;
            break;
        }
        if (!placed) { top = A(g.Local(0, -g.H / 2)); rp = A(g.Local(0, -g.H / 2 + Math.Min(28 / s, g.H / 2))); }
        _rotInside = !placed;
        rp = Clamp(rp);
        _handlePts[4] = rp;
        _rotHandle.Width = _rotHandle.Height = rs;
        _rotHandle.CornerRadius = new CornerRadius(rs / 2);
        _rotHandle.BorderThickness = new Thickness(2 / s);
        Canvas.SetLeft(_rotHandle, rp.X - rs / 2); Canvas.SetTop(_rotHandle, rp.Y - rs / 2);
        _rotStem.X1 = top.X; _rotStem.Y1 = top.Y; _rotStem.X2 = rp.X; _rotStem.Y2 = rp.Y; _rotStem.StrokeThickness = 1.5 / s;
        _selBox.Visibility = _rotHandle.Visibility = _rotStem.Visibility = Visibility.Visible;
        // DD1: clip frame solid purple (a layer's is dashed): clearly a main-track clip
        _selBox.StrokeDashArray = _handlesFor == 2 ? null : new DoubleCollection { 4, 3 };
        _selBox.StrokeThickness = (_handlesFor == 2 ? 2 : 1.5) / s;
        _handlesShown = true;
        InfoChip.Opacity = 0;   // the info text at the top left must not overlap the handles (preview-11)
        if (_cfDrag == CfDrag.None && _dragL == null)
        {
            var fb = Rect.Empty;
            for (int i = 0; i < 4; i++) fb.Union(A(g.Corner(i)));
            fb = Rect.Intersect(fb, PvVisibleRect());
            if (!fb.IsEmpty) PlaceFrameBar(fb, _handlesFor == 2, _selLayer);
        }
        else HideFrameBar();
    }

    /// Which handle p (OuterHost) is over: 0-3 corners, 4 rotate, -1 none
    int HandleAt(Point p)
    {
        if (!_handlesShown) return -1;
        double s = Math.Max(1e-6, _pvScale);
        if ((p - _handlePts[4]).Length <= (11 + 4) / s) return 4;
        int best = -1; double bd = (6 + 5) / s;
        for (int i = 0; i < 4; i++) { double d = (p - _handlePts[i]).Length; if (d <= bd) { bd = d; best = i; } }
        return best;
    }

    /// Layer at point q (layer canvas): visible content box (preview-13). The topmost; within the selected layer's box, the selected one if the upper one is larger.
    /// below (Alt+click): the layer under the selected one at that point (cycles)
    OverlayLayer LayerAt(Point q, bool below = false)
    {
        double tol = 5 / Math.Max(1e-6, _pvScale);
        var hits = new List<OverlayLayer>();
        for (int i = _layers.Count - 1; i >= 0; i--)   // list order = drawing order: the last on top
        {
            var L = _layers[i];
            if (!_geo.TryGetValue(L, out var g) || !_vis.TryGetValue(L, out var el) || el.Visibility != Visibility.Visible) continue;
            bool hit = g.Contains(q, tol) || (L == _selLayer && _selGeo is LGeo sg && sg.Contains(q, tol));
            if (hit) hits.Add(L);
        }
        if (hits.Count == 0) return null;
        if (!below)
        {
            // the topmost wins; but within the selected layer's box, if the upper layer is larger than it (like a full-screen video) the selected one is kept:
            // so selected text underneath can be dragged, and small text over a selected full-screen video can still be clicked
            var top = hits[0];
            if (_selLayer != null && top != _selLayer && hits.Contains(_selLayer) && _selGeo is LGeo sg2 && sg2.Contains(q, tol)
                && _geo.TryGetValue(top, out var tg) && tg.W * tg.H >= sg2.W * sg2.H) return _selLayer;
            return top;
        }
        int i0 = _selLayer != null ? hits.IndexOf(_selLayer) : -1;
        return i0 < 0 ? hits[Math.Min(1, hits.Count - 1)] : hits[(i0 + 1) % hits.Count];
    }

    void UpdatePreviewCursor(Point p)
    {
        if (_pvSpace || _pvPanning) { Stage.Cursor = _pvPanning ? Cursors.ScrollAll : Cursors.Hand; return; }
        if (_dragL != null || _cfDrag != CfDrag.None) return;
        if (_fc != FcKind.None) { Stage.Cursor = Cursors.Cross; return; }
        int h = HandleAt(p);
        if (h >= 0) { Stage.Cursor = h == 4 ? Cursors.Hand : h is 0 or 2 ? Cursors.SizeNWSE : Cursors.SizeNESW; return; }
        if (LayerAt(ToLayerCanvas(p)) != null) { Stage.Cursor = Cursors.SizeAll; return; }
        // DD1: move cursor over the selected clip; if not selected, a hand over the video (click: select)
        int cs = FrameClipSeg();
        if (cs >= 0 && ClipGeo(cs, _segs[cs].View) is LGeo cg && cg.Contains(p)) { Stage.Cursor = Cursors.SizeAll; return; }
        Stage.Cursor = null;
    }

    // ================================================================ mouse: preview (p: OuterHost coordinates)
    /// Press: first the selected layer's handles, then the layer whose visible content was clicked (Alt: the one below). true: something was grabbed (drag starts).
    /// false: empty space (caller: deselects / plays)
    bool PreviewPointerDown(Point p, ModifierKeys mods, int clicks = 1)
    {
        if (!_loaded || _cropEdit) return false;
        if (_fc != FcKind.None) return FcPointerDown(p, mods);   // DD1: crop mode (clip / layer)
        var q = ToLayerCanvas(p);
        if (_selLayer != null && !_playing && _handlesFor == 1)
        {
            int h = HandleAt(p);
            if (h == 4) return RotPointerDown(q);
            if (h >= 0) return ScalePointerDown(q, h);
        }
        // DD1: handles of the selected main-track clip (same frame as layers)
        int cs = FrameClipSeg();
        if (cs >= 0 && _handlesFor == 2 && !_playing)
        {
            int h = HandleAt(p);
            if (h == 4) return ClipPointerDown(p, CfDrag.Rotate, cs);
            if (h >= 0) return ClipPointerDown(p, CfDrag.Scale, cs);
        }
        var L = LayerAt(q, mods.HasFlag(ModifierKeys.Alt));
        // DD1: no layer, over the video: the part at the playhead gets selected and moved; outside the video (empty): false (deselect)
        if (L == null) return ClipAtPointerDown(p, mods);
        if (!OverlayPointerDown(L, q, mods, clicks)) return true;   // double click: edit the text (grabbed but no drag)
        return true;
    }

    void PreviewPointerMove(Point p, ModifierKeys mods)
    {
        if (_fcDrag >= 0) { FcPointerMove(p, mods); return; }
        if (_cfDrag != CfDrag.None) { ClipPointerMove(p, mods); return; }
        if (_dragL == null) return;
        OverlayPointerMove(ToLayerCanvas(p), mods);
    }

    bool PreviewPointerUp(Point p, ModifierKeys mods)
    {
        if (_fcDrag >= 0) return FcPointerUp();
        if (_cfDrag != CfDrag.None) return ClipPointerUp();
        if (_dragL == null) return false;
        return OverlayPointerUp();
    }

    // ================================================================ snapping guides (preview-7)
    /// At drag start: canvas edges / center and the edges / centers of other visible layers; left / center / right (top / center / bottom)
    /// distances relative to the center of the dragged layer's box
    void PrepareLayerSnap(OverlayLayer L)
    {
        double W = OW, H = OH;
        var xs = new List<double> { 0, W / 2, W }; var ys = new List<double> { 0, H / 2, H };
        foreach (var o in _layers)
        {
            if (o == L || !_geo.TryGetValue(o, out var g)) continue;
            if (!_vis.TryGetValue(o, out var el) || el.Visibility != Visibility.Visible) continue;
            var b = g.Bounds;
            xs.Add(b.Left); xs.Add(b.X + b.Width / 2); xs.Add(b.Right);
            ys.Add(b.Top); ys.Add(b.Y + b.Height / 2); ys.Add(b.Bottom);
        }
        _snapCandX = xs.ToArray(); _snapCandY = ys.ToArray();
        LGeo? gg = L == _selLayer && _selGeo.HasValue ? _selGeo : _geo.TryGetValue(L, out var g2) ? g2 : null;
        double cx = L.X * W, cy = L.Y * H;
        if (gg is LGeo gl)
        {
            var b = gl.Bounds;
            _snapOffX = new[] { b.Left - cx, b.X + b.Width / 2 - cx, b.Right - cx };
            _snapOffY = new[] { b.Top - cy, b.Y + b.Height / 2 - cy, b.Bottom - cy };
        }
        else { _snapOffX = new[] { 0.0 }; _snapOffY = new[] { 0.0 }; }
    }

    /// Snaps the layer's center (canvas pixels) to the nearest guide; 6 screen pixel threshold. Alt: off. Shows the guide line.
    (double x, double y) SnapLayerCenter(double ex, double ey, ModifierKeys mods)
    {
        HideGuides();
        if (mods.HasFlag(ModifierKeys.Alt) || _snapCandX == null) return (ex, ey);
        double thr = 6 / Math.Max(1e-6, _pvScale);
        static (double d, double at) Best(double e, double[] offs, double[] cands, double thr)
        {
            double bd = double.MaxValue, at = double.NaN;
            foreach (var o in offs)
                foreach (var c in cands)
                {
                    double d = c - (e + o);
                    if (Math.Abs(d) < thr && Math.Abs(d) < Math.Abs(bd)) { bd = d; at = c; }
                }
            return double.IsNaN(at) ? (0, double.NaN) : (bd, at);
        }
        var (dx, gx) = Best(ex, _snapOffX, _snapCandX, thr);
        var (dy, gy) = Best(ey, _snapOffY, _snapCandY, thr);
        if (!double.IsNaN(gx)) { ex += dx; ShowGuide(true, gx); }
        if (!double.IsNaN(gy)) { ey += dy; ShowGuide(false, gy); }
        return (ex, ey);
    }

    void ShowGuide(bool vertical, double at)
    {
        if (_guideV == null) return;
        var vr = PvVisibleRect(); var o = LayerOrigin; double s = Math.Max(1e-6, _pvScale);
        var l = vertical ? _guideV : _guideH;
        if (vertical) { l.X1 = l.X2 = at + o.X; l.Y1 = vr.Top; l.Y2 = vr.Bottom; }
        else { l.Y1 = l.Y2 = at + o.Y; l.X1 = vr.Left; l.X2 = vr.Right; }
        l.StrokeThickness = 1.2 / s;
        l.Visibility = Visibility.Visible;
    }

    void HideGuides()
    {
        if (_guideV == null) return;
        _guideV.Visibility = _guideH.Visibility = Visibility.Collapsed;
    }

    bool GuideShown(bool vertical) => (vertical ? _guideV : _guideH)?.Visibility == Visibility.Visible;

    // ================================================================ arrow keys: nudge the selected layer (preview-10)
    /// dx, dy: canvas pixels (Shift: 10). Consecutive presses are one undo step. false: no layer to nudge
    bool NudgeLayerPos(double dx, double dy)
    {
        if (_selKind != SelKind.Layer || _selLayers.Count == 0 || _playing || OW <= 0) return false;
        var list = SelectedLayers().Where(l => !LayerLocked(l)).ToList();
        if (list.Count == 0) { Toast(Loc.T("prev.layer_track_locked")); return true; }
        PushUndo(list.Count == 1 ? Loc.T("sel.undo.layer_nudged") : Loc.F("sel.undo.layers_nudged", list.Count), "nudgepos");
        foreach (var L in list)
        {
            L.X += dx / OW; L.Y += dy / OH;
            AutoKey(L);
        }
        UpdateEditorFields(); UpdateOverlays();
        return true;
    }

    /// From OnKey: with the preview focused (last click was in the preview) arrows nudge the layer; with the timeline focused, frame step (like Premiere)
    bool PreviewArrowKey(Key key, ModifierKeys mods)
    {
        if (key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return false;
        if ((mods & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return false;
        if (!_loaded || !PreviewBorder.IsKeyboardFocusWithin || _cropEdit) return false;
        double st = mods.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        double dx = key == Key.Left ? -st : key == Key.Right ? st : 0, dy = key == Key.Up ? -st : key == Key.Down ? st : 0;
        return NudgeLayerPos(dx, dy);
    }

    /// Space: held while zoomed in = pan mode (on release without dragging, play / pause). true: handled
    bool PreviewSpaceDown(KeyEventArgs e)
    {
        if (e.Key != Key.Space || !_loaded) return false;
        if (_pvSpace) { e.Handled = true; return true; }   // repeating key
        if (!_pvOverflow || !PreviewBorder.IsMouseOver || Keyboard.Modifiers != ModifierKeys.None) return false;
        _pvSpace = true; _pvSpaceUsed = false;
        Stage.Cursor = Cursors.Hand;
        e.Handled = true;
        return true;
    }
}
