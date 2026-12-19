using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.IO.Path;

namespace VideoEditor;

/// App shell (UI1): panel arrows, the aspect and "More" menus under the preview,
/// Speed ▾ / Reverse / Freeze on the timeline toolbar, layout migration (new default widths on first launch).
public partial class MainWindow
{
    // ================================================================ layout migration
    /// With the new shell, panel widths and the timeline height are reset to the new defaults once
    void MigrateLayout()
    {
        var s = AppSettings.Cur;
        if (s.LayoutVer >= 3) return;
        if (s.LayoutVer < 2)
        {
            s.MediaWidth = DefaultMediaW;
            s.RightWidth = DefaultRightW;
            s.MediaHidden = false;
        }
        s.TimelineH = DefaultTimelineH();   // UX round 1 (LayoutVer 3): lower timeline, bigger preview
        s.LayoutVer = 3;
        s.Save();
    }

    /// Default timeline height: ~33% of the window (240–400 px). UX round 1: preview first (used to be 42%);
    /// if the tracks don't fit, rows are compressed (Timeline.FitRows)
    double DefaultTimelineH()
    {
        double h = WindowState == WindowState.Maximized || double.IsNaN(Height) ? SystemParameters.WorkArea.Height : Height;
        return Math.Round(Math.Clamp(h * 0.33, 240, 400));
    }

    // ================================================================ right panel
    // UI2: the right panel is an inspector driven by the selection (InspectorUI.cs: SyncInspector, ShowInspectorTab). The old ShowRightPage / RightPage are gone.

    // ================================================================ panel arrows
    void InitShell()
    {
        BtnMedia.Click += (s, e) => ToggleMediaPanel();
        BtnAspect.Click += (s, e) => ShowAspectMenu();
        BtnMore.Click += (s, e) => ShowMoreMenu();
        // DD2: the Speed ▾ / Audio ▾ dropdown buttons are gone: inline sliders on the toolbar (TlInlineUI.cs). The menus (ShowSpeedMenu /
        // ShowAudioMenu) remain in code and open next to the sliders.
        BtnReverse.Click += (s, e) => ReverseTargets();
        // Freeze: TlInlineUI.FreezeClick (the selected video layer's frame, otherwise the main track)
        // the play bar isn't scaled (UX round 1): when narrow, labels drop first, then aspect and zoom move to the ⋯ menu
        if (((FrameworkElement)BtnPlay.Parent).Parent is FrameworkElement playBar)
            playBar.SizeChanged += (o, e) => LayoutPlayBar();
        UpdateAspectText();
        InitInspector();    // right panel: inspector driven by the selection (UI2)
        InitTlInline();     // DD2: inline Speed / Audio on the toolbar
        // in a narrow window the library collapses to an icon strip so the preview stays big (UX round 1)
        Root.SizeChanged += (o, e) => { if (e.WidthChanged) AutoCollapseLibrary(e.PreviousSize.Width, e.NewSize.Width); AutoCompactLayout(); };
    }

    /// UX round 2: in a small window the preview comes first. Below 800 px height the timeline is at most 28% (track rows are compressed by
    /// Timeline.FitRows), above that at most 50%; below 1400 width the inspector is at most 300 px. The user's setting (TimelineH, RightWidth) is unchanged:
    /// it comes back when the window grows. Applied only when the window size changes (resizing by hand with the splitter is free).
    void AutoCompactLayout()
    {
        double h = Root.ActualHeight, w = Root.ActualWidth;
        if (h <= 0 || w <= 0 || TimelineRow == null) return;
        double want = Math.Clamp(AppSettings.Cur.TimelineH, 190, 900);
        want = Math.Min(want, h < 800 ? Math.Max(190, Math.Round(h * 0.28)) : Math.Round(h * 0.5));
        // DD fix 1: even in a small window V1 + two upper tracks (+ the empty drop strip on top) + music are visible without scrolling (most compact rows);
        // at least 58% remains for the preview
        if (h < 800) want = Math.Max(want, Math.Min(TimelineFloorH(), Math.Round(h * 0.42)));
        if (Math.Abs(TimelineRow.Height.Value - want) > 1) TimelineRow.Height = new GridLength(want);
        if (RightPanel.Visibility == Visibility.Visible && RightCol.Width.Value > 0)
        {
            double rw = Math.Clamp(AppSettings.Cur.RightWidth, RightCol.MinWidth, Math.Max(RightCol.MinWidth, RightCol.MaxWidth));
            if (w < NarrowW) rw = Math.Max(RightCol.MinWidth, Math.Min(rw, 300));
            if (Math.Abs(RightCol.Width.Value - rw) > 1) RightCol.Width = new GridLength(rw);
        }
    }

