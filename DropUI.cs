using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace VideoEditor;

/// IP6 — drag and drop from the library and from File Explorer (like CapCut).
/// A single drop plan (PlanTimelineDrop) both draws the ghost while dragging and is applied on drop: what is shown = the result.
///   main track (V1)          → the video is inserted (at the nearest part boundary; splits if mid-clip), the rest shifts
///   occupied layer track     → layer on that track at that moment (first free track above on overlap)
///   topmost empty track      → new track
///   between V2 and V1 (thin) → new track V2 (tracks above move up by one)
///   music row / audio        → music starts at that moment
///   transition tile          → nearest clip boundary; effect tile → whole video
/// Dropping on the preview: layer at the playhead, at the drop point.
/// Point-based methods separate from mouse events: DropMediaOnTimeline, DropMediaOnPreview, DragOverTimeline, PreviewDragOverAt, AutoScrollStep.
public partial class MainWindow
{
    enum DropTo { None, Main, Lane, NewTop, NewBelow, Music, Trans, Effect, Open, Subs }

    /// What is being dragged: files (library tile or File Explorer), text / title / drawing tile, transition or effect tile
    sealed class DropPayload
    {
        public string[] Files = Array.Empty<string>();
        public string LibKey, TransKey, FxKey;
        /// Cutline's own tile (not from File Explorer)
        public bool Internal;
        public bool IsFiles => Files.Length > 0;
    }

    /// Drop plan: where, when, how long (the ghost and the apply step use the same plan)
    sealed class DropPlan
    {
        public DropTo To;
        /// Layer track (Lane / NewTop); NewBelow: 0
        public int Lane = -1;
        /// Output seconds: start and total length of the ghost
        public double O, Len;
        /// Main: insertion point (source seconds)
        public double T;
        /// Trans: clip boundary (clip index ≥ 1)
        public int Boundary = -1;
        public string Label, Why;
        public Color Color;
    }

    DropPayload _dragPayload;
    ModifierKeys _dragMods;
    int _tlDragStamp;
    /// Tests: keep the auto-scroll / drop-check timer from running (no real mouse)
    bool _dropTest;
    readonly DispatcherTimer _dragTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    readonly Dictionary<string, MediaInfo> _dropInfo = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _dropProbing = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string[]> _dropExpand = new(StringComparer.OrdinalIgnoreCase);
    Canvas _prevDropCanvas;
    Rectangle _prevGhost;
    Border _prevGhostLbl;
    TextBlock _prevGhostTxt;
    readonly Dictionary<string, Size> _prevGhostSizes = new();

    /// During a drag the window gets no mouse events: the mouse is asked directly (p: TL coordinates)
#if MAC
    static bool MouseButtonDown() => MacNative.MouseDown;
    bool DragMouse(out Point p) { p = DragDrop.GetPosition(TL); return true; }
#else
    [StructLayout(LayoutKind.Sequential)] struct POINT32 { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT32 p);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    static bool MouseButtonDown() => (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
    bool DragMouse(out Point p)
    {
        p = default;
        if (!GetCursorPos(out var cp)) return false;
        try { p = TL.PointFromScreen(new Point(cp.X, cp.Y)); return true; } catch { return false; }
    }
#endif

    /// Drag threshold for tiles (pixels): a shaky click must not count as a drag
    static double DragThreshold => Math.Max(8, SystemParameters.MinimumHorizontalDragDistance * 2);

    Color AccentColor => (TryFindResource("Accent") as SolidColorBrush)?.Color ?? Color.FromRgb(0x7B, 0x6C, 0xFF);
    Color MusicColor => (TryFindResource("Music") as SolidColorBrush)?.Color ?? Color.FromRgb(0x3D, 0xDC, 0x97);

    // ================================================================ setup
    void InitDrop()
    {
        // timeline: TL and the empty scroll area below it form a single drop target
        TLVScroll.AllowDrop = true;
        TLVScroll.Background = Brushes.Transparent;
        TLVScroll.DragOver += (o, e) =>
        {
            var plan = DragOverTimeline(PayloadOf(e.Data), e.GetPosition(TL), ModsOf(e));
            e.Effects = plan.To == DropTo.None ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        };
        // DragLeave also fires when moving between inner elements: clear only if no DragOver follows right away (no flicker)
        TLVScroll.DragLeave += (o, e) => { int st = _tlDragStamp; Dispatcher.BeginInvoke(() => { if (st == _tlDragStamp) ClearTimelineDrop(); }, DispatcherPriority.Input); };
        TLVScroll.Drop += (o, e) =>
        {
            e.Handled = true;
            var pl = PayloadOf(e.Data);
            var p = e.GetPosition(TL);
            var m = ModsOf(e);
            _ = DropOnTimeline(pl, p, m);
        };
        _dragTimer.Tick += (s, e) => DragTimerTick();
        // keep the overlay (playhead line, snap, ghost) exactly on top of TL: with a fixed height shorter than the scroll area TL was
        // centered while the overlay started at the top (ghost and playhead were drawn offset)
        TLO.VerticalAlignment = TL.VerticalAlignment;
        TLO.SetBinding(HeightProperty, new System.Windows.Data.Binding(nameof(Height)) { Source = TL });
        // the mouse wheel in the empty area below the timeline behaves like the timeline's (transparent background so the area is a drop target)
        TLVScroll.PreviewMouseWheel += (o, e) =>
        {
            var p = e.GetPosition(TL);
            if (p.Y <= TL.ActualHeight || TL.Duration <= 0) return;
            TL.Wheel(p, e.Delta, Keyboard.Modifiers);
            e.Handled = true;
        };

        // preview: ghost of the drop location (in canvas coordinates)
        _prevDropCanvas = new Canvas { IsHitTestVisible = false };
        _prevGhost = new Rectangle { StrokeThickness = 3, StrokeDashArray = new DoubleCollection { 3, 2 }, RadiusX = 8, RadiusY = 8, Visibility = Visibility.Collapsed };
        _prevGhostTxt = new TextBlock { Foreground = Brushes.White, FontWeight = FontWeights.SemiBold };
        _prevGhostLbl = new Border { Child = _prevGhostTxt, Visibility = Visibility.Collapsed };
        _prevDropCanvas.Children.Add(_prevGhost);
        _prevDropCanvas.Children.Add(_prevGhostLbl);
        OuterHost.Children.Add(_prevDropCanvas);
    }

    static ModifierKeys ModsOf(DragEventArgs e)
    {
        var m = ModifierKeys.None;
        if (e.KeyStates.HasFlag(DragDropKeyStates.AltKey)) m |= ModifierKeys.Alt;
        if (e.KeyStates.HasFlag(DragDropKeyStates.ControlKey)) m |= ModifierKeys.Control;
        if (e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey)) m |= ModifierKeys.Shift;
        return m;
    }

