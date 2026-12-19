using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace VideoEditor;

/// Linking layers to the video (EditTools.cs LayerLink) and timeline view settings.
/// Layer times are output seconds. When the edit's timing (parts, speed, clip order) changes, SyncLayerLinks
/// shifts the layers along with the content; since RefreshAll and ApplyLook call it every time, every path that
/// changes the edit (cut, trim, speed, ramp, silence, add/remove/move clip) is covered automatically.
/// Undo and project open (_undoMute) already restore layers at the right time, so no syncing happens there.
public partial class MainWindow
{
    LayerLink.Base _linkBase;                               // edit timing at the last sync
    readonly HashSet<OverlayLayer> _linkWarned = new();     // layers "left in a cut range" that were already reported
    string _linkNote;                                       // note to append to the next toast
    double _rowsTot = -1;                                   // output duration while building the layer list

    LayerLink.Base LinkBaseNow() => new(_clips.Select(c => ((object)c, c.Off, c.Dur)), _segs, _g);

    /// Shifts linked layers if the edit's timing changed since the last sync. true: a layer's time changed.
    /// Anchors are not refreshed during a drag: when a trim is extended back, the layer returns to its old place.
    bool SyncLayerLinks()
    {
        var now = LinkBaseNow();
        var old = _linkBase;
        _linkBase = now;
        if (old == null || _layers.Count == 0 || old.SameTiming(now)) return false;
        if (_undoMute > 0) return false;   // undo / project open: layers are already in place
        if (!AppSettings.Cur.LayersFollow)
        {
            // free: layers stay in place; anchors are stale (re-anchored at their current place when linked again)
            foreach (var L in _layers) L.Link = null;
            return false;
        }
        LayerLink.Ensure(_layers, old);
        return LayerLink.Apply(_layers, old, now).Changed;
    }

    /// Layers left inside a cut range or over a removed clip: reported once (undo brings them back)
    void NoteLinkedLayers()
    {
        var hit = _layers.Where(L => L.Link != null && L.Link.Matches(L) && (L.Link.Collapsed || L.Link.Orphan)).ToList();
        var fresh = hit.Where(L => !_linkWarned.Contains(L)).ToList();
        _linkWarned.Clear();
        foreach (var L in hit) _linkWarned.Add(L);
        // IP9: undo / redo / project open restore a state, not a new cut: the toast is only "Redone: <label>"
        // (redo used to append "… · 3 layers cut, left short" again)
        if (fresh.Count == 0 || _undoMute > 0) return;
        string note;
        if (fresh.Count == 1)
        {
            var L = fresh[0];
            string d = (L.End - L.Start).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            // UX round 2: short note (toast of 5-6 words)
            note = L.Link.Orphan
                ? (L.Link.Collapsed ? Loc.F("layers.link.clip_removed", LayerTitle(L), d) : Loc.F("layers.link.shortened", LayerTitle(L)))
                : Loc.F("layers.link.cut", LayerTitle(L), d);
        }
        else note = Loc.F("layers.link.cut_many", fresh.Count);
        _linkNote = _linkNote == null ? note : _linkNote + " · " + note;
        // the operation's own toast (e.g. "Range cut") gets this note appended; without one the note is shown alone
        Dispatcher.BeginInvoke(() => { if (_linkNote != null) Toast(null); }, DispatcherPriority.Background);
    }

    /// Updates the times of the layer bars on the timeline (while dragging: without rebuilding the bars)
    void UpdateLayerBarTimes()
    {
        foreach (var b in TL.LayerBars)
        {
            if (b.Index < 0 || b.Index >= _layers.Count) continue;
            var L = _layers[b.Index];
            b.A = L.Start; b.B = L.End; b.SrcIn = L.SrcIn;
            b.Keys = KeyAnim.Has(L) ? L.Keys.Select(k => L.Start + k.T).ToList() : null;
            b.Warn = LinkWarn(L);
        }
        TL.Refresh();
    }

    /// Warning for the bar tooltip / outline
    string LinkWarn(OverlayLayer L)
    {
        if (L.Link == null || !L.Link.Matches(L) || !AppSettings.Cur.LayersFollow) return null;
        if (L.Link.Collapsed)
            return L.Link.Orphan ? Loc.T("layers.link.warn_orphan")
                                 : Loc.T("layers.link.warn_cut");
        return null;
    }

    /// Settings: timeline view (output / source time) and whether layers are linked
    void ApplyTimelineSettings()
    {
        var s = AppSettings.Cur;
        if (TglLink.IsChecked != s.LayersFollow) TglLink.IsChecked = s.LayersFollow;
        TL.LinkLayers = s.LayersFollow;
        TL.WheelZooms = s.WheelZoom;
        bool view = !s.ShowCutGaps;
        if (TL.OutputView != view)
        {
            TL.OutputView = view;
            if (_fitMode) TL.Fit(); else TL.ClampView();
            SyncScroll();
            if (_loaded) RefreshAll();
        }
        if (_loaded) RefreshLayerBars();
        TL.Refresh();
    }

    /// "Link" in the toolbar: whether layers move with the video (app setting, not stored in the project)
    void SetLayersFollow(bool on)
    {
        TL.LinkLayers = on;
        if (AppSettings.Cur.LayersFollow == on) { TL.Refresh(); return; }
        AppSettings.Cur.LayersFollow = on;
        AppSettings.Cur.Save();
        foreach (var L in _layers) L.Link = null;   // re-anchored at their current place when linked again
        _linkWarned.Clear();
        if (_loaded) RefreshLayerBars();
        Toast(on ? Loc.T("layers.follow_on")
                 : Loc.T("layers.follow_off"));
    }

    /// Puts a clip dragged on the timeline at its new position (layers and subtitles go with their clip)
    void MoveClipTo(int from, int to)
    {
        if (from < 0 || from >= _clips.Count || to < 0 || to >= _clips.Count || from == to) return;
        var c0 = _clips[from];
        PushUndo(Loc.F("layers.clip_moved", from + 1, to + 1));
        var order = _clips.ToList();
        order.RemoveAt(from); order.Insert(to, c0);
        ReorderClips(order);
        Toast(Loc.F("layers.clip_moved_toast", Path.GetFileName(c0.Path), to + 1));
    }
}
