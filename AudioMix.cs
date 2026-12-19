namespace VideoEditor;

/// Time-dependent audio gain: a polyline (point list, linear in between). Two points at the same time = a step (the right one applies).
/// The preview player (FFPlayer.GainMap) applies it while writing audio samples, by THE SAMPLE's own time: no lag at segment boundaries (audio-4).
/// Immutable: while the audio thread reads, the UI builds a new one (atomic assignment).
public sealed class GainMap
{
    readonly double[] _t;
    readonly float[] _g;
    public int Count => _t.Length;

    public GainMap(IEnumerable<(double t, double g)> pts)
    {
        var l = pts.Where(p => !double.IsNaN(p.t) && !double.IsNaN(p.g)).ToList();
        // stable sort (order of points at the same time is kept: step)
        l = l.Select((p, i) => (p, i)).OrderBy(x => x.p.t).ThenBy(x => x.i).Select(x => x.p).ToList();
        _t = l.Select(p => p.t).ToArray();
        _g = l.Select(p => (float)Math.Clamp(p.g, 0, 4)).ToArray();
    }

    public static GainMap Const(double g) => new(new[] { (0.0, g) });

    /// Product of two maps (sampled at all points of both maps; UX round 2: music ducking × music fade in / out)
    public static GainMap Mul(GainMap a, GainMap b)
    {
        if (a == null) return b;
        if (b == null) return a;
        var ts = a._t.Concat(b._t).Distinct().OrderBy(t => t).ToList();
        var pts = new List<(double, double)>();
        foreach (var t in ts) { pts.Add((t, a.At(t - 1e-9) * b.At(t - 1e-9))); pts.Add((t, a.At(t) * b.At(t))); }
        return new GainMap(pts);
    }

    /// Gain at time t (first value before the first point, last value after the last)
    public float At(double t)
    {
        int n = _t.Length;
        if (n == 0) return 1f;
        if (t < _t[0]) return _g[0];
        if (t >= _t[n - 1]) return _g[n - 1];
        // _t[lo] <= t < _t[hi] (for points at the same time, the right one: step)
        int lo = 0, hi = n - 1;
        while (hi - lo > 1) { int m = (lo + hi) >> 1; if (_t[m] <= t) lo = m; else hi = m; }
        double dt = _t[hi] - _t[lo];
        if (dt <= 1e-12) return _g[hi];
        return (float)(_g[lo] + (_g[hi] - _g[lo]) * ((t - _t[lo]) / dt));
    }
}

/// Audio rules for the main track, layers and music: preview (MainWindow) and export (FF.BuildExport) use THE SAME computation.
public static class AudioMix
{
    /// Short smoothing at segment edges on a discontinuous cut (content jumps) to prevent clicks (s, output time)
    public const double Declick = 0.012;
    /// Audio dip duration at a clip boundary with a transition: min(TransMax, transition / 2) on each side (audio-20)
    public const double TransMax = 0.3;
    public const double MaxGain = 3;

    /// Splits segments at clip boundaries (as on export). clips null or a single clip: returned as is, clipOf all 0.
    public static List<Seg> SplitAtClips(List<Seg> segs, IList<ClipRef> clips, out List<int> clipOf)
    {
        clipOf = new List<int>();
        if (clips == null || clips.Count < 2) { clipOf.AddRange(segs.Select(_ => 0)); return segs; }
        var sp = new List<Seg>();
        foreach (var s in segs)
            for (int c = 0; c < clips.Count; c++)
            {
                double a0 = Math.Max(s.Start, clips[c].Off), b0 = Math.Min(s.End, clips[c].End);
                if (b0 - a0 > 1e-3) { sp.Add(s.With(a0, b0)); clipOf.Add(c); }   // With: the audio fade in / out of the cut side is dropped
            }
        return sp;
    }

    /// Duration of the transition into the clip (s; 0 if none). Same bounds as Transitions.Plans (0.2–3).
    public static double TransInto(IList<ClipRef> clips, int c) =>
        clips == null || c <= 0 || c >= clips.Count || Transitions.IsNone(clips[c].TransKind) ? 0 : Math.Clamp(clips[c].TransDur, 0.2, 3);

