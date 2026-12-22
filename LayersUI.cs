using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace VideoEditor;

public partial class MainWindow
{
    static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff" };

    readonly List<OverlayLayer> _layers = new();
    /// Primary selected layer (shown by the editor). Multi-selection: _selLayers (SelectionUI.cs)
    OverlayLayer _selLayer;
    /// Track states (hidden / muted / locked): saved in the project (ProjectFile.Tracks)
    readonly List<TrackState> _tracks = new();
    readonly Dictionary<OverlayLayer, FrameworkElement> _vis = new();
    StackPanel _layerList, _editorHost;
    TextBlock _layerHeader;
    // selection box and handles: PreviewUI.cs (_selBox, _cornerHandles, _rotHandle)
    bool _rotating;
    double _rotA0, _rotR0;
    ParamRow _pScale, _pRot, _pOpacity, _pPosX, _pPosY;
    TextBox _tbLS, _tbLE, _tbText;

    OverlayLayer _dragL;
    bool _ovBegun;             // undo was pushed in this drag (first real movement)
    Point _dragP0;
    double _dragX0, _dragY0, _dragS0, _dragD0;
    bool _scaling, _maskDrag;
    double _dragMX0, _dragMY0;

    /// Size of the layer canvas (output frame). While editing the crop, the edited rectangle (OuterHost is the full frame then; PreviewUI.PlaceLayerCanvas)
    double OW => _cropEdit ? LayerCanvasRect().Width : OuterHost.Width;   // DD1: on a canvas with edges, while editing the crop the canvas surrounds the crop
    double OH => _cropEdit ? LayerCanvasRect().Height : OuterHost.Height;
    double OutNow => SegOps.OutTime(_segs, _pos, _g);
    double OutTotal => SegOps.OutTotal(_segs, _g);
    double OutToSrc(double o) => SegOps.SrcTime(_segs, o, _g);
    double SrcToOut(double t) => SegOps.OutTime(_segs, t, _g);

    static bool IsImage(string p) => ImageExt.Contains(Path.GetExtension(p).ToLowerInvariant());

    // ================================================================ setup
    void InitLayers()
    {
        TL.SrcToOut = SrcToOut;
        TL.OutToSrc = OutToSrc;
        TL.G = _g;
        TL.LayerContext += ShowLayerMenu;
        // pressing a layer selects it (Ctrl: add/remove, Shift: add); false: no drag
        TL.LayerPressed = (i, mods) => i >= 0 && i < _layers.Count && LayerPress(_layers[i], mods);
        // released without dragging: a plain click in a multi-selection selects only that one
        TL.LayerClicked += (i, mods) => { if (i >= 0 && i < _layers.Count && (mods & (ModifierKeys.Control | ModifierKeys.Shift)) == 0 && _selLayers.Count > 1) SelectLayer(_layers[i], false); };
        // layer drag on the timeline: undo on the first real movement, label gets the track number on release
        TL.LayerDragBegin += (i, trim) =>
        {
            if (i < 0 || i >= _layers.Count) return;
            int n = TL.DraggedLayers.Count;
            _layerDragSnap = PushUndo(TL.LayerSlipping ? Loc.T("layers.undo.slipped") : trim ? Loc.T("layers.undo.trimmed") : n > 1 ? Loc.F("layers.undo.moved_many", n) : Loc.T("layers.undo.moved"));
            _layerDragging = true;   // no sorting or track compaction until the drag ends (indexes stay fixed)
            var L = _layers[i];
            _layerDragTrack0 = L.Track; _layerDragL = L;
            // start trim is computed from this initial state on every move (no error accumulation)
            _ldStart0 = L.Start; _ldSrcIn0 = L.SrcIn; _ldKeys0 = L.Keys?.Select(k => k.Clone()).ToList() ?? new();
        };
        TL.LayerTimeChanged += (i, a, b) =>
        {
            if (i < 0 || i >= _layers.Count) return;
            var L = _layers[i];
            if (TL.LayerTrimStart && L == _layerDragL) a = TrimLayerStart(L, a, _ldStart0, _ldSrcIn0, _ldKeys0);
            L.Start = a; L.End = b;
            LayerLink.ClampVideoEnd(L);   // video: does not extend past the source end (the timeline limits it too)
            // lightweight while dragging: bar and row time only; the list is rebuilt on release (nle-20)
            UpdateLayerBarTimes(); UpdateLayerRowTime(L); UpdateEditorFields(); UpdateOverlays();
        };
        // Alt + drag on a video layer (slip): source in point only; position, duration and keyframes stay (tracks-6)
        TL.LayerSlip += (i, srcIn) =>
        {
            if (i < 0 || i >= _layers.Count) return;
            var L = _layers[i];
            if (L.Kind != LayerKind.Video) return;
            double sp = LayerLink.SpeedOf(L);
            L.SrcIn = Math.Clamp(srcIn, 0, Math.Max(0, L.ClipDur - (L.End - L.Start) * sp));
            UpdateLayerBarTimes(); UpdateEditorFields(); UpdateOverlays();
        };
        // moving between tracks: only the track changes while dragging, sorting on release (indexes stay fixed during the drag)
        TL.LayerTrackChanged += (i, lane) => { if (i >= 0 && i < _layers.Count) { _layerDragging = true; _layers[i].Track = lane; } };
        TL.LayerDragDone += LayerDragDone;

        BuildLayerTab();
    }

    // ================================================================ right panel: layer tab
    Border Card(UIElement child) => new() { Style = (Style)FindResource("Card"), Child = child };
    TextBlock SecTitle(string t, double top = 0) => new() { Text = t, Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(0, top, 0, 10) };
    TextBlock Lbl(string t) => new() { Text = t, Style = (Style)FindResource("Label"), Margin = new Thickness(0, 0, 0, 5) };

    Button IconTextBtn(string glyph, string text, Action click, Thickness m)
    {
        var b = new Button
        {
            Margin = m, Height = 36,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = text, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        b.Click += (s, e) => click();
        return b;
    }

    Button SmallIcon(string glyph, string tip, Action click, double size = 24)
    {
        var b = new Button { Style = (Style)FindResource("IconButton"), Content = glyph, FontSize = Fs(10.5), Width = size, Height = size, ToolTip = tip };
        b.Click += (s, e) => { click(); e.Handled = true; };
        return b;
    }

    /// Layer summary (Project > General; also on the timeline). The selected layer's settings are in the inspector (BuildEditor).
    void BuildLayerTab()
    {
        var listSp = new StackPanel();
        _layerHeader = SecTitle(Loc.T("layers.title"));
        listSp.Children.Add(_layerHeader);
        _layerList = new StackPanel();
        listSp.Children.Add(_layerList);
        ProjLayersCard.Child = listSp;
        _editorHost = new StackPanel();
        RefreshLayerRows();
    }

    static OverlayLayer NewFromTemplate(TemplateDef d) { var l = Templates.NewTemplate(d); StyleStore.Apply(l); return l; }

    Border Tile(OverlayLayer sample, string name, double h, Action click)
    {
        var vb = new Viewbox { Child = OverlayRenderer.Build(sample), Margin = new Thickness(10, 8, 10, 20), Stretch = Stretch.Uniform };
        var lbl = new TextBlock { Text = (StyleStore.Has(sample) ? "✦ " : "") + name, FontSize = Fs(10.5), Foreground = (Brush)FindResource("TextDim"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 4) };
        var bg = new LinearGradientBrush(Color.FromRgb(0x3A, 0x42, 0x56), Color.FromRgb(0x1C, 0x20, 0x2B), 60);
        var b = new Border
        {
            Height = h, Margin = new Thickness(3), CornerRadius = new CornerRadius(8), Background = bg.AsBrush(), Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1), BorderBrush = (Brush)FindResource("Line"), ClipToBounds = true,
            Child = new Grid { Children = { vb, lbl } }, ToolTip = Loc.F("layers.tile_add", name),
        };
        b.MouseEnter += (s, e) => b.BorderBrush = (Brush)FindResource("Accent");
        b.MouseLeave += (s, e) => b.BorderBrush = (Brush)FindResource("Line");
        b.MouseLeftButtonUp += (s, e) => click();
        return b;
    }

    // ================================================================ adding / selection
    void PickImageLayer()
    {
        var d = new OpenFileDialog { Filter = Loc.T("layers.image_filter"), Title = Loc.T("layers.image_pick_title"), Multiselect = true };
        if (d.ShowDialog(this) == true) foreach (var f in d.FileNames) AddImageLayer(f);
    }

    /// Adds an image layer (at: output second, track: track; defaults to the playhead and the first free track)
    OverlayLayer AddImageLayer(string path, double? at = null, int track = -1)
    {
        if (OverlayRenderer.LoadImage(path) == null) { Toast(Loc.F("layers.image_open_failed", Path.GetFileName(path))); return null; }
        return AddLayer(new OverlayLayer { Kind = LayerKind.Image, ImagePath = path, Name = Path.GetFileName(path), Shadow = false, Bg = false }, 4, at, track);
    }

    /// Adds a layer. at: output second (default: playhead); track: track (default: first free track; if occupied, the free track above).
    /// Returns: the added layer (a video must be open first; otherwise null)
    OverlayLayer AddLayer(OverlayLayer L, double wantLen = 4, double? at = null, int track = -1, bool quiet = false)
    {
        if (!_loaded) { Toast(Loc.T("layers.open_video_first")); return null; }
        PushUndo(Loc.F("layers.undo.added", LayerTitle(L)));
        double tot = OutTotal, len = Math.Min(wantLen, tot);
        if (at.HasValue)
        {
            // the dropped / requested place is kept (never pulled back); shortened to the end of the video.
            // If very close to the end (or dropped past it), avoid a pointlessly short layer: shift to leave at least min(duration, 2 s).
            L.Start = _placeExact ? Math.Clamp(at.Value, 0, Math.Max(0, tot - 0.1)) : PlaceStart(at.Value, len, tot);
            L.End = Math.Min(tot, L.Start + len);
        }
        else
        {
            // playhead: shifts back if it doesn't fit before the end
            L.Start = Math.Clamp(OutNow, 0, Math.Max(0, tot - len));
            L.End = Math.Min(tot, L.Start + len);
        }
        L.Track = FreeTrackFor(L, Math.Max(0, track));   // first free, unlocked track upward from the given one (or V2)
        _layers.Add(L);
        AssignTracks();
        RebuildVisuals();
        SelectLayer(L, false);
        if (!quiet) Toast(Loc.F("layers.added_toast", L.Name, Tracks.Name(L.Track)));
        return L;
    }

    /// Dropped / requested start (output s): stays in place; shifts back if less than min(duration, 2 s) remains before the end.
    /// The drag ghost (DropUI) and AddLayer use the same rule.
    /// Second and later files added in sequence: start exactly at the previous layer's end (stay on the same track; no fit-to-end)
    bool _placeExact;

    static double PlaceStart(double at, double len, double tot)
    {
        double s = Math.Clamp(at, 0, Math.Max(0, tot - 0.1));
        double min = Math.Min(Math.Max(0.1, len), 2);
        if (tot - s < min) s = Math.Max(0, tot - min);
        return s;
    }

    /// First free, unlocked track for L upward from `from` (otherwise downward)
    int FreeTrackFor(OverlayLayer L, int from, IEnumerable<OverlayLayer> except = null)
    {
        var ex = new HashSet<OverlayLayer>(except ?? Enumerable.Empty<OverlayLayer>()) { L };
        from = Math.Clamp(from, 0, Tracks.Max);
        for (int t = from; t <= Tracks.Max; t++) if (!Tracks.IsLocked(_tracks, t) && Tracks.Free(_layers, t, L.Start, L.End, ex)) return t;
        for (int t = from - 1; t >= 0; t--) if (!Tracks.IsLocked(_tracks, t) && Tracks.Free(_layers, t, L.Start, L.End, ex)) return t;
        return from;
    }

