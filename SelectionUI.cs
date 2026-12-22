using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace VideoEditor;

/// Selection model, track headers, timeline menus and editing shortcuts (IP3).
///
/// Selection rules (nle-2, tracks-11, undo-2, nle-4, nle-13):
/// - Only one KIND is selected at a time: main-track parts (Seg), layers (Layer), a subtitle line (Sub) or music (Music).
///   Selecting one kind releases the others (SelectionBecame). The selection is highlighted on the timeline and in the lists.
/// - Multi-selection is within one kind: Ctrl+click adds/removes, Shift+click adds (a range for parts), dragging on empty space box-selects,
///   Ctrl+A selects all. Parts: _sel (primary) + _selSegs; layers: _selLayer (primary, editor) + _selLayers.
/// - Delete / Backspace / the toolbar's Delete remove only the visible selection (DeleteSelection); with no selection nothing is deleted.
/// - S / Ctrl+B: with layers selected splits the selected layers at the playhead, otherwise the main track (SplitSelection).
/// - On a locked track (lock in the track header) no moving, trimming, splitting or deleting.
public partial class MainWindow
{
    enum SelKind { None, Seg, Layer, Sub, Music }
    SelKind _selKind;
    /// Selected parts (same object as Timeline.SelSegs); _sel is primary
    readonly HashSet<int> _selSegs = new();
    /// Selected layers; _selLayer is primary (shown in the editor)
    readonly HashSet<OverlayLayer> _selLayers = new();
    bool _musicSel;

    /// Timeline clipboard: layers or a main-track part (with its source and settings)
    sealed class TlClipboard
    {
        public List<OverlayLayer> Layers;
        public string SegPath; public MediaInfo SegInfo; public double SegIn, SegLen; public Seg SegLook;
    }
    TlClipboard _clipboard;

    bool MainLocked => Tracks.IsLocked(_tracks, Tracks.Main);
    bool MusicMuted => Tracks.IsMuted(_tracks, Tracks.Music);
    static string LiftNote => Loc.T("sel.lift_note");

    bool _musicTrimmedNow;
    UndoSnap _musicSnap;   // undo record of a music strip drag (label becomes "Music trimmed" when trimmed from an edge)

    /// Trims the music from an edge (IP8, nle-21). left: visible start to nv (song content stays in place: start forward = starts later in the song),
    /// otherwise visible end to nv. The caller takes the record (first move of the drag on the timeline: "Music trimmed").
    void TrimMusicTo(bool left, double nv)
    {
        if (_mp3Path == null) return;
        double off = PMp3Off.Value, tot = OutTotal;
        bool loop = ChkMp3Loop.IsChecked == true;
        double end = MusicClip.End(off, _mp3In, _mp3Len, _mp3Dur, loop, tot);
        _musicTrimmedNow = true;
        if (_musicSnap != null) _musicSnap.Label = Loc.T("sel.undo.music_trimmed");
        if (left)
        {
            // the song second playing at nv must not change: Mp3Offset = nv (≥ 0), Mp3In = that second
            double song = MusicClip.SongAt(nv, off, _mp3In);
            nv = Math.Max(0, Math.Max(nv, off - _mp3In));
            song = MusicClip.SongAt(nv, off, _mp3In);
            PMp3Off.Value = Math.Round(nv, 3);
            _mp3In = Math.Max(0, Math.Round(song, 3));
            // the end stays in place (unlimited if untrimmed and the end is the end of the song / video)
            if (_mp3Len > 0) _mp3Len = Math.Max(0.1, end - PMp3Off.Value);
        }
        else
        {
            double max = loop || _mp3Dur <= 0 ? tot : off - _mp3In + _mp3Dur;
            // extended to the end of the song / video: the trim is removed (0 = to the end)
            _mp3Len = nv >= Math.Min(tot, max) - 0.02 ? 0 : Math.Max(0.1, Math.Round(nv - off, 3));
        }
        ApplyLook();
        UpdateMusicBar();
    }

    /// Removes the music trim (whole song, start in the same place)
    void ResetMusicTrim()
    {
        if (_mp3Path == null || (_mp3In <= 0 && _mp3Len <= 0)) return;
        PushUndo(Loc.T("sel.music_trim_removed"));
        double skip = MusicClip.Skip(PMp3Off.Value, _mp3In), at = MusicClip.Start(PMp3Off.Value);
        PMp3Off.Value = at - skip;   // same song second at the same moment; the start of the song comes back
        _mp3In = 0; _mp3Len = 0;
        ApplyLook(); UpdateMusicBar(); SyncInspector();
        Toast(Loc.T("sel.music_trim_removed"));
    }