    /// How long each segment's audio is smoothed at start / end (output s). segs: output of SplitAtClips.
    /// Clip boundary with a transition: min(0.3, transition/2) dip on each side. Discontinuous cut (removed part, other clip, reverse): 12 ms.
    /// No smoothing between adjacent (split) segments. Start / end of the video: the fade in / out (FadeIn / FadeOut) is separate.
    public static (double fin, double fout)[] Edges(List<Seg> segs, IList<int> clipOf, IList<ClipRef> clips, Look g)
    {
        int n = segs.Count;
        var r = new (double fin, double fout)[n];
        for (int i = 1; i < n; i++)
        {
            Seg p = segs[i - 1], s = segs[i];
            int cp = clipOf != null && i - 1 < clipOf.Count ? clipOf[i - 1] : 0, cs = clipOf != null && i < clipOf.Count ? clipOf[i] : 0;
            double x;
            double tr = cs != cp ? TransInto(clips, cs) : 0;
            if (tr > 0) x = Math.Min(TransMax, tr / 2);
            else if (cs != cp || Math.Abs(s.Start - p.End) > 1e-3 || p.Reverse || s.Reverse) x = Declick;
            else continue;
            r[i - 1].fout = Math.Max(r[i - 1].fout, x);
            r[i].fin = Math.Max(r[i].fin, x);
        }
        for (int i = 0; i < n; i++)
        {
            double len = segs[i].Len / SegOps.SpeedOf(segs[i], g), lim = Math.Max(0, len / 3);
            r[i].fin = Math.Min(r[i].fin, lim); r[i].fout = Math.Min(r[i].fout, lim);
            // UX round 2: the segment's own audio fade in / out (at most half the length)
            if (segs[i].AFadeIn > 0) r[i].fin = Math.Max(r[i].fin, Math.Min(segs[i].AFadeIn, len / 2));
            if (segs[i].AFadeOut > 0) r[i].fout = Math.Max(r[i].fout, Math.Min(segs[i].AFadeOut, len / 2));
        }
        return r;
    }

    /// UX round 2: music fade in / out map (output s): [a, b) visible range; linear like the export afade
    public static GainMap MusicFadeMap(double a, double b, double fadeIn, double fadeOut)
    {
        double span = Math.Max(0.01, b - a), fi = Math.Min(Math.Max(0, fadeIn), span), fo = Math.Min(Math.Max(0, fadeOut), span);
        var pts = new List<(double, double)> { (a, fi > 0 ? 0 : 1) };
        if (fi > 0) pts.Add((a + fi, 1));
        if (fo > 0) { pts.Add((Math.Max(a, b - fo), 1)); pts.Add((b, 0)); }
        return new GainMap(pts);
    }

    /// Fade factor (at an output second): fade in / out (linear like the export afade)
    public static double Fade(double o, double tot, double fadeIn, double fadeOut)
    {
        double k = 1;
        if (fadeIn > 0) k = Math.Min(k, Math.Clamp(o / fadeIn, 0, 1));
        if (fadeOut > 0) k = Math.Min(k, Math.Clamp((tot - o) / fadeOut, 0, 1));
        return k;
    }

    /// Effective volume of a segment (0 if muted; 300% limit)
    public static double SegGain(Seg s, Look g) => Math.Clamp(s.Eff(g).Volume, 0, MaxGain);

    /// Main-track preview gain at a SOURCE second (clips end to end): segment volume × edge smoothing × fade in/out.
    /// 0 in removed ranges (so cut audio isn't heard while playback jumps over them). segs: output of SplitAtClips.
    public static GainMap MainMap(List<Seg> segs, IList<int> clipOf, IList<ClipRef> clips, Look g, double fadeIn, double fadeOut)
    {
        var pts = new List<(double, double)>();
        if (segs.Count == 0) return GainMap.Const(1);
        var edges = Edges(segs, clipOf, clips, g);
        double tot = SegOps.OutTotal(segs, g), acc = 0;
        for (int i = 0; i < segs.Count; i++)
        {
            var s = segs[i];
            double sp = SegOps.SpeedOf(s, g), oA = acc, oB = acc + s.Len / sp, v = SegGain(s, g);
            var (fin, fout) = edges[i];
            var os = new List<double> { oA, oB };
            void Add(double o) { if (o > oA && o < oB) os.Add(o); }
            Add(oA + fin); Add(oB - fout);
            if (fadeIn > 0) { Add(fadeIn); for (double o = 0.1; o < fadeIn; o += 0.1) Add(o); }
            if (fadeOut > 0) { Add(tot - fadeOut); for (double o = tot - fadeOut + 0.1; o < tot; o += 0.1) Add(o); }
            os.Sort();
            double Gain(double o)
            {
                double e = 1;
                if (fin > 0) e = Math.Min(e, Math.Clamp((o - oA) / fin, 0, 1));
                if (fout > 0) e = Math.Min(e, Math.Clamp((oB - o) / fout, 0, 1));
                return v * e * Fade(o, tot, fadeIn, fadeOut);
            }
            // if content was removed between this and the previous segment: silent there
            if (i > 0 && s.Start - segs[i - 1].End > 2e-6) { pts.Add((segs[i - 1].End + 1e-6, 0)); pts.Add((s.Start - 1e-6, 0)); }
            foreach (var o in os) pts.Add((s.Start + (o - oA) * sp, Gain(o)));
            acc = oB;
        }
        // before the first / after the last segment (removed head / tail): silent
        if (segs[0].Start > 2e-6) { pts.Insert(0, (segs[0].Start - 1e-6, 0)); pts.Insert(0, (0, 0)); }
        pts.Add((segs[^1].End + 1e-6, 0));
        return new GainMap(pts);
    }

