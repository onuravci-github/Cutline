using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace VideoEditor;

/// Videos joined one after another. The timeline is the "joined duration" of all clips placed end to end;
/// segments live on this duration and the preview player opens the current clip.
public partial class MainWindow
{
    List<ClipRef> _clips = new();
    int _curClip;
    int _switchPending;
    bool MultiClip => _clips.Count > 1;
    double CurOff => _curClip >= 0 && _curClip < _clips.Count ? _clips[_curClip].Off : 0;

    int ClipAt(double t)
    {
        for (int i = _clips.Count - 1; i > 0; i--) if (t >= _clips[i].Off - 1e-6) return i;
        return 0;
    }

    /// File and in-file second of a point in joined time
    (string path, double t) SrcAt(double v)
    {
        if (_clips.Count == 0) return (_src, v);
        var c = _clips[ClipAt(v)];
        return (c.Path, Math.Clamp(v - c.Off, 0, Math.Max(0, c.Dur - 0.001)));
    }

    void ResetClips(string path, MediaInfo info)
    {
        _clips = new() { new ClipRef { Path = path, Info = info, Off = 0 } };
        _curClip = 0;
        _framePending = false; _frameSig = null;
        TL.ThumbSets = null; TL.ClipBounds = null;
        ClipsListChanged();
    }

    /// Switch to another clip in the preview player (the caller sets the position)
    void SwitchClip(int ci)
    {
        _curClip = ci;
        var c = _clips[ci];
        _switchPending++;
        // in the preview sized to the main video, clips of other sizes are placed as on export (ClipFrame: edge mode, scale, position…).
        // The previous clip's last frame stays on screen until the new one's first frame arrives; the placement changes at that moment too.
        _framePending = true;
        Player.GainOffset = c.Off;   // file second → source second (audio gain map, AudioUI.cs)
        Player.Open(c.Path, c.Info);
        if (VideoImage.Source == Player.Source) ApplyPendingStretch();
    }

    bool _framePending;
    string _frameSig;
    void ApplyPendingStretch()
    {
        _framePending = false;
        ApplyClipFrame(true);
    }

    /// Segment the placement is based on: the one at the playhead (in the current clip), else the selected segment, else the clip's first segment
    Seg FrameSeg()
    {
        if (_segs.Count == 0) return null;
        var c = _clips.Count > 0 && _curClip >= 0 && _curClip < _clips.Count ? _clips[_curClip] : null;
        bool InClip(Seg s) => c == null || (s.Start < c.End - 1e-6 && s.End > c.Off + 1e-6);
        int i = SegOps.IndexAt(_segs, _pos);
        if (i >= 0 && InClip(_segs[i])) return _segs[i];
        if (_selKind == SelKind.Seg && _sel >= 0 && _sel < _segs.Count && InClip(_segs[_sel])) return _segs[_sel];
        return _segs.FirstOrDefault(InClip);
    }