    void InitSelection()
    {
        TL.SelSegs = _selSegs;
        TL.SegClick += SegClicked;
        TL.SegVolumeDrag += OnSegVolumeDrag;   // volume line (IP5, AudioUI.cs)
        TL.MusicDragBegin += () => _musicSnap = PushUndo(Loc.T("sel.undo.music_moved"));
        TL.MusicOffsetDrag += v => { PMp3Off.Value = _mp3Dur > 1 ? Math.Max(v, -(_mp3Dur - 0.5)) : v; UpdateMusicBar(); UpdateInspHeader(); };
        TL.MusicTrimDrag += (left, v) => { TrimMusicTo(left, v); UpdateInspHeader(); };
        TL.MusicDragDone += () =>
        {
            SyncInspector();
            if (_insp == InspKind.Music) BuildMusicPage();
            _musicSnap = null;
            if (_musicTrimmedNow) { _musicTrimmedNow = false; Toast(Loc.F("sel.music_trimmed_toast", MusicClip.Start(PMp3Off.Value), MusicClip.End(PMp3Off.Value, _mp3In, _mp3Len, _mp3Dur, ChkMp3Loop.IsChecked == true, OutTotal), MusicClip.Skip(PMp3Off.Value, _mp3In))); return; }
            Toast(PMp3Off.Value >= 0 ? Loc.F("sel.music_starts_video", PMp3Off.Value) : Loc.F("sel.music_starts_song", -PMp3Off.Value));
        };
        TL.EmptyClick += mods => { if ((mods & (ModifierKeys.Control | ModifierKeys.Shift)) == 0) ClearSelection(); };
        TL.ItemClickAt += PlayheadIntoSelection;
        TL.BoxSelect += BoxSelected;
        TL.MusicClick += SelectMusic;
        TL.LaneContext += ShowLaneMenu;
        TL.SegContext += ShowSegMenu;
        TL.SubContext += ShowSubMenu;
        TL.MusicContext += ShowMusicMenu;
        TL.TrackButton += ToggleTrack;
        TL.TrackContext += ShowTrackMenu;
        TL.Notice += Toast;
        TL.WheelZooms = AppSettings.Cur.WheelZoom;
        TL.TrackStateOf = t => Tracks.Get(_tracks, t);
        // vertical scrolling: wheel request and the ruler staying on top
        // UX round 1: the wheel scrolls one track; scrolling always snaps to a track boundary (the top track is never half under the ruler)
        TL.VScroll += d => { int n = WheelSteps((int)d); for (int i = Math.Abs(n); i > 0; i--) ScrollTimelineLanes(n < 0 ? 1 : -1); };
        TLVScroll.ScrollChanged += (s, e) =>
        {
            if (Math.Abs(TL.ViewTop - e.VerticalOffset) > 0.01) { TL.ViewTop = e.VerticalOffset; TL.Refresh(); }
            // UX round 2: the music / subtitle row sticks to the bottom of the visible area (Timeline.StickShift)
            double vb = e.VerticalOffset + e.ViewportHeight;
            if (Math.Abs(TL.ViewBottom - vb) > 0.01) { TL.ViewBottom = vb; TL.Refresh(); }
            if ((Math.Abs(e.VerticalChange) > 0.01 || Math.Abs(e.ExtentHeightChange) > 0.01 || Math.Abs(e.ViewportHeightChange) > 0.01) && !_dragTimer.IsEnabled && Mouse.LeftButton != MouseButtonState.Pressed)
                Dispatcher.BeginInvoke(SnapTimelineScroll, DispatcherPriority.Background);
        };
        TLVScroll.PreviewMouseLeftButtonUp += (s, e) => Dispatcher.BeginInvoke(SnapTimelineScroll, DispatcherPriority.Background);
        // row heights are fitted to the visible area (Timeline.FitRows)
        TLVScroll.SizeChanged += (s, e) =>
        {
            if (!e.HeightChanged) return;
            TL.AvailH = TLVScroll.ActualHeight; TL.UpdateHeight(); TL.Refresh();
            // UX round 2: when the visible area shrinks the bottom edge (V1 + music) stays in place; tracks disappear from the top
            double dh = e.PreviousSize.Height - e.NewSize.Height;
            if (e.PreviousSize.Height > 0 && dh > 0.5) TLVScroll.ScrollToVerticalOffset(TLVScroll.VerticalOffset + dh);
        };
        // when tracks are added / removed the main track stays in place on screen: the timeline grows upwards
        TL.SizeChanged += (s, e) =>
        {
            if (!e.HeightChanged || e.PreviousSize.Height <= 0) return;
            double dh = e.NewSize.Height - e.PreviousSize.Height;
            Dispatcher.BeginInvoke(() => TLVScroll.ScrollToVerticalOffset(Math.Max(0, TLVScroll.VerticalOffset + dh)), DispatcherPriority.Loaded);
        };
        // clicking the preview also takes keyboard focus from a text box (nle-10)
        PreviewBorder.Focusable = true; PreviewBorder.FocusVisualStyle = null;
        PreviewBorder.PreviewMouseDown += (s, e) => { if (Keyboard.FocusedElement is TextBox tb && !PreviewBorder.IsAncestorOf(tb)) PreviewBorder.Focus(); };
#if MAC
        PreviewBorder.Focusable = true;
        // two-finger sideways movement scrolls the timeline horizontally (Timeline.OnMouseWheel)
#else
        // touchpad horizontal movement (WM_MOUSEHWHEEL): scrolls the timeline horizontally
        SourceInitialized += (s, e) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(HWheelHook);
#endif
    }

    /// Snaps vertical scrolling to the nearest track boundary
    void SnapTimelineScroll()
    {
        if (_dragTimer.IsEnabled) return;
        double off = TLVScroll.VerticalOffset, t = TL.SnapScroll(off, TLVScroll.ScrollableHeight);
        if (Math.Abs(t - off) > 0.5) TLVScroll.ScrollToVerticalOffset(t);
    }

    /// Scroll between tracks: dir 1 = down (next boundary), −1 = up
    void ScrollTimelineLanes(int dir)
    {
        double off = TLVScroll.VerticalOffset, max = TLVScroll.ScrollableHeight;
        var stops = TL.ScrollStops().Where(x => x <= max + 0.5).Append(max).Append(0).Distinct().OrderBy(x => x).ToList();
        double t = dir > 0 ? stops.FirstOrDefault(x => x > off + 0.5, max) : stops.LastOrDefault(x => x < off - 0.5, 0);
        TLVScroll.ScrollToVerticalOffset(Math.Clamp(t, 0, max));
    }

    /// Scrolls to a layer track if it is not in the visible area (newly added layer or one selected in the preview; UX round 1)
    void EnsureLaneVisible(int lane)
    {
        if (lane < 0 || lane >= TL.LaneCount) return;
        EnsureRowVisible(TL.LaneTop(lane), TL.LaneTop(lane) + TL.LaneHeight(lane), lane);
    }

    /// Scrolls the timeline to row [top, bot] if it is not visible (snaps to a track boundary); if lane ≥ 0 the position is reread after layout
    void EnsureRowVisible(double top0, double bot0, int lane = -1)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (TLVScroll.ScrollableHeight <= 0.5) return;
            TLVScroll.UpdateLayout();
            double off = TLVScroll.VerticalOffset, vh = TLVScroll.ViewportHeight > 0 ? TLVScroll.ViewportHeight : TLVScroll.ActualHeight, max = TLVScroll.ScrollableHeight;
            double top = lane >= 0 && lane < TL.LaneCount ? TL.LaneTop(lane) : top0, bot = lane >= 0 && lane < TL.LaneCount ? top + TL.LaneHeight(lane) : bot0;
            double t = off;
            if (top < off + Timeline.LayTop - 0.5) t = top - Timeline.LayTop;
            // DD fix 1: the music / subtitle row stuck to the bottom must not cover the bottom of the track
            else if (bot > off + vh - TL.BottomBlockH + 0.5) t = TL.ScrollStops().Append(max).Where(x => x >= bot - vh + TL.BottomBlockH - 0.5).DefaultIfEmpty(max).Min();
            t = Math.Clamp(t, 0, max);
            if (Math.Abs(t - off) > 0.5) TLVScroll.ScrollToVerticalOffset(t);
        }, DispatcherPriority.Background);
    }

#if !MAC
    IntPtr HWheelHook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        const int WM_MOUSEHWHEEL = 0x020E;
        if (msg == WM_MOUSEHWHEEL && TL.IsMouseOver)
        {
            int d = (short)((w.ToInt64() >> 16) & 0xFFFF);
            TL.HWheel(d);
            handled = true;
        }
        return IntPtr.Zero;
    }