    /// Fades only, in output seconds (for layers and music; the volume is in the player's Volume, live)
    public static GainMap FadeMap(double tot, double fadeIn, double fadeOut)
    {
        if (fadeIn <= 0 && fadeOut <= 0) return null;
        var pts = new List<(double, double)>();
        if (fadeIn > 0) { pts.Add((0, 0)); pts.Add((fadeIn, Fade(fadeIn, tot, fadeIn, fadeOut))); }
        if (fadeOut > 0) { double a = Math.Max(0, tot - fadeOut); pts.Add((a, Fade(a, tot, fadeIn, fadeOut))); pts.Add((tot, 0)); }
        return new GainMap(pts);
    }

    /// "Duck music under speech" preview: approximation of the export sidechaincompress (threshold 0.035, ratio 9, attack 15 ms, release 380 ms),
    /// music gain × fade at an OUTPUT second. peaks: main-track peak values in source time (pps per second; clips end to end),
    /// mainGain: main audio gain at that source time (segment volume, mute). Peak → RMS ≈ peak / 2.
    public static GainMap DuckMap(float[] peaks, double pps, List<Seg> segs, Look g, Func<double, double> mainGain, double fadeIn, double fadeOut)
    {
        double tot = SegOps.OutTotal(segs, g);
        if (peaks == null || peaks.Length == 0 || tot <= 0) return FadeMap(tot, fadeIn, fadeOut);
        double step = tot > 1800 ? 0.05 : 0.02;
        const double thr = 0.035, ratio = 9;
        double ka = 1 - Math.Exp(-step / 0.015), kr = 1 - Math.Exp(-step / 0.38);
        var pts = new List<(double, double)>();
        double env = 0, acc = 0, lastG = -1, prevO = 0;
        bool skipped = false;
        int si = 0;
        for (double o = 0; o <= tot + 1e-9; o += step)
        {
            while (si < segs.Count - 1 && o >= acc + segs[si].Len / SegOps.SpeedOf(segs[si], g)) { acc += segs[si].Len / SegOps.SpeedOf(segs[si], g); si++; }
            var s = segs[si]; double sp = SegOps.SpeedOf(s, g);
            double a = s.Start + (o - acc) * sp, b = a + step * sp;
            int ia = Math.Clamp((int)(a * pps), 0, peaks.Length - 1), ib = Math.Clamp((int)Math.Ceiling(b * pps), ia + 1, peaks.Length);
            float m = 0;
            for (int i = ia; i < ib; i++) if (peaks[i] > m) m = peaks[i];
            double lvl = m * 0.5 * mainGain(a);
            env += (lvl - env) * (lvl > env ? ka : kr);
            double gain = env > thr ? Math.Pow(thr / env, 1 - 1 / ratio) : 1;
            gain *= Fade(o, tot, fadeIn, fadeOut);
            // skip intermediate points with the same value (keeps the map small); on a change the plateau's last point is written too
            if (Math.Abs(gain - lastG) > 0.004 || o + step > tot)
            {
                if (skipped) pts.Add((prevO, lastG));
                pts.Add((o, gain)); lastG = gain; skipped = false;
            }
            else skipped = true;
            prevO = o;
        }
        return new GainMap(pts);
    }
}