    /// DD fix 1: minimum timeline height: toolbar + ruler + two upper tracks + empty drop strip + V1 (+ subtitle strip) + music, with the most compact rows
    double TimelineFloorH()
    {
        double over = TimelineRow.ActualHeight > 0 && TLVScroll.ActualHeight > 0 ? TimelineRow.ActualHeight - TLVScroll.ActualHeight : 80;
        _tlFloorSubs = _subs.Count > 0;
        return Math.Ceiling(Timeline.NeedH(2, true, true, _tlFloorSubs.Value, -1) + Math.Clamp(over, 60, 110) + 2);
    }

    /// The minimum height changes when the subtitle row appears / disappears (called by RefreshAll)
    bool? _tlFloorSubs;
    void CheckTimelineFloor() { if (_tlFloorSubs.HasValue && _tlFloorSubs != (_subs.Count > 0)) AutoCompactLayout(); }

    /// Below this window width the library collapses to an icon strip on its own; it reopens when the window widens again
    const double NarrowW = 1400;
    bool _libAutoCollapsed;

    void AutoCollapseLibrary(double prevW, double w)
    {
        if (w <= 0) return;
        bool wasWide = prevW <= 0 || prevW >= NarrowW;
        if (w < NarrowW && wasWide && !_libCollapsed) { SetMediaHidden(true); _libAutoCollapsed = true; }
        else if (w >= NarrowW && prevW > 0 && prevW < NarrowW && _libAutoCollapsed && _libCollapsed) { SetMediaHidden(false); _libAutoCollapsed = false; }
    }

    /// Right side of the play bar: 0 = everything labeled, 1 = icons without labels (Loop, zoom −/+ hidden), 2 = aspect and zoom in the ⋯ menu
    int _playBarLevel = -1;
    bool _playBarLaying;

    /// Fits the right side: no scaling (text doesn't shrink); what doesn't fit first drops its label, then moves to the ⋯ menu
    void LayoutPlayBar()
    {
        if (_playBarLaying || PlayBarRight == null || ((FrameworkElement)BtnPlay.Parent).Parent is not Grid bar || bar.ActualWidth <= 0) return;
        _playBarLaying = true;
        try
        {
            var center = (FrameworkElement)BtnPlay.Parent;
            center.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double avail = (bar.ActualWidth - center.DesiredSize.Width) / 2 - 4;
            // DD1: the aspect button is hidden last. DD fix 1: the edge label turns into an icon first, the "Aspect" label drops last
            int level = 0;
            for (; level < PlayBarMaxLevel; level++)
            {
                ApplyPlayBarLevel(level);
                PlayBarRight.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (PlayBarRight.DesiredSize.Width <= avail) break;
            }
            if (level == PlayBarMaxLevel) ApplyPlayBarLevel(PlayBarMaxLevel);
        }
        finally { _playBarLaying = false; }
    }

    /// Test / ui-shot: bar measurements and the chosen level
    string PlayBarInfo()
    {
        var center = (FrameworkElement)BtnPlay.Parent;
        var bar = (FrameworkElement)center.Parent;
        int keep = _playBarLevel;
        var w = new List<string>();
        for (int l = 0; l <= PlayBarMaxLevel; l++)
        {
            ApplyPlayBarLevel(l);
            PlayBarRight.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            w.Add($"{l}: {PlayBarRight.DesiredSize.Width:0} [" + string.Join(" ", PlayBarRight.Children.OfType<FrameworkElement>().Select(c => $"{c.Name}={c.DesiredSize.Width:0}")) + "]");
        }
        ApplyPlayBarLevel(keep);
        return $"bar {bar.ActualWidth:0} · center {center.ActualWidth:0} · level {keep}\n" + string.Join("\n", w);
    }