    /// UX round 2: in the preview the main video frame is placed with the current clip's and segment's view; THE SAME computation as ClipFrame.Rect on export.
    /// With blurred edges, a blurred, enlarged copy of the same frame sits behind (VideoBg). Cheap: does nothing if the signature is unchanged.
    void ApplyClipFrame(bool force = false)
    {
        if (_framePending && !force) return;
        double W = VideoHost.Width, H = VideoHost.Height;
        if (double.IsNaN(W) || double.IsNaN(H) || W <= 0 || H <= 0) return;
        var c = _clips.Count > 0 && _curClip >= 0 && _curClip < _clips.Count ? _clips[_curClip] : null;
        double sw = c?.Info?.Width ?? 0, sh = c?.Info?.Height ?? 0;
        if (sw <= 0 || sh <= 0) { sw = W; sh = H; }
        var v = FrameSeg()?.View;
        string mode = ClipFrame.Mode(v, _clipFill, sw, sh, W, H);
        string sig = $"{_curClip}|{W}x{H}|{sw}x{sh}|{mode}|{v?.Zoom}|{v?.X}|{v?.Y}|{v?.Rot}|{v?.FlipH}|{v?.FlipV}|{v?.Angle}|{v?.CropL}|{v?.CropT}|{v?.CropR}|{v?.CropB}";
        if (!force && sig == _frameSig) return;
        _frameSig = sig;
        static void Place(Image im, (int x, int y, int w, int h) r, int rot, bool fh, bool fv)
        {
            double iw = rot is 90 or 270 ? r.h : r.w, ih = rot is 90 or 270 ? r.w : r.h;
            im.Width = iw; im.Height = ih;
            im.Clip = null;
            Canvas.SetLeft(im, r.x + (r.w - iw) / 2); Canvas.SetTop(im, r.y + (r.h - ih) / 2);
            im.RenderTransformOrigin = new Point(0.5, 0.5);
            if (rot == 0 && !fh && !fv) { im.RenderTransform = Transform.Identity; return; }
            var tg = new TransformGroup();
            tg.Children.Add(new RotateTransform(rot));                       // FF: transpose first
            tg.Children.Add(new ScaleTransform(fh ? -1 : 1, fv ? -1 : 1));   // then mirroring in output orientation
            im.RenderTransform = tg;
        }
        int rot = SegView.NormRot(v?.Rot ?? 0);
        bool identity = ClipFrame.Identity(v, sw, sh, W, H);
        double ang = SegView.NormAngle(v?.Angle ?? 0);
        if (!identity && v != null && (v.HasCrop || Math.Abs(ang) > 0.01))
        {
            // DD1: cropped / freely angled clip (same as FF ClipFrame.Graph): one matrix (rotate 90° → mirror → place → angle) + clip to the visible region
            var r = ClipFrame.Rect(sw, sh, W, H, v, mode);
            var vr = ClipFrame.VisRect(sw, sh, W, H, v, mode);
            double iw = rot is 90 or 270 ? r.h : r.w, ih = rot is 90 or 270 ? r.w : r.h;
            VideoImage.Width = iw; VideoImage.Height = ih;
            Canvas.SetLeft(VideoImage, 0); Canvas.SetTop(VideoImage, 0);
            VideoImage.RenderTransformOrigin = new Point(0, 0);
            var m = Matrix.Identity;
            m.Translate(-iw / 2, -ih / 2);
            m.Rotate(rot);
            m.Scale(v.FlipH ? -1 : 1, v.FlipV ? -1 : 1);
            m.Translate(r.x + r.w / 2.0, r.y + r.h / 2.0);
            var inv = m; inv.Invert();
            var local = new Rect(vr.x, vr.y, vr.w, vr.h);
            local.Transform(inv);
            VideoImage.Clip = v.HasCrop ? new RectangleGeometry(local) : null;
            if (Math.Abs(ang) > 0.01) m.RotateAt(ang, vr.x + vr.w / 2.0, vr.y + vr.h / 2.0);
            VideoImage.RenderTransform = new MatrixTransform(m);
        }
        else Place(VideoImage, identity ? (0, 0, (int)W, (int)H) : ClipFrame.Rect(sw, sh, W, H, v, mode), rot, v?.FlipH == true, v?.FlipV == true);
        if (mode == "blur" && !identity)
        {
            if (VideoBg.Effect == null)
            {
                VideoBg.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("Source") { Source = VideoImage });
                VideoBg.Effect = new System.Windows.Media.Effects.BlurEffect { KernelType = System.Windows.Media.Effects.KernelType.Gaussian, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance };
            }
            ((System.Windows.Media.Effects.BlurEffect)VideoBg.Effect).Radius = Math.Clamp(Math.Min(W, H) / 40, 4, 40) * 2.2;   // boxblur r:2 ≈
            Place(VideoBg, ClipFrame.Rect(sw, sh, W, H, new SegView { Rot = rot, FlipH = v?.FlipH == true, FlipV = v?.FlipV == true }, "crop"), rot, v?.FlipH == true, v?.FlipV == true);
            VideoBg.Visibility = Visibility.Visible;
        }
        else VideoBg.Visibility = Visibility.Collapsed;
    }

    /// While playing, move to the next clip when the end of a clip is reached
    double ClipBoundary(double t)
    {
        if (!MultiClip || !_playing || DateTime.UtcNow < _seekUntil || _curClip >= _clips.Count - 1) return t;
        var c = _clips[_curClip];
        if (t >= c.End - 0.6 * FrameT) { Seek(c.End); return _seekT; }
        return t;
    }

    // ================================================================ adding / order
    void PickAppendVideos()
    {
        var d = new OpenFileDialog { Filter = VideoFilter, Title = Loc.T("clips.append_title"), Multiselect = true };
        if (_src != null) d.InitialDirectory = Path.GetDirectoryName(_src);
        if (d.ShowDialog(this) == true) _ = AppendClips(d.FileNames);
    }

    /// Appends videos at the end. All in one undo step (no step if none could be added).
    async Task AppendClips(IEnumerable<string> paths)
    {
        if (!_loaded) { Toast(Loc.T("clips.open_first")); return; }
        var list = paths.ToList();
        int added = 0;
        var step = UndoStep(list.Count == 1 ? Loc.T("clips.added_one") : Loc.F("clips.added_many", list.Count));
        try
        {
            foreach (var p in list)
            {
                MediaInfo info;
                try { info = await FF.Probe(p); }
                catch (Exception ex) { Toast(Loc.F("clips.open_failed", ex.Message)); continue; }
                if (info.Duration <= 0.05) { Toast(Loc.F("clips.no_duration", Path.GetFileName(p))); continue; }
                if (_info.HasVideo && !info.HasVideo) { Toast(Loc.F("clips.no_picture", Path.GetFileName(p))); continue; }
                var c = new ClipRef { Path = p, Info = info, Off = Dur, TransKind = Transitions.Norm(AppSettings.Cur.DefaultTrans), TransDur = AppSettings.Cur.DefaultTransDur };
                _clips.Add(c);
                _segs.Add(new Seg(c.Off, c.End));
                added++;
                _ = LoadClipVisuals(c, _bgCts?.Token ?? CancellationToken.None);
            }
            if (added == 0) return;
            if (added != list.Count && step.Snap != null) step.Snap.Label = added == 1 ? Loc.T("clips.added_one") : Loc.F("clips.added_many", added);
            AfterClipsChanged();
            Toast(added == 1 ? Loc.T("clips.appended_one") : Loc.F("clips.appended_many", added));
        }
        finally { step.Dispose(); }
    }

    void MoveClip(int i, int dir)
    {
        int j = i + dir;
        if (j < 0 || j >= _clips.Count) return;
        PushUndo(dir < 0 ? Loc.F("clips.moved_earlier", i + 1) : Loc.F("clips.moved_later", i + 1));
        var order = _clips.ToList();
        (order[i], order[j]) = (order[j], order[i]);
        ReorderClips(order);
    }

    async void RemoveClip(int i)
    {
        if (_clips.Count <= 1) return;
        if (!await Ask(Loc.T("clips.remove_title"), Loc.F("clips.remove_text", Path.GetFileName(_clips[i].Path)), Loc.T("clips.remove_btn"), Loc.T("common.cancel"))) return;
        PushUndo(Loc.F("clips.removed_undo", Path.GetFileName(_clips[i].Path)));
        var order = _clips.ToList();
        order.RemoveAt(i);
        ReorderClips(order);
    }

    /// Puts the clips in a new order (move, insert, remove); every segment, subtitle line and layer goes with its own clip.
    /// Layers via SyncLayerLinks in RefreshAll (clip + in-clip second anchor); a removed clip's layer stays short at the start of the next clip.
    void ReorderClips(List<ClipRef> order)
    {
        if (_playing) Pause();
        var oldOff = _clips.ToDictionary(c => c, c => c.Off);
        var oldClips = _clips.ToList();
        var pieces = new List<(ClipRef c, Seg s)>();
        foreach (var s in _segs)
            foreach (var c in _clips)
            {
                double a = Math.Max(s.Start, c.Off), b = Math.Min(s.End, c.End);
                if (b - a > 1e-3) pieces.Add((c, s.With(a, b)));
            }
        // a subtitle line's clip: the clip its start falls in (before the video → first, past the end → last clip; same as cutline-cli)
        ClipRef SubClip(SubCue q)
        {
            double t = q.Start + _subOffset;
            for (int i = oldClips.Count - 1; i > 0; i--) if (t >= oldClips[i].Off - 1e-6) return oldClips[i];
            return oldClips.Count > 0 ? oldClips[0] : null;
        }
        var subOwner = _subs.Select(q => (q, c: SubClip(q))).ToList();
        // keep the playhead on the same content
        var posClip = _clips.Count > 0 ? _clips[ClipAt(_pos)] : null;
        double posLocal = posClip != null ? _pos - posClip.Off : 0;

        double off = 0;
        foreach (var c in order) { c.Off = off; off += c.Dur; }
        var segs = new List<Seg>();
        foreach (var c in order)
            foreach (var (pc, s) in pieces.Where(x => x.c == c).OrderBy(x => x.s.Start))
                segs.Add(s.With(s.Start - oldOff[pc] + c.Off, s.End - oldOff[pc] + c.Off));

        // subtitles (in source time) go with their clips; a removed clip's lines are dropped (undo brings them back)
        int dropped = 0;
        if (_subs.Count > 0)
        {
            var kept = new List<SubCue>();
            foreach (var (q, c) in subOwner)
            {
                if (c == null || !order.Contains(c)) { dropped++; continue; }
                double d = c.Off - oldOff[c];
                q.Start += d; q.End += d;
                kept.Add(q);
            }
            _subs.Clear();
            foreach (var q in kept.OrderBy(x => x.Start)) _subs.Add(q);
            BuildSubTab(); SyncSubTimeline();
        }
        _clips = order;
        _segs = segs;
        _sel = -1; _in = _out = null;
        _curClip = -1;
        AfterClipsChanged();
        if (dropped > 0) _linkNote = (_linkNote != null ? _linkNote + " · " : "") + Loc.F(dropped == 1 ? "clips.subs_dropped_one" : "clips.subs_dropped", dropped);
        Seek(posClip != null && order.Contains(posClip) ? posClip.Off + Math.Clamp(posLocal, 0, posClip.Dur - 0.001) : segs.Count > 0 ? segs[0].Start : 0);
    }

    void AfterClipsChanged()
    {
        TL.Duration = Dur;
        TL.ClampView();
        ComposeClipStrip();
        ClipsListChanged();
        RefreshAll();
        UpdateMusicBar();
        UpdateExportNote();
        if (_curClip < 0 || _curClip >= _clips.Count) { _curClip = 0; SwitchClip(ClipAt(_pos)); Seek(_pos); }
    }

    // ================================================================ timeline visuals
    async Task LoadClipVisuals(ClipRef c, CancellationToken ct)
    {
        try
        {
            if (c.Info.HasVideo)
            {
                var (imgs, interval) = await Task.Run(() => FF.Thumbs(c.Path, c.Dur, ct), ct);
                if (ct.IsCancellationRequested) return;
                c.Thumbs = imgs; c.ThumbInterval = interval;
            }
            if (c.Info.HasAudio)
            {
                c.Peaks = await Task.Run(() => FF.Peaks(c.Path, 100, ct), ct);
                if (ct.IsCancellationRequested) return;
            }
            ComposeClipStrip();
        }
        catch { }
    }

    /// Combines the clips' thumbnails and waveforms into one strip
    void ComposeClipStrip()
    {
        if (!MultiClip)
        {
            TL.ThumbSets = null; TL.ClipBounds = null; TL.TransMarks = null;
            var c0 = _clips.Count > 0 ? _clips[0] : null;
            if (c0 != null && c0.Peaks != null) { TL.Peaks = c0.Peaks; TL.PeakNorm = 0.9 / Math.Max(0.05, c0.Peaks.Length > 0 ? c0.Peaks.Max() : 1); }
            if (c0 != null && c0.Thumbs != null) { TL.Thumbs = c0.Thumbs; TL.ThumbInterval = c0.ThumbInterval; }
            TL.Refresh();
            return;
        }
        TL.ThumbSets = _clips.Where(c => c.Thumbs != null && c.Thumbs.Count > 0).Select(c => (c.Off, c.Dur, c.Thumbs, c.ThumbInterval)).ToList();
        TL.ClipBounds = _clips.Skip(1).Select(c => c.Off).ToList();
        UpdateTransMarks();
        int total = (int)Math.Ceiling(Dur * 100) + 1;
        var pk = new float[total];
        bool any = false;
        foreach (var c in _clips)
        {
            if (c.Peaks == null) continue;
            any = true;
            int o = (int)Math.Round(c.Off * 100);
            int len = Math.Min(c.Peaks.Length, Math.Min(total - o, (int)Math.Round(c.Dur * 100)));
            if (len > 0 && o >= 0) Array.Copy(c.Peaks, 0, pk, o, len);
        }
        TL.Peaks = any ? pk : null;
        TL.PeaksPerSec = 100;
        if (any) TL.PeakNorm = 0.9 / Math.Max(0.05, pk.Max());
        TL.Loading = false;
        TL.Refresh();
    }

    // ================================================================ inserting at the playhead (split if inside a clip)
    /// Inserts videos into the main track at the playhead (t: source time). If the point is inside a clip, the clip is split
    /// (its second half becomes a new copy of the same file) and the new videos go in between; at a clip boundary, before / after it.
    /// Layers and subtitles move with their content. One undo step.
    /// The inserted clips become selected (Clip settings in the right panel), the playhead goes to the start of the new clip (doesn't jump to the beginning),
    /// in / out marks are kept (those after the insert point shift by the inserted duration). Returns: the inserted clips.
    async Task<List<ClipRef>> InsertClipsAt(List<string> paths, double t, string label = null)
    {
        double totBefore = _loaded ? OutTotal : 0, oIns = _loaded ? SrcToOut(t) : 0;
        double? inO = _loaded && _in.HasValue ? SrcToOut(_in.Value) : null, outO = _loaded && _out.HasValue ? SrcToOut(_out.Value) : null;
        var news = await InsertClipsAtCore(paths, t, label);
        if (news == null || news.Count == 0 || !_loaded) return news ?? new();
        // in / out: shift by the inserted duration (if after the insert point)
        double added = OutTotal - totBefore;
        double? Shift(double? o) => o.HasValue ? OutToSrc(o.Value >= oIns - 1e-6 ? o.Value + added : o.Value) : null;
        _in = Shift(inO); _out = Shift(outO);
        if (_in.HasValue && _out.HasValue && _out <= _in) _in = _out = null;
        // the new clip's segments are selected (to adjust speed / volume right away)
        double a = news.Min(c => c.Off), b = news.Max(c => c.End);
        var idx = Enumerable.Range(0, _segs.Count).Where(i => _segs[i].Start >= a - 1e-6 && _segs[i].End <= b + 1e-6).ToList();
        if (idx.Count > 0) SelectSegs(idx, idx[0]); else RefreshAll();
        return news;
    }

    async Task<List<ClipRef>> InsertClipsAtCore(List<string> paths, double t, string label)
    {
        paths = paths.Where(File.Exists).ToList();
        if (paths.Count == 0) return null;
        if (!_loaded) { if (paths.Count > 1) _pendingAppend = paths.Skip(1).ToList(); OpenFile(paths[0]); return null; }
        if (MainLocked) { Toast(Loc.T("clips.insert_locked")); return null; }
        using var step = UndoStep(label ?? (paths.Count == 1 ? Loc.T("clips.added_one") : Loc.F("clips.added_many", paths.Count)));
        int ci = ClipAt(Math.Clamp(t, 0, Math.Max(0, Dur - 1e-3)));
        var c = _clips[ci];
        double eps = Math.Max(FrameT * 0.5, 1e-3);
        // does c have kept content before / after this point (only the part inside c counts)
        bool before = _segs.Any(s => s.End > c.Off + 1e-6 && s.Start < c.End - 1e-6 && Math.Max(s.Start, c.Off) < t - eps);
        bool after = _segs.Any(s => s.End > c.Off + 1e-6 && s.Start < c.End - 1e-6 && Math.Min(s.End, c.End) > t + eps);
        if (!before || !after)
        {
            int index = !before ? ci : ci + 1;
            int n0 = _clips.Count;
            await InsertClips(paths, index);
            if (_clips.Count <= n0) return null;
            var ins = _clips.Skip(index).Take(_clips.Count - n0).ToList();
            Seek(_clips[index].Off);
            Toast(index >= n0 ? (ins.Count == 1 ? Loc.T("clips.appended_one") : Loc.F("clips.appended_many", ins.Count))
                : ins.Count == 1 ? Loc.F("clips.inserted_one_at", index + 1) : Loc.F("clips.inserted_many_at", ins.Count, index + 1));
            return ins;
        }
        // split: the new videos + a second copy of c from the same file (D) are appended, then ordered after c
        int before0 = _clips.Count;
        await AppendClips(paths.Append(c.Path));
        int added = _clips.Count - before0;
        var D = added > 0 ? _clips[^1] : null;
        bool isCopy = D != null && string.Equals(D.Path, c.Path, StringComparison.OrdinalIgnoreCase);
        if (!isCopy || added < 2)
        {
            // the copy couldn't be opened or no new video was added: drop the copy, put the added ones after the clip
            if (isCopy) { _clips.Remove(D); _segs.RemoveAll(s => s.Start >= D.Off - 1e-6); AfterClipsChanged(); }
            var fresh = _clips.Skip(before0).ToList();
            if (fresh.Count == 0) return null;
            var ord = _clips.Take(ci + 1).Concat(fresh).Concat(_clips.Skip(ci + 1).Take(before0 - ci - 1)).ToList();
            ReorderClips(ord);
            Seek(fresh[0].Off);
            return fresh;
        }
        D.TransKind = "none";   // continuation of the same video: no transition
        var news = _clips.Skip(before0).Take(added - 1).ToList();
        // instead of D's full segment, c's segments after the point (with their settings) move to D
        _segs.RemoveAll(s => s.Start >= D.Off - 1e-6);
        double shift = D.Off - c.Off;
        var keep = new List<Seg>(); var moved = new List<Seg>();
        foreach (var s in _segs)
        {
            if (s.End <= t + 1e-6 || s.Start >= c.End - 1e-6) { keep.Add(s); continue; }
            if (s.Start < t - 1e-6) keep.Add(s.With(s.Start, t));                              // c's part before the point
            double a = Math.Max(s.Start, t), b = Math.Min(s.End, c.End);
            if (b - a > 1e-3) moved.Add(s.With(a + shift, b + shift));                         // to D
            if (s.End > c.End + 1e-6) keep.Add(s.With(Math.Max(s.Start, c.End), s.End));        // the part spilling into later clips
        }
        _segs = keep.Concat(moved).OrderBy(s => s.Start).ToList();
        // subtitles: lines starting after the point go with D
        foreach (var q in _subs)
        {
            double qs = q.Start + _subOffset;
            if (qs >= t - 1e-6 && qs < c.End - 1e-6) { q.Start += shift; q.End += shift; }
        }
        // 1) intermediate order: D right after c, the new videos at the end → output time of the old content doesn't change.
        //    Layers aren't shifted in this step (_undoMute: SyncLayerLinks only updates the base); then they are re-anchored from this order,
        //    so layers after the point get linked to D.
        var rest = _clips.Skip(ci + 1).Take(before0 - ci - 1).ToList();
        var order1 = _clips.Take(ci + 1).Append(D).Concat(rest).Concat(news).ToList();
        _undoMute++;
        try { ReorderClips(order1); }
        finally { _undoMute--; }
        foreach (var L in _layers) L.Link = null;
        _linkBase = LinkBaseNow();
        // 2) final order: the new videos between c and D; layers / subtitles of D and after move with their content
        var order = _clips.Take(ci + 1).Concat(news).Append(D).Concat(rest).ToList();
        ReorderClips(order);
        Seek(news[0].Off);
        Toast(news.Count == 1 ? Loc.F("clips.inserted_split_one", Path.GetFileName(news[0].Path)) : Loc.F("clips.inserted_split_many", news.Count));
        return news;
    }
}
