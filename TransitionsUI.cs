using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace VideoEditor;

/// Scene transitions between joined clips: selection (the library's Transitions tab, the boundary on the timeline, the gallery) and preview.
/// The preview shows a small copy of the export frames (prepared in the background).
public partial class MainWindow
{
    TransitionVisual _transVis;
    sealed class TransCache { public string Key; public VideoEditor.Transitions.Plan Plan; public List<BitmapSource> Frames; }
    readonly Dictionary<ClipRef, TransCache> _transCache = new();
    readonly DispatcherTimer _transTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    CancellationTokenSource _transCts;
    bool _transBusy;

    void InitTransitions()
    {
        // in the video's container (VideoHost), above the video: rotation / mirroring, color (ColorEffect), stabilization zoom and crop
        // apply to the transition frames just as to the video (export order; consistency-8). Layers and subtitles stay on top.
        _transVis = new TransitionVisual();
        VideoHost.Children.Add(_transVis);
        _transTimer.Tick += async (s, e) => { _transTimer.Stop(); await RenderTransPreviews(); };
        _galTimer.Tick += (s, e) => GalleryTick();
        // UX round 2: a single gallery: the marker at a boundary opens the library's Transitions tab for that boundary (big gallery only from old shortcuts)
        TL.TransClick += ci => { if (ci > 0 && ci < _clips.Count) ShowTransitionsFor(ci); };
    }

    double TransFps => _info?.Fps > 0 ? _info.Fps : 30;

    /// Cache key: everything that changes the rendered frames (cuts, speed, reverse, clips, LUT, effect). Color, rotation and crop
    /// don't change the frames (they are applied in VideoHost together with the video).
    string TransKey(VideoEditor.Transitions.Plan pl) => pl.Clip < 1 || pl.Clip >= _clips.Count ? "" :   // invalid if the clip list changed meanwhile (after an await)
        $"{pl.Kind}|{pl.Na}|{pl.Cut:0.###}|{_clips[pl.Clip - 1].Path}|{_clips[pl.Clip].Path}|{_g.Speed}|{_lut}|{_fxKey}{_fxK:0.##}|{_clipFill}|{string.Join(",", _segs.Select(x => $"{x.Start:0.##}-{x.End:0.##}{x.Speed}{(x.Reverse ? "r" : "")}{ViewKey(x.View)}"))}";

    static string ViewKey(SegView v) => v == null ? "" : $"v{v.Fill}{v.Zoom:0.###}{v.X:0.###}{v.Y:0.###}{v.Rot}{(v.FlipH ? "h" : "")}{(v.FlipV ? "v" : "")}a{v.Angle:0.##}c{v.CropL:0.###},{v.CropT:0.###},{v.CropR:0.###},{v.CropB:0.###}";

    List<VideoEditor.Transitions.Plan> TransPlans() => MultiClip ? VideoEditor.Transitions.Plans(_clips, _segs, _g, TransFps) : new();

    /// Every frame: if the playhead is inside a transition, show its prepared frame
    void UpdateTransitionPreview(double t)
    {
        if (_transVis == null) return;
        ImageSource frame = null;
        if (MultiClip)
        {
            double ot = SrcToOut(t);
            foreach (var pl in TransPlans())
            {
                double s0 = Math.Round(pl.Start * pl.Fps) / pl.Fps, q = 0.25 / pl.Fps;
                if (ot < s0 - q || ot >= s0 + pl.Dur - q) continue;
                var c = _clips[pl.Clip];
                if (_transCache.TryGetValue(c, out var tc) && tc.Key == TransKey(pl) && tc.Frames?.Count > 0)
                {
                    // as on export: the transition start is on the frame grid, the frame snaps to the nearest main frame (FF.BuildExport transition overlay)
                    frame = tc.Frames[Math.Clamp((int)Math.Round((ot - s0) * pl.Fps), 0, tc.Frames.Count - 1)];
                }
                else ScheduleTransPreview();
                break;
            }
        }
        if (!ReferenceEquals(frame, _transVis.Frame)) { _transVis.Frame = frame; _transVis.InvalidateVisual(); }
    }

    void ScheduleTransPreview()
    {
        if (_transBusy || _transTimer.IsEnabled) return;
        _transTimer.Start();
    }

    /// Prepares missing / stale transition previews one by one
    async Task RenderTransPreviews()
    {
        if (!_loaded || !MultiClip || _transBusy) return;
        _transBusy = true;
        _transCts = new CancellationTokenSource();
        try
        {
            foreach (var k in _transCache.Keys.Where(c => !_clips.Contains(c) || VideoEditor.Transitions.IsNone(c.TransKind)).ToList()) _transCache.Remove(k);
            // preview size: the main video's unrotated full frame, long side at most 640 (fills VideoHost)
            double vw = _info.Width > 0 ? _info.Width : OW, vh = _info.Height > 0 ? _info.Height : OH;
            double s = Math.Min(1, 640 / Math.Max(vw, vh));
            int pw = Math.Max(2, (int)Math.Round(vw * s / 2) * 2), ph = Math.Max(2, (int)Math.Round(vh * s / 2) * 2);
            foreach (var pl in TransPlans())
            {
                var c = _clips[pl.Clip];
                string key = TransKey(pl);
                if (_transCache.TryGetValue(c, out var tc) && tc.Key == key) continue;
                var es = CurrentEdit(); es.Clips = _clips.ToList();
                try
                {
                    var frames = await VideoEditor.Transitions.PreviewFrames(_src, _info, es, pl, pw, ph, _transCts.Token, FFPlayer.MatrixOf(_info));
                    _transCache[c] = new TransCache { Key = key, Plan = pl, Frames = frames };
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { Toast(Loc.F("trans.preview_failed", ex.Message)); _transCache[c] = new TransCache { Key = key, Plan = pl, Frames = new() }; }
                if (key != TransKey(pl)) break;   // changed meanwhile: replan
            }
        }
        finally { _transBusy = false; }
        UpdateTransitionPreview(_pos);
    }

    void TransitionsChanged(ClipRef c)
    {
        _transCts?.Cancel();
        UpdateTransMarks();
        UpdateExportNote();
        UpdateTitle();
        ScheduleTransPreview();
        // seek to just before the transition so it's seen right away (leave alone while playing)
        if (!_playing && !VideoEditor.Transitions.IsNone(c.TransKind))
            Seek(Math.Max(0, OutToSrc(Math.Max(0, SrcToOut(c.Off) - c.TransDur / 2 - 0.4))));
    }
}