    void ApplyPlayBarLevel(int level)
    {
        _playBarLevel = level;
        var vis = (bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        // when an inner element's visibility changes the measure chain (element → bar) is invalidated so it can be measured right away
        void Set(UIElement e, Visibility v)
        {
            if (e.Visibility == v) return;
            e.Visibility = v;
            for (DependencyObject d = e; d != null && d != PlayBarRight; d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d)) (d as UIElement)?.InvalidateMeasure();
            PlayBarRight.InvalidateMeasure();
        }
        // DD fix 1 levels: 0 everything · 1 Loop label and zoom −/+ hidden · 2 edge label (" · blurred") turns into an icon ·
        // 3 zoom moves to the ⋯ menu · 4 aspect icon hidden · 5 "Aspect" label hidden · 6 aspect moves to the ⋯ menu
        if (TglLoop.Content is StackPanel sp && sp.Children.Count > 1) Set(sp.Children[1], vis(level == 0));
        if (BtnAspect.Content is StackPanel ap && ap.Children.Count > 0) Set(ap.Children[0], vis(level < 4));
        bool edge = !string.IsNullOrEmpty(_aspectEdge);
        Set(AspectEdgeText, vis(edge && level < 2));
        Set(AspectEdgeIcon, vis(edge && level >= 2));
        Set(AspectLabel, vis(level < 5));
        Set(BtnAspect, vis(level < 6));
        Set(PreviewZoomHost, vis(level < 3));
        if (PreviewZoomHost.Children.Count == 3) { Set(PreviewZoomHost.Children[0], vis(level == 0)); Set(PreviewZoomHost.Children[2], vis(level == 0)); }
        BtnMore.ToolTip = level >= 6 ? Loc.T("shell.more_tip_6") : level >= 3 ? Loc.T("shell.more_tip_3") : Loc.T("shell.more_tip_0");
    }

    const int PlayBarMaxLevel = 6;
    /// Edge suffix on the aspect button ("blurred" / "black"; empty if none) and the button's full text ("9:16 · blurred"; tests)
    string _aspectEdge = "";
    string AspectFull => (AspectText?.Text ?? "") + (string.IsNullOrEmpty(_aspectEdge) ? "" : " · " + _aspectEdge);

    // ================================================================ aspect (Original, 16:9, 9:16, 1:1, 4:5)
    static readonly (string name, string hint, double a)[] AspectPresets =
    {
        ("16:9", Loc.T("shell.aspect.16_9"), 16 / 9.0), ("9:16", Loc.T("shell.aspect.9_16"), 9 / 16.0), ("1:1", Loc.T("shell.aspect.1_1"), 1.0), ("4:5", Loc.T("shell.aspect.4_5"), 0.8),
    };

    /// Edges when an aspect is chosen (WP7, preview-15): crop = centered crop; black / blurred edges = the whole picture fits the canvas
    static readonly (string key, string name, string tip)[] AspectFills =
    {
        ("crop", Loc.T("shell.fill.crop"), Loc.T("shell.fill.crop_tip")),
        ("black", Loc.T("shell.fill.black"), Loc.T("shell.fill.black_tip")),
        ("blur", Loc.T("shell.fill.blur"), Loc.T("shell.fill.blur_tip")),
    };

    /// DD fix 2: does the edge choice have a visible effect: an aspect is chosen or a clip has a different aspect than the video
    bool EdgeHasEffect() => !_loaded || CurAspect() > 0 || Enumerable.Range(0, _segs.Count).Any(i => !ClipSameAspect(i));

    /// Current output aspect (0 = original): the edged canvas, otherwise the crop
    double CurAspect() => _canvasA > 0 ? _canvasA : _crop.HasValue ? _crop.Value.Width / Math.Max(1, _crop.Value.Height) : 0;

    /// Current edge mode: with an edged canvas its background, with a crop "crop", without an aspect the last chosen
    string CurFill => _canvasA > 0 ? (_canvasBg == "blur" ? "blur" : "black") : _crop.HasValue ? "crop" : _clipFill;