    /// Drag data: library tiles carry their own formats ("cutline-media" = array of file paths or a single path)
    static DropPayload PayloadOf(IDataObject d)
    {
        var p = new DropPayload();
        if (d == null) return p;
        try
        {
            if (d.GetDataPresent("cutline-new-layer")) { p.LibKey = d.GetData("cutline-new-layer") as string; p.Internal = true; return p; }
            if (d.GetDataPresent("cutline-trans")) { p.TransKey = d.GetData("cutline-trans") as string; p.Internal = true; return p; }
            if (d.GetDataPresent("cutline-fx")) { p.FxKey = d.GetData("cutline-fx") as string; p.Internal = true; return p; }
            if (d.GetDataPresent("cutline-media"))
            {
                var v = d.GetData("cutline-media");
                p.Files = v as string[] ?? (v is string s ? new[] { s } : Array.Empty<string>());
                p.Internal = true;
                return p;
            }
            if (d.GetDataPresent(DataFormats.FileDrop) && d.GetData(DataFormats.FileDrop) is string[] f) p.Files = f.Where(x => !string.IsNullOrEmpty(x)).ToArray();
        }
        catch { }
        return p;
    }

    static bool IsProjectFile(string f) => AppPaths.IsProject(f);

    /// Expands folders into the media files inside (subfolders included, at most 300 files); cached for the duration of the drag
    IEnumerable<string> ExpandFolders(IEnumerable<string> files)
    {
        foreach (var f in files)
        {
            if (!Directory.Exists(f)) { yield return f; continue; }
            if (!_dropExpand.TryGetValue(f, out var inner))
            {
                try { inner = Directory.EnumerateFiles(f, "*", SearchOption.AllDirectories).Where(x => KindOf(x) != null || SubIO.IsSub(x)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Take(300).ToArray(); }
                catch { inner = Array.Empty<string>(); }
                _dropExpand[f] = inner;
            }
            foreach (var x in inner) yield return x;
        }
    }

    // ================================================================ file duration (ghost length)
    /// File duration (s): if not in the library or cache it is probed in the background (4 s assumed; the ghost updates when it arrives)
    double DropDur(string f)
    {
        var k = KindOf(f);
        if (k == "image") return 4;
        var it = _media.FirstOrDefault(m => m.Path.Equals(f, StringComparison.OrdinalIgnoreCase));
        if (it != null && it.Dur > 0) return it.Dur;
        if (_dropInfo.TryGetValue(f, out var mi) && mi.Duration > 0) return mi.Duration;
        if (_vinfo.TryGetValue(f, out var vi) && vi.Duration > 0) return vi.Duration;
        if (File.Exists(f) && _dropProbing.Add(f)) _ = ProbeForDrop(f);
        return 4;
    }

    async Task ProbeForDrop(string f)
    {
        try { _dropInfo[f] = await FF.Probe(f); } catch { }
        if (_dragPayload != null && _dragPayload.Files.Contains(f, StringComparer.OrdinalIgnoreCase)) RefreshDragGhost();
    }

    void RefreshDragGhost()
    {
        if (_dragPayload == null || _dropTest) return;
        if (!DragMouse(out var p)) return;
        try { ShowTimelineGhost(PlanTimelineDrop(_dragPayload, p, _dragMods), p); } catch { }
    }

    // ================================================================ timeline: plan
    /// Output second of position x (past the end of the video too; below 0 is 0)
    double DropOut(double x) => Math.Max(0, TL.OutputView ? TL.TV(x) : TL.TOut(x));

    double GhostX(double o) => TL.XOut(o);

    /// Plan for the dragged item (p: TL coordinates). Used by the ghost while dragging and by the apply step on drop.
    DropPlan PlanTimelineDrop(DropPayload pl, Point p, ModifierKeys mods)
    {
        var plan = new DropPlan { Color = AccentColor };
        DropPlan No(string why) { plan.To = DropTo.None; plan.Why = why; return plan; }
        if (DialogOverlay.Visibility == Visibility.Visible || ExportOverlay.Visibility == Visibility.Visible) return No(Loc.T("drop.close_dialog"));

        // transition: nearest clip boundary
        if (pl.TransKey != null)
        {
            if (!_loaded) return No(Loc.T("media.need_video"));
            var (ci, _) = NearestBoundary(Math.Clamp(TL.T(p.X), 0, Math.Max(0, Dur)));
            if (ci < 1) return No(Loc.T("lib.trans_need_two"));
            plan.To = DropTo.Trans; plan.Boundary = ci;
            plan.Label = Loc.F("lib.trans_set_between", VideoEditor.Transitions.Get(pl.TransKey).Name, ci, ci + 1);
            return plan;
        }
        // effect: whole video (no per-part effects)
        if (pl.FxKey != null)
        {
            if (!_loaded) return No(Loc.T("media.need_video"));
            plan.To = DropTo.Effect; plan.O = 0; plan.Len = OutTotal;
            plan.Label = Loc.F("drop.fx_whole", Effects.Name(pl.FxKey));
            return plan;
        }

        var files = pl.IsFiles ? ExpandFolders(pl.Files).ToList() : new List<string>();
        var vids = files.Where(f => KindOf(f) == "video").ToList();
        var imgs = files.Where(f => KindOf(f) == "image").ToList();
        var auds = files.Where(f => KindOf(f) == "audio").ToList();
        if (pl.LibKey == null && vids.Count + imgs.Count + auds.Count == 0)
        {
            var proj = files.FirstOrDefault(IsProjectFile);
            if (proj != null) { plan.To = DropTo.Open; plan.Label = Loc.F("drop.open_project_file", Path.GetFileName(proj)); return plan; }
            var sub = files.FirstOrDefault(SubIO.IsSub);
            if (sub != null && _loaded) { plan.To = DropTo.Subs; plan.Label = Loc.F("drop.subs_file_named", Path.GetFileName(sub)); return plan; }
            if (sub != null) return No(Loc.T("media.need_video_for_subs"));
            return No(files.Count == 0 ? Loc.T("drop.cant_drop_type") : Loc.F("drop.unsupported_one", Path.GetFileName(files[0])));
        }
        if (!_loaded)
        {
            if (vids.Count == 0) return No(Loc.T("drop.need_video_here"));
            plan.To = DropTo.Open; plan.Label = Loc.F("drop.new_project", vids.Count == 1 ? Path.GetFileName(vids[0]) : Loc.F("drop.n_videos", vids.Count));
            return plan;
        }

        double tot = OutTotal, o = DropOut(p.X);
        bool visual = pl.LibKey != null || vids.Count + imgs.Count > 0;
        if (!visual) return PlanMusic(plan, auds, o, mods);

        // zone
        int lanes = TL.LaneCount, lane = TL.LaneAt(p.Y);
        bool lane0Used = TL.LayerBars.Any(b => b.Lane == 0);
        bool belowBand = lane0Used && p.Y >= TL.VidY - 16 && p.Y < TL.VidY + 3;
        if (belowBand) plan.To = DropTo.NewBelow;
        else if (lane >= 0) plan.To = TL.LayerBars.Any(b => b.Lane == lane) ? DropTo.Lane : DropTo.NewTop;
        else if (p.Y < Timeline.LayTop - 2) { plan.To = DropTo.NewTop; lane = Math.Max(0, lanes - 1); }
        else plan.To = pl.LibKey == null && vids.Count > 0 ? DropTo.Main : DropTo.Lane;   // main track and below: video is inserted, image / text goes to the first free track
        plan.Lane = plan.To == DropTo.NewBelow ? 0 : plan.To == DropTo.Main ? -1 : lane;

        if (plan.To == DropTo.Main) return PlanMain(plan, vids, imgs, auds, o);

        // layer: lengths (in sequence), snapping, shifts back if near the end
        var lens = new List<double>();
        string what;
        if (pl.LibKey != null) { lens.Add(4); what = LibKeyName(pl.LibKey); }   // UX round 2: the ghost always uses the accent color (no per-kind colors)
        else
        {
            foreach (var f in files.Where(f => KindOf(f) is "video" or "image")) lens.Add(KindOf(f) == "image" ? 4 : DropDur(f));
            var first = files.First(f => KindOf(f) is "video" or "image");
            what = vids.Count + imgs.Count == 1 ? Path.GetFileName(first) : Loc.F("drop.n_files_seq", vids.Count + imgs.Count);
            // UX round 2: ghost in the accent color (DropPlan default)
        }
        double len0 = Math.Min(lens[0], tot), total = lens.Sum();
        double s = TL.SnapDrop(Math.Min(o, tot), Math.Min(total, tot), mods);
        s = PlaceStart(s, len0, tot);
        plan.O = s; plan.Len = Math.Max(0.05, Math.Min(total, tot - s));
        if (plan.To is DropTo.Lane or DropTo.NewTop)
        {
            if (plan.Lane >= 0 && Tracks.IsLocked(_tracks, plan.Lane)) return No(Loc.F("drop.track_locked", Tracks.Name(plan.Lane)));
            int want = Math.Max(0, plan.Lane);
            int got = FreeTrackFor(new OverlayLayer { Start = s, End = s + Math.Min(len0, tot - s) }, want);
            string head = plan.To == DropTo.NewTop ? Loc.F("drop.new_track", Tracks.Name(got)) : Tracks.Name(got);
            if (plan.Lane >= 0 && got != want) head = Loc.F("drop.track_full", Tracks.Name(want), Tracks.Name(got));
            if (plan.Lane < 0) head = Tracks.Name(got) + (pl.LibKey == null && vids.Count == 0 ? " " + Loc.T("drop.image_not_main") : "");
            plan.Lane = got;
            plan.Label = $"{head} · {TimeFmt.Fmt(s)} – {TimeFmt.Fmt(s + plan.Len)} · {what}";
        }
        else plan.Label = Loc.F("drop.new_v2_label", TimeFmt.Fmt(s), what);
        if (o > tot + 0.05 || s < Math.Min(o, tot) - 0.05) plan.Label += " · " + Loc.T("drop.fit_end");
        if (auds.Count > 0) plan.Label += " · " + Loc.T("drop.audio_becomes_music");
        return plan;
    }

    /// Main track: insert at the nearest part boundary (past the end of the video = at the end)
    DropPlan PlanMain(DropPlan plan, List<string> vids, List<string> imgs, List<string> auds, double o)
    {
        if (MainLocked) { plan.To = DropTo.None; plan.Why = Loc.T("drop.main_locked"); return plan; }
        // candidate insertion points (output s → source s): part boundaries and clip boundaries (a part may span several clips)
        int n = _segs.Count;
        var cand = new List<(double o, double t)>();
        double acc = 0;
        for (int i = 0; i < n; i++) { cand.Add((acc, _segs[i].Start)); acc += _segs[i].Len / SegOps.SpeedOf(_segs[i], _g); }
        double end = acc;
        foreach (var c0 in _clips.Skip(1))
            if (_segs.Any(sg => sg.Start < c0.Off - 1e-6 && sg.End > c0.Off + 1e-6)) cand.Add((SrcToOut(c0.Off), c0.Off));
        cand.Add((end, n == 0 ? 0 : _segs[^1].End));
        (double o, double t) best = cand[^1];
        if (o < end)
        {
            double bx = double.MaxValue, px = TL.XOut(o);
            foreach (var cd in cand) { double d = Math.Abs(TL.XOut(cd.o) - px); if (d < bx) { bx = d; best = cd; } }
        }
        plan.O = best.o;
        plan.T = best.t;
        double sp = Math.Max(0.1, _g.Speed);
        plan.Len = Math.Max(0.1, vids.Sum(DropDur) / sp);
        string where;
        if (plan.O >= end - 1e-6) where = Loc.T("media.menu.add_end");
        else if (plan.O <= 1e-6) where = Loc.T("drop.add_start");
        else
        {
            int ci = ClipAt(Math.Clamp(plan.T, 0, Math.Max(0, Dur - 1e-3)));
            var c = _clips[ci];
            double t = plan.T, eps = Math.Max(FrameT * 0.5, 1e-3);
            bool before = _segs.Any(s => s.End > c.Off + 1e-6 && s.Start < c.End - 1e-6 && Math.Max(s.Start, c.Off) < t - eps);
            bool after = _segs.Any(s => s.End > c.Off + 1e-6 && s.Start < c.End - 1e-6 && Math.Min(s.End, c.End) > t + eps);
            string prev = Path.GetFileName(_clips[ClipAt(OutToSrc(Math.Max(0, plan.O - 0.02)))].Path), next = Path.GetFileName(c.Path);
            where = before && after ? Loc.F("drop.into_clip", next) : Loc.F("drop.between", prev, next);
        }
        plan.Label = Loc.F("drop.main_label", where, vids.Count == 1 ? Path.GetFileName(vids[0]) : Loc.F("drop.n_videos", vids.Count), plan.Len);
        if (imgs.Count > 0) plan.Label += " · " + Loc.T("drop.images_become_layers");
        if (auds.Count > 0) plan.Label += " · " + Loc.T("drop.audio_becomes_music");
        return plan;
    }

    /// Audio only: onto the music row, starting at the drop moment (Cutline has a single music track)
    DropPlan PlanMusic(DropPlan plan, List<string> auds, double o, ModifierKeys mods)
    {
        if (Tracks.IsLocked(_tracks, Tracks.Music)) { plan.To = DropTo.None; plan.Why = Loc.T("drop.music_locked"); return plan; }
        double tot = OutTotal, len = DropDur(auds[0]);
        double s = TL.SnapDrop(Math.Min(o, tot), Math.Min(len, tot), mods);
        s = Math.Clamp(s, 0, Math.Max(0, tot - 0.5));
        plan.To = DropTo.Music; plan.O = s; plan.Len = Math.Max(0.1, Math.Min(len, tot - s)); plan.Color = MusicColor;
        bool same = string.Equals(_mp3Path, auds[0], StringComparison.OrdinalIgnoreCase);
        plan.Label = Loc.F(_mp3Path == null ? "drop.music_new" : same ? "drop.music_move" : "drop.music_replace", Path.GetFileName(auds[0]), TimeFmt.Fmt(s))
                     + (auds.Count > 1 ? " · " + Loc.T("drop.first_only") : "");
        return plan;
    }

    static string LibKeyName(string key) => key.StartsWith("tpl_") ? Loc.T("drop.kind.title") : key.StartsWith("shape_") ? Loc.T("drop.kind.shape") : Loc.T("lib.layer_text");

    static Color LibKeyColor(string key) => BarColor(new OverlayLayer { Kind = key.StartsWith("tpl_") ? LayerKind.Template : key.StartsWith("shape_") ? LayerKind.Shape : LayerKind.Text });

    // ================================================================ timeline: feedback
    /// Dragging over the timeline (p: TL coordinates): computes the plan, draws the ghost, starts edge scrolling
    DropPlan DragOverTimeline(DropPayload pl, Point p, ModifierKeys mods)
    {
        _tlDragStamp++;
        _dragPayload = pl; _dragMods = mods;
        if (TL.EndRoom <= 0 && _loaded) TL.EndRoom = Math.Max(2, TL.ViewSec * 0.3);   // allow dropping past the end
        if (!_dropTest && !_dragTimer.IsEnabled) _dragTimer.Start();
        var plan = PlanTimelineDrop(pl, p, mods);
        ShowTimelineGhost(plan, p);
        return plan;
    }

    void ShowTimelineGhost(DropPlan plan, Point p)
    {
        var g = new Timeline.DropGhostInfo { C = plan.Color, Bad = plan.To == DropTo.None, Label = plan.To == DropTo.None ? plan.Why : plan.Label };
        TL.DropLane = -1; TL.DropX = -1;
        double W(double a, double len) => Math.Max(6, GhostX(a + len) - GhostX(a));
        switch (plan.To)
        {
            case DropTo.Main:
                g.R = new Rect(GhostX(plan.O), TL.VidY + 3, Math.Max(6, plan.Len * TL.Pps), Timeline.VidH - 6);
                g.LineX = GhostX(plan.O);
                break;
            case DropTo.Lane:
            case DropTo.NewTop:
                {
                    // if the new track is scrolled out of view above, bring it into view (UX round 1); the ghost stays below the ruler
                    if (plan.To == DropTo.NewTop && TLVScroll.VerticalOffset > 0.5)
                    {
                        double want = plan.Lane < TL.LaneCount ? Math.Max(0, TL.LaneTop(plan.Lane) - Timeline.LayTop) : 0;
                        if (want < TLVScroll.VerticalOffset - 0.5) { TLVScroll.ScrollToVerticalOffset(want); TLVScroll.UpdateLayout(); TL.ViewTop = TLVScroll.VerticalOffset; }
                    }
                    double lt = Math.Max(TL.LaneTop(plan.Lane), TL.ViewTop + Timeline.RulerH + 2);
                    double lh = plan.Lane < TL.LaneCount ? TL.LaneHeight(plan.Lane) : Timeline.LaneH;
                    g.R = new Rect(GhostX(plan.O), lt + 3, W(plan.O, plan.Len), Math.Max(10, lh - 6));
                }
                TL.DropLane = plan.Lane;
                break;
            case DropTo.NewBelow:
                g.LineY = TL.VidY - 3;
                g.R = new Rect(GhostX(plan.O), TL.VidY - 16, W(plan.O, plan.Len), 11);
                break;
            case DropTo.Music:
                g.R = new Rect(GhostX(plan.O), TL.MusY, W(plan.O, plan.Len), Timeline.MusH);
                break;
            case DropTo.Trans:
                double bx = TL.X(_clips[plan.Boundary].Off);
                g.LineX = bx;
                g.R = new Rect(bx - 14, TL.VidY + 3, 28, Timeline.VidH - 6);
                break;
            case DropTo.Effect:
                g.R = new Rect(GhostX(0), TL.VidY + 3, W(0, Math.Max(0.1, plan.Len)), Timeline.VidH - 6);
                break;
            default:
                g.LabelAt = p;
                break;
        }
        if (plan.To is not (DropTo.Lane or DropTo.NewTop or DropTo.Music or DropTo.NewBelow)) TL.SnapX = -1;
        TL.DropGhost = g;
        TL.Refresh();
    }

    /// Clears the drop indicators on the timeline (ghost, track highlight, line, snap, scrolling)
    void ClearTimelineDrop()
    {
        _dragTimer.Stop();
        _dragPayload = null;
        bool any = TL.DropGhost != null || TL.DropX >= 0 || TL.DropLane >= 0 || TL.EndRoom > 0;
        TL.DropGhost = null; TL.DropX = -1; TL.DropLane = -1; TL.SnapX = -1;
        if (TL.EndRoom > 0) { TL.EndRoom = 0; TL.HWheel(0); }   // if scrolled past the end, scroll back (the scrollbar too)
        if (any) TL.Refresh();
    }

    /// All drop indicators (timeline, preview, library border)
    void ClearDropFeedback()
    {
        ClearTimelineDrop();
        ClearPreviewGhost();
        MediaPanel.BorderThickness = new Thickness(0);
        _dropExpand.Clear();
    }

    /// While dragging: auto-scroll at the edges (even if the mouse is still), clean up if the button was released
    void DragTimerTick()
    {
        if (_dragPayload == null) { _dragTimer.Stop(); return; }
        if (!MouseButtonDown()) { ClearTimelineDrop(); return; }
        if (!DragMouse(out var p)) return;
        var ps = TL.TranslatePoint(p, TLVScroll);
        if (ps.X < 0 || ps.Y < 0 || ps.X > TLVScroll.ActualWidth || ps.Y > TLVScroll.ActualHeight) return;   // outside: DragLeave cleans up
        if (AutoScrollStep(p)) ShowTimelineGhost(PlanTimelineDrop(_dragPayload, p, _dragMods), p);
    }

    /// Scrolls the timeline when near an edge (p: TL coordinates). Vertical: tracks (TLVScroll), horizontal: time. true: it scrolled.
    bool AutoScrollStep(Point p)
    {
        bool moved = false;
        var ps = TL.TranslatePoint(p, TLVScroll);
        const double edge = 28;
        double vh = TLVScroll.ViewportHeight > 0 ? TLVScroll.ViewportHeight : TLVScroll.ActualHeight;
        double off0 = TLVScroll.VerticalOffset;
        if (ps.Y < edge && off0 > 0) TLVScroll.ScrollToVerticalOffset(Math.Max(0, off0 - (4 + (edge - Math.Max(0, ps.Y)) * 0.6)));
        else if (ps.Y > vh - edge && off0 < TLVScroll.ScrollableHeight) TLVScroll.ScrollToVerticalOffset(Math.Min(TLVScroll.ScrollableHeight, off0 + 4 + (ps.Y - (vh - edge)) * 0.6));
        if (Math.Abs(TLVScroll.VerticalOffset - off0) > 0.01) { TLVScroll.UpdateLayout(); TL.ViewTop = TLVScroll.VerticalOffset; moved = true; }
        double left = Timeline.Left, right = TL.ActualWidth - Timeline.Pad;
        double sc0 = TL.Scroll;
        if (p.X >= 0 && p.X < left + edge && TL.Scroll > 0) TL.HWheel(-(int)Math.Round(10 + 30 * Math.Min(1, (left + edge - p.X) / (left + edge))));
        else if (p.X > right - edge && right > left) TL.HWheel((int)Math.Round(10 + 30 * Math.Min(1, (p.X - (right - edge)) / edge)));
        if (Math.Abs(TL.Scroll - sc0) > 1e-9) moved = true;
        return moved;
    }

    // ================================================================ timeline: drop
    /// Files dropped on the timeline (p: TL coordinates). Separate from the mouse event: tests can call it too.
    Task DropMediaOnTimeline(string[] files, Point p) => DropOnTimeline(new DropPayload { Files = files ?? Array.Empty<string>(), Internal = true }, p, ModifierKeys.None);

    async Task DropOnTimeline(DropPayload pl, Point p, ModifierKeys mods)
    {
        var plan = PlanTimelineDrop(pl, p, mods);
        ClearDropFeedback();
        if (pl.TransKey != null) { if (plan.To == DropTo.Trans) ApplyTransition(plan.Boundary, pl.TransKey); else Toast(plan.Why); return; }
        if (pl.FxKey != null) { if (plan.To == DropTo.Effect) ApplyFxDrop(pl.FxKey); else Toast(plan.Why); return; }
        if (pl.LibKey != null) { DropLibLayerPlan(pl.LibKey, plan); return; }
        if (pl.IsFiles) await DropFilesPlan(pl.Files, plan, null);
    }

    void ApplyFxDrop(string key)
    {
        SelectEffect(key);
        if (key != "none") Toast(Loc.F("drop.fx_applied", Effects.Name(key)));
    }

    /// A library text / title / drawing was dropped on the timeline (p: TL coordinates): on that track at that moment; between tracks = new track
    OverlayLayer DropLibLayer(string key, Point p)
    {
        var plan = PlanTimelineDrop(new DropPayload { LibKey = key, Internal = true }, p, ModifierKeys.None);
        ClearDropFeedback();
        return DropLibLayerPlan(key, plan);
    }

    OverlayLayer DropLibLayerPlan(string key, DropPlan plan)
    {
        if (!_loaded) { Toast(Loc.T("lib.need_video_media")); return null; }
        if (plan.To == DropTo.None) { Toast(plan.Why); return null; }
        if (plan.To == DropTo.NewBelow)
        {
            using (UndoStep(Loc.T("drop.undo.layer_new_v2")))
            {
                var L = AddLibLayer(key, plan.O, Math.Max(0, TL.LaneCount - 1), 4);
                if (L != null) MoveToNewBottomTrack(new List<OverlayLayer> { L });
                return L;
            }
        }
        return AddLibLayer(key, plan.O, plan.To is DropTo.Lane or DropTo.NewTop ? plan.Lane : -1);
    }

    /// A transition tile was dropped on the timeline: applied to the nearest clip boundary
    void DropLibTrans(string key, Point p) => _ = DropOnTimeline(new DropPayload { TransKey = key, Internal = true }, p, ModifierKeys.None);

    /// Applies the planned file drop: single undo step
    async Task DropFilesPlan(string[] files0, DropPlan plan, Point? unused)
    {
        var files = ExpandFolders(files0).ToList();
        _dropExpand.Clear();
        var proj = files.FirstOrDefault(IsProjectFile);
        if (proj != null) { _ = OpenProject(proj); return; }   // OpenProject asks about unsaved changes
        var subsF = files.Where(SubIO.IsSub).ToList();
        if (files.Any(NeedsProbe)) await ResolveKinds(files);
        var vids = files.Where(f => KindOf(f) == "video").ToList();
        var imgs = files.Where(f => KindOf(f) == "image").ToList();
        var auds = files.Where(f => KindOf(f) == "audio").ToList();
        var bad = files.Where(f => KindOf(f) == null && !SubIO.IsSub(f)).ToList();
        if (vids.Count + imgs.Count + auds.Count > 0) await ImportMedia(vids.Concat(imgs).Concat(auds), false);
        if (!_loaded)
        {
            if (vids.Count > 0)
            {
                if (vids.Count > 1) _pendingAppend = vids.Skip(1).ToList();
                if (subsF.Count > 0) _pendingSub = subsF[0];
                OpenFile(vids[0], auds.FirstOrDefault());
            }
            else if (auds.Count + imgs.Count > 0) Toast(Loc.T("drop.need_video_drag"));
            else if (subsF.Count > 0) Toast(Loc.T("media.need_video_for_subs"));
            else if (bad.Count > 0) Toast(UnsupportedText(bad));
            return;
        }
        if (plan.To == DropTo.None)
        {
            Toast(plan.Why ?? (bad.Count > 0 ? UnsupportedText(bad) : Loc.T("drop.cant_drop_here")));
            return;
        }
        var notes = new List<string>();
        string label = vids.Count + imgs.Count == 0 && auds.Count > 0 ? (_mp3Path == null ? Loc.T("media.undo.music_added") : Loc.T("media.undo.music_changed"))
            : plan.To == DropTo.Main && imgs.Count + auds.Count == 0 ? (vids.Count == 1 ? Loc.T("media.undo.video_added") : Loc.F("media.undo.videos_added", vids.Count))
            : plan.To is DropTo.Lane or DropTo.NewTop ? Loc.F("media.undo.layer_added_on", Tracks.Name(plan.Lane))
            : plan.To == DropTo.NewBelow ? Loc.T("drop.undo.layer_new_v2") : Loc.T("media.undo.media_added");
        string done = null;
        using (var step = UndoStep(label))
        {
            switch (plan.To)
            {
                case DropTo.Main:
                    if (vids.Count > 0) await InsertClipsAt(vids, plan.T);
                    if (imgs.Count > 0) { var li = await AddFilesAsLayers(imgs, plan.O, -1); if (li.Count > 0) notes.Add(li.Count == 1 ? Loc.F("drop.image_on_track", Tracks.Name(li[0].Track)) : Loc.F("drop.images_on_tracks", li.Count)); }
                    break;
                case DropTo.Lane:
                case DropTo.NewTop:
                case DropTo.NewBelow:
                {
                    var vis = files.Where(f => KindOf(f) is "video" or "image").ToList();
                    int lane = plan.To == DropTo.NewBelow ? Math.Max(0, TL.LaneCount - 1) : plan.Lane;
                    var added = await AddFilesAsLayers(vis, plan.O, lane);
                    if (plan.To == DropTo.NewBelow && added.Count > 0) MoveToNewBottomTrack(added);
                    if (added.Count > 0)
                    {
                        if (step.Snap != null) step.Snap.Label = added.Count == 1 ? Loc.F("media.undo.layer_added_on", Tracks.Name(added[0].Track)) : Loc.F("media.undo.layers_added", added.Count);
                        var a0 = added[0];
                        done = added.Count == 1 ? $"{a0.Name} → {Tracks.Name(a0.Track)} · {TimeFmt.Fmt(a0.Start)} – {TimeFmt.Fmt(a0.End)}"
                            : Loc.F("drop.layers_seq_on", added.Count, string.Join(", ", added.Select(l => Tracks.Name(l.Track)).Distinct()));
                        if (plan.To == DropTo.NewBelow) done = Loc.F("drop.new_v2_prefix", done);
                    }
                    break;
                }
                case DropTo.Subs:
                    break;
            }
            if (auds.Count > 0)
            {
                double mo = plan.To == DropTo.Music ? plan.O : Math.Clamp(plan.O, 0, Math.Max(0, OutTotal - 0.5));
                SetMusicAt(auds[0], mo);
                if (auds.Count > 1) notes.Add(Loc.F("drop.one_music_track", Path.GetFileName(auds[0]), auds.Count - 1));
                if (vids.Count + imgs.Count == 0) done = null;   // SetMusicAt shows its own toast
            }
            foreach (var sf in subsF) ImportSubs(sf);
        }
        SyncMediaUsage();
        if (bad.Count > 0) notes.Add(UnsupportedText(bad));
        if (done != null || notes.Count > 0) Toast(string.Join(" · ", new[] { done }.Concat(notes).Where(x => !string.IsNullOrEmpty(x))));
    }

    static string UnsupportedText(List<string> bad) => bad.Count == 1 ? Loc.F("drop.unsupported_one", Path.GetFileName(bad[0])) : Loc.F("drop.unsupported_n", bad.Count, string.Join(", ", bad.Take(3).Select(Path.GetFileName)) + (bad.Count > 3 ? "…" : ""));

    /// Adds image / video files as consecutive layers on this track at this moment (output s); if the track is occupied, the first free track above
    async Task<List<OverlayLayer>> AddFilesAsLayers(IList<string> files, double o, int lane)
    {
        var added = new List<OverlayLayer>();
        int skipped = 0;
        foreach (var f in files)
        {
            if (KindOf(f) is not ("image" or "video")) continue;
            // second and later: exactly at the end of the previous one, on the same track (in sequence); skipped if there's no room left at the end of the video
            if (added.Count > 0 && o >= OutTotal - 0.1) { skipped++; continue; }
            _placeExact = added.Count > 0;
            try
            {
                if (KindOf(f) == "image")
                {
                    var L = AddImageLayer(f, o, lane);
                    if (L != null) { added.Add(L); o = L.End; lane = L.Track; }
                }
                else
                    foreach (var L in await AddVideoLayers(new[] { f }, "full", o, lane)) { added.Add(L); o = L.End; lane = L.Track; }
            }
            finally { _placeExact = false; }
        }
        if (skipped > 0) _linkNote = (_linkNote != null ? _linkNote + " · " : "") + Loc.F(skipped == 1 ? "drop.skipped_end.one" : "drop.skipped_end.many", skipped);
        return added;
    }

    /// Moves the added layers down to a new V2 track: all other layers (and track states) move up one track
    void MoveToNewBottomTrack(List<OverlayLayer> added)
    {
        var set = added.ToHashSet();
        int from = added.Min(l => l.Track), k = added.Max(l => l.Track) - from + 1;   // if the added layers span several tracks their relative order is kept
        if (_layers.Any(l => !set.Contains(l) && l.Track + k > Tracks.Max)) { Toast(Loc.T("drop.track_limit")); return; }
        foreach (var L in _layers) if (!set.Contains(L) && L.Track >= 0) L.Track += k;
        foreach (var s in _tracks) if (s != null && s.Track >= 0) s.Track += k;
        foreach (var L in added) L.Track -= from;
        AssignTracks();
        RebuildVisuals();
        RefreshLayerBars();
        RefreshLayerRows();
        UpdateOverlays();
    }

    // ================================================================ preview
    /// Dragging over the preview (p: OverlayCanvas coordinates): shows the drop location. false: can't drop.
    bool PreviewDragOverAt(DropPayload pl, Point p)
    {
        if (!_loaded) { ClearPreviewGhost(); return pl.IsFiles; }
        string label; Size sz = Size.Empty; Color c = AccentColor;
        double W = OW, H = OH;
        if (pl.TransKey != null)
        {
            if (!MultiClip) { ShowPreviewGhost(p, Size.Empty, Loc.T("lib.trans_need_two"), Color.FromRgb(0xFF, 0x55, 0x66)); return false; }
            int ci = TransTarget();
            label = Loc.F("lib.trans_set_between", VideoEditor.Transitions.Get(pl.TransKey).Name, ci, ci + 1);
        }
        else if (pl.FxKey != null) { label = Loc.F("drop.fx_whole_short", Effects.Name(pl.FxKey)); sz = new Size(W, H); p = new Point(W / 2, H / 2); }
        else if (pl.LibKey != null)
        {
            sz = GhostSizeOfLib(pl.LibKey);
            c = LibKeyColor(pl.LibKey);
            label = Loc.F("drop.lib_here", LibKeyName(pl.LibKey), TimeFmt.Fmt(OutNow));
        }
        else
        {
            var files = ExpandFolders(pl.Files).ToList();
            var vis = files.Where(f => KindOf(f) is "video" or "image").ToList();
            var aud = files.FirstOrDefault(f => KindOf(f) == "audio");
            if (vis.Count == 0)
            {
                if (aud != null) label = Loc.F("drop.music_at_playhead", Path.GetFileName(aud), TimeFmt.Fmt(OutNow));
                else if (files.Any(IsProjectFile)) label = Loc.T("drop.open_project");
                else if (files.Any(SubIO.IsSub)) label = Loc.T("drop.subs_file");
                else { ShowPreviewGhost(p, Size.Empty, Loc.T("drop.unsupported"), Color.FromRgb(0xFF, 0x55, 0x66)); return false; }
                c = aud != null ? MusicColor : c;
            }
            else if (!pl.Internal && vis.Any(f => KindOf(f) == "video"))
            {
                // video from File Explorer: asks add to edit / new project (for a layer, drag onto the timeline or from the library)
                label = Loc.T("drop.explorer_video");
            }
            else
            {
                sz = GhostSizeOfFile(vis[0]);
                c = BarColor(new OverlayLayer { Kind = KindOf(vis[0]) == "image" ? LayerKind.Image : LayerKind.Video });
                label = Loc.F("drop.layer_at_playhead", vis.Count == 1 ? Path.GetFileName(vis[0]) : Loc.F("drop.n_files", vis.Count), TimeFmt.Fmt(OutNow));
            }
        }
        ShowPreviewGhost(p, sz, label, c);
        return true;
    }

    /// Box of a library tile in the preview (design units → canvas)
    Size GhostSizeOfLib(string key)
    {
        if (_prevGhostSizes.TryGetValue("lib:" + key, out var s)) return s;
        s = new Size(OW * 0.4, OH * 0.12);
        try
        {
            if (_layerMakers.TryGetValue(key, out var mk))
            {
                var L = mk();
                var el = OverlayRenderer.Build(L);
                el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double k = OverlayRenderer.DesignK(OW, OH) * L.Scale;
                if (el.DesiredSize.Width > 0) s = new Size(el.DesiredSize.Width * k, el.DesiredSize.Height * k);
            }
        }
        catch { }
        return _prevGhostSizes["lib:" + key] = s;
    }

    /// Box of an image (default size) or video (picture-in-picture) layer in the preview
    Size GhostSizeOfFile(string f)
    {
        if (_prevGhostSizes.TryGetValue(f, out var s)) return s;
        s = new Size(OW * 0.3, OH * 0.3);
        try
        {
            OverlayLayer L;
            if (KindOf(f) == "image") L = new OverlayLayer { Kind = LayerKind.Image, ImagePath = f };
            else
            {
                var it = _media.FirstOrDefault(m => m.Path.Equals(f, StringComparison.OrdinalIgnoreCase));
                int vw = it?.W > 0 ? it.W : _dropInfo.TryGetValue(f, out var mi) ? mi.Width : 16, vh = it?.H > 0 ? it.H : _dropInfo.TryGetValue(f, out var mj) ? mj.Height : 9;
                L = new OverlayLayer { Kind = LayerKind.Video, VW0 = Math.Max(1, vw), VH0 = Math.Max(1, vh) };
                Layouts.Apply(L, "pip", OW, OH);
            }
            var (bw, bh) = OverlayRenderer.BoxSize(L);
            double k = OverlayRenderer.DesignK(OW, OH) * L.Scale;
            if (bw > 0 && bh > 0) s = new Size(bw * k, bh * k);
        }
        catch { }
        return _prevGhostSizes[f] = s;
    }

    void ShowPreviewGhost(Point p, Size sz, string label, Color c)
    {
        double W = OW, H = OH;
        // the canvas is scaled on screen (Viewbox): keep text and lines a constant on-screen size
        double z = Math.Max(0.05, (OuterHost.TransformToVisual(PreviewBorder) as Transform)?.Value.M11 ?? 1);
        var stroke = new SolidColorBrush(c); stroke.Freeze();
        if (sz.Width > 0 && sz.Height > 0)
        {
            _prevGhost.Width = sz.Width; _prevGhost.Height = sz.Height;
            _prevGhost.Stroke = stroke;
            _prevGhost.StrokeThickness = 2 / z;
            _prevGhost.StrokeDashArray = new DoubleCollection { 4, 3 };
            _prevGhost.RadiusX = _prevGhost.RadiusY = 6 / z;
            _prevGhost.Fill = new SolidColorBrush(Color.FromArgb(0x38, c.R, c.G, c.B));
            Canvas.SetLeft(_prevGhost, p.X - sz.Width / 2); Canvas.SetTop(_prevGhost, p.Y - sz.Height / 2);
            _prevGhost.Visibility = Visibility.Visible;
        }
        else _prevGhost.Visibility = Visibility.Collapsed;
        _prevGhostTxt.Text = label;
        _prevGhostTxt.FontSize = Fs(12.5) / z;
        _prevGhostLbl.Background = new SolidColorBrush(Color.FromArgb(0xE8, (byte)(c.R * 0.45), (byte)(c.G * 0.45), (byte)(c.B * 0.45)));
        _prevGhostLbl.BorderBrush = stroke; _prevGhostLbl.BorderThickness = new Thickness(1 / z);
        _prevGhostLbl.CornerRadius = new CornerRadius(_prevGhostTxt.FontSize * 0.45);
        _prevGhostLbl.Padding = new Thickness(_prevGhostTxt.FontSize * 0.6, _prevGhostTxt.FontSize * 0.3, _prevGhostTxt.FontSize * 0.6, _prevGhostTxt.FontSize * 0.35);
        _prevGhostLbl.MaxWidth = W * 0.9;
        _prevGhostTxt.TextWrapping = TextWrapping.Wrap;
        _prevGhostLbl.Visibility = Visibility.Visible;
        _prevGhostLbl.Measure(new Size(W * 0.9, double.PositiveInfinity));
        var ls = _prevGhostLbl.DesiredSize;
        double gap = 8 / z;
        double top = sz.Height > 0 ? p.Y - sz.Height / 2 - ls.Height - gap : p.Y - ls.Height - 2 * gap;
        if (top < 4) top = sz.Height > 0 ? Math.Min(H - ls.Height - 4, p.Y + sz.Height / 2 + gap) : p.Y + 2 * gap;
        Canvas.SetLeft(_prevGhostLbl, Math.Clamp(p.X - ls.Width / 2, 4, Math.Max(4, W - ls.Width - 4)));
        Canvas.SetTop(_prevGhostLbl, Math.Clamp(top, 4, Math.Max(4, H - ls.Height - 4)));
    }

    void ClearPreviewGhost()
    {
        if (_prevGhost == null) return;
        _prevGhost.Visibility = Visibility.Collapsed;
        _prevGhostLbl.Visibility = Visibility.Collapsed;
    }

    /// Files dropped on the preview (p: OverlayCanvas coordinates): layer at the playhead, at the drop point
    /// (video as picture-in-picture, image at its own size); audio becomes music. Separate from the mouse event: tests can call it too.
    Task DropMediaOnPreview(string[] files, Point p) => DropOnPreview(new DropPayload { Files = files ?? Array.Empty<string>(), Internal = true }, p);

    async Task DropOnPreview(DropPayload pl, Point p)
    {
        ClearDropFeedback();
        if (!_loaded) { if (pl.IsFiles) DropFilesOnWindow(pl.Files); return; }
        double o = OutNow, x = Math.Clamp(p.X / Math.Max(1, OW), 0.03, 0.97), y = Math.Clamp(p.Y / Math.Max(1, OH), 0.03, 0.97);
        if (_playing) Pause();
        if (pl.TransKey != null) { ApplyTransition(TransTarget(), pl.TransKey); return; }
        if (pl.FxKey != null) { ApplyFxDrop(pl.FxKey); return; }
        if (pl.LibKey != null)
        {
            using (UndoStep(Loc.F("media.undo.layer_added_on", LibKeyName(pl.LibKey))))
            {
                var L = AddLibLayer(pl.LibKey, o, -1);
                if (L != null) PlaceLayerAt(L, x, y);
            }
            return;
        }
        var files = ExpandFolders(pl.Files).ToList();
        _dropExpand.Clear();
        var proj = files.FirstOrDefault(IsProjectFile);
        if (proj != null) { _ = OpenProject(proj); return; }
        if (files.Any(NeedsProbe)) await ResolveKinds(files);
        var vis = files.Where(f => KindOf(f) is "video" or "image").ToList();
        var aud = files.FirstOrDefault(f => KindOf(f) == "audio");
        var bad = files.Where(f => KindOf(f) == null && !SubIO.IsSub(f)).ToList();
        if (vis.Count + (aud != null ? 1 : 0) > 0) await ImportMedia(vis.Append(aud).Where(f => f != null), false);
        var added = new List<OverlayLayer>();
        using (var step = UndoStep(vis.Count == 0 ? (_mp3Path == null ? Loc.T("media.undo.music_added") : Loc.T("media.undo.music_changed")) : vis.Count == 1 ? Loc.T("media.undo.layer_added") : Loc.F("media.undo.layers_added", vis.Count)))
        {
            int i = 0;
            foreach (var f in vis)
            {
                OverlayLayer L = KindOf(f) == "image" ? AddImageLayer(f, o, -1) : (await AddVideoLayers(new[] { f }, "pip", o, -1)).FirstOrDefault();
                if (L == null) continue;
                PlaceLayerAt(L, Math.Clamp(x + 0.04 * i, 0.03, 0.97), Math.Clamp(y + 0.04 * i, 0.03, 0.97));
                added.Add(L); i++;
            }
            if (aud != null) SetMusicAt(aud, o);
            foreach (var sf in files.Where(SubIO.IsSub)) ImportSubs(sf);
            if (step.Snap != null && added.Count > 0) step.Snap.Label = added.Count == 1 ? Loc.F("media.undo.layer_added_on", Tracks.Name(added[0].Track)) : Loc.F("media.undo.layers_added", added.Count);
        }
        SyncMediaUsage();
        if (added.Count > 0) SelectLayer(added[^1], false);
        var msg = new List<string>();
        if (added.Count > 0) msg.Add(added.Count == 1 ? Loc.F("drop.placed_here", added[0].Name, Tracks.Name(added[0].Track), TimeFmt.Fmt(added[0].Start)) : Loc.F("drop.layers_placed_here", added.Count));
        if (bad.Count > 0) msg.Add(UnsupportedText(bad));
        if (msg.Count > 0) Toast(string.Join(" · ", msg));
    }

    /// Places the layer at this point (0–1) in the preview
    void PlaceLayerAt(OverlayLayer L, double x, double y)
    {
        L.X = x; L.Y = y;
        RebuildVisual(L);
        if (_selLayer == L) BuildEditor();
        UpdateOverlays();
    }

    // ================================================================ window-level routing
    /// Where the dragged item is: "timeline" | "media" | "preview" | "other"
    string DropWhere(DragEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d != null)
        {
            if (d == TLVScroll || d == TL) return "timeline";
            if (d == MediaPanel) return "media";
            if (d == PreviewBorder) return "preview";
            d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return "other";
    }

    bool PreviewAcceptsDrop => _loaded && DropZone.Visibility != Visibility.Visible && !_cropEdit && DialogOverlay.Visibility != Visibility.Visible;

    /// The window's PreviewDragOver: the timeline and library handle themselves; the preview is handled here; elsewhere internal drags get the "not allowed" cursor
    void WindowDragOver(DragEventArgs e)
    {
        string where = DropWhere(e);
        if (where != "preview") ClearPreviewGhost();
        if (where == "timeline") return;   // TLVScroll.DragOver
        var pl = PayloadOf(e.Data);
        if (where == "media")
        {
            if (pl.Internal) { e.Effects = DragDropEffects.None; e.Handled = true; }   // the library's own tile: no dropping inside the panel
            return;   // from File Explorer: MediaPanel.DragOver
        }
        if (where == "preview" && PreviewAcceptsDrop)
        {
            bool ok = PreviewDragOverAt(pl, e.GetPosition(OverlayCanvas));
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true;
            return;
        }
        // elsewhere: internal drags can't be dropped ("not allowed" cursor); files from File Explorer can be dropped on the window (library tiles too when no project is open: opens it)
        e.Effects = pl.IsFiles && (!pl.Internal || !_loaded) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void WindowDrop(DragEventArgs e)
    {
        string where = DropWhere(e);
        if (where == "timeline") return;   // TLVScroll.Drop
        var pl = PayloadOf(e.Data);
        if (where == "media") { if (pl.Internal) { e.Handled = true; ClearDropFeedback(); } return; }
        e.Handled = true;
        if (where == "preview" && PreviewAcceptsDrop)
        {
            var p = e.GetPosition(OverlayCanvas);
            if (pl.Internal) _ = DropOnPreview(pl, p);
            else { ClearDropFeedback(); DropFilesOnWindow(pl.Files, p); }
            return;
        }
        ClearDropFeedback();
        if (pl.IsFiles && (!pl.Internal || !_loaded)) DropFilesOnWindow(pl.Files);
    }
}