    /// Whether the layer (and its track) is visible in preview and export
    bool LayerShown(OverlayLayer L) => Tracks.Shown(_tracks, L);
    bool LayerLocked(OverlayLayer L) => Tracks.IsLocked(_tracks, L.Track);

    /// Selects a single layer (multi-selection collapses to one), or L = null: clears the layer selection
    void SelectLayer(OverlayLayer L, bool seek)
    {
        _selLayer = L;
        _selLayers.Clear();
        if (L != null) { _selLayers.Add(L); SelectionBecame(SelKind.Layer); }
        else if (_selKind == SelKind.Layer) _selKind = SelKind.None;
        RefreshLayerRows();
        BuildEditor();
        RefreshLayerBars();
        if (L != null) EnsureLaneVisible(L.Track);
        if (seek && L != null)
        {
            double o = OutNow;
            if (o < L.Start || o > L.End) { if (_playing) Pause(); Seek(OutToSrc(L.Start + Math.Min(0.5, (L.End - L.Start) / 2))); }
        }
        UpdateOverlays();
    }

    /// Short layer name for undo labels
    static string LayerTitle(OverlayLayer L)
    {
        string t = L.Kind is LayerKind.Text ? L.Text : L.Name;
        t = (t ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return t.Length > 24 ? t[..23] + "…" : t.Length == 0 ? Loc.T("layers.title_fallback") : t;
    }

    void DeleteLayer(OverlayLayer L) => DeleteLayers(new List<OverlayLayer> { L });

    /// Deletes layers (those on locked tracks stay). Single undo step.
    void DeleteLayers(List<OverlayLayer> list)
    {
        var locked = list.Where(LayerLocked).ToList();
        list = list.Except(locked).ToList();
        if (list.Count == 0) { if (locked.Count > 0) Toast(Loc.F("layers.locked_cant_delete", Tracks.Name(locked[0].Track))); return; }
        PushUndo(list.Count == 1 ? Loc.F("layers.undo.deleted", LayerTitle(list[0])) : Loc.F("layers.deleted_many", list.Count));
        foreach (var L in list) { _layers.Remove(L); _selLayers.Remove(L); }
        if (_selLayer != null && !_layers.Contains(_selLayer)) _selLayer = _selLayers.FirstOrDefault();
        if (_selLayers.Count == 0 && _selKind == SelKind.Layer) _selKind = SelKind.None;
        AssignTracks();
        RebuildVisuals(); RefreshLayerRows(); BuildEditor(); RefreshLayerBars();
        CleanupPlayers();
        Toast((list.Count == 1 ? Loc.T("layers.deleted") : Loc.F("layers.deleted_many", list.Count)) + (locked.Count > 0 ? " · " + Loc.F("layers.locked_not_deleted", locked.Count) : "") + " · " + Loc.T("layers.undo_hint"));
    }

    /// Duplicate: the copy goes somewhere visible (tracks-2): right after it on the same track; if no room, at the same time on the free track above
    OverlayLayer DuplicateLayer(OverlayLayer L)
    {
        PushUndo(Loc.F("layers.undo.duplicated", LayerTitle(L)));
        var c = L.Clone();
        c.Frame = null; c.Link = null;
        double len = L.End - L.Start, tot = OutTotal;
        c.Start = L.End; c.End = L.End + len;
        bool after = c.End <= tot + 1e-3 && !LayerLocked(L) && Tracks.Free(_layers, L.Track, c.Start, c.End, new[] { L });
        if (!after)
        {
            c.Start = L.Start; c.End = L.End;
            c.Track = FreeTrackFor(c, L.Track + 1);
        }
        _layers.Add(c);
        AssignTracks();
        RebuildVisuals();
        SelectLayer(c, false);
        Toast(after ? Loc.F("layers.dup_after", TimeFmt.Fmt(c.Start)) : Loc.F("layers.dup_track", Tracks.Name(c.Track)));
        return c;
    }

    /// Bring forward / send back: moves the layer one track up / down (track order = draw order). On overlap, to the first free track in that direction.
    void MoveLayer(OverlayLayer L, int dir) => MoveLayers(new List<OverlayLayer> { L }, dir);

    void MoveLayers(List<OverlayLayer> list, int dir)
    {
        list = list.Where(l => !LayerLocked(l)).ToList();
        if (list.Count == 0) { Toast(Loc.T("layers.locked_cant_move")); return; }
        var plan = new List<(OverlayLayer L, int t)>();
        foreach (var L in (dir > 0 ? list.OrderByDescending(l => l.Track) : list.OrderBy(l => l.Track)))
        {
            int t = L.Track + dir;
            while (t >= 0 && t <= Tracks.Max && (Tracks.IsLocked(_tracks, t) || !Tracks.Free(_layers, t, L.Start, L.End, list))) t += dir;
            if (t < 0 || t > Tracks.Max) continue;
            plan.Add((L, t));
        }
        if (plan.Count == 0) { Toast(dir > 0 ? Loc.T("layers.no_track_above") : Loc.T("layers.already_bottom")); return; }
        var snap = PushUndo(plan.Count == 1 ? Loc.T("layers.undo.moved") : Loc.F("layers.undo.moved_many", plan.Count));
        foreach (var (L, t) in plan) L.Track = t;
        AssignTracks();   // empty tracks are compacted: a track left empty closes
        RebuildVisuals(); RefreshLayerRows(); RefreshLayerBars();
        if (snap != null && plan.Count == 1) snap.Label = Loc.F("layers.undo.moved_to", Tracks.Name(plan[0].L.Track));
        Toast(plan.Count == 1 ? $"{LayerTitle(plan[0].L)} → {Tracks.Name(plan[0].L.Track)}" : Loc.F(dir > 0 ? "layers.moved_up_many" : "layers.moved_down_many", plan.Count));
    }

    /// Layer drag on the timeline ended: a layer overlapping on its track goes to the first free track above (tracks-2, nle-8),
    /// empty tracks are compacted (tracks-1), the undo label names the final track
    void LayerDragDone()
    {
        var moved = TL.DraggedLayers.Where(i => i >= 0 && i < _layers.Count).Select(i => _layers[i]).ToList();
        string clashNote = null;
        foreach (var L in moved)
        {
            if (Tracks.Free(_layers, L.Track, L.Start, L.End, new[] { L })) continue;
            int want = L.Track;
            L.Track = FreeTrackFor(L, want + 1);
            clashNote = Loc.F("layers.track_busy", Tracks.Name(want));
        }
        _layerDragging = false;
        AssignTracks();   // sort + compact empty tracks
        if (_layerDragSnap != null && _layerDragL != null && _layerDragL.Track != _layerDragTrack0 && moved.Count == 1) _layerDragSnap.Label = Loc.F("layers.undo.moved_to", Tracks.Name(_layerDragL.Track));
        _layerDragSnap = null; _layerDragL = null;
        TL.UpdateHeight();
        RefreshLayerBars(); RefreshLayerRows(); KeyListIfSelected(); UpdateOverlays();
        UpdateUndoButtons();
        if (clashNote != null) Toast(clashNote);
    }

    bool _layerDragging;
    UndoSnap _layerDragSnap;
    OverlayLayer _layerDragL;
    int _layerDragTrack0;
    double _ldStart0, _ldSrcIn0;
    List<LayerKey> _ldKeys0 = new();

    /// When the layer's start is trimmed (timeline, "Appears at"): keyframes stay at their moments in the video (cut-5),
    /// a video layer is trimmed from inside (the same frame of the inserted video stays at the same time). start0/srcIn0/keys0: state before trimming.
    /// Returns: the valid start (a video layer cannot extend before the clip's start).
    double TrimLayerStart(OverlayLayer L, double a, double start0, double srcIn0, List<LayerKey> keys0)
    {
        if (L.Kind == LayerKind.Video)
        {
            double sp = LayerLink.SpeedOf(L);
            a = Math.Max(a, start0 - srcIn0 / sp);
            double si = srcIn0 + (a - start0) * sp;
            if (L.ClipDur > 0) si = Math.Min(si, Math.Max(0, L.ClipDur - 0.1));
            L.SrcIn = Math.Max(0, si);
        }
        if (keys0 != null && keys0.Count > 0) L.Keys = KeyAnim.ShiftStart(keys0, a - start0);
        return a;
    }

    void KeyListIfSelected() { if (_selLayer != null) RefreshKeyList(); }

    /// Only the time text of the layer row while dragging
    readonly Dictionary<OverlayLayer, TextBlock> _rowTime = new();
    void UpdateLayerRowTime(OverlayLayer L) { if (_rowTime.TryGetValue(L, out var tb)) tb.Text = RowTimeText(L, OutTotal); }

    string RowTimeText(OverlayLayer L, double tot)
    {
        string t = $"{Tracks.Name(Math.Max(0, L.Track))} · {TimeFmt.Fmt(L.Start)} – {TimeFmt.Fmt(L.End)}";
        if (Tracks.IsHidden(_tracks, L.Track)) t += "  · " + Loc.T("layers.row.track_hidden");
        if (LayerLocked(L)) t += "  · " + Loc.T("layers.row.locked");
        if (L.Start >= tot - 1e-3) t += "  · " + Loc.T("layers.row.outside");
        else if (L.Link != null && L.Link.Matches(L) && L.Link.Collapsed && AppSettings.Cur.LayersFollow) t += "  · " + Loc.T("layers.row.cut");
        return t;
    }

    // ================================================================ layer list
    void RefreshLayerRows()
    {
        if (_layerList == null) return;
        _layerList.Children.Clear();
        _rowTime.Clear();
        double tot = _rowsTot = OutTotal;
        _layerHeader.Text = Loc.F("layers.title_count", _layers.Count);
        if (_layers.Count == 0)
        {
            _layerList.Children.Add(InfoLine(Loc.T("layers.empty"), 11.5, new Thickness(0, 0, 0, 10), Loc.T("layers.empty_detail")));
            var go = new Button { Content = Loc.T("layers.add_text"), Height = 30 };
            go.Click += (s, e) => ShowLibrary("text");
            _layerList.Children.Add(go);
            return;
        }
        var soft = (Brush)FindResource("AccentSoft"); var bg2 = (Brush)FindResource("Bg2"); var acc = (Brush)FindResource("Accent");
        var faint = (Brush)FindResource("TextFaint"); var dim = (Brush)FindResource("TextDim");
        for (int i = _layers.Count - 1; i >= 0; i--)
        {
            var L = _layers[i];
            bool sel = _selLayers.Contains(L);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var eye = SmallIcon(L.Visible ? "" : "", L.Visible ? Loc.T("layers.hide") : Loc.T("layers.show"), () => { PushUndo(L.Visible ? Loc.F("layers.undo.hidden_named", LayerTitle(L)) : Loc.F("layers.undo.shown_named", LayerTitle(L))); L.Visible = !L.Visible; RefreshLayerRows(); RefreshLayerBars(); UpdateOverlays(); });
            eye.Opacity = L.Visible ? 1 : 0.45;
            var kind = new TextBlock
            {
                Text = L.Kind switch { LayerKind.Text => "", LayerKind.Image => "", LayerKind.Video => "\uE714", _ => "" },
                FontFamily = (FontFamily)FindResource("Icons"), Foreground = new SolidColorBrush(BarColor(L)), VerticalAlignment = VerticalAlignment.Center, FontSize = 12,
            };
            string title = L.Kind switch { LayerKind.Text => L.Text, LayerKind.Template => $"{L.Name} · {L.Text}", _ => L.Name };
            title = (title ?? "").Replace("\r", " ").Replace("\n", " ");
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
            names.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, Foreground = LayerShown(L) ? Brushes.White : dim });
            bool bad = L.Start >= tot - 1e-3 || L.Link != null && L.Link.Matches(L) && L.Link.Collapsed && AppSettings.Cur.LayersFollow;
            var tt = new TextBlock { Text = RowTimeText(L, tot), FontSize = Fs(10.5), Foreground = bad ? (Brush)FindResource("Danger") : faint, TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = L.Start >= tot - 1e-3 ? Loc.T("layers.row.after_end_tip") : bad ? LinkWarn(L) : null };
            _rowTime[L] = tt;
            names.Children.Add(tt);
            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            btns.Children.Add(SmallIcon("", Loc.T("layers.bring_forward"), () => MoveLayer(L, 1)));
            btns.Children.Add(SmallIcon("", Loc.T("layers.send_back"), () => MoveLayer(L, -1)));
            btns.Children.Add(SmallIcon("", Loc.T("common.delete"), () => DeleteLayer(L)));
            Grid.SetColumn(kind, 1); Grid.SetColumn(names, 2); Grid.SetColumn(btns, 3);
            g.Children.Add(eye); g.Children.Add(kind); g.Children.Add(names); g.Children.Add(btns);
            var row = new Border
            {
                CornerRadius = new CornerRadius(7), Padding = new Thickness(2, 4, 2, 4), Margin = new Thickness(0, 0, 0, 4), Child = g, Cursor = PressCursor,
                Background = sel ? soft : bg2, BorderBrush = sel ? acc : Brushes.Transparent, BorderThickness = new Thickness(1),
            };
            row.MouseLeftButtonUp += (s, e) => { if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) LayerPress(L, Keyboard.Modifiers); else SelectLayer(L, true); };
            _layerList.Children.Add(row);
        }
    }

    static Color BarColor(OverlayLayer L) => L.Kind switch
    {
        LayerKind.Text => Color.FromRgb(0x5E, 0x9B, 0xFF),
        LayerKind.Image => Color.FromRgb(0x3D, 0xDC, 0x97),
        LayerKind.Shape => Color.FromRgb(0xFF, 0xD2, 0x3F),
        LayerKind.Video => Color.FromRgb(0xFF, 0x8A, 0x3D),
        _ => Color.FromRgb(0xFF, 0x6F, 0xB5),
    };

    // ================================================================ editor
    /// Slider row. undo: undo label (default from the label: "Size (%)" → "Size changed"); a drag is one step.
    ParamRow MkParam(string label, double min, double max, double def, double step, double scale, string fmt, double value, Action<double> set, string undo = null)
    {
        var p = new ParamRow { Label = label, Min = min, Max = max, Default = def, Step = step, Scale = scale, Format = fmt };
        p.BeginInit(); p.EndInit();
        p.Value = value;
        string ul = undo ?? Loc.F("layers.undo.changed", UndoName(label));
        UndoParam(p, () => ul);
        p.ValueChanged += v => set(v);
        return p;
    }

    /// "Box opacity (%)" → "Box opacity"
    static string UndoName(string label) { int i = label.IndexOf(" ("); return i > 0 ? label[..i] : label; }

    /// Check box. undo: name for the undo label ("Shadow" → "Shadow turned on / off")
    CheckBox MkCheck(string text, bool val, Action<bool> set, string undo = null)
    {
        var c = new CheckBox { Content = text, IsChecked = val, Margin = new Thickness(0, 0, 0, 10) };
        string n = undo ?? UndoName(text);
        c.Checked += (s, e) => { PushUndo(Loc.F("layers.undo.turned_on", n)); set(true); };
        c.Unchecked += (s, e) => { PushUndo(Loc.F("layers.undo.turned_off", n)); set(false); };
        return c;
    }

    /// Color picker. undo: name for the undo label ("Text color" → "Text color changed"); a drag in the picker is one step.
    UIElement Swatches(string label, Func<Color> get, Action<Color> set, Action changed = null, string undo = null)
    {
        string ul = Loc.F("layers.undo.changed", undo ?? label);
        var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        sp.Children.Add(Lbl(label));
        var wp = new WrapPanel();
        var hex = new TextBox { Width = 78, Height = Hit(24), FontSize = Fs(11.5), FontFamily = new FontFamily("Consolas"), Margin = new Thickness(0, 0, 0, 6), Text = Hex(get()) };
        var dots = new List<Border>();
        var curDot = new Border { Width = Hit(22), Height = Hit(22), CornerRadius = new CornerRadius(Hit(22) / 2), BorderThickness = new Thickness(2), BorderBrush = Brushes.White, Margin = new Thickness(0, 0, 5, 6) };
        void Mark()
        {
            var cur = get();
            foreach (var d in dots) d.BorderBrush = ((SolidColorBrush)d.Background).Color == cur ? Brushes.White : (Brush)FindResource("Line");
            hex.Text = Hex(cur);
            curDot.Background = new SolidColorBrush(cur);
        }
        // color picker button (rainbow ring)
        var wheel = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        for (int i = 0; i <= 6; i++) wheel.GradientStops.Add(new GradientStop(ColorPickerPopup.FromHsv(i * 60 % 360, 0.85, 1), i / 6.0));
        var pickBtn = new Border
        {
            Width = Hit(22), Height = Hit(22), CornerRadius = new CornerRadius(Hit(22) / 2), Background = wheel.AsBrush(), Margin = new Thickness(0, 0, 5, 6), Cursor = PressCursor,
            ToolTip = Loc.T("layers.color_picker_tip"),
            Child = new TextBlock { Text = "+", Foreground = Brushes.White, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -2, 0, 0) },
        };
        void Apply(Color c) { if (c != get()) PushUndo(ul, sp); set(c); Mark(); (changed ?? LayerVisualChanged)(); }
        pickBtn.MouseLeftButtonUp += (s, e) =>
        {
            var pp = new ColorPickerPopup(pickBtn, get());
            pp.Changed += Apply;
            pp.EyedropperRequested += () => StartEyedropper(Apply);
            pp.Open();
        };
        wp.Children.Add(curDot);
        wp.Children.Add(pickBtn);
        foreach (var c in Templates.Palette)
        {
            var col = c;
            var dot = new Border { Width = Hit(22), Height = Hit(22), CornerRadius = new CornerRadius(Hit(22) / 2), Background = new SolidColorBrush(col), BorderThickness = new Thickness(2), Margin = new Thickness(0, 0, 5, 6), Cursor = PressCursor };
            dot.MouseLeftButtonUp += (s, e) => { if (col != get()) PushUndo(ul); set(col); Mark(); (changed ?? LayerVisualChanged)(); };
            dots.Add(dot);
            wp.Children.Add(dot);
        }
        void CommitHex()
        {
            try
            {
                var t = hex.Text.Trim(); if (!t.StartsWith("#")) t = "#" + t;
                var c = (Color)ColorConverter.ConvertFromString(t);
                c = Rgb(c.R, c.G, c.B);
                if (c != get()) { PushUndo(ul); set(c); (changed ?? LayerVisualChanged)(); }
            }
            catch { }
            Mark();
        }
        hex.KeyDown += (s, e) => { if (e.Key == Key.Enter) { CommitHex(); Keyboard.ClearFocus(); } };
        hex.LostKeyboardFocus += (s, e) => CommitHex();
        hex.ToolTip = Loc.T("layers.custom_color_tip");
        wp.Children.Add(hex);
        sp.Children.Add(wp);
        Mark();
        return sp;
    }

    static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    // ================================================================ eyedropper
    Action<Color> _pickCb;

    void StartEyedropper(Action<Color> cb)
    {
        if (!_loaded) return;
        if (_playing) Pause();
        _pickCb = cb;
        PreviewBorder.Cursor = Cursors.Cross;
        Toast(Loc.T("layers.eyedropper_hint"));
    }

    void CancelEyedropper() { _pickCb = null; PreviewBorder.Cursor = null; }

    async void EyedropperClick(object s, MouseButtonEventArgs e)
    {
        if (_pickCb == null) return;
        e.Handled = true;
        var p = e.GetPosition(OuterHost);
        var cb = _pickCb;
        CancelEyedropper();
        if (p.X < 0 || p.Y < 0 || p.X >= OW || p.Y >= OH) { Toast(Loc.T("layers.click_inside_video")); return; }
        var l = CurLook();
        var es = CurrentEdit();
        es.Bright = l.Bright; es.Contrast = l.Contrast; es.Sat = l.Sat; es.Gamma = l.Gamma;
        var (cp, ct0) = SrcAt(_pos);
        es.CropW = 0;   // color is read from the full frame, with the crop offset
        var c = await FF.PickColor(cp, ct0, es, (int)(p.X + CropOffX), (int)(p.Y + CropOffY));
        if (c.HasValue) { cb(c.Value); Toast(Loc.F("layers.color_picked", Hex(c.Value))); }
        else Toast(Loc.T("layers.color_pick_failed"));
    }

    void LayerVisualChanged()
    {
        if (_selLayer == null) return;
        RebuildVisual(_selLayer);
        RefreshLayerRows();
    }

    // ================================================================ inspector: layer (UI2)
    // With a layer selected the right panel has tabs by kind: Text / Title = Text │ Style │ Animation, Image = Basic │ Mask │ Animation,
    // Video = Basic │ Speed │ Audio │ Mask │ Animation, Shape = Basic │ Animation. InspectorUI.cs (SyncInspector) picks the tab;
    // the content is built here. Helper sections (AddMaskEditor, AddKeyEditor, AddFollowEditor…) add to _editorHost: EdCard opens a new card.
    OverlayLayer _layerSigL;
    string _layerSigTab;
    bool _inBuildEditor;

    /// Opens a new card; subsequent editor elements are added to it
    StackPanel EdCard(string title = null)
    {
        _editorHost = new StackPanel();
        if (title != null) _editorHost.Children.Add(SecTitle(title));
        LayerTab.Children.Add(Card(_editorHost));
        return _editorHost;
    }

    /// Short hint line (UX round 1): only the first sentence is shown, the rest in the ⓘ tooltip (no 3-4 line paragraphs in cards)
    TextBlock Hint(string t, double top = 0, double bottom = 0) => InfoLine(t, 11, new Thickness(0, top, 0, bottom));

    /// First sentence + ⓘ (full text in the tooltip). Short text as is.
    TextBlock InfoLine(string t, double size, Thickness margin, string detail = null)
    {
        var (head, more) = detail != null ? (t, true) : SplitHint(t);
        var tb = new TextBlock { Foreground = (Brush)FindResource("TextFaint"), FontSize = Fs(size), TextWrapping = TextWrapping.Wrap, Margin = margin };
        tb.Inlines.Add(new System.Windows.Documents.Run(head));
        if (more)
        {
            tb.Inlines.Add(new System.Windows.Documents.Run("  \uE946") { FontFamily = (FontFamily)FindResource("Icons"), FontSize = Fs(size - 1), Foreground = (Brush)FindResource("TextDim") });
            tb.ToolTip = new TextBlock { Text = detail ?? t, TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };
            ToolTipService.SetShowDuration(tb, 30000);
            tb.Cursor = Cursors.Help;
        }
        return tb;
    }

    /// First sentence of the hint (≤ 64 chars: about one line in the panel; DD3: down from 90); whether there is more (ⓘ + tooltip)
    static (string head, bool more) SplitHint(string t)
    {
        const int Max = 64;
        t = (t ?? "").Trim();
        int i = t.IndexOf(". ", StringComparison.Ordinal);
        if (i > 0 && i <= Max) return (t[..i] + ".", true);
        if (t.Length <= Max) return (t, false);
        foreach (var sep in new[] { "; ", " · ", ": ", ", ", " (" })
        {
            int k = t.LastIndexOf(sep, Max - 2, StringComparison.Ordinal);
            if (k > 24) return (t[..k] + "…", true);
        }
        int sp = t.LastIndexOf(' ', Max - 4);
        return (t[..(sp > 24 ? sp : Max - 4)].TrimEnd() + "…", true);
    }

    /// DD3: colored badge for an important state (instead of a gray paragraph): icon + short text, details in the tooltip
    Border StateBadge(string glyph, string text, string fg, string bg, string tip)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var c = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fg));
        if (glyph != null) sp.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = Fs(11), Foreground = c, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
        sp.Children.Add(new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = c, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var b = new Border { Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bg)), CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 5, 10, 5),
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10), Child = sp, ToolTip = tip };
        if (tip != null) ToolTipService.SetShowDuration(b, 30000);
        return b;
    }

    void BuildEditor()
    {
        if (LayerTab == null) return;
        _inBuildEditor = true;
        try
        {
            LayerTab.Children.Clear();
            _pScale = _pRot = _pOpacity = _pPosX = _pPosY = null; _tbLS = _tbLE = _tbText = null; _keyList = null; _pMaskX = _pMaskY = _pMaskS = null;
            _lpSrcIn = _lpVol = _lpSpeed = null; _lpLen = null; _lpSrcInfo = _lpDur = null; _lpMute = null;
            _editorHost = new StackPanel();
            SyncInspector();   // page, header and tabs follow the selection
            var L = _selLayer;
            if (L == null || _insp != InspKind.Layer) { _layerSigL = null; _layerSigTab = null; return; }
            string tab = CurInspTab;
            _layerSigL = L; _layerSigTab = tab;
            if (LayerLocked(L))
                LayerTab.Children.Add(StateBadge("\uE72E", Loc.F("layers.track_locked", Tracks.Name(L.Track)), "#FFC772", "#3A2A10", Loc.T("layers.locked_badge_tip")));
            if (_selLayers.Count > 1)
                LayerTab.Children.Add(StateBadge("\uE8B3", Loc.F("layers.multi_badge", _selLayers.Count, LayerTitle(L)), "#C4BCFF", "#2A2552", Loc.F("layers.multi_badge_tip", LayerTitle(L))));
            switch (tab)
            {
                case "text": BuildLayerText(L); break;
                case "style": BuildLayerStyle(L); break;
                case "speed": BuildLayerSpeed(L); break;
                case "audio": BuildLayerAudio(L); break;
                case "mask": EdCard(); AddMaskEditor(L); break;
                case "color": BuildLayerColor(L); break;   // UX round 2: video layer color
                case "anim": BuildLayerAnim(L); break;
                default: BuildLayerBasic(L); break;
            }
            UpdateEditorFields();
        }
        finally { _inBuildEditor = false; }
    }

    /// Text / title: Text tab (text, second line, font, time)
    void BuildLayerText(OverlayLayer L)
    {
        EdCard(Loc.T("layers.text.card"));
        if (L.UsesText)
        {
            _tbText = new TextBox { Text = L.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 64, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(6, 5, 6, 5), Margin = new Thickness(0, 0, 0, 10) };
            var tbx = _tbText;
            _tbText.TextChanged += (s, e) => { PushUndo(Loc.T("layers.undo.text_changed"), tbx); L.Text = tbx.Text; LayerVisualChanged(); UpdateInspHeader(); };
            _tbText.KeyDown += (s, e) => { if (e.Key == Key.Escape) { TL.Focus(); e.Handled = true; } };   // Esc: stop typing so shortcuts work
            _editorHost.Children.Add(_tbText);
            if (L.UsesSub)
            {
                _editorHost.Children.Add(Lbl(Loc.T("layers.text.subline")));
                var sub = new TextBox { Text = L.Sub, Margin = new Thickness(0, 0, 0, 10) };
                sub.TextChanged += (s, e) => { PushUndo(Loc.T("layers.undo.subline_changed"), sub); L.Sub = sub.Text; LayerVisualChanged(); };
                _editorHost.Children.Add(sub);
            }
            _editorHost.Children.Add(Lbl(Loc.T("layers.text.font")));
            var cb = new ComboBox { Margin = new Thickness(0, 0, 0, 4) };
            foreach (var f in Templates.Fonts.Append(L.Font).Distinct())
                cb.Items.Add(new ComboBoxItem { Content = f, FontFamily = new FontFamily(f), Tag = f, FontSize = 14 });
            cb.SelectedItem = cb.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == L.Font);
            cb.SelectionChanged += (s, e) => { if (cb.SelectedItem is ComboBoxItem it) { PushUndo(Loc.F("layers.undo.font", it.Tag)); L.Font = (string)it.Tag; LayerVisualChanged(); } };
            _editorHost.Children.Add(cb);
            _editorHost.Children.Add(Hint(Loc.T("layers.text.hint"), 8));
        }
        AddTimeEditor(L);
        AddLayerActions(L);
    }

    /// Text / title: Style tab (colors, box, shadow, default) + position and size
    void BuildLayerStyle(OverlayLayer L)
    {
        EdCard(Loc.T("layers.style.card"));
        if (L.Kind == LayerKind.Template)
        {
            _editorHost.Children.Add(Swatches(Loc.T("layers.style.main_color"), () => L.C1, c => L.C1 = c));
            _editorHost.Children.Add(Swatches(Loc.T("layers.style.second_color"), () => L.C2, c => L.C2 = c));
            _editorHost.Children.Add(Swatches(Loc.T("layers.style.text_color"), () => L.TextColor, c => L.TextColor = c));
        }
        else
        {
            _editorHost.Children.Add(Swatches(Loc.T("layers.style.text_color"), () => L.TextColor, c => L.TextColor = c));
            _editorHost.Children.Add(MkCheck(Loc.T("layers.style.bg_box"), L.Bg, v => { L.Bg = v; LayerVisualChanged(); }));
            _editorHost.Children.Add(Swatches(Loc.T("layers.style.box_color"), () => L.BgColor, c => L.BgColor = c));
            _editorHost.Children.Add(MkParam(Loc.T("layers.style.box_opacity"), 0, 1, 0.6, 0.01, 100, "0", L.BgOpacity, v => { L.BgOpacity = v; LayerVisualChanged(); }));
            _editorHost.Children.Add(MkCheck(Loc.T("layers.style.outline"), L.Outline, v => { L.Outline = v; LayerVisualChanged(); }));
        }
        _editorHost.Children.Add(MkCheck(Loc.T("layers.style.shadow"), L.Shadow, v => { L.Shadow = v; LayerVisualChanged(); }));
        AddStyleDefaults(L);
        AddTransformEditor(L);
    }

    /// "Make default / Factory reset" (text, title, shape)
    void AddStyleDefaults(OverlayLayer L)
    {
        var dg = new UniformGrid { Columns = 2, Margin = new Thickness(0, 2, 0, 0) };
        var bSave = new Button { Height = 30, FontSize = 12, Margin = new Thickness(0, 0, 4, 0), ToolTip = Loc.T("layers.style.save_default_tip"), Content = Loc.T("layers.style.save_default") };
        var bReset = new Button { Height = 30, FontSize = 12, Margin = new Thickness(4, 0, 0, 0), ToolTip = Loc.T("layers.style.reset_tip"), Content = Loc.T("layers.style.reset") };
        bSave.Click += (s, e) => { StyleStore.Save(L); BuildTextPages(); Toast(Loc.F("layers.style.default_saved", L.Name)); };
        bReset.Click += (s, e) => { PushUndo(Loc.T("layers.style.restored")); StyleStore.Remove(L); StyleStore.Factory(L); BuildTextPages(); LayerVisualChanged(); BuildEditor(); UpdateOverlays(); Toast(Loc.T("layers.style.restored")); };
        dg.Children.Add(bSave); dg.Children.Add(bReset);
        _editorHost.Children.Add(dg);
    }

    /// Image / video / shape: Basic tab
    void BuildLayerBasic(OverlayLayer L)
    {
        switch (L.Kind)
        {
            case LayerKind.Shape:
                EdCard(Loc.T("layers.style.color"));
                _editorHost.Children.Add(Swatches(Loc.T("layers.style.color"), () => L.C1, c => L.C1 = c));
                _editorHost.Children.Add(MkCheck(Loc.T("layers.style.shadow"), L.Shadow, v => { L.Shadow = v; LayerVisualChanged(); }));
                AddStyleDefaults(L);
                break;
            case LayerKind.Image:
                AddTransformEditor(L);   // DD1: picture (rotate, fit, crop) at the top
                AddLayerActions(L);      // DD fix 1: Split / Delete right below, on the first screen
                EdCard(Loc.T("layers.image.card"));
                var rb = new Button { Content = Loc.T("layers.image.replace"), Margin = new Thickness(0, 0, 0, 12) };
                rb.Click += (s, e) =>
                {
                    var d = new OpenFileDialog { Filter = Loc.T("layers.image_filter") };
                    if (d.ShowDialog(this) == true && OverlayRenderer.LoadImage(d.FileName) != null) { PushUndo(Loc.T("layers.undo.image_replaced")); L.ImagePath = d.FileName; L.Name = Path.GetFileName(d.FileName); LayerVisualChanged(); BuildEditor(); }
                };
                _editorHost.Children.Add(rb);
                var sh = MkCheck(Loc.T("layers.style.shadow"), L.Shadow, v => { L.Shadow = v; LayerVisualChanged(); }); sh.Margin = new Thickness(0);
                _editorHost.Children.Add(sh);
                AddTimeEditor(L);
                return;
            case LayerKind.Video:
                AddTransformEditor(L);   // DD1: picture (rotate, fit, crop) at the top
                AddLayerActions(L);      // DD fix 1: Split / Delete / Reverse / Freeze right below, on the first screen (cutting a video on an upper track)
                EdCard("Video");
                AddVideoEditor(L);
                EdCard(); AddMaskEditor(L);   // UX round 2: mask is on Basic (tabs match the clip: Basic, Speed, Audio, Color, Animation)
                AddTimeEditor(L);
                return;
            default:
                // text / title don't open here (Text tab), but don't leave it empty
                BuildLayerText(L);
                return;
        }
        AddTransformEditor(L);
        AddTimeEditor(L);
        AddLayerActions(L);
    }

    /// Position and size card: X / Y, size, rotate, opacity (numbers), quick position, reset transform, fit / fill canvas (preview-9).
    /// On a keyframed layer every change is written to the keyframe at that moment (AutoKey; preview-8).
    void AddTransformEditor(OverlayLayer L)
    {
        // DD1: mouse-editing shortcuts first (one row of icon buttons), numbers inside a collapsible "Details" (starts closed)
        var card = EdCard(null);
        var head = new Grid();
        head.Children.Add(SecTitle(L.Maskable ? Loc.T("layers.xf.picture") : Loc.T("layers.xf.title")));
        var rst = new Button { Style = (Style)FindResource("GhostButton"), Content = Loc.T("common.reset"), Height = Hit(22), FontSize = Fs(11.5), Padding = new Thickness(6, 0, 6, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, ToolTip = Loc.T("layers.xf.reset_tip") };
        rst.Click += (s, e) => ResetLayerTransform(L);
        head.Children.Add(rst);
        card.Children.Add(head);
        var row = new UniformGrid { Columns = L.Maskable ? 5 : 2, Margin = new Thickness(-2, 0, -2, 0) };
        row.Children.Add(IconCap("\uE7AD", Loc.T("layers.xf.left"), Loc.T("layers.xf.left_tip"), () => RotateLayers90(-90), new ScaleTransform(-1, 1)));
        row.Children.Add(IconCap("\uE7AD", Loc.T("layers.xf.right"), Loc.T("layers.xf.right_tip"), () => RotateLayers90(90)));
        if (L.Maskable)
        {
            row.Children.Add(IconCap("\uE9A6", Loc.T("layers.xf.fit"), Loc.T("layers.xf.fit_tip"), () => FitLayerToCanvas(L, false)));
            row.Children.Add(IconCap("\uE740", Loc.T("layers.xf.fill"), Loc.T("layers.xf.fill_tip"), () => FitLayerToCanvas(L, true)));
            row.Children.Add(IconCap("\uE7A8", Loc.T("layers.xf.crop"), Loc.F("layers.xf.crop_tip", KeyOf("crop")), () => TglCrop.IsChecked = true));
        }
        card.Children.Add(row);
        _pOpacity = MkParam(Loc.T("layers.xf.opacity"), 0, 1, 1, 0.01, 100, "0", L.Opacity, v => { L.Opacity = v; AutoKey(L); UpdateOverlays(); }, Loc.T("layers.undo.opacity"));
        _pOpacity.Margin = new Thickness(0, 10, 0, 0);
        card.Children.Add(_pOpacity);
        var fold = MakeFold("layerxf");
        card.Children.Add(fold.Root);
        _editorHost = fold.Body;
        // X / Y: percent of the canvas (center); can be outside the canvas (−100 … 200)
        _pPosX = MkParam(Loc.T("layers.xf.pos_x"), -1, 2, 0.5, 0.001, 100, "0.#", L.X, v => { L.X = v; AutoKey(L); UpdateOverlays(); }, Loc.T("layers.undo.position"));
        _pPosY = MkParam(Loc.T("layers.xf.pos_y"), -1, 2, 0.5, 0.001, 100, "0.#", L.Y, v => { L.Y = v; AutoKey(L); UpdateOverlays(); }, Loc.T("layers.undo.position"));
        _pPosX.ToolTip = Loc.T("layers.xf.pos_x_tip");
        _pPosY.ToolTip = Loc.T("layers.xf.pos_y_tip");
        _editorHost.Children.Add(_pPosX); _editorHost.Children.Add(_pPosY);
        _editorHost.Children.Add(Lbl(Loc.T("layers.xf.quick_pos")));
        var pos = new UniformGrid { Columns = 3, Rows = 3, Width = 120, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
        foreach (var y in new[] { 0.12, 0.5, 0.88 })
            foreach (var x in new[] { 0.2, 0.5, 0.8 })
            {
                double px = x, py = y;
                var b = new Button { Height = Hit(26), Margin = new Thickness(2), Padding = new Thickness(0), Content = new Ellipse { Width = 6, Height = 6, Fill = (Brush)FindResource("TextDim") } };
                b.Click += (s, e) => { PushUndo(Loc.T("layers.undo.position")); L.X = px; L.Y = py; AutoKey(L); UpdateEditorFields(); UpdateOverlays(); };   // on a keyframed layer, into the current keyframe (preview-8)
                pos.Children.Add(b);
            }
        _editorHost.Children.Add(pos);
        _pScale = MkParam(Loc.T("layers.xf.size"), 0.1, 4, 1, 0.01, 100, "0", L.Scale, v => { L.Scale = v; AutoKey(L); UpdateOverlays(); }, Loc.T("layers.undo.size"));
        _pRot = MkParam(Loc.T("layers.xf.rotate"), -180, 180, 0, 1, 1, "0", L.Rotation, v => { L.Rotation = v; AutoKey(L); UpdateOverlays(); }, Loc.T("layers.undo.rotated"));
        _editorHost.Children.Add(_pScale); _editorHost.Children.Add(_pRot);
        if (L.HasCrop)
        {
            var uc = new Button { Content = Loc.T("layers.xf.remove_crop"), Height = 28, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 0, 6) };
            uc.Click += (s, e) => { PushUndo(Loc.T("layers.undo.crop_removed")); NormalizeLayerAspect(L); SetLayerCropKeep(L, 0, 0, 0, 0); RebuildVisual(L); BuildEditor(); UpdateOverlays(); };
            _editorHost.Children.Add(uc);
        }
        _editorHost = card;
    }

    /// X = Y = 50%, size 100%, rotation 0° (keyframes are removed on a keyframed layer: back to a fixed transform). Single undo step.
    void ResetLayerTransform(OverlayLayer L)
    {
        PushUndo(Loc.T("layers.undo.xf_reset"));
        bool keyed = KeyAnim.Has(L);
        if (keyed) L.Keys = new();
        L.X = 0.5; L.Y = 0.5; L.Scale = 1; L.Rotation = 0;
        if (keyed) { RefreshLayerBars(); KeyListIfSelected(); }
        UpdateEditorFields(); UpdateOverlays();
        Toast(Loc.T("layers.xf_reset_toast") + (keyed ? " · " + Loc.T("layers.keys_deleted_lower") : "") + " · " + Loc.T("layers.undo_hint"));
    }

    /// Image / video: fit to canvas (own aspect, fully visible) or fill the canvas ("full" layout). Keyframes are removed.
    void FitLayerToCanvas(OverlayLayer L, bool fill)
    {
        if (!L.Maskable || OW <= 0) return;
        PushUndo(fill ? Loc.T("layers.undo.fill") : Loc.T("layers.undo.fit"));
        bool keyed = KeyAnim.Has(L);
        if (keyed) L.Keys = new();
        double W = OW, H = OH;
        if (fill) Layouts.Apply(L, "full", W, H);
        else
        {
            L.Aspect = 0; L.Rotation = 0; L.X = 0.5; L.Y = 0.5;
            var (bw, bh) = OverlayRenderer.BoxSize(L);
            L.Scale = Math.Max(0.02, Math.Min(W / bw, H / bh) / OverlayRenderer.DesignK(W, H));
        }
        RebuildVisual(L);
        if (keyed) { RefreshLayerBars(); KeyListIfSelected(); }
        UpdateEditorFields(); UpdateOverlays();
        if (keyed) Toast(Loc.T("layers.keys_deleted") + " · " + Loc.T("layers.undo_hint"));
    }

    /// Time card: appear / disappear time (output seconds), show for the whole video
    void AddTimeEditor(OverlayLayer L)
    {
        EdCard(Loc.T("layers.time.card"));
        var tg = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        tg.ColumnDefinitions.Add(new ColumnDefinition());
        tg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        tg.ColumnDefinitions.Add(new ColumnDefinition());
        _tbLS = new TextBox { Padding = new Thickness(6, 0, 30, 0) };
        _tbLE = new TextBox { Padding = new Thickness(6, 0, 30, 0) };
        UIElement TimeBox(string label, TextBox tb, Action now)
        {
            var g = new Grid();
            g.Children.Add(tb);
            var nb = SmallIcon("", Loc.T("layers.time.use_playhead"), now, 24);
            nb.HorizontalAlignment = HorizontalAlignment.Right; nb.Margin = new Thickness(0, 0, 2, 0);
            g.Children.Add(nb);
            return new StackPanel { Children = { Lbl(label), g } };
        }
        void CommitTimes()
        {
            double tot = OutTotal, ns = L.Start, ne = L.End;
            if (TimeFmt.TryParse(_tbLS.Text, out var a)) ns = Math.Clamp(a, 0, tot);
            if (TimeFmt.TryParse(_tbLE.Text, out var b)) ne = Math.Clamp(b, 0, tot);
            if (ne < ns + 0.1) ne = Math.Min(tot, ns + 0.1);
            // also called on focus loss: push undo only if something really changed
            if (Math.Abs(ns - L.Start) > 1e-6 || Math.Abs(ne - L.End) > 1e-6)
            {
                PushUndo(Loc.T("layers.undo.time"));
                // only the start changed: it's a trim, keyframes (and the video content) stay; both changed: it's a move
                if (Math.Abs(ns - L.Start) > 1e-6 && Math.Abs(ne - L.End) <= 1e-6) ns = TrimLayerStart(L, ns, L.Start, L.SrcIn, L.Keys?.Select(k => k.Clone()).ToList());
                L.Start = ns; L.End = Math.Max(ne, ns + 0.1);
                if (LayerLink.ClampVideoEnd(L, tot)) Toast(Loc.T("layers.time.video_ends"));   // cannot exceed the source end (tracks-4)
                KeyListIfSelected();
            }
            UpdateEditorFields(); RefreshLayerRows(); RefreshLayerBars(); UpdateOverlays(); UpdateInspHeader();
        }
        foreach (var tb in new[] { _tbLS, _tbLE })
        {
            tb.KeyDown += (s, e) => { if (e.Key == Key.Enter) { CommitTimes(); Keyboard.ClearFocus(); } };
            tb.LostKeyboardFocus += (s, e) => CommitTimes();
        }
        void CommitAfterNow() { UpdateEditorFields(); RefreshLayerRows(); RefreshLayerBars(); UpdateOverlays(); UpdateInspHeader(); }
        var c1 = TimeBox(Loc.T("layers.time.in"), _tbLS, () =>
        {
            double ns = Math.Min(OutNow, L.End - 0.1);
            if (Math.Abs(ns - L.Start) < 1e-6) return;
            PushUndo(Loc.T("layers.undo.start"));
            L.Start = TrimLayerStart(L, ns, L.Start, L.SrcIn, L.Keys?.Select(k => k.Clone()).ToList());
            KeyListIfSelected(); CommitAfterNow();
        });
        var c2 = TimeBox(Loc.T("layers.time.out"), _tbLE, () => { PushUndo(Loc.T("layers.undo.end")); L.End = Math.Max(OutNow, L.Start + 0.1); LayerLink.ClampVideoEnd(L, OutTotal); CommitAfterNow(); });
        Grid.SetColumn((UIElement)c2, 2);
        tg.Children.Add(c1); tg.Children.Add(c2);
        _editorHost.Children.Add(tg);
        if (L.Kind != LayerKind.Video)
        {
            var full = new Button { Content = Loc.T("layers.time.full"), Height = 28, FontSize = 12 };
            full.Click += (s, e) => { PushUndo(Loc.T("layers.undo.full")); L.Start = 0; L.End = OutTotal; CommitAfterNow(); };
            _editorHost.Children.Add(full);
        }
        else _editorHost.Children.Add(Hint(Loc.T("layers.time.video_hint"), 0));
    }

    /// DD2: "Edit" card (like the clip's): Split, Delete; on a video layer Reverse, Freeze; Duplicate, Copy (deselect via ✕ in the header)
    void AddLayerActions(OverlayLayer L)
    {
        var ed = EdCard(Loc.T("layers.actions.card"));
        var sel = _selLayers.Contains(L) ? SelectedLayers() : new List<OverlayLayer> { L };
        var r1 = new UniformGrid2();
        var split = IconTextBtn("\uE7A8", Loc.T("layers.actions.split"), SplitSelection, new Thickness(0, 0, 3, 0));
        split.ToolTip = Loc.F("layers.actions.split_tip", KeyOf("split"));
        var del = IconTextBtn("\uE74D", sel.Count > 1 ? Loc.F("layers.actions.delete_n", sel.Count) : Loc.T("common.delete"), () => DeleteLayers(sel), new Thickness(3, 0, 0, 0));
        del.ToolTip = Loc.T("layers.actions.delete_tip");
        r1.Add(split, del);
        ed.Children.Add(r1.Grid);
        if (L.Kind == LayerKind.Video)
        {
            var r2 = new UniformGrid2();
            var rev = IconTextBtn("\uE8AB", L.Reverse ? Loc.T("layers.actions.reverse_off") : Loc.T("layers.reverse"), () => SetLayersReverse(sel.Where(x => x.Kind == LayerKind.Video).ToList(), !L.Reverse), new Thickness(0, 0, 3, 0));
            rev.ToolTip = Loc.T("layers.actions.reverse_tip");
            var frz = IconTextBtn("\uE769", Loc.T("layers.actions.freeze"), () => _ = FreezeLayerFrame(L), new Thickness(3, 0, 0, 0));
            frz.ToolTip = Loc.T("layers.actions.freeze_tip");
            r2.Add(rev, frz);
            r2.Grid.Margin = new Thickness(0, 6, 0, 0);
            ed.Children.Add(r2.Grid);
        }
        var r3 = new UniformGrid2();
        r3.Add(IconTextBtn("\uE8C8", Loc.T("layers.actions.duplicate"), () => DuplicateLayer(L), new Thickness(0, 0, 3, 0)),
               IconTextBtn("\uE16F", Loc.T("layers.actions.copy"), CopySelection, new Thickness(3, 0, 0, 0)));
        r3.Grid.Margin = new Thickness(0, 6, 0, 0);
        ed.Children.Add(r3.Grid);
    }

    /// Video layer: Audio tab (same layout as the clip's Audio tab: 0–300% + Mute; IP4 Mute field, live preview)
    ParamRow _lpVol;
    ToggleButton _lpMute;
    void BuildLayerAudio(OverlayLayer L)
    {
        _lpVol = null; _lpMute = null;
        EdCard(Loc.T("layers.audio.card"));
        if (L.Kind != LayerKind.Video) { _editorHost.Children.Add(Hint(Loc.T("layers.audio.only_video"))); return; }
        if (!L.HasAudio) { _editorHost.Children.Add(new TextBlock { Text = Loc.T("layers.audio.none"), Foreground = (Brush)FindResource("TextDim"), FontSize = 12 }); return; }
        // UX round 1: same as the clip's Audio tab: big Mute at the top, presets 25%–300%
        _lpMute = MuteToggle(Loc.T("layers.audio.mute_tip"));
        _lpMute.IsChecked = L.Mute;
        _lpMute.Checked += (s, e) => { if (!_cpSync) SetLayersMute(new List<OverlayLayer> { L }, true); };
        _lpMute.Unchecked += (s, e) => { if (!_cpSync) SetLayersMute(new List<OverlayLayer> { L }, false); };
        _editorHost.Children.Add(_lpMute);
        _editorHost.Children.Add(VolPresetGrid(v => SetLayerVolume(new List<OverlayLayer> { L }, v), _lpVolBtns));
        _lpVol = MkParam(Loc.T("layers.audio.volume"), 0, FFPlayer.MaxVolume, 1, 0.01, 100, "0", L.Volume, v =>
        {
            L.Volume = v;
            if (L.Mute && v > 0.001) { L.Mute = false; UpdateLayerAudioValues(L); }   // moving the slider unmutes
            ApplyLayerGains(); RefreshLayerBars();
        }, Loc.T("layers.undo.volume"));
        _editorHost.Children.Add(_lpVol);
        if (!Tracks.Audible(_tracks, L)) _editorHost.Children.Add(new TextBlock { Text = Loc.F("layers.audio.track_muted", Tracks.Name(L.Track)), Foreground = (Brush)FindResource("Io"), FontSize = Fs(11.5), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        if (Math.Abs(LayerLink.SpeedOf(L) - 1) > 1e-3) _editorHost.Children.Add(Hint(Loc.F("layers.audio.speed_hint", Sx(LayerLink.SpeedOf(L))), 4));
        _editorHost.Children.Add(Hint(Loc.T("layers.audio.hint"), 6));
        UpdateLayerAudioValues(L);
    }

    void UpdateLayerAudioValues(OverlayLayer L)
    {
        if (L == null || _selLayer != L) return;
        _cpSync = true;
        try
        {
            if (_lpMute != null && _lpMute.IsChecked != L.Mute) _lpMute.IsChecked = L.Mute;
            if (_lpVol != null)
            {
                if (!_lpVol.IsKeyboardFocusWithin && Math.Abs(_lpVol.Value - L.Volume) > 1e-9) _lpVol.Value = L.Volume;
                _lpVol.Opacity = L.Mute ? 0.5 : 1;
            }
            MarkVolPresets(_lpVolBtns, L.Mute, L.Volume);
        }
        finally { _cpSync = false; }
    }

    /// Animation tab: in / out animation, keyframes, follow the person
    void BuildLayerAnim(OverlayLayer L)
    {
        EdCard(Loc.T("layers.anim.card"));
        var an = new ComboBox();
        foreach (var (k, n) in OverlayRenderer.Anims)
            an.Items.Add(new ComboBoxItem { Content = n, Tag = k });
        an.SelectedItem = an.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == L.Anim) ?? an.Items[1];
        an.SelectionChanged += (s, e) => { if (an.SelectedItem is ComboBoxItem it) { PushUndo(Loc.F("layers.undo.anim", it.Content)); L.Anim = (string)it.Tag; } };
        _editorHost.Children.Add(an);
        // on a split layer the cut side has no animation; it can be toggled here
        var ainOut = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var cin = MkCheck(Loc.T("layers.anim.in"), !L.NoAnimIn, v => L.NoAnimIn = !v, Loc.T("layers.anim.in_undo"));
        var cout = MkCheck(Loc.T("layers.anim.out"), !L.NoAnimOut, v => L.NoAnimOut = !v, Loc.T("layers.anim.out_undo"));
        cin.Margin = new Thickness(0, 0, 14, 0); cout.Margin = new Thickness(0);
        cin.ToolTip = Loc.T("layers.anim.in_tip");
        cout.ToolTip = Loc.T("layers.anim.out_tip");
        ainOut.Children.Add(cin); ainOut.Children.Add(cout);
        _editorHost.Children.Add(ainOut);
        EdCard();
        AddKeyEditor(L);   // on video layers too: applied with the same curve in export (IP4, consistency-5)
        if (L.Kind != LayerKind.Video) AddFollowEditor(L);
    }

    void UpdateEditorFields()
    {
        var L = _selLayer;
        if (L == null) return;
        if (_pScale != null) _pScale.Value = L.Scale;
        if (_pRot != null) _pRot.Value = L.Rotation;
        if (_pOpacity != null) _pOpacity.Value = L.Opacity;
        if (_pPosX != null && !_pPosX.IsKeyboardFocusWithin) _pPosX.Value = L.X;
        if (_pPosY != null && !_pPosY.IsKeyboardFocusWithin) _pPosY.Value = L.Y;
        if (_tbLS != null && !_tbLS.IsKeyboardFocused) _tbLS.Text = TimeFmt.Fmt(L.Start);
        if (_tbLE != null && !_tbLE.IsKeyboardFocused) _tbLE.Text = TimeFmt.Fmt(L.End);
        if (L.Kind == LayerKind.Video) { UpdateLayerSourceValues(L); UpdateLayerSpeedValues(L); UpdateLayerAudioValues(L); }
    }

    // ================================================================ preview layers
    void RebuildVisuals()
    {
        OverlayCanvas.Children.Clear();
        _vis.Clear();
        _contentBox.Clear();
        for (int i = 0; i < _layers.Count; i++)
        {
            var el = MakeVisual(_layers[i]);
            OverlayCanvas.Children.Add(el);
        }
        UpdateOverlays();
    }

    void RebuildVisual(OverlayLayer L)
    {
        if (!_vis.TryGetValue(L, out var old)) { RebuildVisuals(); return; }
        int idx = OverlayCanvas.Children.IndexOf(old);
        var el = MakeVisual(L);
        OverlayCanvas.Children.RemoveAt(idx);
        OverlayCanvas.Children.Insert(idx, el);
        UpdateOverlays();
    }

    FrameworkElement MakeVisual(OverlayLayer L)
    {
        if (L.Kind == LayerKind.Video) EnsurePlayer(L);
        var el = OverlayRenderer.Build(L);
        // mouse events are on the scene, not the element (PreviewUI.cs): hit area is the visible content, handles also outside the canvas, Alt+click the one below
        el.IsHitTestVisible = false;
        if (_vis.TryGetValue(L, out var old)) _contentBox.Remove(old);
        _vis[L] = el;
        return el;
    }

    // ---- mouse in the preview (p: layer canvas = OverlayCanvas coordinates). The scene's handlers call these via
    //      PreviewUI.PreviewPointerDown/Move/Up (hit testing and handles live there); tests can call them directly too

    /// Layer pressed: selects it, prepares the drag. false: no drag (double click: edit the text)
    bool OverlayPointerDown(OverlayLayer L, Point p, ModifierKeys mods, int clicks = 1)
    {
        if (_selLayer != L) SelectLayer(L, false);
        if (clicks == 2 && L.UsesText)
        {
            // double click: edit the text (opens the Text tab)
            if (_tbText == null) ShowInspectorTab(InspKind.Layer, "text");
            _tbText?.Focus(); _tbText?.SelectAll();
            return false;
        }
        _dragL = L; _scaling = false; _rotating = false; _ovBegun = false;
        _maskDrag = L.Maskable && (L.Mask ?? "none") != "none" && mods.HasFlag(ModifierKeys.Control);
        _dragP0 = p; _dragX0 = L.X; _dragY0 = L.Y; _dragMX0 = L.MaskX; _dragMY0 = L.MaskY;
        PrepareLayerSnap(L);
        return true;
    }

    /// Corner handle (0 top-left, 1 top-right, 2 bottom-right, 3 bottom-left): starts resizing (from the center, aspect kept)
    bool ScalePointerDown(Point p, int corner = 2)
    {
        if (_selLayer == null) return false;
        _dragL = _selLayer; _scaling = true; _rotating = false; _maskDrag = false; _ovBegun = false;
        _dragP0 = p;
        var c = new Point(_dragL.X * OW, _dragL.Y * OH);
        _dragS0 = _dragL.Scale;
        _dragD0 = Math.Max(1, (_dragP0 - c).Length);
        return true;
    }

    /// Rotate handle (above the middle of the top edge): starts rotating
    bool RotPointerDown(Point p)
    {
        if (_selLayer == null) return false;
        _dragL = _selLayer; _scaling = false; _rotating = true; _maskDrag = false; _ovBegun = false;
        _rotA0 = Math.Atan2(p.Y - _dragL.Y * OH, p.X - _dragL.X * OW) * 180 / Math.PI;
        _rotR0 = _dragL.Rotation;
        return true;
    }

    /// Wheel: size (Shift: rotation, Ctrl+Alt: mask size; Ctrl+wheel zooms the preview). Consecutive wheel steps are one undo step.
    bool OverlayWheel(OverlayLayer L, int delta, ModifierKeys mods)
    {
        if (_selLayer != L) return false;
        if (L.Maskable && (L.Mask ?? "none") != "none" && mods.HasFlag(ModifierKeys.Control) && mods.HasFlag(ModifierKeys.Alt))
        {
            PushUndo(Loc.T("layers.undo.mask_size"), L);
            L.MaskScale = Math.Clamp(L.MaskScale * Math.Pow(1.06, delta / 120.0), 0.1, 3);
            MaskChanged(L);
            return true;
        }
        if (mods.HasFlag(ModifierKeys.Shift)) { int n = WheelSteps(delta); if (n == 0) return true; PushUndo(Loc.T("layers.undo.rotated"), L); L.Rotation = Math.Clamp(L.Rotation + n * 5, -180, 180); }
        else { PushUndo(Loc.T("layers.undo.size"), L); L.Scale = Math.Clamp(L.Scale * Math.Pow(1.08, delta / 120.0), 0.05, 10); }
        AutoKey(L);
        UpdateEditorFields(); UpdateOverlays();
        return true;
    }

    void OverlayPointerMove(Point p, ModifierKeys mods)
    {
        if (_dragL == null) return;
        var L = _dragL;
        if (!_ovBegun)
        {
            // one undo on the first real movement: a plain click doesn't create an undo step
            _ovBegun = true;
            PushUndo(_rotating ? Loc.T("layers.undo.rotated") : _maskDrag ? Loc.T("layers.undo.mask_moved") : _scaling ? Loc.T("layers.undo.size") : Loc.T("layers.undo.moved"));
        }
        if (_rotating)
        {
            double a = Math.Atan2(p.Y - L.Y * OH, p.X - L.X * OW) * 180 / Math.PI;
            double r = _rotR0 + (a - _rotA0);
            r = ((r + 180) % 360 + 360) % 360 - 180;
            if (mods.HasFlag(ModifierKeys.Shift)) r = Math.Round(r / 15) * 15;
            else if (!mods.HasFlag(ModifierKeys.Alt))
                foreach (var a90 in new[] { -180.0, -90, 0, 90, 180 }) if (Math.Abs(r - a90) < 3) { r = a90 == -180 ? 180 : a90; break; }   // snaps to 0 / 90 / 180 (Alt: off)
            L.Rotation = r;
            if (_pRot != null) _pRot.Value = r;
        }
        else if (_maskDrag)
        {
            // convert screen movement to the layer's own (rotated) axes
            var (bw, bh) = OverlayRenderer.BoxSize(L);
            double k = OverlayRenderer.DesignK(OW, OH) * L.Scale;
            double dx = p.X - _dragP0.X, dy = p.Y - _dragP0.Y, r = -L.Rotation * Math.PI / 180;
            double lx = dx * Math.Cos(r) - dy * Math.Sin(r), ly = dx * Math.Sin(r) + dy * Math.Cos(r);
            L.MaskX = Math.Clamp(_dragMX0 + lx / Math.Max(1, bw * k), -1, 1);
            L.MaskY = Math.Clamp(_dragMY0 + ly / Math.Max(1, bh * k), -1, 1);
            if (Math.Abs(L.MaskX) < 0.015) L.MaskX = 0;
            if (Math.Abs(L.MaskY) < 0.015) L.MaskY = 0;
            MaskChanged(L, false);
            return;
        }
        else if (_scaling)
        {
            var c = new Point(L.X * OW, L.Y * OH);
            double sc = Math.Clamp(_dragS0 * (p - c).Length / _dragD0, 0.05, 10);
            if (mods.HasFlag(ModifierKeys.Shift)) sc = Math.Max(0.05, Math.Round(sc * 20) / 20);   // 5% steps
            L.Scale = sc;
            if (_pScale != null) _pScale.Value = sc;
        }
        else
        {
            // move: snaps to guides (canvas edge / center, other layers; 6 screen pixels; Alt: off); can go fully outside the canvas
            double W = OW, H = OH;
            var (ex, ey) = SnapLayerCenter(_dragX0 * W + (p.X - _dragP0.X), _dragY0 * H + (p.Y - _dragP0.Y), mods);
            L.X = Math.Clamp(ex / W, -1, 2); L.Y = Math.Clamp(ey / H, -1, 2);
        }
        UpdateEditorFields();
        UpdateOverlays();
    }

    /// Drag ended. If nothing moved (just a click) no keyframe is written either.
    bool OverlayPointerUp()
    {
        if (_dragL == null) return false;
        if (_ovBegun)
        {
            if (_maskDrag) MaskChanged(_dragL);
            else AutoKey(_dragL);
        }
        _dragL = null; _rotating = false; _scaling = false; _maskDrag = false; _ovBegun = false;
        HideGuides();
        UpdateUndoButtons(); UpdateEditorFields(); UpdateOverlays();
        return true;
    }

    /// Every frame: visibility, animation, layer boxes (hit testing), selection frame and handles.
    /// Preview = output (consistency-21): the selected layer's in / out animation plays too; the selection box stays put without animation.
    void UpdateOverlays()
    {
        if (OverlayCanvas == null) return;
        OverlayCanvas.ClipToBounds = _playing;   // while playing, like the output (nothing outside the canvas); when paused the overflow shows faded and can be grabbed
        PlaceLayerCanvas();
        _geo.Clear(); _selGeo = null;
        if (_layers.Count == 0 || OW <= 0) { UpdateLayerAdorners(); UpdateOffChip(); return; }   // DD1: the selected clip's frame even without layers
        double W = OW, H = OH, o = OutNow, tot = OutTotal;
        foreach (var L in _layers)
        {
            if (!_vis.TryGetValue(L, out var el)) continue;
            bool inR = o >= L.Start - 1e-3 && o <= LayerLink.ShownEnd(L) + 1e-3;   // video: ends at the source end (same as export)
            if (L != _dragL && KeyAnim.Has(L)) KeyAnim.Apply(L, Math.Clamp(o - L.Start, 0, L.End - L.Start));
            bool sel = L == _selLayer && !_playing;
            bool show = LayerShown(L) && (inR || sel);   // hidden layer or hidden track is not shown
            el.Visibility = show ? Visibility.Visible : Visibility.Hidden;
            if (!show) continue;
            (double op, double dx, double dy, double sc) a = inR ? OverlayRenderer.Anim(L, o, W, H, tot) : (0.45, 0.0, 0.0, 1.0);
            double op = L.Opacity * a.op;
            // don't let the selected layer vanish when fully transparent (first frame of the intro): at least 30% while paused
            if (sel && inR && op < 0.3 * L.Opacity) op = 0.3 * L.Opacity;
            el.Opacity = op;
            OverlayRenderer.Place(el, L, W, H, a.dx, a.dy, a.sc);
            _geo[L] = LayerGeo(el, L, W, H, a.dx, a.dy, a.sc);
            if (sel) _selGeo = Math.Abs(a.dx) + Math.Abs(a.dy) + Math.Abs(a.sc - 1) < 1e-9 ? _geo[L] : LayerGeo(el, L, W, H, 0, 0, 1);
        }
        UpdateLayerAdorners();
        UpdateOffChip();   // DD fix 2: if the selected item is outside the playhead, "Bring playhead" in the preview
    }

    // ================================================================ timeline bars
    /// Gives layers without a track the first free track, compacts empty tracks (V2, V3… no gaps; track states move too),
    /// sorts the list by track (order = draw order, higher track on top). Rules are in EditTools.cs Tracks, shared with cutline-cli.
    /// Does nothing during a drag (indexes stay fixed).
    void AssignTracks() => SortLayersByTrack();

    /// Same as AssignTracks; rebuilds visuals if the order changed. true: order changed
    bool SortLayersByTrack()
    {
        if (_layerDragging) return false;
        var before = _layers.ToList();
        Tracks.Normalize(_layers);   // stable: layers on the same track keep their order
        Tracks.Compact(_layers, _tracks);
        if (before.SequenceEqual(_layers)) return false;
        RebuildVisuals();
        RefreshLayerRows();
        return true;
    }

    void RefreshLayerBars()
    {
        AssignTracks();
        var bars = new List<Timeline.LayerBar>();
        for (int i = 0; i < _layers.Count; i++)
        {
            var L = _layers[i];
            var (lth, lti) = LayerThumbs(L);
            bars.Add(new Timeline.LayerBar { Thumbs = lth, ThumbInterval = lti, SrcIn = L.SrcIn, Speed = LayerLink.SpeedOf(L), Image = L.Kind == LayerKind.Image ? OverlayRenderer.LoadImage(L.ImagePath) : null, Keys = KeyAnim.Has(L) ? L.Keys.Select(k => L.Start + k.T).ToList() : null, Index = i, A = L.Start, B = L.End, Name = L.Kind == LayerKind.Template || L.Kind == LayerKind.Text ? L.Text : L.Name, ClipDur = L.Kind == LayerKind.Video ? Math.Max(0, L.ClipDur) : 0, Audio = L.Kind != LayerKind.Video || !L.HasAudio ? 0 : L.Mute || L.Volume <= 0.001 || !Tracks.Audible(_tracks, L) ? 2 : 1, Volume = L.Volume, Peaks = LayerPeaks(L), PeakNorm = LayerPeakNorm(L), Sel = _selLayers.Contains(L), Lane = L.Track, Color = BarColor(L), Hidden = !L.Visible, Warn = LinkWarn(L) });
        }
        // one empty track above the used ones (drop target, new track); with a video open at least one track is shown
        TL.TrackCount = _loaded ? Math.Min(Tracks.Max + 1, (_layers.Count == 0 ? 0 : _layers.Max(l => l.Track) + 1) + 1) : 0;
        TL.TrackStateOf = t => Tracks.Get(_tracks, t);
        TL.MainMuted = ChkMute.IsChecked == true;
        TL.LayerBars = bars;
        TL.UpdateHeight();
        TL.Refresh();
    }

    // ================================================================ export
    /// Layers to export. audioOnly (MP3): only audible video layers, no drawing (tracks-19, audio-11).
    List<OverlayRender> RenderOverlaysForExport(out string dir, bool audioOnly = false)
    {
        dir = Path.Combine(FF.TempDir, "ov_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var list = new List<OverlayRender>();
        int W = (int)Math.Round(OW), H = (int)Math.Round(OH);
        double tot = OutTotal;
        for (int i = 0; i < _layers.Count; i++)
        {
            var L = _layers[i];
            if (!LayerShown(L) || L.End <= L.Start || L.Start >= tot) continue;   // hidden layer or hidden track
            if (L.Kind == LayerKind.Video)
            {
                var vr = VideoLayerForExport(L, W, H, tot, dir, i, audioOnly);
                if (vr != null) list.Add(vr);
                continue;
            }
            if (audioOnly) continue;
            // keyframed image / text: single PNG + FF expressions (consistency-13; was frame-by-frame WPF rendering that froze the UI)
            if (KeyAnim.Has(L)) { var kr = OverlayRenderer.KeyedForExport(L, W, H, tot, Path.Combine(dir, $"k{i:000}.png")); if (kr != null) list.Add(kr); continue; }
            var png = Path.Combine(dir, $"l{i:000}.png");
            var r = OverlayRenderer.RenderPng(L, W, H, png);
            if (r.IsEmpty) continue;
            list.Add(new OverlayRender { Png = png, X = r.X, Y = r.Y, W = r.Width, H = r.Height, Start = L.Start, End = Math.Min(L.End, tot), Anim = L.Anim, AnimIn = !L.NoAnimIn, AnimOut = !L.NoAnimOut, VW = W, VH = H });
        }
        return list;
    }
}

public partial class MainWindow
{
    // ================================================================ track strips: video layer thumbnails
    readonly Dictionary<string, (List<BitmapSource> imgs, double interval)> _layThumbs = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _layThumbsLoading = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, long> _layThumbsUse = new(StringComparer.OrdinalIgnoreCase);
    long _layThumbsTick;
    /// Cache limit: at most this many videos and total thumbnails (~50 KB/image → ~75 MB)
    const int LayThumbsMaxVideos = 16, LayThumbsMaxImages = 1500;

    /// Over the limit, thumbnails of videos no longer in the project go first, then the least recently used
    void TrimLayerThumbs()
    {
        int total = _layThumbs.Values.Sum(v => v.imgs?.Count ?? 0);
        if (_layThumbs.Count <= LayThumbsMaxVideos && total <= LayThumbsMaxImages) return;
        var used = new HashSet<string>(_layers.Where(l => l.Kind == LayerKind.Video && !string.IsNullOrEmpty(l.VideoPath)).Select(l => l.VideoPath), StringComparer.OrdinalIgnoreCase);
        foreach (var k in _layThumbs.Keys.OrderBy(k => used.Contains(k) ? 1 : 0).ThenBy(k => _layThumbsUse.GetValueOrDefault(k)).ToList())
        {
            if (_layThumbs.Count <= LayThumbsMaxVideos && total <= LayThumbsMaxImages) break;
            total -= _layThumbs[k].imgs?.Count ?? 0;
            _layThumbs.Remove(k); _layThumbsUse.Remove(k);
        }
    }

    (List<BitmapSource>, double) LayerThumbs(OverlayLayer L)
    {
        if (L.Kind != LayerKind.Video || string.IsNullOrEmpty(L.VideoPath)) return (null, 1);
        if (_layThumbs.TryGetValue(L.VideoPath, out var t)) { _layThumbsUse[L.VideoPath] = ++_layThumbsTick; return (t.imgs, t.interval); }
        if (_layThumbsLoading.Add(L.VideoPath))
        {
            string p = L.VideoPath; double d = Math.Max(0.5, L.ClipDur);
            _ = Task.Run(async () =>
            {
                try { var r = await FF.Thumbs(p, d, CancellationToken.None); await Dispatcher.InvokeAsync(() => { _layThumbs[p] = r; _layThumbsUse[p] = ++_layThumbsTick; _layThumbsLoading.Remove(p); TrimLayerThumbs(); RefreshLayerBars(); }); }
                catch { }
            });
        }
        return (null, 1);
    }

    /// Right click on a layer on the timeline (nle-12): split, delete, duplicate, copy, track, hide, audio; layout, mask, animation, AI
    void ShowLayerMenu(int i)
    {
        if (i < 0 || i >= _layers.Count) return;
        var L = _layers[i];
        if (!_selLayers.Contains(L)) SelectLayer(L, false);
        var sel = SelectedLayers();
        bool multi = sel.Count > 1, locked = LayerLocked(L);
        var m = new ContextMenu { PlacementTarget = TL, Placement = PlacementMode.MousePoint };
        MenuItem It(ItemsControl parent, string h, Action a, bool chk = false, string g = null, bool en = true) { var mi = new MenuItem { Header = h, IsChecked = chk, InputGestureText = g ?? "", IsEnabled = en }; mi.Click += (s, e) => a(); parent.Items.Add(mi); return mi; }
        string K(string id) => KeyMap.Pretty(KeyMap.Get(id));
        void Changed() { RebuildVisual(L); BuildEditor(); RefreshLayerBars(); UpdateOverlays(); UpdateTitle(); }
        double o = OutNow;
        if (multi) m.Items.Add(new MenuItem { Header = Loc.F("layers.menu.n_selected", sel.Count), IsEnabled = false });
        It(m, Loc.T("layers.menu.split"), () => SplitSelection(), g: K("split"), en: !locked && sel.Any(x => o > x.Start + 0.05 && o < x.End - 0.05));
        It(m, multi ? Loc.F("layers.menu.delete_n", sel.Count) : Loc.T("common.delete"), () => DeleteLayers(sel), g: K("delete"), en: !locked);
        // DD2: the main-track clip's cutting tools also on upper-track layers (reverse, freeze, crop)
        var rv = sel.Where(x => x.Kind == LayerKind.Video).ToList();
        if (rv.Count > 0)
        {
            bool allRev = rv.All(x => x.Reverse);
            It(m, allRev ? Loc.T("layers.menu.reverse_off") : Loc.T("layers.reverse"), () => SetLayersReverse(rv, !allRev), chk: allRev, en: !locked);
            if (!multi) It(m, Loc.T("layers.menu.freeze"), () => _ = FreezeLayerFrame(L), en: !locked && o > L.Start + 0.02 && o < LayerLink.ShownEnd(L) - 0.02);
        }
        if (!multi && L.Maskable) It(m, Loc.T("layers.menu.crop"), () => { SelectLayer(L, false); TglCrop.IsChecked = true; }, g: K("crop"), en: !locked);
        It(m, Loc.T("layers.actions.duplicate"), () => DuplicateSelection(), g: K("duplicate"));
        It(m, Loc.T("layers.actions.copy"), () => CopySelection(), g: K("copy"));
        if (_clipboard != null) It(m, Loc.T("layers.menu.paste"), () => PasteClipboard(null, -1), g: K("paste"));
        m.Items.Add(new Separator());
        It(m, Loc.T("layers.menu.track_up"), () => MoveLayers(sel, 1), g: K("trackUp"), en: !locked);
        if (!multi && L.Kind == LayerKind.Video) It(m, Loc.T("layers.menu.to_main"), () => _ = DropLayerToMain(L), en: !locked && !MainLocked);
        It(m, Loc.T("layers.menu.track_down"), () => MoveLayers(sel, -1), g: K("trackDown"), en: !locked && sel.Any(x => x.Track > 0));
        It(m, L.Visible ? (multi ? Loc.T("layers.menu.hide_sel") : Loc.T("layers.hide")) : (multi ? Loc.T("layers.menu.show_sel") : Loc.T("layers.show")), () =>
        {
            bool v = !L.Visible;
            PushUndo(v ? Loc.T("layers.undo.shown") : Loc.T("layers.undo.hidden"));
            foreach (var x in sel) x.Visible = v;
            RefreshLayerRows(); RefreshLayerBars(); UpdateOverlays();
        });
        // to bring back a layer lost in the preview (pushed off the canvas) (consistency-15)
        It(m, multi ? Loc.T("layers.menu.center_sel") : Loc.T("layers.menu.center"), () =>
        {
            PushUndo(Loc.T("layers.undo.centered"));
            foreach (var x in sel) { x.X = 0.5; x.Y = 0.5; AutoKey(x); }
            UpdateEditorFields(); UpdateOverlays();
        });
        if (!multi) It(m, Loc.T("layers.menu.reset_xf"), () => ResetLayerTransform(L));
        var vids = sel.Where(x => x.Kind == LayerKind.Video).ToList();
        if (vids.Count > 0)
        {
            // speed (IP4): presets like the clip's; details in the Speed tab on the right
            var spd = new MenuItem { Header = Loc.T("layers.menu.speed") };
            foreach (var v in SpeedPresets) { double vv = v; It(spd, Sx(v) + (v == 1 ? "  (normal)" : ""), () => SetLayersSpeed(vids, vv), chk: vids.All(x => Math.Abs(LayerLink.SpeedOf(x) - vv) < 1e-3), en: !locked); }
            spd.Items.Add(new Separator());
            It(spd, Loc.T("layers.menu.speed_other"), () => { SelectLayer(L, false); ShowInspectorTab(InspKind.Layer, "speed"); });
            m.Items.Add(spd);
            bool allMuted = vids.All(x => x.Mute || x.Volume <= 0.001);
            It(m, allMuted ? Loc.T("layers.menu.unmute") : Loc.T("layers.menu.mute"), () => SetLayersMute(vids, !allMuted));
            var vol = new MenuItem { Header = Loc.T("layers.menu.volume") };
            foreach (var v in new[] { 0.0, 0.25, 0.5, 1, 1.5, 2, 3 }) { double vv = v; It(vol, v <= 0 ? Loc.T("layers.menu.silent") : Loc.F("layers.pct", v * 100), () => SetLayerVolume(vids, vv), chk: v <= 0 ? vids.All(x => x.Mute) : vids.All(x => !x.Mute && Math.Abs(x.Volume - vv) < 0.005)); }
            m.Items.Add(vol);
        }
        m.Items.Add(new Separator());
        if (L.Maskable)
        {
            var lay = new MenuItem { Header = Loc.T("layers.menu.layout") };
            foreach (var (k, n) in new[] { ("full", Loc.T("layers.layout.full")), ("pip", Loc.T("layers.layout.pip")), ("circle", Loc.T("layers.layout.circle")), ("split", Loc.T("layers.layout.split")) }) { string key = k, name = n; It(lay, n, () => { PushUndo(Loc.F("layers.undo.layout", name)); ApplyLayout(L, key); Changed(); }); }
            m.Items.Add(lay);
            var mask = new MenuItem { Header = Loc.T("layers.mask") };
            foreach (var (k, n) in OverlayRenderer.Masks) { string key = k, name = n; It(mask, n, () => { PushUndo(Loc.F("layers.undo.mask", name)); L.Mask = key; if (key == "circle" && Math.Abs(L.Aspect - 1) > 0.01) KeepWidth(L, () => L.Aspect = 1); MaskChanged(L); Changed(); }, (L.Mask ?? "none") == key); }
            m.Items.Add(mask);
        }
        var an = new MenuItem { Header = Loc.T("layers.menu.anim") };
        foreach (var (k, n) in OverlayRenderer.Anims) { string key = k, name = n; It(an, n, () => { PushUndo(Loc.F("layers.undo.anim", name)); foreach (var x in sel) x.Anim = key; Changed(); }, L.Anim == key); }
        m.Items.Add(an);
        if (L.Kind == LayerKind.Video)
            It(m, L.AiCut ? Loc.T("layers.menu.aicut_off") : Loc.T("layers.menu.aicut"), () => { PushUndo(L.AiCut ? Loc.T("layers.undo.aicut_off") : Loc.T("layers.undo.aicut_on")); L.AiCut = !L.AiCut; Changed(); Toast(L.AiCut ? Loc.T("layers.aicut_on_toast") : Loc.T("layers.undo.aicut_off")); });
        m.Items.Add(new Separator());
        AddUndoMenuItems(m, false);
        OpenMenu(m);
    }

    /// Volume of video layers (heard immediately in preview)
    void SetLayerVolume(List<OverlayLayer> vids, double v)
    {
        vids = vids.Where(x => x.Kind == LayerKind.Video).ToList();
        if (v <= 0.001) { SetLayersMute(vids, true); return; }
        v = Math.Clamp(v, 0, FFPlayer.MaxVolume);
        if (vids.Count == 0 || vids.All(x => !x.Mute && Math.Abs(x.Volume - v) < 1e-6)) return;
        PushUndo(Loc.F("layers.volume_set", v * 100));
        foreach (var x in vids) { x.Volume = v; x.Mute = false; }   // HasAudio is the file's actual audio stream, not changed here (tracks-20)
        LayerAudioChanged(vids);
        Toast(Loc.F("layers.volume_set", v * 100));
    }

    /// Mute / unmute video layers (IP4: Mute field; the volume level is kept and returns on unmute). Single undo step.
    void SetLayersMute(List<OverlayLayer> vids, bool on)
    {
        vids = vids.Where(x => x.Kind == LayerKind.Video && _layers.Contains(x)).ToList();
        if (vids.Count == 0 || vids.All(x => x.Mute == on)) return;
        PushUndo(vids.Count == 1 ? (on ? Loc.T("layers.undo.muted") : Loc.T("layers.undo.unmuted")) : (on ? Loc.F("layers.undo.muted_many", vids.Count) : Loc.F("layers.undo.unmuted_many", vids.Count)));
        foreach (var x in vids) { x.Mute = on; if (!on && x.Volume <= 0.001) x.Volume = 1; }
        LayerAudioChanged(vids);
        Toast(on ? Loc.T("layers.muted_toast") : Loc.T("layers.undo.unmuted"));
    }

    /// Layer audio changed: players (live), speaker on the bar, open Audio tab
    void LayerAudioChanged(List<OverlayLayer> vids)
    {
        ApplyLayerGains();
        RefreshLayerBars();
        if (_selLayer != null && vids.Contains(_selLayer)) UpdateLayerAudioValues(_selLayer);
        UpdateInspHeader();
    }
}