    void ShowAspectMenu()
    {
        var m = new ContextMenu { PlacementTarget = BtnAspect, Placement = PlacementMode.Top };
        double fw = FullW, fh = FullH, ca = CurAspect();
        string orig = _loaded && fh > 0 ? Loc.F("shell.original_with", AspectName(fw / fh) ?? $"{(int)fw}×{(int)fh}") : Loc.T("shell.original");
        MI(m, orig, null, () => SetOutputAspect(0), _loaded, ca <= 0);
        m.Items.Add(new Separator());
        foreach (var (n, hint, a) in AspectPresets)
        {
            double av = a;
            bool cur = ca > 0 && Math.Abs(ca - a) / a < 0.02;
            MI(m, $"{n}   {hint}", null, () => SetOutputAspect(av), _loaded, cur);
        }
        m.Items.Add(new Separator());
        bool fx = EdgeHasEffect();
        m.Items.Add(new MenuItem { Header = fx ? Loc.T("shell.edges") : Loc.T("shell.edges_no_effect"), IsEnabled = false });
        string f = CurFill;
        foreach (var (k, n, _) in AspectFills)
        {
            string kk = k; MI(m, "   " + n, null, () => SetAspectFill(kk), _loaded && !ReframeOn, f == k);
            if (!fx && m.Items[^1] is MenuItem mi) mi.Opacity = 0.5;   // DD fix 2: dimmed when it has no effect
        }
        m.Items.Add(new Separator());
        // DD1: the crop here is the whole video's (a selected clip / layer is deselected; theirs is under Crop in the frame)
        MI(m, Loc.T("shell.edit_crop"), KeyOf("crop"), () => { if (FrameCropTarget) ClearSelection(); TglCrop.IsChecked = true; }, _loaded);
        OpenMenu(m);
    }

    static string AspectName(double r)
    {
        foreach (var (n, _, a) in AspectPresets) if (Math.Abs(r - a) / a < 0.015) return n;
        if (Math.Abs(r - 4 / 3.0) < 0.02) return "4:3";
        if (Math.Abs(r - 21 / 9.0) < 0.03) return "21:9";
        return null;
    }

    /// Changes the edge mode (the last choice is remembered); if an aspect is chosen it is reapplied with the same aspect
    void SetAspectFill(string fill)
    {
        if (fill is not ("crop" or "black" or "blur")) return;
        AppSettings.Cur.AspectFill = fill;
        try { AppSettings.Cur.Save(); } catch { }
        double a = CurAspect();
        // UX round 2: the same choice also sets the edges of clips with a different aspect (ProjectFile.Fill); with an aspect chosen the canvas is rebuilt too (one step)
        if (_loaded && a > 0 && fill != CurFill) { SetOutputAspect(a, fill); _clipFill = fill; _frameSig = null; ApplyClipFrame(); UpdateAspectChips(); }
        else if (_loaded && _clipFill != fill) { SetProjectFill(fill); Toast(Loc.F("shell.edges_toast", Loc.Lower(AspectFills.First(x => x.key == fill).name))); }
        else UpdateAspectText();
    }

    /// Output aspect (0 = original). fill: crop = crops the picture's center to this aspect; black / blur = the whole picture fits a canvas
    /// of this aspect, edges black or blurred (null: last chosen, AppSettings.AspectFill). For smart 9:16 see AI > smart crop.
    /// Layers and subtitles stay in place within the video content (RemapForCanvas). One undo step.
    void SetOutputAspect(double a, string fill = null)
    {
        if (!_loaded) return;
        if (_cropEdit) EndCropEdit();
        if (ReframeOn)
        {
            Toast(Loc.T("shell.reframe_on"));
            UpdateAspectText();
            return;
        }
        // UX round 2: edge mode = "Edges" in Project > General (project setting; blurred edges by default): same result as the visible choice
        fill ??= _clipFill ?? "crop";
        if (fill is not ("black" or "blur")) fill = "crop";
        // layers and subtitles stay in place within the video content (WP7, preview-5 / consistency-7): old and new canvas
        var before = LayerCanvasRect();
        string an = a > 0 ? AspectName(a) ?? a.ToString("0.##") : "";
        bool natural = a > 0 && Math.Abs(FullW / Math.Max(1, FullH) - a) / a < 0.01;   // video already has this aspect
        if (a <= 0)
        {
            if (!_crop.HasValue && _canvasA <= 0) { UpdateAspectText(); return; }
            PushUndo(Loc.T("shell.ratio_undo_original"));
            _crop = null; _cropAspect = 0; _canvasA = 0;
        }
        else if (fill == "crop")
        {
            PushUndo(Loc.F("shell.ratio_undo", an));
            _canvasA = 0;
            _crop = null;            // centered, largest crop
            SetCropAspect(a);
            if (_crop.HasValue && _crop.Value.Width >= FullW - 1 && _crop.Value.Height >= FullH - 1) _crop = null;   // video already has this aspect
        }
        else
        {
            PushUndo(Loc.F("shell.ratio_undo_edge", an, Loc.Lower(Loc.T(fill == "blur" ? "shell.fill.blur" : "shell.fill.black"))));
            _crop = null; _cropAspect = 0;
            _canvasA = natural ? 0 : a; _canvasBg = fill;
        }
        ApplyLook();
        int outside = RemapForCanvas(before, LayerCanvasRect());
        RebuildVisuals();
        _subShownKey = null; UpdateSubs();
        UpdateAspectText();
        // UX round 2: short notification
        string msg = _canvasA > 0 ? Loc.F(fill == "blur" ? "shell.ratio_toast_blur" : "shell.ratio_toast_black", an)
            : _crop.HasValue ? Loc.F("shell.ratio_toast", AspectName(_crop.Value.Width / _crop.Value.Height) ?? Loc.T("shell.custom_lower"))
            : natural ? Loc.F("shell.already_ratio", an) : Loc.T("shell.ratio_original_toast");
        Toast(msg + OutsideNote(outside));
    }

