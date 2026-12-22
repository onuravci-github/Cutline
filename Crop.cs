using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Controls.Primitives;
using Path = System.Windows.Shapes.Path;

namespace VideoEditor;

/// Framing crop: reduces the output canvas to a region of the video. The cropped area is the new canvas for layers, subtitles and export.
/// IP7: when the framing changes, layers stay in place in the video content (PreviewUI.RemapForCanvas; live while editing); while editing,
/// layers are drawn in the rectangle being edited (no jumping), handle sizes follow the current stage scale (_pvScale).
public partial class MainWindow
{
    Rect? _crop;               // in pixels of the rotated full frame
    int _cropRot;              // rotation the crop was made in (crop is reset if it changes)
    bool _cropEdit;
    double _cropAspect;        // 0 = free
    Canvas _cropLayer;
    Path _cropDim;
    Rectangle _cropFrame;
    readonly Line[] _cropThirds = new Line[4];
    readonly Rectangle[] _cropHandles = new Rectangle[8];
    int _cropDrag = -1;        // 0-7 handle, 8 = move
    bool _cropBegun;           // undo record already taken during this drag
    Point _cropP0;
    Rect _cropR0;

    double FullW => _rot % 180 != 0 ? VideoHost.Height : VideoHost.Width;
    double FullH => _rot % 180 != 0 ? VideoHost.Width : VideoHost.Height;
    bool CropApplied => _crop.HasValue && !_cropEdit;
    double CropOffX => CropApplied ? _crop.Value.X : 0;
    double CropOffY => CropApplied ? _crop.Value.Y : 0;

