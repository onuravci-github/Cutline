using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VideoEditor;

/// UX round 2: Clip > Basic "View" card (like CapCut's Basic): how the selected clip (part) looks in the output frame:
/// edges (fill / black edges / blurred edges), scale, position, 90° rotate, mirror. Model: Seg.View (SegView, immutable object),
/// placement ClipFrame (SHARED by export, transition frames, preview and cutline-cli). Rotating / mirroring the whole video is in Project > General.
/// The project's edge setting (_clipFill, ProjectFile.Fill) is the default for clips with a different aspect; a clip can make its own choice.
/// Programmatically: SetSegsFill(segs, "blur"), SetSegsZoom(segs, 1.2), SetSegsPos(segs, x, y), RotateSegs(segs, 90), FlipSegs(segs, true), ResetSegsView(segs).
public partial class MainWindow
{
    static readonly (string key, string name, string tip)[] ClipFills =
    {
        ("crop", Loc.T("frame.fill.crop"), Loc.T("frame.fill.crop_tip")),
        ("black", Loc.T("frame.fill.black"), Loc.T("frame.fill.black_tip")),
        ("blur", Loc.T("frame.fill.blur"), Loc.T("frame.fill.blur_tip")),
    };

    readonly Dictionary<string, Button> _cfFill = new();
    ParamRow _cfZoom, _cfX, _cfY, _cfAngle;
    Button _cfFlipH, _cfFlipV;
    TextBlock _cfNote;   // DD1: removed (no description above Basic); stays null
    Fold _cfMore;        // DD1: numbers (scale, position, angle, crop) are in the collapsible "Details", starts closed
    StackPanel _cfMoreSp;