    void UpdateAspectText()
    {
        if (AspectText == null) return;
        double ca = CurAspect();
        AspectText.Text = ReframeOn ? Loc.T("shell.smart_916") : ca <= 0 ? Loc.T("shell.original") : AspectName(ca) ?? Loc.T("shell.custom");
        // DD fix 1: edge shown separately: on a narrow bar a small icon instead of text (blurred: dashed purple border, black: black fill); the "Aspect" label stays
        _aspectEdge = !ReframeOn && ca > 0 && _canvasA > 0 ? (_canvasBg == "blur" ? Loc.T("shell.edge_blur_short") : Loc.T("shell.edge_black_short")) : "";
        if (AspectEdgeText != null)
        {
            AspectEdgeText.Text = _aspectEdge.Length > 0 ? " · " + _aspectEdge : "";
            bool blur = _aspectEdge == Loc.T("shell.edge_blur_short");
            AspectEdgeIcon.Stroke = blur ? (Brush)FindResource("AccentHover") : new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xAC));
            AspectEdgeIcon.Fill = blur ? new SolidColorBrush(Color.FromArgb(0x55, 0x9B, 0x8C, 0xFF)) : Brushes.Black;
            AspectEdgeIcon.StrokeDashArray = blur ? new DoubleCollection { 1.2, 0.9 } : null;
            AspectEdgeIcon.ToolTip = blur ? Loc.T("shell.fill.blur") : Loc.T("shell.fill.black");
            if (_playBarLevel >= 0) ApplyPlayBarLevel(_playBarLevel);
        }
        UpdateAspectChips();   // Project > General aspect buttons
        LayoutPlayBar();
    }

    // ================================================================ "More" menu (under the preview)
    void ShowMoreMenu()
    {
        var m = new ContextMenu { PlacementTarget = BtnMore, Placement = PlacementMode.Top };
        if (_playBarLevel >= 3)
        {
            // narrow bar: zoom (and at the narrowest, aspect) moved here
            double ca = CurAspect();
            if (_playBarLevel >= 6)
            {
                var asp = new MenuItem { Header = Loc.F("shell.ratio_menu", AspectFull) };
                MI(asp, Loc.T("shell.original"), null, () => SetOutputAspect(0), _loaded, ca <= 0);
                foreach (var (n, hint, a) in AspectPresets) { double av = a; MI(asp, $"{n}   {hint}", null, () => SetOutputAspect(av), _loaded, ca > 0 && Math.Abs(ca - a) / a < 0.02); }
                m.Items.Add(asp);
            }
            var zm = new MenuItem { Header = Loc.F("shell.preview_zoom", PctText(PvPercent)) };
            MI(zm, Loc.T("shell.fit_window"), KeyOf("pvfit"), () => SetPreviewZoom(0), true, PvFit);
            foreach (var z in PvPresets) { double zz = z; MI(zm, PctText(z * 100), z == 1 ? KeyOf("pv100") : null, () => SetPreviewZoom(zz), true, !PvFit && Math.Abs(_pvZoom - z) < 0.005); }
            m.Items.Add(zm);
            m.Items.Add(new Separator());
        }
        MI(m, Loc.T("shell.range_in"), KeyOf("in"), () => SetIn(_pos), _loaded);
        MI(m, Loc.T("shell.range_out"), KeyOf("out"), () => SetOut(_pos), _loaded);
        MI(m, Loc.T("shell.range_clear"), "Esc", () => { _in = _out = null; RefreshAll(); }, _in.HasValue || _out.HasValue);
        m.Items.Add(new Separator());
        MI(m, Loc.T("shell.preview_cut"), KeyOf("trans"), () => TglTrans.IsChecked = TglTrans.IsChecked != true, _loaded, TglTrans.IsChecked == true);
        MI(m, Loc.T("shell.loop"), KeyOf("loop"), () => TglLoop.IsChecked = TglLoop.IsChecked != true, true, TglLoop.IsChecked == true);
        m.Items.Add(new Separator());
        MI(m, Loc.T("shell.save_frame"), KeyOf("snapshot"), () => _ = Snapshot(), _loaded);
        MI(m, Loc.T("shell.output_preview"), KeyOf("outprev"), () => _ = RenderOutputPreview(), _loaded);
        OpenMenu(m);
    }

    // ================================================================ timeline: Speed ▾, Reverse, Freeze
    /// Target segments for speed / reverse: the selected segments; without a selection the segment at the playhead (gets selected). null: not applicable (user notified)
    List<int> EditTargets(string what)
    {
        if (!_loaded) return null;
        if (_selKind == SelKind.Seg && SelectedSegs().Count > 0) return SelectedSegs();
        if (_selKind == SelKind.Layer && _selLayers.Count > 0)
        {
            Toast(Loc.F("shell.target_not_on_layer", what));
            return null;
        }
        int i = SegOps.IndexAt(_segs, _pos);
        if (i < 0) { Toast(Loc.F("shell.target_click_clip", what)); return null; }
        SelectSegs(new[] { i }, i);
        Toast(Loc.F("shell.target_selected", i + 1, Loc.Lower(what)));
        return new List<int> { i };
    }

    void ShowSpeedMenu()
    {
        // with a video layer selected, its speed (UI2: OverlayLayer.Speed)
        if (_loaded && _selKind == SelKind.Layer && SelectedLayers().Where(l => l.Kind == LayerKind.Video).ToList() is { Count: > 0 } vids) { ShowLayerSpeedMenu(vids); return; }
        var segs = EditTargets(Loc.T("shell.what_speed"));
        if (segs == null) return;
        ShowInspectorTab(InspKind.Clip, "speed");   // also opens the Speed tab on the right (slider, speed curve)
        var m = new ContextMenu { PlacementTarget = TlInlineHost, Placement = PlacementMode.Bottom };
        m.Items.Add(new MenuItem { Header = segs.Count > 1 ? Loc.F("audio.segs_count", segs.Count) : Loc.F("shell.seg_speed_now", segs[0] + 1, SegOps.SpeedOf(_segs[segs[0]], _g)), IsEnabled = false });
        foreach (var v in new[] { 0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4 })
        {
            double vv = v;
            MI(m, $"{v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}×" + (v == 1 ? "  " + Loc.T("audio.normal_paren") : ""), null, () => SetSegsSpeed(segs, vv),
               !MainLocked, segs.All(i => Math.Abs(SegOps.SpeedOf(_segs[i], _g) - vv) < 1e-3));
        }
        m.Items.Add(new Separator());
        MI(m, Loc.T("shell.speed_custom"), null, () => OpenSegPanel(segs[0], "speed"));
        var ramp = new MenuItem { Header = Loc.T("shell.speed_curve") };
        foreach (var (k, n, _) in SmartTools.Ramps) { string key = k; MI(ramp, n, null, () => ApplyRampSegs(segs, key), !MainLocked); }
        m.Items.Add(ramp);
        OpenMenu(m);
    }

    void ReverseTargets()
    {
        // DD2: with a video layer selected the layer plays reversed (OverlayLayer.Reverse); not for text / images
        if (_loaded && _selKind == SelKind.Layer && _selLayers.Count > 0)
        {
            var vids = SelectedLayers().Where(l => l.Kind == LayerKind.Video).ToList();
            if (vids.Count == 0) { Toast(Loc.T("shell.reverse_video_only")); return; }
            SetLayersReverse(vids, !vids.All(l => l.Reverse));
            return;
        }
        var segs = EditTargets(Loc.T("shell.what_reverse"));
        if (segs == null) return;
        if (MainLocked) { Toast(Loc.T("tools.v1_locked")); return; }
        bool on = !_segs[segs[0]].Reverse;
        PushUndo(segs.Count == 1 ? (on ? Loc.F("tools.reverse_on_undo_one", segs[0] + 1) : Loc.F("tools.reverse_off_undo_one", segs[0] + 1))
                                 : (on ? Loc.F("tools.reverse_on_undo_many", segs.Count) : Loc.F("tools.reverse_off_undo_many", segs.Count)));
        foreach (var i in segs) _segs[i].Reverse = on;
        RefreshAll();
        Toast(on ? Loc.T("tools.reverse_on") : Loc.T("tools.reverse_off"));
    }

    /// Freeze frame: the frame at the playhead becomes a 2 s silent clip inserted into the main track (the clip is split).
    /// The clip file is written to the "Frozen frames" folder next to the project (under the projects folder if the project is unsaved).
    async Task FreezeFrame(double seconds = 2)
    {
        if (!_loaded || _segs.Count == 0) return;
        if (MainLocked) { Toast(Loc.T("shell.freeze_locked")); return; }
        if (!_info.HasVideo) { Toast(Loc.T("shell.no_picture")); return; }
        Pause();
        var c = _clips[ClipAt(_pos)];
        double st = Math.Clamp(_pos - c.Off, 0, Math.Max(0, c.Dur - 0.05));
        string dir = Path.Combine(_projPath != null ? Path.GetDirectoryName(_projPath) : ProjDir, Loc.T("shell.freeze_folder"));
        string baseName = $"{Path.GetFileNameWithoutExtension(c.Path)}_{Loc.T("shell.freeze_file_tag")}_{TimeFmt.Fmt(st).Replace(":", "-").Replace(".", "_")}";
        string outp = Path.Combine(dir, baseName + ".mp4");
        for (int k = 2; File.Exists(outp); k++) outp = Path.Combine(dir, $"{baseName}_{k}.mp4");
        double fps = c.Info.Fps > 1 ? c.Info.Fps : 30;
        BusyShow(Loc.T("shell.freeze_busy"), true);
        string png = Path.Combine(FF.TempDir, "freeze_" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(FF.TempDir);
            var r = await FF.Run(new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-ss", TimeFmt.F(st), "-i", c.Path, "-frames:v", "1", png }, 0, null, CancellationToken.None);
            if (r.code != 0 || !File.Exists(png)) throw new Exception(string.IsNullOrWhiteSpace(r.err) ? Loc.T("shell.freeze_grab_failed") : r.err);
            r = await FF.Run(new List<string>
            {
                "-y", "-hide_banner", "-loglevel", "error", "-loop", "1", "-framerate", TimeFmt.F(fps), "-t", TimeFmt.F(seconds), "-i", png,
                "-f", "lavfi", "-t", TimeFmt.F(seconds), "-i", "anullsrc=r=48000:cl=stereo",
                "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2,setsar=1,format=yuv420p", "-r", TimeFmt.F(fps),
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "14", "-c:a", "aac", "-b:a", "128k", "-shortest", "-movflags", "+faststart", outp,
            }, seconds, null, CancellationToken.None);
            if (r.code != 0 || !File.Exists(outp)) throw new Exception(string.IsNullOrWhiteSpace(r.err) ? Loc.T("shell.freeze_write_failed") : r.err);
        }
        catch (Exception ex) { BusyHide(); await Ask(Loc.T("shell.freeze_failed"), ex.Message, Loc.T("common.ok"), null); return; }
        finally { try { File.Delete(png); } catch { } }
        BusyHide();
        await InsertClipsAt(new List<string> { outp }, _pos, Loc.T("shell.frozen_undo"));
        Toast(Loc.F("shell.frozen_toast", seconds));
    }
}