    void InitCrop()
    {
        _cropLayer = new Canvas { Visibility = Visibility.Collapsed, Background = Brushes.Transparent, Cursor = Cursors.Cross };
        _cropDim = new Path { Fill = new SolidColorBrush(Color.FromArgb(0xA8, 0, 0, 0)), IsHitTestVisible = false };
        _cropFrame = new Rectangle { Stroke = Brushes.White, IsHitTestVisible = false };
        _cropLayer.Children.Add(_cropDim);
        _cropLayer.Children.Add(_cropFrame);
        for (int i = 0; i < 4; i++) { _cropThirds[i] = new Line { Stroke = new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)), IsHitTestVisible = false }; _cropLayer.Children.Add(_cropThirds[i]); }
        Cursor[] cur = { Cursors.SizeNWSE, Cursors.SizeNS, Cursors.SizeNESW, Cursors.SizeWE, Cursors.SizeNWSE, Cursors.SizeNS, Cursors.SizeNESW, Cursors.SizeWE };
        for (int i = 0; i < 8; i++)
        {
            int k = i;
            var h = new Rectangle { Fill = Brushes.White, Stroke = (Brush)FindResource("Accent"), Cursor = cur[i] };
            h.MouseLeftButtonDown += (s, e) => { CropPointerDown(k, e.GetPosition(_cropLayer)); _cropLayer.CaptureMouse(); e.Handled = true; };
            _cropHandles[i] = h;
            _cropLayer.Children.Add(h);
        }
        _cropLayer.MouseLeftButtonDown += (s, e) =>
        {
            var p = e.GetPosition(_cropLayer);
            var r = CurCropRect();
            if (r.Contains(p)) { CropPointerDown(8, p); _cropLayer.CaptureMouse(); }
            e.Handled = true;
        };
        _cropLayer.MouseMove += (s, e) => { if (e.LeftButton == MouseButtonState.Pressed) CropPointerMove(e.GetPosition(_cropLayer), Keyboard.Modifiers); };
        _cropLayer.MouseLeftButtonUp += (s, e) => { CropPointerUp(); _cropLayer.ReleaseMouseCapture(); };
        _cropLayer.MouseMove += (s, e) => { if (_cropDrag < 0) _cropLayer.Cursor = CurCropRect().Contains(e.GetPosition(_cropLayer)) ? Cursors.SizeAll : Cursors.Arrow; };
        AdornCanvas.Children.Add(_cropLayer);
        TglCrop.Checked += (s, e) => { if (!_fcSync) BeginCropEdit(); };
        TglCrop.Unchecked += (s, e) => { if (!_fcSync) EndCropEdit(); };
        BuildCropBar();
        CropBar.MouseLeftButtonDown += (s, e) => e.Handled = true;
    }

    Rect CurCropRect() => _crop ?? new Rect(0, 0, FullW, FullH);

    /// Sizes OuterHost to the canvas (called from ApplyLook): full frame while editing the framing; the centered 9:16 if smart 9:16 crop is on
    /// (consistency-6); otherwise the framing or the full frame. Then the stage (zoom, off-canvas) and handles are updated together (preview-12).
    void ApplyCropLayout()
    {
        double fw = FullW, fh = FullH;
        if (_crop.HasValue && (_cropRot != _rot || _crop.Value.Right > fw + 0.5 || _crop.Value.Bottom > fh + 0.5)) _crop = null;
        var r = _cropEdit ? new Rect(0, 0, fw, fh) : LayerCanvasRect();
        OuterHost.Width = r.Width; OuterHost.Height = r.Height;
#if MAC
        FrameworkElement place = VideoHostBox;   // carries VideoHost's LayoutTransform
#else
        FrameworkElement place = VideoHost;
#endif
        Canvas.SetLeft(place, -r.X); Canvas.SetTop(place, -r.Y);
        ApplyCanvasVisual(r);   // canvas with edges: outside the video area is black / blurred
        PlaceLayerCanvas();
        LayoutStage();
        UpdateCropAdorner();
        UpdateCropBar();
        UpdateAspectText();
    }

    /// The crop button (C) works in every mode (DD1): with a main-track clip selected, the clip's image; with an image / video layer selected, the
    /// layer's image (FrameEditUI crop mode); with nothing selected, the framing of the whole video (also with a canvas with edges: framing first, then canvas).
    void BeginCropEdit()
    {
        if (!_loaded) { TglCrop.IsChecked = false; return; }
        if (FrameCropTarget)
        {
            BeginFrameCrop();
            if (_fc == FcKind.None && TglCrop.IsChecked == true) { _fcSync = true; TglCrop.IsChecked = false; _fcSync = false; }
            return;
        }
        if (ReframeOn)
        {
            // smart 9:16 crop decides the framing itself; the user's framing is ignored on export
            TglCrop.IsChecked = false;
            Toast(Loc.T("crop.reframe_on"));
            return;
        }
        if (_selLayer != null) SelectLayer(null, false);
        _cropUndo0 = _undo.Count + (_pend != null ? 1 : 0);
        _cropEdit = true;
        _cropLayer.Visibility = Visibility.Visible;
        CropBar.Visibility = Visibility.Visible;
        ApplyCropLayout();
        RebuildVisuals();
    }

    int _cropUndo0;

    /// Esc: cancel editing the whole video's framing (undo steps taken during the edit are undone and discarded)
    void CancelCropEdit()
    {
        if (!_cropEdit) return;
        SettleUndo(true);
        int n = _undo.Count - _cropUndo0;
        _cropEdit = false;
        if (TglCrop.IsChecked == true) { _fcSync = true; TglCrop.IsChecked = false; _fcSync = false; }
        _cropLayer.Visibility = Visibility.Collapsed;
        CropBar.Visibility = Visibility.Collapsed;
        if (n > 0)
        {
            int r0 = _redo.Count;
            UndoRedo(true, n);
            if (_redo.Count > r0) _redo.RemoveRange(r0, _redo.Count - r0);   // the canceled edit must not be redoable
            UpdateUndoButtons();
        }
        ApplyLook();
        RebuildVisuals();
        _subShownKey = null; UpdateSubs();
        Toast(Loc.T("crop.canceled"));
    }

    void EndCropEdit()
    {
        if (_fc != FcKind.None) { EndFrameCrop(true); return; }   // DD1: clip / layer crop mode
        if (!_cropEdit) return;
        _cropEdit = false;
        if (TglCrop.IsChecked == true) TglCrop.IsChecked = false;
        _cropLayer.Visibility = Visibility.Collapsed;
        CropBar.Visibility = Visibility.Collapsed;
        _cropEdit = true; var before = LayerCanvasRect(); _cropEdit = false;
        if (_crop.HasValue && _crop.Value.Width >= FullW - 1 && _crop.Value.Height >= FullH - 1) _crop = null;
        RemapForCanvas(before, LayerCanvasRect());   // a framing very close to full frame was removed (layers were already remapped live while editing)
        ApplyLook();
        RebuildVisuals();
        _subShownKey = null; UpdateSubs();
        int outside = AppSettings.Cur.LayersFollowCrop ? LayersOutsideCanvas() : 0;
        if (_crop.HasValue) Toast(Loc.F("crop.size_toast", (int)_crop.Value.Width, (int)_crop.Value.Height) + OutsideNote(outside));
        else if (outside > 0) Toast(Loc.T("crop.removed") + OutsideNote(outside));
    }

    void SetCrop(Rect r)
    {
        double fw = FullW, fh = FullH;
        double rw = Math.Clamp(r.Width, 16, fw), rh = Math.Clamp(r.Height, 16, fh);
        r = new Rect(Math.Clamp(r.X, 0, fw - rw), Math.Clamp(r.Y, 0, fh - rh), rw, rh);
        // export needs even pixel sizes
        r = new Rect(Math.Floor(r.X / 2) * 2, Math.Floor(r.Y / 2) * 2, Math.Max(16, Math.Floor(r.Width / 2) * 2), Math.Max(16, Math.Floor(r.Height / 2) * 2));
        var before = LayerCanvasRect();
        _crop = r; _cropRot = _rot;
        // while editing: layers and subtitle size stay in place in the content live (same undo step; lossless transform, comes back when pulled back)
        if (_cropEdit) { RemapForCanvas(before, LayerCanvasRect()); PlaceLayerCanvas(); UpdateOverlays(); _subShownKey = null; UpdateSubs(); }
        UpdateCropAdorner();
        UpdateCropBar();
    }

    void SetCropAspect(double a)
    {
        if (a > 0) PushUndo(Loc.T("crop.undo_aspect"));
        _cropAspect = a;
        double fw = FullW, fh = FullH;
        if (a <= 0) { UpdateCropBar(); return; }
        var cur = CurCropRect();
        double w = Math.Min(fw, fh * a), h = w / a;
        double cx = cur.X + cur.Width / 2, cy = cur.Y + cur.Height / 2;
        SetCrop(new Rect(cx - w / 2, cy - h / 2, w, h));
    }

    // ---- mouse: event handlers only call these (p: crop layer coordinate); tests can call them directly
    /// k: 0-7 handle (clockwise from top-left), 8 = move the frame
    void CropPointerDown(int k, Point p)
    {
        _cropDrag = k;
        _cropBegun = false;
        _cropP0 = p;
        _cropR0 = CurCropRect();
    }

    void CropPointerUp() { _cropDrag = -1; _cropBegun = false; UpdateUndoButtons(); }

    void CropPointerMove(Point p, ModifierKeys mods)
    {
        if (_cropDrag < 0) return;
        if (!_cropBegun) { _cropBegun = true; PushUndo(_cropDrag == 8 ? Loc.T("crop.undo_moved") : Loc.T("crop.undo_resized")); }
        double dx = p.X - _cropP0.X, dy = p.Y - _cropP0.Y;
        var r0 = _cropR0;
        double fw = FullW, fh = FullH;
        if (_cropDrag == 8) { SetCrop(new Rect(r0.X + dx, r0.Y + dy, r0.Width, r0.Height)); return; }
        // handles: 0 top-left, 1 top, 2 top-right, 3 right, 4 bottom-right, 5 bottom, 6 bottom-left, 7 left
        int k = _cropDrag;
        bool L = k is 0 or 6 or 7, R = k is 2 or 3 or 4, T = k is 0 or 1 or 2, B = k is 4 or 5 or 6;
        double x0 = r0.Left, x1 = r0.Right, y0 = r0.Top, y1 = r0.Bottom;
        if (L) x0 = Math.Clamp(x0 + dx, 0, x1 - 16);
        if (R) x1 = Math.Clamp(x1 + dx, x0 + 16, fw);
        if (T) y0 = Math.Clamp(y0 + dy, 0, y1 - 16);
        if (B) y1 = Math.Clamp(y1 + dy, y0 + 16, fh);
        double a = _cropAspect > 0 ? _cropAspect : mods.HasFlag(ModifierKeys.Shift) ? r0.Width / r0.Height : 0;
        if (a > 0)
        {
            double w = x1 - x0, h = y1 - y0;
            if (k is 1 or 5) w = h * a;                 // top/bottom edge: height decides
            else if (k is 3 or 7) h = w / a;            // right/left edge: width decides
            else if (w / h > a) w = h * a; else h = w / a;
            // fit (relative to the fixed edge / center)
            double cx0 = r0.X + r0.Width / 2, cy0 = r0.Y + r0.Height / 2;
            double maxW = k is 1 or 5 ? 2 * Math.Min(cx0, fw - cx0) : L ? r0.Right : fw - r0.Left;
            double maxH = k is 3 or 7 ? 2 * Math.Min(cy0, fh - cy0) : T ? r0.Bottom : fh - r0.Top;
            if (w > maxW) { w = maxW; h = w / a; }
            if (h > maxH) { h = maxH; w = h * a; }
            if (k is 1 or 5) { double cx = r0.X + r0.Width / 2; x0 = cx - w / 2; x1 = cx + w / 2; }
            else { if (L) x0 = r0.Right - w; else x1 = r0.Left + w; }
            if (k is 3 or 7) { double cy = r0.Y + r0.Height / 2; y0 = cy - h / 2; y1 = cy + h / 2; }
            else { if (T) y0 = r0.Bottom - h; else y1 = r0.Top + h; }
        }
        SetCrop(RectOf(new Point(x0, y0), new Point(x1, y1)));
    }

    void UpdateCropAdorner()
    {
        if (_cropLayer == null || !_cropEdit) return;
        double fw = FullW, fh = FullH;
        _cropLayer.Width = fw; _cropLayer.Height = fh;
        var r = CurCropRect();
        double z = Math.Max(0.01, _pvScale);   // current stage scale (does not wait for layout; preview-12)
        var gg = new GeometryGroup { FillRule = FillRule.EvenOdd };
        gg.Children.Add(new RectangleGeometry(new Rect(0, 0, fw, fh)));
        gg.Children.Add(new RectangleGeometry(r));
        _cropDim.Data = gg;
        _cropFrame.Width = r.Width; _cropFrame.Height = r.Height; _cropFrame.StrokeThickness = 1.5 / z;
        Canvas.SetLeft(_cropFrame, r.X); Canvas.SetTop(_cropFrame, r.Y);
        for (int i = 0; i < 2; i++)
        {
            double fx = r.X + r.Width * (i + 1) / 3, fy = r.Y + r.Height * (i + 1) / 3;
            var v = _cropThirds[i]; v.X1 = v.X2 = fx; v.Y1 = r.Top; v.Y2 = r.Bottom; v.StrokeThickness = 1 / z;
            var hl = _cropThirds[i + 2]; hl.Y1 = hl.Y2 = fy; hl.X1 = r.Left; hl.X2 = r.Right; hl.StrokeThickness = 1 / z;
        }
        double hs = 12 / z;
        Point[] pts = { r.TopLeft, new(r.X + r.Width / 2, r.Top), r.TopRight, new(r.Right, r.Y + r.Height / 2), r.BottomRight, new(r.X + r.Width / 2, r.Bottom), r.BottomLeft, new(r.Left, r.Y + r.Height / 2) };
        for (int i = 0; i < 8; i++)
        {
            var h = _cropHandles[i];
            h.Width = h.Height = hs; h.StrokeThickness = 1.5 / z;
            Canvas.SetLeft(h, pts[i].X - hs / 2); Canvas.SetTop(h, pts[i].Y - hs / 2);
        }
    }

    // ---------------------------------------------------------------- top bar (aspect ratios)
    ToggleButton _cropLock;
    TextBlock _cropSize;

    void BuildCropBar()
    {
        // UX round 1: the aspect picker is only in Project > General and below the preview; here only locking the current ratio (CapCut's "keep ratio")
        var wp = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        wp.Children.Add(new TextBlock { Text = Loc.T("crop.bar_title"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0) });
        _cropLock = new ToggleButton
        {
            Style = (Style)FindResource("Chip"), Height = 28, FontSize = 12, Margin = new Thickness(0, 0, 4, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = "\uE72E", FontFamily = (FontFamily)FindResource("Icons"), FontSize = Fs(11), VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = Loc.T("crop.keep_ratio"), Margin = new Thickness(6, 0, 0, 0) } } },
            ToolTip = Loc.T("crop.keep_ratio_tip"),
        };
        _cropLock.Click += (s, e) => { var r = CurCropRect(); _cropAspect = _cropLock.IsChecked == true ? r.Width / Math.Max(1, r.Height) : 0; UpdateCropBar(); };
        wp.Children.Add(_cropLock);
        _cropSize = new TextBlock { Foreground = (Brush)FindResource("TextDim"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 10, 0) };
        wp.Children.Add(_cropSize);
        var reset = new Button { Content = Loc.T("common.reset"), Height = 28, FontSize = 12, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 4, 0), ToolTip = Loc.T("crop.remove_crop_tip") };
        reset.Click += (s, e) =>
        {
            PushUndo(Loc.T("crop.removed"));
            var before = LayerCanvasRect();
            _crop = null; _cropAspect = 0;
            if (_cropEdit) { RemapForCanvas(before, LayerCanvasRect()); PlaceLayerCanvas(); UpdateOverlays(); _subShownKey = null; UpdateSubs(); }
            UpdateCropAdorner(); UpdateCropBar();
        };
        var done = new Button { Content = Loc.T("crop.done"), Height = 28, FontSize = 12, Padding = new Thickness(14, 0, 14, 0), Style = (Style)FindResource("AccentButton"), ToolTip = Loc.T("crop.done_tip") };
        done.Click += (s, e) => EndCropEdit();
        var cancel = new Button { Content = Loc.T("common.cancel"), Height = 28, FontSize = 12, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 4, 0), ToolTip = Loc.T("crop.cancel_tip") };
        cancel.Click += (s, e) => CancelCropEdit();
        wp.Children.Add(reset); wp.Children.Add(cancel); wp.Children.Add(done);
        CropBar.Child = wp;
    }

    void UpdateCropBar()
    {
        if (_cropSize == null) return;
        var r = CurCropRect();
        _cropSize.Text = $"{(int)r.Width}×{(int)r.Height}";
        if (_cropLock != null && _cropLock.IsChecked != _cropAspect > 0) _cropLock.IsChecked = _cropAspect > 0;
    }
}