    /// DD1: collapsible section (header button + body). Starts closed; open / closed is remembered for the session (by key).
    sealed class Fold
    {
        public readonly StackPanel Root = new(), Body = new() { Margin = new Thickness(0, 8, 0, 0) };
        readonly TextBlock _arrow;
        public event Action<bool> Toggled;
        public Fold(string title, bool open, Style ghost, FontFamily icons)
        {
            _arrow = new TextBlock { FontFamily = icons, FontSize = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) };
            var head = new Button
            {
                Style = ghost, Height = 28, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(4, 0, 8, 0), Margin = new Thickness(-4, 4, 0, 0), Focusable = false,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _arrow, new TextBlock { Text = title, FontSize = 12, VerticalAlignment = VerticalAlignment.Center } } },
                ToolTip = Loc.T("frame.fold_tip"),
            };
            head.Click += (s, e) => IsExpanded = !IsExpanded;
            Root.Children.Add(head); Root.Children.Add(Body);
            IsExpanded = open;
        }
        public bool IsExpanded
        {
            get => Body.Visibility == Visibility.Visible;
            set { Body.Visibility = value ? Visibility.Visible : Visibility.Collapsed; _arrow.Text = value ? "\uE70D" : "\uE76C"; Toggled?.Invoke(value); }
        }
    }
    static readonly Dictionary<string, bool> FoldOpen = new();
    Fold MakeFold(string key, string title = null)
    {
        title ??= Loc.T("frame.fold_details");
        var f = new Fold(title, FoldOpen.TryGetValue(key, out var o) && o, (Style)FindResource("GhostButton"), (FontFamily)FindResource("Icons"));
        f.Toggled += v => FoldOpen[key] = v;
        return f;
    }

    /// DD1: icon + short caption (below) button: rotate / mirror / crop in one row (like CapCut)
    Button IconCap(string glyph, string cap, string tip, Action a, Transform iconXf = null)
    {
        var ic = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center };
        if (iconXf != null) { ic.RenderTransformOrigin = new Point(0.5, 0.5); ic.RenderTransform = iconXf; }
        var b = new Button
        {
            Height = 50, Margin = new Thickness(2), Padding = new Thickness(0), ToolTip = tip,
            Content = new StackPanel { Children = { ic, new TextBlock { Text = cap, FontSize = 10.5, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Foreground = (Brush)FindResource("TextDim") } } },
        };
        b.Click += (s, e) => a();
        return b;
    }

    /// Clip > Basic "View": edge chips, one row of icon buttons (rotate, mirror, crop), Reset; numbers in the collapsible Details (closed).
    /// The main editing happens in the preview with the mouse (FrameEditUI: frame, handles, floating bar).
    void BuildClipFrameCard(List<int> segs)
    {
        _cfFill.Clear();
        _cfNote = null;
        var sp = CPCard(null);
        var head = new Grid();
        head.Children.Add(SecTitle(segs.Count > 1 ? Loc.F("frame.card_title_many", segs.Count) : Loc.T("frame.card_title")));
        var reset = new Button { Style = (Style)FindResource("GhostButton"), Content = Loc.T("common.reset"), Height = 22, FontSize = 11.5, Padding = new Thickness(6, 0, 6, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, ToolTip = Loc.T("frame.reset_clip_tip") };
        reset.Click += (s, e) => ResetSegsView(SelectedSegs());
        head.Children.Add(reset);
        sp.Children.Add(head);

        var ug = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(-3, 0, -3, 6) };
        foreach (var (k, n, tip) in ClipFills)
        {
            string kk = k;
            var b = new Button { Content = n, Height = 32, FontSize = 12, Margin = new Thickness(3), Padding = new Thickness(4, 0, 4, 0), ToolTip = Loc.F("frame.edges_x", tip) };
            b.Click += (s, e) => SetSegsFill(SelectedSegs(), kk);
            _cfFill[k] = b;
            ug.Children.Add(b);
        }
        sp.Children.Add(ug);

        var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = 5, Margin = new Thickness(-2, 0, -2, 0) };
        row.Children.Add(IconCap("\uE7AD", Loc.T("frame.rot_left"), Loc.T("frame.rot_left_tip"), () => RotateSegs(SelectedSegs(), -90), new ScaleTransform(-1, 1)));
        row.Children.Add(IconCap("\uE7AD", Loc.T("frame.rot_right"), Loc.T("frame.rot_right_tip"), () => RotateSegs(SelectedSegs(), 90)));
        _cfFlipH = IconCap("\uE8AB", Loc.T("frame.flip_h"), Loc.T("frame.flip_h_tip"), () => FlipSegs(SelectedSegs(), true));
        _cfFlipV = IconCap("\uE8AB", Loc.T("frame.flip_v"), Loc.T("frame.flip_v_tip"), () => FlipSegs(SelectedSegs(), false), new RotateTransform(90));
        row.Children.Add(_cfFlipH); row.Children.Add(_cfFlipV);
        row.Children.Add(IconCap("\uE7A8", Loc.T("frame.crop"), Loc.F("frame.crop_clip_tip", KeyOf("crop")), () => TglCrop.IsChecked = true));
        sp.Children.Add(row);

        _cfMore = MakeFold("clipview");
        _cfMoreSp = _cfMore.Body;
        sp.Children.Add(_cfMore.Root);
        _cfZoom = NewParam(Loc.T("frame.scale_pct"), 0.1, 3, 1, 0.01, 100, "0", true);
        _cfZoom.ToolTip = Loc.T("frame.scale_range_tip");
        _cfZoom.ValueChanged += v => { if (!_cpSync) SetSegsZoom(SelectedSegs(), v, true); };
        _cfMoreSp.Children.Add(_cfZoom);
        var pg = new Grid();
        pg.ColumnDefinitions.Add(new ColumnDefinition()); pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) }); pg.ColumnDefinitions.Add(new ColumnDefinition());
        _cfMoreSp.Children.Add(pg);
        ParamRow Pos(string label)
        {
            var p = new ParamRow { Label = label, Min = -1, Max = 1, Default = 0, Step = 0.005, Scale = 100, Format = "0", Centered = true, ToolTip = Loc.T("frame.pos_tip") };
            p.BeginInit(); p.EndInit();
            Grid.SetColumn(p, pg.Children.Count == 0 ? 0 : 2);
            pg.Children.Add(p);
            return p;
        }
        _cfX = Pos(Loc.T("frame.pos_x"));
        _cfX.ValueChanged += v => { if (!_cpSync) SetSegsPos(SelectedSegs(), v, null, true); };
        _cfY = Pos(Loc.T("frame.pos_y"));
        _cfY.ValueChanged += v => { if (!_cpSync) SetSegsPos(SelectedSegs(), null, v, true); };
        _cfAngle = NewParam(Loc.T("frame.angle_deg"), -180, 180, 0, 1, 1, "0.#");
        _cfAngle.ToolTip = Loc.T("frame.angle_tip");
        _cfAngle.ValueChanged += v => { if (!_cpSync) SetSegsAngle(SelectedSegs(), v, true); };
        _cfMoreSp.Children.Add(_cfAngle);
    }

    /// Refreshes the card's values from the selected parts (called by UpdateClipValues; inside _cpSync)
    void UpdateClipFrameValues(List<int> segs)
    {
        if (_cfZoom == null || segs.Count == 0) return;
        var views = segs.Select(i => _segs[i].View).ToList();
        var modes = segs.Select(i => FillOfSeg(i)).Distinct().ToList();
        foreach (var (k, b) in _cfFill) MarkChoice(b, modes.Count == 1 && modes[0] == k);
        // DD fix 2: if the clip has the video's aspect (and is not scaled down, tilted or cropped) there are no edges: the choice is dimmed, the tooltip says why
        bool edgeFx = segs.Any(i => !ClipSameAspect(i) || _segs[i].View is { } v && (v.Zoom < 0.999 || Math.Abs(v.Angle) > 0.01 || v.HasCrop));
        foreach (var (k, b) in _cfFill)
        {
            b.Opacity = edgeFx ? 1 : 0.45;
            string tip = Loc.F("frame.edges_x", ClipFills.First(x => x.key == k).tip);
            b.ToolTip = edgeFx ? tip : Loc.F("frame.no_edges_tip", tip);
        }
        SetParamValues(_cfZoom, views.Select(v => v?.Zoom ?? 1).ToList());
        SetParamValues(_cfX, views.Select(v => v?.X ?? 0).ToList());
        SetParamValues(_cfY, views.Select(v => v?.Y ?? 0).ToList());
        if (_cfAngle != null) SetParamValues(_cfAngle, views.Select(v => v?.Angle ?? 0).ToList());
        MarkChoice(_cfFlipH, views.All(v => v?.FlipH == true));
        MarkChoice(_cfFlipV, views.All(v => v?.FlipV == true));
        if (_cfNote != null)
        {
            bool own = views.Any(v => v?.Fill != null);
            bool same = segs.All(i => ClipSameAspect(i));
            int rot = views[0] == null ? 0 : SegView.NormRot(views[0].Rot);
            string rotNote = rot != 0 ? " · " + Loc.F("frame.note_rotated", rot) : "";
            _cfNote.Text = same && !own ? Loc.T("frame.note_same_aspect") + rotNote
                : own ? Loc.T("frame.note_own") + rotNote
                : Loc.T("frame.note_project") + rotNote;
        }
    }

    /// The part's effective edge mode (ClipFrame.Mode: its own choice, fill when same aspect, otherwise the project's setting)
    string FillOfSeg(int i)
    {
        var c = ClipOfSeg(i);
        double W = _info?.Width ?? 0, H = _info?.Height ?? 0;
        return ClipFrame.Mode(_segs[i].View, _clipFill, c?.Info?.Width ?? W, c?.Info?.Height ?? H, W, H);
    }

    bool ClipSameAspect(int i)
    {
        var c = ClipOfSeg(i);
        double sw = c?.Info?.Width ?? 0, sh = c?.Info?.Height ?? 0;
        if (SegView.NormRot(_segs[i].View?.Rot ?? 0) is 90 or 270) (sw, sh) = (sh, sw);
        return ClipFrame.NearAspect(sw, sh, _info?.Width ?? 0, _info?.Height ?? 0);
    }

    /// Changes the parts' view (single undo step; merge: slider drags are merged)
    void SetSegsView(List<int> segs, string label, Func<SegView, SegView> f, object merge = null, string toast = null)
    {
        if (MainLocked) { Toast(Loc.T("frame.main_locked")); return; }
        segs = segs.Where(i => i >= 0 && i < _segs.Count).ToList();
        if (segs.Count == 0) return;
        PushUndo(label, merge);
        foreach (var i in segs) _segs[i].View = SegView.OrNull(f((_segs[i].View ?? new SegView()).Copy()));
        // if the playhead is outside these parts, move it inside so the change shows in the preview
        int at = SegOps.IndexAt(_segs, _pos);
        if (!segs.Contains(at)) Seek(Math.Min(_segs[segs[0]].End - 0.02, _segs[segs[0]].Start + 0.02));
        _frameSig = null; ApplyClipFrame();
        UpdateClipValues(); UpdateTitle(); UpdateExportNote();
        UpdateOverlays();   // DD1: the frame in the preview at its new place
        if (toast != null) Toast(toast);
    }

    void SetSegsFill(List<int> segs, string fill)
    {
        if (ClipFrame.NormFill(fill) == null) return;
        string n = ClipFills.First(x => x.key == fill).name;
        SetSegsView(segs, SegsLabel(segs, Loc.T("frame.what.edges")) + ": " + Loc.Lower(n), v => { v.Fill = fill; return v; }, null, Loc.F("frame.edges_x", Loc.Lower(n)));
    }

    void SetSegsZoom(List<int> segs, double z, bool quiet = false) =>
        SetSegsView(segs, SegsLabel(segs, Loc.T("frame.what.scale")), v => { v.Zoom = Math.Clamp(z, 0.1, 5); return v; }, quiet ? ("segzoom", string.Join(",", segs)) : null);

    void SetSegsPos(List<int> segs, double? x, double? y, bool quiet = false) =>
        SetSegsView(segs, SegsLabel(segs, Loc.T("frame.what.position")), v => { if (x.HasValue) v.X = Math.Clamp(x.Value, -1, 1); if (y.HasValue) v.Y = Math.Clamp(y.Value, -1, 1); return v; }, quiet ? ("segpos", string.Join(",", segs)) : null);

    /// DD1: free angle (box in Details; the rotate handle in the preview writes the same field)
    void SetSegsAngle(List<int> segs, double a, bool quiet = false) =>
        SetSegsView(segs, SegsLabel(segs, Loc.T("frame.what.angle")), v => { v.Angle = Math.Round(SegView.NormAngle(a), 2); return v; }, quiet ? ("segangle", string.Join(",", segs)) : null);

    void RotateSegs(List<int> segs, int deg) =>
        SetSegsView(segs, Loc.F(deg < 0 ? "frame.undo_rotated_left" : "frame.undo_rotated_right", SegsWho(segs)),
            v => { v.Rot = SegView.NormRot(v.Rot + deg); return v; });

    /// "part 3" / "2 parts" for the undo label
    static string SegsWho(List<int> segs) => segs.Count == 1 ? Loc.F("frame.seg_one", segs[0] + 1) : Loc.F("frame.seg_many", segs.Count);

    void FlipSegs(List<int> segs, bool horizontal)
    {
        segs = segs.Where(i => i >= 0 && i < _segs.Count).ToList();
        if (segs.Count == 0) return;
        bool on = !segs.All(i => horizontal ? _segs[i].View?.FlipH == true : _segs[i].View?.FlipV == true);
        SetSegsView(segs, Loc.T(horizontal ? (on ? "frame.undo_flip_h_on" : "frame.undo_flip_h_off") : (on ? "frame.undo_flip_v_on" : "frame.undo_flip_v_off")), v => { if (horizontal) v.FlipH = on; else v.FlipV = on; return v; });
    }

    void ResetSegsView(List<int> segs)
    {
        segs = segs.Where(i => i >= 0 && i < _segs.Count && _segs[i].View != null).ToList();
        if (segs.Count == 0) { Toast(Loc.T("frame.already_default")); return; }
        SetSegsView(segs, SegsLabel(segs, Loc.T("frame.what.view_reset")), v => null, null, Loc.T("frame.view_reset"));
    }

    /// Project > General "Edges": edge mode for clips with a different aspect (and the canvas when an aspect is selected). Single undo step.
    void SetProjectFill(string fill)
    {
        if (ClipFrame.NormFill(fill) == null || !_loaded || _clipFill == fill) return;
        PushUndo(Loc.F("frame.edges_x", Loc.Lower(ClipFills.First(x => x.key == fill).name)));
        _clipFill = fill;
        _frameSig = null; ApplyClipFrame();
        UpdateAspectChips(); UpdateClipValues(); UpdateTitle(); UpdateExportNote();
    }
}