#endif

    // ================================================================ selection
    /// This kind was selected: the other kinds' selection is released (single visible selection)
    void SelectionBecame(SelKind kind)
    {
        if (_selKind == kind) return;
        _selKind = kind;
        if (kind != SelKind.Layer && (_selLayer != null || _selLayers.Count > 0)) { _selLayers.Clear(); SelectLayer(null, false); _selKind = kind; }
        if (kind != SelKind.Seg && (_sel >= 0 || _selSegs.Count > 0))
        {
            _sel = -1; _selSegs.Clear(); TL.Selected = -1;
            RebuildSegList(); TL.Refresh();
        }
        if (kind != SelKind.Sub) ClearSubSelection();
        if (kind != SelKind.Music && _musicSel) { _musicSel = false; TL.MusicSel = false; TL.Refresh(); }
    }

    void ClearSubSelection()
    {
        if (_subList == null || _subList.SelectedIndex < 0) return;
        _subSync = true; _subList.SelectedIndex = -1; _subSync = false;
        TL.SubSel = -1; BuildSubEditor(); TL.Refresh();
    }

    /// Resets the selection fields without touching the UI (new project / open)
    void ClearSelectionState()
    {
        _selKind = SelKind.None; _selSegs.Clear(); _selLayers.Clear(); _musicSel = false; TL.MusicSel = false;
    }

    /// Deselects everything (click on empty space, Esc)
    void ClearSelection()
    {
        bool seg = _sel >= 0 || _selSegs.Count > 0;
        if (_selLayer != null || _selLayers.Count > 0) { _selLayers.Clear(); SelectLayer(null, false); }
        ClearSubSelection();
        if (_musicSel) { _musicSel = false; TL.MusicSel = false; }
        _selKind = SelKind.None;
        if (seg) { _sel = -1; _selSegs.Clear(); RefreshAll(); }
        TL.Refresh();
        SyncInspector();   // with no selection the right panel returns to Project
    }

    bool AnySelection => _selKind != SelKind.None && (_selLayers.Count > 0 || _sel >= 0 || _musicSel || (_subList?.SelectedIndex ?? -1) >= 0);

    /// Selected layers (in drawing order)
    List<OverlayLayer> SelectedLayers() => _layers.Where(_selLayers.Contains).ToList();
    /// Selected parts (sorted)
    List<int> SelectedSegs() => _selSegs.Where(i => i >= 0 && i < _segs.Count).OrderBy(i => i).ToList();

    /// At the start of RefreshAll: reconciles the multi-selection with old paths that change _sel directly (split, list, range)
    void SyncSegSelection()
    {
        _selSegs.RemoveWhere(i => i < 0 || i >= _segs.Count);
        if (_sel < 0) { _selSegs.Clear(); if (_selKind == SelKind.Seg) _selKind = SelKind.None; return; }
        if (!_selSegs.Contains(_sel)) { _selSegs.Clear(); _selSegs.Add(_sel); }
        if (_selKind != SelKind.Seg) SelectionBecame(SelKind.Seg);
    }

    /// A part was clicked on the main track: plain = only it, Ctrl = add/remove, Shift = from the primary up to here
    void SegClicked(int i, ModifierKeys mods)
    {
        if (i < 0 || i >= _segs.Count) { ClearSelection(); return; }
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift);
        var set = _selKind == SelKind.Seg ? new HashSet<int>(_selSegs) : new HashSet<int>();
        int primary = i;
        if (ctrl) { if (!set.Add(i)) { set.Remove(i); primary = set.Contains(_sel) ? _sel : set.DefaultIfEmpty(-1).Max(); } }
        else if (shift && _sel >= 0 && _selKind == SelKind.Seg) { for (int k = Math.Min(_sel, i); k <= Math.Max(_sel, i); k++) set.Add(k); primary = _sel; }
        else { set.Clear(); set.Add(i); }
        SelectSegs(set, primary);
    }

    /// Selects parts (primary: the primary one, used by the right panel and the loop)
    void SelectSegs(IEnumerable<int> idx, int primary)
    {
        var set = idx.Where(i => i >= 0 && i < _segs.Count).ToHashSet();
        if (set.Count == 0) { ClearSelection(); return; }
        if (!set.Contains(primary)) primary = set.Max();
        _sel = primary;
        SelectionBecame(SelKind.Seg);
        _selSegs.Clear(); _selSegs.UnionWith(set);
        RefreshAll();   // right panel: Clip inspector (SyncInspector)
        EnsureRowVisible(TL.VidY, TL.AudY + Timeline.AudH);
    }

    /// A layer bar was pressed (timeline or list). Returns: whether a drag may start
    bool LayerPress(OverlayLayer L, ModifierKeys mods)
    {
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift);
        if (ctrl && _selKind == SelKind.Layer && _selLayers.Contains(L))
        {
            // remove from the selection
            _selLayers.Remove(L);
            if (_selLayers.Count == 0) { SelectLayer(null, false); return false; }
            if (_selLayer == L) _selLayer = SelectedLayers().LastOrDefault();
            AfterLayerSelChanged();
            return false;
        }
        if ((ctrl || shift) && _selKind == SelKind.Layer && _selLayers.Count > 0)
        {
            _selLayers.Add(L); _selLayer = L;
            AfterLayerSelChanged();
            return true;
        }
        if (!_selLayers.Contains(L) || _selKind != SelKind.Layer) SelectLayer(L, false);
        else if (_selLayer != L) { _selLayer = L; AfterLayerSelChanged(); }   // multi-selection kept (dragged together)
        return true;
    }

    void AfterLayerSelChanged() { RefreshLayerRows(); BuildEditor(); RefreshLayerBars(); UpdateOverlays(); }

    /// Selects layers (multiple)
    void SelectLayers(IEnumerable<OverlayLayer> list, OverlayLayer primary = null)
    {
        var l = list.Where(_layers.Contains).Distinct().ToList();
        if (l.Count == 0) { SelectLayer(null, false); return; }
        SelectLayer(primary != null && l.Contains(primary) ? primary : l[^1], false);
        foreach (var x in l) _selLayers.Add(x);
        AfterLayerSelChanged();
    }

    void BoxSelected(List<int> layers, List<int> segs, ModifierKeys mods)
    {
        bool add = (mods & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
        var ls = layers.Where(i => i >= 0 && i < _layers.Count).Select(i => _layers[i]).ToList();
        if (ls.Count > 0)
        {
            // layers take precedence (single kind rule)
            if (add && _selKind == SelKind.Layer) ls = SelectedLayers().Concat(ls).ToList();
            SelectLayers(ls);
            if (_selLayers.Count > 1) Toast(Loc.F("sel.layers_selected_hint", _selLayers.Count));
        }
        else if (segs.Count > 0)
        {
            var set = add && _selKind == SelKind.Seg ? _selSegs.Concat(segs) : segs;
            SelectSegs(set, segs[0]);
            if (_selSegs.Count > 1) Toast(Loc.F("sel.segs_selected_hint", _selSegs.Count));
        }
        else if (!add) ClearSelection();
    }

    void SelectMusic()
    {
        if (_mp3Path == null) return;
        SelectionBecame(SelKind.Music);
        _musicSel = true; TL.MusicSel = true; TL.Refresh();
        SyncInspector();   // right panel: music settings
        EnsureRowVisible(TL.MusY, TL.MusY + Timeline.MusH);
    }

    /// Ctrl+A: all of the selected kind (parts if there are no layers)
    void SelectAll()
    {
        if (!_loaded) return;
        if (_selKind == SelKind.Seg || _layers.Count == 0) { SelectSegs(Enumerable.Range(0, _segs.Count), _sel >= 0 ? _sel : 0); Toast(Loc.F(_selSegs.Count == 1 ? "sel.segs_selected.one" : "sel.segs_selected.many", _selSegs.Count)); return; }
        SelectLayers(_layers, _selLayer);
        Toast(Loc.F(_selLayers.Count == 1 ? "sel.layers_selected.one" : "sel.layers_selected.many", _selLayers.Count));
    }

    // ================================================================ delete and split
    /// Delete / Backspace / Delete button: deletes only the visible selection. lift (Shift+Delete): the main track leaves no gap, this is explained.
    void DeleteSelection(bool lift = false)
    {
        if (!_loaded) return;
        switch (_selKind)
        {
            case SelKind.Layer when _selLayers.Count > 0:
                DeleteLayers(SelectedLayers());
                break;
            case SelKind.Seg when _sel >= 0:
                if (lift) { Toast(LiftNote); return; }
                DeleteSegs(SelectedSegs());
                break;
            case SelKind.Sub when (_subList?.SelectedIndex ?? -1) >= 0:
                DeleteSub(_subList.SelectedIndex);
                break;
            case SelKind.Music when _musicSel && _mp3Path != null:
                RemoveMp3();
                ClearSelection();
                Toast(Loc.T("sel.music_removed"));
                break;
            default:
                Toast(Loc.T("sel.delete_nothing"));
                break;
        }
    }

    /// Deletes main-track parts (what follows moves forward). One undo step.
    void DeleteSegs(List<int> idx)
    {
        if (!_loaded) return;
        idx = idx.Where(i => i >= 0 && i < _segs.Count).Distinct().OrderByDescending(i => i).ToList();
        if (idx.Count == 0) { Toast(Loc.T("sel.delete_no_seg")); return; }
        if (MainLocked) { Toast(Loc.T("sel.v1_locked_delete")); return; }
        PushUndo(idx.Count == 1 ? Loc.F("sel.undo.seg_deleted", idx[0] + 1) : Loc.F("sel.undo.segs_deleted", idx.Count));
        foreach (var i in idx) _segs.RemoveAt(i);
        _sel = -1; _selSegs.Clear();
        RefreshAll();
        Toast(_segs.Count == 0 ? Loc.T("sel.all_segs_deleted")
            : idx.Count == 1 ? Loc.T("sel.seg_deleted_toast") : Loc.F("sel.segs_deleted_toast", idx.Count));
    }

    // ================================================================ main track ↔ upper track (IP8, vertical part of drag-16; via menu)
    /// Moves a main-track part to an upper track as a full-screen video layer at the same output moment; the magnetic main track closes the gap
    /// (like dragging a main-track clip to an upper track in CapCut). Speed, volume and mute move to the layer; reverse playback does not exist on layers (reported). One step.
    void LiftSegToLayer(int i)
    {
        if (!_loaded || i < 0 || i >= _segs.Count) return;
        if (MainLocked) { Toast(Loc.T("sel.v1_locked")); return; }
        if (_segs.Count < 2) { Toast(Loc.T("sel.lift_single_seg")); return; }
        var s = _segs[i];
        var c = _clips[Math.Clamp(ClipAt(s.Start + 1e-6), 0, _clips.Count - 1)];
        if (c.Info == null || !File.Exists(c.Path)) { Toast(Loc.T("sel.seg_video_missing")); return; }
        var (o, _) = SegOutRange(i);
        double sp = SegOps.SpeedOf(s, _g), len = (Math.Min(s.End, c.End) - s.Start) / sp;
        _vinfo[c.Path] = c.Info;
        var L = new OverlayLayer
        {
            Kind = LayerKind.Video, VideoPath = c.Path, Name = Path.GetFileName(c.Path), ClipDur = c.Info.Duration,
            VW0 = c.Info.Width, VH0 = c.Info.Height, HasAudio = c.Info.HasAudio, Shadow = false, Bg = false, Anim = "none",
            SrcIn = Math.Max(0, s.Start - c.Off), Volume = s.Volume ?? _g.Volume, Mute = s.Mute, Speed = sp,
        };
        ApplyLayout(L, "full");
        using (UndoStep(Loc.F("sel.undo.seg_lifted", i + 1)))
        {
            _segs.RemoveAt(i);
            _sel = -1; _selSegs.Clear();
            RefreshAll();
            var r = AddLayer(L, len, Math.Min(o, Math.Max(0, OutTotal - 0.05)), 0, true);
            if (r != null) SelectLayer(r, false);
            Toast(Loc.F("sel.seg_lifted_toast", r != null ? Tracks.Name(r.Track) : Loc.T("sel.upper_track")) + (s.Reverse ? " · " + Loc.T("sel.no_reverse_on_layer") : "") + " · " + Loc.T("sel.ctrlz_undo"));
        }
    }

    /// Moves a video layer down to the main track: inserted at the layer's start (a clip is split if it is in the middle, what follows shifts). The source's
    /// used range, speed, volume and mute move to the part. Position / scale / mask / keyframes do not exist on the main track (full frame). One step.
    async Task DropLayerToMain(OverlayLayer L)
    {
        if (!_loaded || L == null || L.Kind != LayerKind.Video || string.IsNullOrEmpty(L.VideoPath)) return;
        if (MainLocked) { Toast(Loc.T("sel.v1_locked")); return; }
        if (LayerLocked(L)) { Toast(Loc.F("tl.track_locked", Tracks.Name(L.Track))); return; }
        if (!File.Exists(L.VideoPath)) { Toast(Loc.T("sel.layer_video_missing")); return; }
        double sp = LayerLink.SpeedOf(L), srcIn = Math.Max(0, L.SrcIn), srcLen = (Math.Min(L.End, LayerLink.VideoEnd(L)) - L.Start) * sp;
        double vol = L.Volume; bool mute = L.Mute;
        // insertion point on the main track: the layer's start (source time; where two parts meet, the start of the next one)
        double t = SegOps.SrcTime(_segs, Math.Min(L.Start, Math.Max(0, OutTotal - 0.01)), _g, true);
        using var step = UndoStep(Loc.T("sel.undo.layer_to_main"));
        _layers.Remove(L); _selLayers.Remove(L);
        if (_selLayer == L) _selLayer = null;
        if (_selKind == SelKind.Layer && _selLayers.Count == 0) _selKind = SelKind.None;
        AssignTracks(); RebuildVisuals(); CleanupPlayers();
        var news = await InsertClipsAt(new List<string> { L.VideoPath }, t, Loc.T("sel.undo.layer_to_main"));
        var nc = news?.FirstOrDefault();
        if (nc == null) { Toast(Loc.T("sel.main_insert_failed")); return; }
        // the new clip's part: the source range and settings the layer uses
        double a = nc.Off + Math.Min(srcIn, Math.Max(0, nc.Dur - 0.1)), b = Math.Min(nc.End, a + Math.Max(0.1, srcLen));
        _segs.RemoveAll(x => x.Start >= nc.Off - 1e-6 && x.End <= nc.End + 1e-6);
        var seg = new Seg(a, b) { Speed = Math.Abs(sp - _g.Speed) < 1e-9 ? null : sp, Volume = Math.Abs(vol - _g.Volume) < 1e-9 ? null : vol, Mute = mute };
        _segs.Add(seg);
        _segs = _segs.OrderBy(x => x.Start).ToList();
        int si = _segs.IndexOf(seg);
        SelectSegs(new[] { si }, si);
        RefreshAll(); ApplyLook();
        Seek(seg.Start);
        Toast(Loc.F("sel.layer_to_main_toast", si + 1, TimeFmt.Fmt(SegOutRange(si).b - SegOutRange(si).a)));
    }

    /// S / Ctrl+B / Split button: splits the selected layer (at the playhead) if a layer is selected, otherwise the main track (nle-14, tracks-18)
    void SplitSelection()
    {
        if (!_loaded) return;
        if (_selKind == SelKind.Layer && _selLayers.Count > 0)
        {
            double o = OutNow;
            var hit = SelectedLayers().Where(L => o > L.Start + 0.05 && o < L.End - 0.05).ToList();
            if (hit.Count == 0) { Toast(Loc.T("sel.split_not_on_layer")); return; }
            var locked = hit.Where(LayerLocked).ToList();
            hit = hit.Except(locked).ToList();
            if (hit.Count == 0) { Toast(Loc.F("tl.track_locked_split", Tracks.Name(locked[0].Track))); return; }
            PushUndo(hit.Count == 1 ? Loc.F("sel.undo.layer_split", LayerTitle(hit[0])) : Loc.F("sel.layers_split", hit.Count));
            var rights = hit.Select(L => SplitLayer(L, o)).ToList();
            AssignTracks();
            RebuildVisuals(); CleanupPlayers();
            SelectLayers(rights);
            Toast(hit.Count == 1 ? Loc.T("sel.layer_split_toast") : Loc.F("sel.layers_split", hit.Count));
            return;
        }
        if (MainLocked) { Toast(Loc.T("sel.v1_locked_split")); return; }
        Split(_pos);
    }

    /// Splits the layer in two at output second o; returns the right piece. The caller takes the undo record.
    /// In a video layer the right piece continues from the same point of the clip (SrcIn); keyframes are split in two with the value at that moment;
    /// in/out animation does not play at the cut point (the left piece's out and the right piece's in are off).
    OverlayLayer SplitLayer(OverlayLayer L, double o)
    {
        var r = LayerLink.Split(L, o);   // shared rule (EditTools.cs): cutline-cli layer-split does the same
        if (L.Kind == LayerKind.Video && !L.Reverse) _seedFrom[r] = L;   // DD fix 2: the right piece starts with the frame at the cut moment
        _layers.Insert(_layers.IndexOf(L) + 1, r);
        return r;
    }

    // ================================================================ copy / paste / duplicate
    void CopySelection()
    {
        if (!_loaded) return;
        if (_selKind == SelKind.Layer && _selLayers.Count > 0)
        {
            _clipboard = new TlClipboard { Layers = SelectedLayers().Select(l => { var c = KeyAnim.Has(l) ? KeyAnim.Stored(l) : l.Clone(); c.Frame = null; c.Link = null; return c; }).ToList() };
            Toast(_clipboard.Layers.Count == 1 ? Loc.F("sel.layer_copied", KeyMap.Pretty(KeyMap.Get("paste"))) : Loc.F("sel.layers_copied", _clipboard.Layers.Count, KeyMap.Pretty(KeyMap.Get("paste"))));
            return;
        }
        if (_selKind == SelKind.Seg && _sel >= 0 && _sel < _segs.Count)
        {
            var s = _segs[_sel];
            var c = _clips[Math.Clamp(ClipAt(s.Start + 1e-6), 0, _clips.Count - 1)];
            _clipboard = new TlClipboard { SegPath = c.Path, SegInfo = c.Info, SegIn = Math.Max(0, s.Start - c.Off), SegLen = Math.Max(0.1, Math.Min(s.End, c.End) - s.Start), SegLook = s.Clone() };
            Toast(Loc.F("sel.seg_copied", _sel + 1, KeyMap.Pretty(KeyMap.Get("paste"))));
            return;
        }
        Toast(Loc.T("sel.copy_nothing"));
    }

    /// Pastes the clipboard: at = output second (null: playhead), lane = track (−1: the layers' own track / first free track).
    /// Layers keep their relative time and track offsets; on an occupied track they go to a free track above.
    /// A main-track part arrives as a full-screen video layer on an upper track (the main track plays in source order, a copy cannot be inserted).
    void PasteClipboard(double? at, int lane)
    {
        if (!_loaded) return;
        if (_clipboard == null) { Toast(Loc.F("sel.clipboard_empty", KeyMap.Pretty(KeyMap.Get("copy")))); return; }
        double o = at ?? OutNow, tot = OutTotal;
        if (o >= tot - 0.05) { Toast(Loc.T("sel.paste_after_end")); return; }
        if (lane >= 0 && Tracks.IsLocked(_tracks, lane)) { Toast(Loc.F("tl.track_locked", Tracks.Name(lane))); return; }
        if (_clipboard.Layers != null)
        {
            var src = _clipboard.Layers;
            double a0 = src.Min(l => l.Start);
            int t0 = src.Min(l => Math.Max(0, l.Track));
            PushUndo(src.Count == 1 ? Loc.F("sel.undo.layer_pasted", LayerTitle(src[0])) : Loc.F("sel.layers_pasted", src.Count));
            var made = new List<OverlayLayer>();
            foreach (var s in src.OrderBy(l => l.Track))
            {
                if (s.Kind == LayerKind.Video && !_vinfo.ContainsKey(s.VideoPath ?? "")) continue;   // its video was not opened in this session
                var c = s.Clone(); c.Frame = null; c.Link = null;
                c.Start = o + (s.Start - a0); c.End = Math.Min(tot, c.Start + (s.End - s.Start));
                if (c.End - c.Start < 0.05) continue;
                int want = lane >= 0 ? lane + (Math.Max(0, s.Track) - t0) : Math.Max(0, s.Track);
                c.Track = FreeTrackFor(c, want);
                _layers.Add(c); made.Add(c);
            }
            if (made.Count == 0) { Toast(Loc.T("sel.paste_no_layers")); return; }
            AssignTracks();
            RebuildVisuals();
            SelectLayers(made);
            Toast(made.Count == 1 ? Loc.F("sel.pasted_at", Tracks.Name(made[0].Track), TimeFmt.Fmt(made[0].Start)) : Loc.F("sel.layers_pasted", made.Count));
            return;
        }
        if (_clipboard.SegPath != null)
        {
            if (!File.Exists(_clipboard.SegPath)) { Toast(Loc.T("sel.copied_seg_video_missing")); return; }
            var info = _clipboard.SegInfo;
            _vinfo[_clipboard.SegPath] = info;
            var s = _clipboard.SegLook;
            double sp = s == null ? 1 : SegOps.SpeedOf(s, _g);
            var L = new OverlayLayer
            {
                Kind = LayerKind.Video, VideoPath = _clipboard.SegPath, Name = Path.GetFileName(_clipboard.SegPath), ClipDur = info.Duration,
                VW0 = info.Width, VH0 = info.Height, HasAudio = info.HasAudio, Shadow = false, Bg = false, Anim = "none",
                SrcIn = _clipboard.SegIn, Volume = s?.Volume ?? 1, Mute = s?.Mute == true, Speed = sp,
            };
            ApplyLayout(L, "full");
            PushUndo(Loc.T("sel.undo.seg_pasted_up"));
            var r = AddLayer(L, _clipboard.SegLen / sp, o, Math.Max(0, lane), true);
            if (r == null) return;
            Toast(Loc.F("sel.seg_pasted_toast", Tracks.Name(r.Track)) + (Math.Abs(sp - 1) > 1e-3 ? " " + Loc.F("sel.at_speed", sp) : "") + (s?.Reverse == true ? " · " + Loc.T("sel.no_reverse_on_layer") : ""));
        }
    }

    /// Ctrl+D: duplicates the selected layers (no duplicating on the main track: explained)
    void DuplicateSelection()
    {
        if (!_loaded) return;
        if (_selKind == SelKind.Layer && _selLayers.Count > 0)
        {
            var sel = SelectedLayers();
            if (sel.Count == 1) { DuplicateLayer(sel[0]); return; }
            PushUndo(Loc.F("sel.layers_duplicated", sel.Count));
            var copies = sel.Select(L => DuplicateLayer(L)).ToList();
            SelectLayers(copies);
            Toast(Loc.F("sel.layers_duplicated", copies.Count));
            return;
        }
        if (_selKind == SelKind.Seg) { Toast(Loc.F("sel.dup_main_none", KeyMap.Pretty(KeyMap.Get("copy")), KeyMap.Pretty(KeyMap.Get("paste")))); return; }
        Toast(Loc.T("sel.dup_nothing"));
    }

    /// Applies the copied part's speed / volume / color / reverse settings to the selected parts
    void PasteSegLook(List<int> segs)
    {
        var c = _clipboard?.SegLook;
        if (c == null || segs.Count == 0) return;
        if (MainLocked) { Toast(Loc.T("sel.v1_locked")); return; }
        PushUndo(segs.Count == 1 ? Loc.F("sel.undo.seg_settings_pasted", segs[0] + 1) : Loc.F("sel.undo.segs_settings_pasted", segs.Count));
        foreach (var i in segs.Where(i => i >= 0 && i < _segs.Count))
        {
            var s = _segs[i];
            s.Speed = c.Speed; s.Bright = c.Bright; s.Contrast = c.Contrast; s.Sat = c.Sat; s.Gamma = c.Gamma; s.Volume = c.Volume; s.Mute = c.Mute; s.Reverse = c.Reverse;
            s.View = c.View; s.AFadeIn = c.AFadeIn; s.AFadeOut = c.AFadeOut; s.PitchShift = c.PitchShift;   // UX round 2: view, audio fade in / out, pitch
        }
        RefreshAll(); ApplyLook(); _frameSig = null; ApplyClipFrame();
        Toast(Loc.T("sel.settings_pasted"));
    }

    // ================================================================ keyboard: nudge, cut points, shuttle
    /// Alt+← / Alt+→: nudge selected layers frame by frame (Shift: 10 frames). Stops against a neighbor on the same track.
    void NudgeLayers(int frames)
    {
        var sel = SelectedLayers().Where(l => !LayerLocked(l)).ToList();
        if (_selKind != SelKind.Layer || sel.Count == 0) { Toast(Loc.T("sel.nudge_nothing")); return; }
        double d = frames * FrameT, tot = OutTotal;
        d = Math.Max(d, -sel.Min(l => l.Start));
        d = Math.Min(d, Math.Max(0, tot - sel.Max(l => l.End)));
        if (Math.Abs(d) < 1e-9) return;
        foreach (var L in sel)
            if (!Tracks.Free(_layers, L.Track, L.Start + d, L.End + d, sel)) { Toast(Loc.T("sel.nudge_blocked")); return; }
        PushUndo(sel.Count == 1 ? Loc.T("sel.undo.layer_nudged") : Loc.F("sel.undo.layers_nudged", sel.Count), "nudge");
        foreach (var L in sel) { L.Start += d; L.End += d; }
        UpdateLayerBarTimes(); foreach (var L in sel) UpdateLayerRowTime(L); UpdateEditorFields(); UpdateOverlays();
    }

    /// ↑ / ↓: previous / next cut point (part and clip boundaries, layer ends, start and end)
    void GoEdit(int dir)
    {
        if (!_loaded) return;
        double tot = OutTotal;
        var pts = new List<double> { 0, tot };
        double acc = 0;
        foreach (var s in _segs) { pts.Add(acc); acc += s.Len / SegOps.SpeedOf(s, _g); }
        foreach (var c in _clips) pts.Add(SrcToOut(c.Off));
        foreach (var L in _layers) { pts.Add(L.Start); pts.Add(Math.Min(L.End, tot)); }
        double o = OutNow;
        var cand = dir < 0 ? pts.Where(x => x < o - 2e-3).OrderByDescending(x => x) : pts.Where(x => x > o + 2e-3).OrderBy(x => x);
        if (!cand.Any()) return;
        double target = cand.First();
        if (_playing) Pause();
        Seek(target >= tot - 1e-6 ? (_segs.Count > 0 ? _segs[^1].End - FrameT : Dur) : SegOps.SrcTime(_segs, target, _g, true));
        double vs = TL.ViewSec, v = TL.ViewOf(_pos);
        if (v > TL.Scroll + vs * 0.97 || v < TL.Scroll) { TL.Scroll = v - vs * 0.3; TL.ClampView(); TL.Refresh(); SyncScroll(); }
    }

    /// J / K / L (shuttle): L plays forward, repeatedly 2× / 4×; K pauses; J slows down, when stopped 1 s back (no reverse playback)
    double _shuttle = 1;
    void Shuttle(int dir)
    {
        if (!_loaded) return;
        if (dir == 0) { if (_playing) Pause(); return; }
        if (dir > 0)
        {
            if (!_playing) { _shuttle = 1; Play(); }
            else { _shuttle = Math.Min(4, _shuttle * 2); ApplyCurLook(true); Toast(Loc.F("sel.playback_speed", _shuttle)); }
            return;
        }
        if (_playing && _shuttle > 1) { _shuttle /= 2; ApplyCurLook(true); Toast(Loc.F("sel.playback_speed", _shuttle)); return; }
        if (_playing) { Pause(); return; }
        Step(-1);
    }

    // ================================================================ track headers (eye, speaker, lock)
    /// Track header button: track 0.. layer track, −1 V1 (speaker = the video's audio, lock), −2 music (speaker)
    void ToggleTrack(int track, string what)
    {
        if (!_loaded) return;
        if (track == Tracks.Main && what == "mute")
        {
            bool m = ChkMute.IsChecked != true;
            PushUndo(m ? Loc.T("sel.undo.video_muted") : Loc.T("sel.undo.video_unmuted"));
            ChkMute.IsChecked = m;   // ApplyLook: preview, waveform and export (Mute)
            Toast(m ? Loc.T("sel.v1_muted_toast") : Loc.T("sel.v1_unmuted_toast"));
            return;
        }
        if (track == Tracks.Main && what == "hide") return;
        var s = Tracks.Get(_tracks, track);
        bool on = what switch { "hide" => s?.Hidden != true, "mute" => s?.Muted != true, _ => s?.Locked != true };
        string n = Tracks.Name(track);
        PushUndo(what switch
        {
            "hide" => Loc.F(on ? "sel.undo.track_hidden" : "sel.undo.track_shown", n),
            "mute" => Loc.F(on ? "sel.undo.track_muted" : "sel.undo.track_unmuted", n),
            _ => Loc.F(on ? "sel.undo.track_locked" : "sel.undo.track_unlocked", n),
        });
        Tracks.Set(_tracks, track, x => { if (what == "hide") x.Hidden = on; else if (what == "mute") x.Muted = on; else x.Locked = on; });
        if (what == "mute") { ApplyLayerGains(); UpdateMusicMute(); }
        RefreshLayerBars(); RefreshLayerRows(); UpdateOverlays();
        if (_selLayer != null) BuildEditor();
        TL.Refresh();
        Toast(what switch
        {
            "hide" => Loc.F(on ? "sel.track_hidden_toast" : "sel.track_visible_toast", n),
            "mute" => Loc.F(on ? "sel.track_muted_toast" : "sel.track_unmuted_toast", n),
            _ => Loc.F(on ? "sel.track_locked_toast" : "sel.track_unlocked_toast", n),
        });
    }

    /// Music track mute: applied in the preview in UpdateFadeAndAudio, in export in CurrentEdit
    void UpdateMusicMute() { TL.Refresh(); UpdateExportNote(); }

    // ================================================================ right-click menus (nle-12)
    MenuItem MI(ItemsControl parent, string header, string gesture, Action a, bool en = true, bool chk = false)
    {
        var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "", IsEnabled = en, IsChecked = chk };
        mi.Click += (s, e) => a();
        parent.Items.Add(mi);
        return mi;
    }

    static string KeyOf(string id) => KeyMap.Pretty(KeyMap.Get(id));

    ContextMenu NewMenu() => new() { PlacementTarget = TL, Placement = PlacementMode.MousePoint };

    /// IP9: opens a context menu. In test mode (--ui-test) with _menuSink set the menu is not opened (a popup is invisible in the off-screen
    /// capture) but handed to the sink: the test checks the items and draws the menu inside the window into a PNG.
    Action<ContextMenu> _menuSink;
    void OpenMenu(ContextMenu m)
    {
        if (_menuSink != null) { _menuSink(m); return; }
        m.IsOpen = true;
    }

    /// Right-click on a main-track part: the part gets selected (applies to all if in a multi-selection)
    void ShowSegMenu(double t, int idx)
    {
        if (idx < 0 || idx >= _segs.Count) { ShowTimelineMenu(t, -1); return; }
        if (!(_selKind == SelKind.Seg && _selSegs.Contains(idx))) SelectSegs(new[] { idx }, idx);
        ShowTimelineMenu(t, idx);
    }

    /// Speed section of the part menu
    void AddSegSpeedItems(ContextMenu m, List<int> segs, int idx)
    {
        var sp = new MenuItem { Header = Loc.T("sel.menu.speed") };
        foreach (var v in new[] { 0.25, 0.5, 0.75, 1, 1.5, 2, 3, 4 })
        {
            double vv = v;
            MI(sp, $"{v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}×", null, () => SetSegsSpeed(segs, vv), !MainLocked, segs.All(i => Math.Abs(SegOps.SpeedOf(_segs[i], _g) - vv) < 1e-3));
        }
        sp.Items.Add(new Separator());
        MI(sp, Loc.T("sel.menu.speed_other"), null, () => OpenSegPanel(idx, "speed"));
        m.Items.Add(sp);
    }

    /// Part audio section: mute (Seg.Mute), volume ▸, all parts of this clip ▸ (IP5: AudioUI.FillSegAudioItems; same as Volume ▾)
    void AddSegAudioItems(ContextMenu m, List<int> segs) => FillSegAudioItems(m, segs, false);

    /// Part speed (the inspector's Speed tab, the toolbar's Speed ▾ and right-click "Speed" all call this). One undo step:
    /// "Speed of part 2 0.5×". Linked layers move with the content (RefreshAll → SyncLayerLinks). quiet: no notification (slider).
    void SetSegsSpeed(List<int> segs, double v, bool quiet = false)
    {
        if (MainLocked) { Toast(Loc.T("sel.v1_locked")); return; }
        segs = segs.Where(i => i >= 0 && i < _segs.Count).ToList();
        if (segs.Count == 0) return;
        v = Math.Clamp(v, 0.1, 10);
        string vs = v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        var snap = PushUndo(SegsLabel(segs, Loc.T("sel.what.speed")), quiet ? ("segspeed", string.Join(",", segs)) : null);   // a slider drag is one step
        if (snap != null) snap.Label = SegsLabel(segs, Loc.T("sel.what.speed")) + $" {vs}×";
        foreach (var i in segs) _segs[i].Speed = Math.Abs(v - _g.Speed) < 1e-9 ? null : v;
        RefreshAll(); ApplyLook();
        if (!quiet) Toast(Loc.F("sel.speed_toast", vs, TimeFmt.Fmt(OutTotal)));
    }

    /// "Volume of part 2" / "Volume of 3 parts" (what: lowercase noun phrase in the current language, e.g. Loc.T("sel.what.volume"))
    static string SegsLabel(List<int> segs, string what) => segs.Count == 1 ? Loc.F("sel.segs_label.one", segs[0] + 1, what) : Loc.F("sel.segs_label.many", segs.Count, what);

    /// Volume of parts (v = null: the whole video's). A muted part gets unmuted too.
    void SetSegsVolume(List<int> segs, double? v, bool quiet = false)
    {
        if (MainLocked) { Toast(Loc.T("sel.v1_locked")); return; }
        segs = segs.Where(i => i >= 0 && i < _segs.Count).ToList();
        if (segs.Count == 0) return;
        double ev = v ?? _g.Volume;
        PushUndo(SegsLabel(segs, Loc.T("sel.what.volume")), quiet ? ("segvol", string.Join(",", segs)) : null);
        foreach (var i in segs) { _segs[i].Volume = v; _segs[i].Mute = false; }
        RefreshAll(); ApplyLook();
        if (!quiet) Toast(ev <= 0.001 ? Loc.T("sel.seg_volume_zero") : Loc.F("sel.seg_volume_pct", ev * 100));
    }

    /// Mute / unmute parts (Seg.Mute: the volume level is kept and comes back when unmuted)
    void SetSegsMute(List<int> segs, bool mute)
    {
        if (MainLocked) { Toast(Loc.T("sel.v1_locked")); return; }
        segs = segs.Where(i => i >= 0 && i < _segs.Count).ToList();
        if (segs.Count == 0 || segs.All(i => _segs[i].Mute == mute)) return;
        PushUndo(segs.Count == 1 ? Loc.F(mute ? "sel.undo.seg_muted" : "sel.undo.seg_unmuted", segs[0] + 1) : Loc.F(mute ? "sel.undo.segs_muted" : "sel.undo.segs_unmuted", segs.Count));
        foreach (var i in segs) _segs[i].Mute = mute;
        RefreshAll(); ApplyLook();
        Toast(mute ? (segs.Count == 1 ? Loc.T("sel.seg_muted_toast") : Loc.F("sel.segs_muted_toast", segs.Count)) : Loc.T("sel.seg_unmuted_toast"));
    }

    /// The part's settings in the right panel: the part gets selected, the inspector opens the requested tab of the Clip page ("basic", "speed", "audio", "color")
    void OpenSegPanel(int idx, string tab = "basic")
    {
        if (idx < 0 || idx >= _segs.Count) return;
        if (!(_selKind == SelKind.Seg && _selSegs.Contains(idx))) SelectSegs(new[] { idx }, idx);
        ShowInspectorTab(InspKind.Clip, tab);
    }

    /// Right-click on an empty layer track: paste here / add text / image / video
    void ShowLaneMenu(int lane, double o)
    {
        if (lane < 0 || !_loaded) return;
        var m = NewMenu();
        bool locked = Tracks.IsLocked(_tracks, lane);
        m.Items.Add(new MenuItem { Header = $"{Tracks.Name(lane)} · {TimeFmt.Fmt(o)}" + (locked ? " · " + Loc.T("sel.locked_lower") : ""), IsEnabled = false });
        MI(m, Loc.T("sel.menu.paste_here"), KeyOf("paste"), () => PasteClipboard(o, lane), _clipboard != null && !locked);
        MI(m, Loc.T("sel.menu.add_text_here"), null, () =>
        {
            var l = new OverlayLayer { Kind = LayerKind.Text, Name = Loc.T("sel.text_layer_name"), Text = Loc.T("sel.text_placeholder"), Font = "Segoe UI Semibold", Y = 0.82 };
            StyleStore.Apply(l);
            AddLayer(l, 4, o, lane);
        }, !locked);
        MI(m, Loc.T("sel.menu.add_image_here"), null, () =>
        {
            var d = new OpenFileDialog { Filter = Loc.T("sel.filter.images"), Title = Loc.T("sel.pick_image"), Multiselect = true };
            if (d.ShowDialog(this) == true) _ = AddToTrack(d.FileNames, OutToSrc(o), lane);
        }, !locked);
        MI(m, Loc.T("sel.menu.add_video_here"), null, () =>
        {
            var d = new OpenFileDialog { Filter = VideoFilter, Title = Loc.T("sel.pick_video"), Multiselect = true };
            if (d.ShowDialog(this) == true) _ = AddToTrack(d.FileNames, OutToSrc(o), lane);
        }, !locked);
        if (_layers.Any(l => l.Track == lane))
        {
            m.Items.Add(new Separator());
            MI(m, Loc.T("sel.menu.select_track_layers"), null, () => { SelectLayers(_layers.Where(l => l.Track == lane)); });
        }
        m.Items.Add(new Separator());
        AddUndoMenuItems(m, false);
        OpenMenu(m);
    }

    /// Right-click on a subtitle block: edit, delete, line after it
    void ShowSubMenu(int i)
    {
        if (i < 0 || i >= _subs.Count) return;
        SelectSub(i, false);   // IP9: the library tab does not change (like a left click; the line editor is in the right panel)
        var m = NewMenu();
        MI(m, Loc.T("sel.menu.edit"), null, () => { SelectSub(i, true); _subTb?.Focus(); _subTb?.SelectAll(); });
        MI(m, Loc.T("common.delete"), KeyOf("delete"), () => DeleteSub(i));
        MI(m, Loc.T("sel.menu.add_line_after"), null, () => InsertSub(_subs[i].End + 0.05));
        m.Items.Add(new Separator());
        AddUndoMenuItems(m, false);
        OpenMenu(m);
    }

    /// Right-click on the music strip
    void ShowMusicMenu()
    {
        if (_mp3Path == null) return;
        SelectMusic();
        var m = NewMenu();
        MI(m, MusicMuted ? Loc.T("sel.menu.unmute_music") : Loc.T("sel.menu.mute_music"), null, () => ToggleTrack(Tracks.Music, "mute"));
        MI(m, Loc.T("sel.menu.replace_music"), null, () =>
        {
            var d = new OpenFileDialog { Filter = Loc.T("sel.filter.audio"), Title = Loc.T("sel.pick_music") };
            if (d.ShowDialog(this) == true) SetMp3(d.FileName);
        });
        MI(m, Loc.T("sel.menu.music_volume_start"), null, () => { SelectMusic(); RightScroll.ScrollToTop(); });
        MI(m, Loc.T("sel.menu.remove_music"), KeyOf("delete"), () => { RemoveMp3(); ClearSelection(); Toast(Loc.T("sel.music_removed")); });
        m.Items.Add(new Separator());
        AddUndoMenuItems(m, false);
        OpenMenu(m);
    }

    /// Right-click on a track header
    void ShowTrackMenu(int track)
    {
        if (!_loaded) return;
        var m = NewMenu();
        var s = Tracks.Get(_tracks, track);
        string n = Tracks.Name(track);
        m.Items.Add(new MenuItem { Header = track == Tracks.Main ? Loc.T("sel.menu.v1_main") : n, IsEnabled = false });
        if (track >= 0) MI(m, s?.Hidden == true ? Loc.T("sel.menu.show_track") : Loc.T("sel.menu.hide_track"), null, () => ToggleTrack(track, "hide"));
        bool muted = track == Tracks.Main ? ChkMute.IsChecked == true : s?.Muted == true;
        MI(m, muted ? Loc.T("sel.menu.unmute") : Loc.T("sel.menu.mute"), null, () => ToggleTrack(track, "mute"), track != Tracks.Music || _mp3Path != null);
        if (track != Tracks.Music) MI(m, s?.Locked == true ? Loc.T("sel.menu.unlock") : Loc.T("sel.menu.lock"), null, () => ToggleTrack(track, "lock"));
        if (track >= 0 && _layers.Any(l => l.Track == track))
        {
            m.Items.Add(new Separator());
            MI(m, Loc.T("sel.menu.select_track_layers"), null, () => { SelectLayers(_layers.Where(l => l.Track == track)); });
        }
        OpenMenu(m);
    }
}
