using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VideoEditor;

/// Editing tools shared by the app and cutline-cli: silence detection, beat detection, speed ramp, subtitle grouping.
/// UI independent (uses no WPF controls).
public static class SmartTools
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ================================================================ silence
    /// Silent ranges in a file (the file's own seconds)
    public static List<(double a, double b)> DetectSilence(string path, double db = -35, double minDur = 0.6)
    {
        var res = new List<(double, double)>();
        var psi = new ProcessStartInfo(FF.FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var x in new[] { "-hide_banner", "-nostats", "-i", path, "-vn", "-af", $"silencedetect=n={db.ToString("0.#", Inv)}dB:d={minDur.ToString("0.###", Inv)}", "-f", "null", "-" }) psi.ArgumentList.Add(x);
        using var p = Process.Start(psi);
        _ = p.StandardOutput.ReadToEndAsync();
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        double? s = null;
        foreach (Match m in Regex.Matches(err, @"silence_(start|end): (-?[\d.]+)"))
        {
            double v = double.Parse(m.Groups[2].Value, Inv);
            if (m.Groups[1].Value == "start") s = Math.Max(0, v);
            else if (s != null) { res.Add((s.Value, v)); s = null; }
        }
        return res;
    }

    /// Silences to cut in the edit (combined source time). pad: margin left at the start/end of speech.
    public static List<(double a, double b)> SilenceCuts(IEnumerable<ClipRef> clips, double db = -35, double minDur = 0.6, double pad = 0.12)
    {
        var ranges = new List<(double a, double b)>();
        foreach (var c in clips.Where(c => c.Info?.HasAudio == true))
            foreach (var (a, b) in DetectSilence(c.Path, db, minDur)) ranges.Add((c.Off + a, c.Off + Math.Min(b, c.Dur)));
        return ranges.Select(r => (a: r.a + pad, b: r.b - pad)).Where(r => r.b - r.a > 0.2).ToList();
    }

    // ================================================================ beats
    /// Simple beat finder: energy rise (onset) in short windows, above the local mean and at least minGap s apart.
    /// Returned times are the file's own seconds.
    public static List<double> DetectBeats(string path, double minGap = 0.25)
    {
        const int sr = 11025, hop = 256;
        var psi = new ProcessStartInfo(FF.FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var x in new[] { "-hide_banner", "-loglevel", "error", "-i", path, "-vn", "-ac", "1", "-ar", sr.ToString(), "-f", "s16le", "pipe:1" }) psi.ArgumentList.Add(x);
        using var p = Process.Start(psi);
        _ = p.StandardError.ReadToEndAsync();
        var ms = new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(ms);
        p.WaitForExit();
        var buf = ms.ToArray();
        int n = buf.Length / 2;
        int frames = n / hop;
        if (frames < 8) return new();
        var energy = new double[frames];
        for (int f = 0; f < frames; f++)
        {
            double e = 0;
            for (int i = 0; i < hop; i++) { short v = (short)(buf[(f * hop + i) * 2] | (buf[(f * hop + i) * 2 + 1] << 8)); e += v * (double)v; }
            energy[f] = Math.Log10(1 + e / hop);
        }
        var flux = new double[frames];
        for (int f = 1; f < frames; f++) flux[f] = Math.Max(0, energy[f] - energy[f - 1]);
        int win = (int)(0.5 * sr / hop);
        var beats = new List<double>();
        double last = -1;
        for (int f = 1; f < frames - 1; f++)
        {
            int a = Math.Max(0, f - win), b = Math.Min(frames - 1, f + win);
            double mean = 0; for (int k = a; k <= b; k++) mean += flux[k]; mean /= (b - a + 1);
            if (flux[f] > mean * 1.8 + 0.02 && flux[f] >= flux[f - 1] && flux[f] >= flux[f + 1])
            {
                double t = f * hop / (double)sr;
                if (t - last >= minGap) { beats.Add(t); last = t; }
            }
        }
        return beats;
    }

    // ================================================================ speed ramp
    public static readonly (string key, string name, Func<double, double> f)[] Ramps =
    {
        ("hero", Loc.T("tl.ramp.hero"), u => 1 - 0.72 * Math.Sin(Math.PI * u)),
        ("montage", Loc.T("tl.ramp.montage"), u => 0.6 + 2.4 * Math.Sin(Math.PI * u)),
        ("speedup", Loc.T("tl.ramp.speedup"), u => 1 + 2 * u * u),
        ("slowdown", Loc.T("tl.ramp.slowdown"), u => 2 - 1.6 * Math.Sqrt(u)),
        ("bullet", Loc.T("tl.ramp.bullet"), u => 2.5 - 2.25 * Math.Sin(Math.PI * u)),
    };

    /// Splits the part into N sub-parts and gives each a speed along the curve. Null if the part is too short.
    public static List<Seg> Ramp(Seg s, string key, int n = 12)
    {
        var r = Ramps.FirstOrDefault(x => x.key == key);
        if (r.f == null) throw new ArgumentException("Unknown ramp: " + key);
        if (s.Len < 0.3) return null;
        var parts = new List<Seg>();
        for (int i = 0; i < n; i++)
        {
            double a = s.Start + s.Len * i / n, b = s.Start + s.Len * (i + 1) / n;
            var p = s.With(a, b);
            p.Speed = Math.Round(Math.Clamp(r.f((i + 0.5) / n), 0.15, 8), 3);
            parts.Add(p);
        }
        return parts;
    }

    // ================================================================ subtitle grouping
    /// Splits Whisper words (OUTPUT time) into subtitle lines. outToSrc: output → source time.
    /// shortCues: TikTok style 1-3 words; otherwise sentence by sentence.
    public static List<SubCue> GroupWords(IEnumerable<(string w, double s, double e)> words, bool shortCues, Func<double, double> outToSrc, double subOffset)
    {
        var cues = new List<SubCue>();
        var cur = new List<(string w, double s, double e)>();
        void Flush()
        {
            if (cur.Count == 0) return;
            double a = cur[0].s, b = Math.Max(cur[^1].e, a + 0.35);
            cues.Add(new SubCue { Start = outToSrc(a) - subOffset, End = outToSrc(b) - subOffset, Text = string.Join(" ", cur.Select(x => x.w)).Trim() });
            cur.Clear();
        }
        foreach (var w in words)
        {
            if (cur.Count > 0 && w.s - cur[^1].e > 0.6) Flush();   // long pause
            cur.Add(w);
            bool end = w.w.EndsWith('.') || w.w.EndsWith('?') || w.w.EndsWith('!') || w.w.EndsWith(',');
            if (shortCues ? (cur.Count >= 3 || end || cur[^1].e - cur[0].s > 1.3) : (end && cur.Count >= 3) || cur.Count >= 9) Flush();
        }
        Flush();
        // consecutive lines must not overlap
        for (int i = 0; i < cues.Count - 1; i++) cues[i].End = Math.Min(cues[i].End, cues[i + 1].Start);
        return cues;
    }
}

/// Templates: an edit's structure (.cutline-template, legacy .kesit-sablon) is filled with new videos; cuts are scaled to the new durations.
public static class ProjectTemplate
{
    public static string Dir => AppPaths.Templates;   // AppPaths moves the legacy templates folder here on start

    public static IEnumerable<string> List()
    {
        try { return Directory.Exists(Dir) ? Directory.GetFiles(Dir).Where(AppPaths.IsTemplate).OrderBy(f => Path.GetFileName(f)) : Enumerable.Empty<string>(); }
        catch { return Enumerable.Empty<string>(); }
    }

    /// Saves the project as a template (media list and playhead position excluded)
    public static void Save(ProjectFile p, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        var c = JsonSerializer.Deserialize<ProjectFile>(JsonSerializer.Serialize(p, ProjectFile.Json), ProjectFile.Json);
        c.Media = new(); c.Pos = 0;
        File.WriteAllText(path, JsonSerializer.Serialize(c, ProjectFile.Json));
    }

    /// Fills the template with new videos (files and newDur in the same order). Videos beyond the template's slot count are not taken.
    public static ProjectFile Fill(ProjectFile p, IList<string> files, IList<double> newDur)
    {
        int slots = p.Clips.Count;
        int n = Math.Min(slots, files.Count);
        var oldOff = new List<double>(); double acc = 0;
        for (int i = 0; i < slots; i++) { oldOff.Add(acc); acc += i < p.ClipDurs.Count ? p.ClipDurs[i] : 0; }
        var newOff = new List<double>(); acc = 0;
        for (int i = 0; i < n; i++) { newOff.Add(acc); acc += newDur[i]; }

        // scale the cuts within each clip
        var segs = new List<SegDto>();
        foreach (var s in p.Segs ?? new())
            for (int i = 0; i < n; i++)
            {
                double od = i < p.ClipDurs.Count ? p.ClipDurs[i] : 0;
                if (od <= 0) continue;
                double a = Math.Max(s.Start, oldOff[i]), b = Math.Min(s.End, oldOff[i] + od);
                if (b - a < 1e-3) continue;
                double k = newDur[i] / od;
                segs.Add(new SegDto { Start = newOff[i] + (a - oldOff[i]) * k, End = newOff[i] + (b - oldOff[i]) * k, Speed = s.Speed, Bright = s.Bright, Contrast = s.Contrast, Sat = s.Sat, Gamma = s.Gamma, Volume = s.Volume, Mute = s.Mute, Reverse = s.Reverse, View = SegView.OrNull(s.View), AFadeIn = s.AFadeIn, AFadeOut = s.AFadeOut, PitchShift = s.PitchShift });
            }
        p.Clips = files.Take(n).ToList(); p.ClipDurs = newDur.Take(n).ToList(); p.Segs = segs;
        p.Trans = (p.Trans ?? new()).Where(t => t.At < n).ToList();
        p.Media = p.Clips.ToList();
        if (!string.IsNullOrEmpty(p.Mp3) && !File.Exists(p.Mp3)) p.Mp3 = null;
        p.Pos = 0;
        return p;
    }
}

/// Project save history: before every save the previous state is copied to the hidden ".<name>_history" folder.
/// The app's "Save history" menu and cutline-cli's undo/history commands use the same folder.
/// Older projects may have backups in the legacy ".<name>_gecmis" folder: they are listed (and undone) together with the new ones.
public static class ProjectHistory
{
    public const int Keep = 40;
    public const string StampFormat = "yyyy-MM-dd_HH-mm-ss";
    const string Suffix = "_history";
    const string LegacySuffix = "_gecmis";   // legacy: folder suffix used by older versions

    static string DirWith(string proj, string suffix)
    {
        proj = Path.GetFullPath(proj);
        return Path.Combine(Path.GetDirectoryName(proj), "." + Path.GetFileNameWithoutExtension(proj) + suffix);
    }

    /// Folder new backups are written to
    public static string Dir(string proj) => DirWith(proj, Suffix);

    /// Legacy backup folder of older versions (listed and undone; new backups are never written there)
    public static string LegacyDir(string proj) => DirWith(proj, LegacySuffix);

    /// Copies the current file to the history (named after the file's last write time). Path of the copy, or null.
    public static string Backup(string proj)
    {
        try
        {
            if (!File.Exists(proj)) return null;
            var di = Directory.CreateDirectory(Dir(proj));
            di.Attributes |= FileAttributes.Hidden;
            var t = File.GetLastWriteTime(proj);
            var dest = Path.Combine(di.FullName, t.ToString(StampFormat) + AppPaths.ProjectExt);
            // several saves within the same second (cutline-cli): distinguish by milliseconds
            if (File.Exists(dest) && File.ReadAllText(dest) != File.ReadAllText(proj)) dest = Path.Combine(di.FullName, t.ToString(StampFormat + ".fff") + AppPaths.ProjectExt);
            File.Copy(proj, dest, true);
            foreach (var old in Entries(proj).Skip(Keep)) File.Delete(old);
            return dest;
        }
        catch { return null; }
    }

    /// History files of the new and the legacy folder together, newest first
    public static List<string> Entries(string proj)
    {
        var res = new List<string>();
        foreach (var d in new[] { Dir(proj), LegacyDir(proj) })
            try { if (Directory.Exists(d)) res.AddRange(Directory.GetFiles(d).Where(AppPaths.IsProject)); } catch { }
        return res.OrderByDescending(f => Path.GetFileNameWithoutExtension(f), StringComparer.Ordinal).ToList();
    }

    /// Readable date from a history file's name
    public static string Label(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        foreach (var f in new[] { StampFormat + ".fff", StampFormat })
            if (DateTime.TryParseExact(name, f, null, DateTimeStyles.None, out var dt)) return dt.ToString(f.EndsWith("fff") ? "dd.MM.yyyy HH:mm:ss.fff" : "dd.MM.yyyy HH:mm:ss");
        return name;
    }
}

/// Binding layers to content. Layer times are output seconds; so that they stay on the same content when cuts, trims, speed or
/// clip order change, each layer's start, end and keyframes are held as anchors (clip, second within clip)
/// (not saved). When the edit changes, times are recomputed from the anchors: when a trim is extended back, the layer returns too.
/// The app (MainWindow.SyncLayerLinks) and cutline-cli (cut commands) use the same code.
public static class LayerLink
{
    /// Effective speed of a video layer (0.1–10, SegOps.MinSpeed/MaxSpeed; old projects lack the field → 1)
    public static double SpeedOf(OverlayLayer L) => L == null || L.Kind != LayerKind.Video || !(L.Speed > 0) ? 1 : SegOps.ClampSpeed(L.Speed);

    /// Moment the video layer's source ends (output second): Start + (ClipDur − SrcIn) / Speed. Unlimited if not a video or the
    /// duration is unknown. The SINGLE helper (IP4): timeline right trim limit, dragging, editor, preview, export, CLI.
    public static double VideoEnd(OverlayLayer L)
    {
        if (L == null || L.Kind != LayerKind.Video || !(L.ClipDur > 0)) return double.MaxValue;
        return L.Start + Math.Max(0.1, (L.ClipDur - Math.Max(0, L.SrcIn)) / SpeedOf(L));
    }

    /// The layer's really visible end: End, for a video layer not past the end of its source
    public static double ShownEnd(OverlayLayer L) => Math.Min(L.End, VideoEnd(L));

    /// Clamps a video layer's End to the end of its source (and to tot if given); at least 0.1 s remains. true: changed.
    public static bool ClampVideoEnd(OverlayLayer L, double tot = double.MaxValue)
    {
        if (L == null || L.Kind != LayerKind.Video) return false;
        if (L.ClipDur > 0 && L.SrcIn > L.ClipDur - 0.1) L.SrcIn = Math.Max(0, L.ClipDur - 0.1);
        if (L.SrcIn < 0) L.SrcIn = 0;
        double e = Math.Min(L.End, Math.Min(VideoEnd(L), tot));
        e = Math.Max(e, L.Start + 0.1);
        if (Math.Abs(e - L.End) < 1e-9) return false;
        L.End = e;
        return true;
    }

    /// Volume of a video layer (same in preview and export): 0 if muted, otherwise Volume (0–3)
    public static double AudioLevel(OverlayLayer L) => L == null || L.Kind != LayerKind.Video || L.Mute ? 0 : Math.Clamp(L.Volume, 0, 3);

    /// Source second shown by a video layer at output second o. A reversed layer plays its source from end to start (DD2).
    public static double SrcAt(OverlayLayer L, double o)
    {
        double rel = o - L.Start, sp = SpeedOf(L), len = Math.Max(rel, ShownEnd(L) - L.Start);
        return L.Reverse ? L.SrcIn + (len - rel) * sp : L.SrcIn + rel * sp;
    }

    /// Splits the layer in two at output second o: L becomes the left piece, the right piece is returned (adding it to the list is the caller's job).
    /// In a video layer the right piece continues from the same point (in a reversed layer the left piece shows the source's END, the right its start);
    /// keyframes are split with the interpolated value at that moment; in/out animation does not play at the cut point.
    /// The app (MainWindow.SplitLayer) and cutline-cli (layer-split) use the same code.
    public static OverlayLayer Split(OverlayLayer L, double o)
    {
        double rel = o - L.Start;
        var r = L.Clone();
        r.Frame = null; r.Link = null; L.Link = null;
        if (KeyAnim.Has(L)) { var (a, b) = KeyAnim.SplitAt(L.Keys, rel); L.Keys = a; r.Keys = b; }
        if (L.Kind == LayerKind.Video)
        {
            double sp = SpeedOf(L);
            if (L.Reverse)
            {
                double len = Math.Max(rel, ShownEnd(L) - L.Start);
                r.SrcIn = L.SrcIn;
                L.SrcIn = L.SrcIn + (len - rel) * sp;
            }
            else r.SrcIn = L.SrcIn + rel * sp;
        }
        r.Start = o; L.End = o;
        if (L.Anim != "none") { L.NoAnimOut = true; r.NoAnimIn = true; }
        return r;
    }

    /// ffmpeg arguments for freezing a frame in a layer: the frame visible at that moment (last frame with timestamp ≤ the moment,
    /// as in export), PNG with the layer's color applied. fps: the video's frame rate.
    public static List<string> FreezeFrameArgs(OverlayLayer L, double o, double fps, string png)
    {
        double srcT = Math.Clamp(SrcAt(L, o), 0, Math.Max(0, L.ClipDur - 0.04));
        double ss = Math.Max(0, srcT - 1 / (fps > 1 ? fps : 30) + 0.001);
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-ss", TimeFmt.F(ss), "-i", L.VideoPath, "-frames:v", "1" };
        if (L.HasColor) { args.Add("-vf"); args.Add($"eq=brightness={TimeFmt.F(L.Bright)}:contrast={TimeFmt.F(L.Contrast)}:saturation={TimeFmt.F(L.Sat)}:gamma={TimeFmt.F(L.Gamma)}"); }
        args.Add(png);
        return args;
    }

    /// PNG name for the frozen frame (by source second; does not overwrite an existing one)
    public static string FreezePngPath(OverlayLayer L, double o, string dir)
    {
        double srcT = Math.Clamp(SrcAt(L, o), 0, Math.Max(0, L.ClipDur - 0.04));
        string baseName = $"{Path.GetFileNameWithoutExtension(L.VideoPath)}_{Loc.T("tl.freeze.file_tag")}_{TimeFmt.Fmt(srcT).Replace(":", "-").Replace(".", "_")}";
        string png = Path.Combine(dir, baseName + ".png");
        for (int k = 2; File.Exists(png); k++) png = Path.Combine(dir, $"{baseName}_{k}.png");
        return png;
    }

    /// Duration usable for the freeze: the right piece and later ones on the track shift, not past the end of the last video. Below 0.1 there is no room.
    public static double FreezeRoom(IEnumerable<OverlayLayer> layers, OverlayLayer L, double o, double seconds, double tot)
    {
        double lastStart = layers.Where(x => x != L && x.Track == L.Track && x.Start >= o - 1e-6).Select(x => x.Start).DefaultIfEmpty(o).Max();
        lastStart = Math.Max(lastStart, o);
        return Math.Min(seconds, Math.Min(tot - 0.1 - lastStart, tot - o));
    }

    /// Freezes a frame in a video layer (like Freeze on the main track, DD2): the current frame becomes a d-second image layer on the same track
    /// with the same position / size / crop / mask; the layer is split at that moment (split: the caller's split method, adds the right piece to the list),
    /// the right piece and later ones on the track shift by d s. The image layer is added to the list and returned. The app and cutline-cli (layer-freeze) use the same code.
    public static OverlayLayer Freeze(List<OverlayLayer> layers, OverlayLayer L, double o, double d, double tot, string png, Func<OverlayLayer, double, OverlayLayer> split)
    {
        double rel = o - L.Start, shown = ShownEnd(L);
        // image layer: position / size / rotation at that moment (interpolated if keyframed), same crop, mask, border
        var img = L.Clone();
        if (KeyAnim.Has(L)) KeyAnim.Apply(img, rel);
        img.Keys = new();
        img.Kind = LayerKind.Image; img.ImagePath = png; img.Name = Loc.T("tl.freeze.layer_name");
        img.VideoPath = null; img.ClipDur = 0; img.SrcIn = 0; img.Speed = 1; img.Reverse = false; img.HasAudio = false; img.Mute = false; img.AiCut = false;
        img.Bright = 0; img.Contrast = 1; img.Sat = 1; img.Gamma = 1;
        img.Frame = null; img.Link = null; img.Anim = "none"; img.NoAnimIn = img.NoAnimOut = false;
        img.Shadow = false;   // no shadow is drawn on a video layer: the image should look the same
        if (img.Aspect <= 0 && L.VW0 > 0 && L.VH0 > 0) img.Aspect = (double)L.VW0 / L.VH0;
        var (vbw, _) = OverlayRenderer.BoxSize(KeyAnim.Has(L) ? KeyAnim.Stored(L) : L);
        var (ibw, _) = OverlayRenderer.BoxSize(img);
        if (ibw > 1) img.Scale *= vbw / ibw;   // image box the same size as the video's (base sizes differ: 700 / 800)
        // the layer is split (if the moment is inside it); the right piece and later ones on the track shift
        var others = layers.Where(x => x != L && x.Track == L.Track && x.Start >= o - 1e-6).ToList();
        OverlayLayer right = rel > 0.05 && o < shown - 0.05 ? split(L, o) : rel <= 0.05 ? L : null;   // at the start: the whole layer shifts
        var shift = others.ToList();
        if (right != null) shift.Add(right);
        foreach (var x in shift)
        {
            double len0 = x.End - x.Start;
            x.Start += d; x.End = Math.Min(tot, x.Start + len0); x.Link = null;
            if (x.End - x.Start < 0.05) x.End = Math.Min(tot, x.Start + 0.05);
        }
        if (right != L) { L.End = Math.Min(L.End, o); L.Link = null; }
        img.Start = o; img.End = o + d;
        layers.Add(img);
        return img;
    }

    /// A moment: which second of which clip (identity)
    public sealed record Pin(object Clip, double Local);

    /// Timing structure of the edit: clips (identity, combined offset, duration), kept parts, whole-video speed
    public sealed class Base
    {
        public readonly List<(object Key, double Off, double Dur)> Clips;
        public readonly List<Seg> Segs;
        public readonly Look G;

        public Base(IEnumerable<(object Key, double Off, double Dur)> clips, List<Seg> segs, Look g)
        {
            Clips = clips?.ToList() ?? new();
            Segs = SegOps.Clone(segs ?? new());
            G = new Look { Speed = g?.Speed ?? 1 };
            if (Clips.Count == 0) Clips.Add((null, 0, Segs.Count > 0 ? Segs[^1].End : 0));
        }

        public double OutTotal => SegOps.OutTotal(Segs, G);
        public double SrcTotal => Clips.Count > 0 ? Clips[^1].Off + Clips[^1].Dur : 0;
        public double Out(double src) => SegOps.OutTime(Segs, src, G);
        public double Src(double o, bool start) => SegOps.SrcTime(Segs, o, G, start);
        public int IndexOf(object key) => Clips.FindIndex(c => Equals(c.Key, key));

        /// Clip of a moment in source time. end: exactly at a clip boundary counts as the end of the previous clip
        public Pin Locate(double src, bool end)
        {
            int k = 0;
            for (int i = Clips.Count - 1; i > 0; i--) if (src >= Clips[i].Off - 1e-9) { k = i; break; }
            if (end && k > 0 && Math.Abs(src - Clips[k].Off) < 1e-9) k--;
            return new Pin(Clips[k].Key, src - Clips[k].Off);
        }

        /// Anchor of an output time
        public Pin PinAt(double o, bool end) => Locate(Src(o, !end), end);

        /// Same timing structure (clips, offsets, parts, speeds)?
        public bool SameTiming(Base o)
        {
            if (o == null || o.Clips.Count != Clips.Count || o.Segs.Count != Segs.Count || Math.Abs(o.G.Speed - G.Speed) > 1e-12) return false;
            for (int i = 0; i < Clips.Count; i++)
                if (!Equals(o.Clips[i].Key, Clips[i].Key) || Math.Abs(o.Clips[i].Off - Clips[i].Off) > 1e-9 || Math.Abs(o.Clips[i].Dur - Clips[i].Dur) > 1e-9) return false;
            for (int i = 0; i < Segs.Count; i++)
                if (Math.Abs(o.Segs[i].Start - Segs[i].Start) > 1e-9 || Math.Abs(o.Segs[i].End - Segs[i].End) > 1e-9
                    || Math.Abs(SegOps.SpeedOf(o.Segs[i], o.G) - SegOps.SpeedOf(Segs[i], G)) > 1e-12) return false;
            return true;
        }
    }

    /// A layer's anchor. Immutable: new object for new values (undo copies may share the same object).
    public sealed class Anchor
    {
        public Pin A, B;                     // start and end
        public Pin[] Keys;                   // absolute moments of the keyframes
        public double SrcIn0, Dur0;          // clip start (video layer) and duration at anchoring time
        // values this anchor corresponds to: if the layer changed otherwise (the user moved it) the anchor is renewed
        public double S, E, SrcIn;
        public double[] KeyT;
        public bool Collapsed;               // its content was cut entirely: it stays short at the cut point
        public bool Orphan;                  // the clip it sat on was removed from the edit

        public bool Matches(OverlayLayer L)
        {
            if (L.Start != S || L.End != E || L.SrcIn != SrcIn) return false;
            int n = L.Keys?.Count ?? 0;
            if (n != (KeyT?.Length ?? 0)) return false;
            for (int i = 0; i < n; i++) if (L.Keys[i].T != KeyT[i]) return false;
            return true;
        }
    }

    /// Longest duration kept for a layer falling into a cut range (s)
    public const double CollapsedMax = 1.0, MinLen = 0.1;

    static Anchor Make(OverlayLayer L, Base b)
    {
        var a = new Anchor
        {
            A = b.PinAt(L.Start, false), B = b.PinAt(L.End, true),
            Keys = (L.Keys ?? new()).Select(k => b.PinAt(L.Start + k.T, false)).ToArray(),
            SrcIn0 = L.SrcIn, Dur0 = Math.Max(0, L.End - L.Start),
        };
        Snap(a, L);
        return a;
    }

    static void Snap(Anchor a, OverlayLayer L)
    {
        a.S = L.Start; a.E = L.End; a.SrcIn = L.SrcIn;
        a.KeyT = (L.Keys ?? new()).Select(k => k.T).ToArray();
    }

    /// Anchors layers that have no anchor or whose time changed after anchoring (moved / trimmed by the user) to this edit
    public static void Ensure(IList<OverlayLayer> layers, Base b)
    {
        foreach (var L in layers)
            if (L.Link == null || !L.Link.Matches(L) || (L.Link.Keys?.Length ?? 0) != (L.Keys?.Count ?? 0)) L.Link = Make(L, b);
    }

    public sealed class Result
    {
        public bool Changed;
        public List<int> Collapsed = new(), Orphaned = new();
    }

    /// Source time of the anchor in the new edit. If its clip was removed: the start of the clip that took its place (orphan = true)
    static double Resolve(Pin p, double cur, bool end, Base old, Base now, out bool orphan)
    {
        orphan = false;
        int ni = now.IndexOf(p.Clip);
        if (ni >= 0) return now.Clips[ni].Off + Math.Clamp(p.Local, 0, now.Clips[ni].Dur);
        int oi = old.IndexOf(p.Clip);
        if (oi < 0)
        {
            // anchor from an older edit: find it again from the current value
            var q = old.PinAt(cur, end);
            oi = Math.Max(0, old.IndexOf(q.Clip));
            ni = now.IndexOf(old.Clips[oi].Key);
            if (ni >= 0) return now.Clips[ni].Off + Math.Clamp(q.Local, 0, now.Clips[ni].Dur);
        }
        orphan = true;
        for (int j = oi + 1; j < old.Clips.Count; j++)
        {
            ni = now.IndexOf(old.Clips[j].Key);
            if (ni >= 0) return now.Clips[ni].Off;
        }
        return now.SrcTotal;
    }

    /// Writes the times in the new edit from the anchors (Ensure(old) must have been called first). Anchors do not change:
    /// when a trim is extended back, the layer returns to its old place.
    public static Result Apply(IList<OverlayLayer> layers, Base old, Base now)
    {
        var r = new Result();
        double tot = now.OutTotal;
        for (int i = 0; i < layers.Count; i++)
        {
            var L = layers[i];
            var a = L.Link ?? Make(L, old);
            double srcA = Resolve(a.A, L.Start, false, old, now, out bool oa);
            double srcB = Resolve(a.B, L.End, true, old, now, out bool ob);
            double s = now.Out(srcA), e = now.Out(srcB);
            bool collapsed = false;
            if (oa && ob || e - s < 1e-3)
            {
                // content cut entirely (or clip removed): not deleted, stays short at the cut point
                collapsed = true;
                e = s + Math.Clamp(a.Dur0, MinLen, CollapsedMax);
            }
            else if (e - s < MinLen) e = s + MinLen;
            if (tot > 0 && e > tot + 1e-9)
            {
                // left at the end: push against the end of the video (so it does not get lost outside)
                double d = e - s;
                if (s > tot - 0.05) s = Math.Max(0, tot - d);
                e = Math.Min(s + d, tot);
                if (e - s < MinLen) s = Math.Max(0, e - MinLen);
            }
            double srcIn = a.SrcIn0;
            if (L.Kind == LayerKind.Video && !collapsed)
            {
                // if the start was cut, the added video starts that much later too (shows the same moment as the content)
                double kept = now.Src(s, true);
                if (kept - srcA > 1e-6) srcIn += (kept - srcA) / Math.Max(0.1, now.G.Speed) * SpeedOf(L);   // at the layer's own speed (UI2)
                if (L.ClipDur > 0) srcIn = Math.Clamp(srcIn, 0, Math.Max(0, L.ClipDur - 0.1));
            }
            bool changed = Math.Abs(L.Start - s) > 1e-9 || Math.Abs(L.End - e) > 1e-9 || Math.Abs(L.SrcIn - srcIn) > 1e-9;
            if (L.Keys != null && a.Keys != null && a.Keys.Length == L.Keys.Count)
                for (int k = 0; k < L.Keys.Count; k++)
                {
                    double ko = now.Out(Resolve(a.Keys[k], L.Start + L.Keys[k].T, false, old, now, out _));
                    double t = collapsed ? 0 : ko - s;
                    if (Math.Abs(L.Keys[k].T - t) > 1e-9) { L.Keys[k].T = t; changed = true; }
                }
            L.Start = s; L.End = e; L.SrcIn = srcIn;
            Anchor na;
            if (oa || ob)
            {
                // clip removed: re-anchor to the new place (undo brings back the old anchor too)
                na = Make(L, now);
                na.Collapsed = collapsed; na.Orphan = true;
            }
            else
            {
                na = new Anchor { A = a.A, B = a.B, Keys = a.Keys, SrcIn0 = a.SrcIn0, Dur0 = a.Dur0, Collapsed = collapsed };
                Snap(na, L);
            }
            L.Link = na;
            if (changed) r.Changed = true;
            if (collapsed) r.Collapsed.Add(i);
            if (oa) r.Orphaned.Add(i);
        }
        return r;
    }
}

/// Track state (eye, speaker, lock). Track: 0.. layer track (0 = V2), −1 = V1 main video, −2 = music.
/// Default (all off) states are not saved; in old projects the list is empty (everything visible, audible, unlocked).
public class TrackState
{
    public int Track;
    public bool Hidden, Muted, Locked;
    public bool IsDefault => !Hidden && !Muted && !Locked;
    public TrackState Clone() => (TrackState)MemberwiseClone();
}

/// Layer tracks: the app and cutline-cli use the same rules. Track 0 = V2 (just above the main video); higher tracks draw on top.
/// No two layers on the same track overlap in time. Empty tracks are compacted (V2, V3… no gaps, order kept).
public static class Tracks
{
    /// Highest track number (V21)
    public const int Max = 19;
    public const int Main = -1, Music = -2;

    /// V name: 0 → V2, −1 → V1, −2 → Music
    public static string Name(int track) => track == Music ? Loc.T("tl.track.music") : track == Main ? "V1" : "V" + (track + 2);

    static bool Overlap(OverlayLayer o, double a, double b) => o.Start < b - 1e-3 && a < o.End - 1e-3;

    /// Is the range [a, b) free on this track (except: layers not counted, e.g. the ones being moved)
    public static bool Free(IEnumerable<OverlayLayer> layers, int track, double a, double b, ICollection<OverlayLayer> except = null)
        => !layers.Any(o => o.Track == track && (except == null || !except.Contains(o)) && Overlap(o, a, b));

    /// First free track upwards from track from; if none up to Max, downwards from from; if none at all, from
    public static int FirstFree(IEnumerable<OverlayLayer> layers, double a, double b, int from = 0, ICollection<OverlayLayer> except = null)
    {
        var list = layers as IList<OverlayLayer> ?? layers.ToList();
        from = Math.Clamp(from, 0, Max);
        for (int t = from; t <= Max; t++) if (Free(list, t, a, b, except)) return t;
        for (int t = from - 1; t >= 0; t--) if (Free(list, t, a, b, except)) return t;
        return from;
    }

    /// Gives layers without a track (−1) the first non-overlapping track, clamps those beyond the limit, sorts the list by track, then by start
    /// within a track (stable): whatever the order in the file, the app and cutline-cli see the same layer numbers.
    /// List order = drawing order (later on top). true: something changed.
    public static bool Normalize(List<OverlayLayer> layers)
    {
        if (layers == null) return false;
        bool ch = false;
        foreach (var L in layers.Where(l => l.Track < 0).ToList())
        {
            int t = 0;
            while (t < Max && layers.Any(o => o != L && o.Track == t && Overlap(o, L.Start, L.End))) t++;
            L.Track = t; ch = true;
        }
        foreach (var L in layers) if (L.Track > Max) { L.Track = Max; ch = true; }
        var sorted = layers.OrderBy(l => l.Track).ThenBy(l => l.Start).ToList();
        if (!sorted.SequenceEqual(layers)) { layers.Clear(); layers.AddRange(sorted); ch = true; }
        return ch;
    }

    /// Removes empty tracks: used tracks become 0, 1, 2… (order kept). Track states move to their new numbers too,
    /// the state of an emptied track is deleted (V1 and music stay). true: a number changed.
    public static bool Compact(List<OverlayLayer> layers, List<TrackState> states)
    {
        if (layers == null) return false;
        var used = layers.Select(l => l.Track).Where(t => t >= 0).Distinct().OrderBy(t => t).ToList();
        var map = new Dictionary<int, int>();
        for (int i = 0; i < used.Count; i++) map[used[i]] = i;
        bool ch = false;
        foreach (var L in layers) if (L.Track >= 0 && map[L.Track] != L.Track) { L.Track = map[L.Track]; ch = true; }
        if (states != null)
        {
            int before = states.Count;
            var keep = new List<TrackState>();
            foreach (var s in states)
            {
                if (s == null || s.IsDefault) continue;
                if (s.Track < 0) { keep.Add(s); continue; }
                if (!map.TryGetValue(s.Track, out int nt)) continue;
                if (nt != s.Track) ch = true;
                s.Track = nt; keep.Add(s);
            }
            if (keep.Count != before) ch = true;
            states.Clear(); states.AddRange(keep.GroupBy(s => s.Track).Select(g => g.Last()).OrderBy(s => s.Track));
        }
        return ch;
    }

    /// Opens a new (empty) track at track: layers and states of that track and above shift up by one.
    /// false: the top track (Max) is occupied, no room (nothing changes).
    public static bool InsertAt(List<OverlayLayer> layers, List<TrackState> states, int track)
    {
        if (layers == null) return false;
        track = Math.Clamp(track, 0, Max);
        if (layers.Any(l => l.Track >= Max) || states != null && states.Any(s => s != null && s.Track >= Max && !s.IsDefault)) return false;
        foreach (var L in layers) if (L.Track >= track) L.Track++;
        if (states != null) foreach (var s in states) if (s != null && s.Track >= track) s.Track++;
        return true;
    }

    /// Normalize + Compact (when opening, saving a project)
    public static bool Tidy(List<OverlayLayer> layers, List<TrackState> states) { bool a = Normalize(layers); bool b = Compact(layers, states); return a || b; }

    public static TrackState Get(List<TrackState> states, int track) => states?.LastOrDefault(s => s != null && s.Track == track);
    public static bool IsHidden(List<TrackState> states, int track) => Get(states, track)?.Hidden == true;
    public static bool IsMuted(List<TrackState> states, int track) => Get(states, track)?.Muted == true;
    public static bool IsLocked(List<TrackState> states, int track) => Get(states, track)?.Locked == true;

    /// Is the layer visible in the output (its own eye and its track's eye)
    public static bool Shown(List<TrackState> states, OverlayLayer L) => L.Visible && !IsHidden(states, L.Track);
    /// Is the layer's audio heard (if its track is not muted)
    public static bool Audible(List<TrackState> states, OverlayLayer L) => !IsMuted(states, L.Track);

    /// Changes a track state (a state back at default is removed from the list)
    public static void Set(List<TrackState> states, int track, Action<TrackState> change)
    {
        var s = Get(states, track);
        if (s == null) { s = new TrackState { Track = track }; states.Add(s); }
        change(s);
        if (s.IsDefault) states.RemoveAll(x => x.Track == track);
        states.Sort((x, y) => x.Track.CompareTo(y.Track));
    }
}

/// Keeps layers in place IN THE VIDEO CONTENT when the canvas (framing, aspect, smart 9:16 crop) changes (IP7; shared by the app, the CLI may use it too).
/// Rectangles are in pixels of the rotated full frame: (ox, oy, ow, oh) old canvas, (nx, ny, nw, nh) new canvas.
/// Rule: the layer's center stays at the same content pixel, its size the same in content pixels (Scale × DesignK(old) / DesignK(new));
/// keyframes get the same transform. An image / video filling the canvas ("full" layout, no keyframes) is refitted to the new canvas.
/// NOT USED for rotation (content axes change; layers stay relative to the canvas). Returns: number of layers whose center falls outside the new canvas
/// (not deleted; shown dimmed outside the canvas in the preview, can be dragged back).
public static class CanvasMap
{
    /// Size of the canvas with edges (IP7, preview-15): a vw × vh video (after framing) fits a canvas of aspect a = width/height; the canvas grows on the short side
    /// (the video is not scaled down), even pixels. The video's top left (x, y) on the canvas is even pixels (same as ffmpeg pad). a ≤ 0: canvas = video.
    public static (int w, int h, int x, int y) CanvasSize(int vw, int vh, double a)
    {
        if (a <= 0 || vw <= 0 || vh <= 0) return (vw, vh, 0, 0);
        int w = vw, h = vh;
        if ((double)vw / vh > a) h = Math.Max(vh, (int)Math.Round(vw / a / 2) * 2);
        else w = Math.Max(vw, (int)Math.Round(vh * a / 2) * 2);
        return (w, h, ((w - vw) / 2) & ~1, ((h - vh) / 2) & ~1);
    }

    public static double SizeRatio(double ow, double oh, double nw, double nh) =>
        nw > 0 && nh > 0 && ow > 0 && oh > 0 ? OverlayRenderer.DesignK(ow, oh) / OverlayRenderer.DesignK(nw, nh) : 1;

    public static bool Same(double ox, double oy, double ow, double oh, double nx, double ny, double nw, double nh) =>
        Math.Abs(ox - nx) < 0.01 && Math.Abs(oy - ny) < 0.01 && Math.Abs(ow - nw) < 0.01 && Math.Abs(oh - nh) < 0.01;

    public static int Layers(IList<OverlayLayer> layers, double ox, double oy, double ow, double oh, double nx, double ny, double nw, double nh)
    {
        if (layers == null || ow <= 0 || oh <= 0 || nw <= 0 || nh <= 0 || Same(ox, oy, ow, oh, nx, ny, nw, nh)) return 0;
        double k = SizeRatio(ow, oh, nw, nh);
        int outside = 0;
        foreach (var L in layers)
        {
            if (FillsCanvas(L, ow, oh)) { Layouts.Apply(L, "full", nw, nh); continue; }
            (L.X, L.Y) = Map(L.X, L.Y);
            L.Scale = Math.Max(0.01, L.Scale * k);
            if (L.Keys != null)
                foreach (var key in L.Keys)
                {
                    (key.X, key.Y) = Map(key.X, key.Y);
                    key.Scale = Math.Max(0.01, key.Scale * k);
                }
            if (L.X < 0 || L.X > 1 || L.Y < 0 || L.Y > 1) outside++;
        }
        return outside;

        (double, double) Map(double x, double y) => ((ox + x * ow - nx) / nw, (oy + y * oh - ny) / nh);
    }

    /// Image / video layer in "full" layout (fills the canvas exactly, not rotated, no mask, no keyframes)
    public static bool FillsCanvas(OverlayLayer L, double w, double h)
    {
        if (L == null || L.Kind is not (LayerKind.Video or LayerKind.Image) || (L.Mask ?? "none") != "none" || L.Keys is { Count: > 0 }) return false;
        if (Math.Abs(L.Rotation) > 0.01 || Math.Abs(L.X - 0.5) > 0.003 || Math.Abs(L.Y - 0.5) > 0.003) return false;
        double a = w / h;
        if (L.Aspect <= 0 || Math.Abs(L.Aspect - a) > 0.01 * a) return false;
        var (bw, _) = OverlayRenderer.BoxSize(L);
        double pw = bw * OverlayRenderer.DesignK(w, h) * L.Scale;
        return Math.Abs(pw - w) < 0.01 * w;
    }
}

/// Crop of an image / video layer (DD1). When the crop changes the content on screen stays in place. The app (crop mode, inspector)
/// and cutline-cli (layer-set --crop) use the same code.
public static class LayerCrop
{
    /// At least 5% remains: on each axis the sum of the edges is at most 0.95
    public const double Max = 0.95;

    /// Converts a preset layout's box aspect (Aspect: source cropped from the center) to crop fractions; box and visible content stay the same.
    public static void Normalize(OverlayLayer L)
    {
        if (L.Aspect <= 0 || !L.Maskable) return;
        var (bwA, _) = OverlayRenderer.BoxSize(L);
        double sw, sh;
        if (L.Kind == LayerKind.Video) { sw = Math.Max(1, L.VW0); sh = Math.Max(1, L.VH0); }
        else { var bi = OverlayRenderer.LoadImage(L.ImagePath); sw = bi?.PixelWidth ?? 300; sh = bi?.PixelHeight ?? 200; }
        var (l, t, r, b) = OverlayRenderer.CropOf(L);
        double cw = sw * (1 - l - r), ch = sh * (1 - t - b), sa = cw / ch, a = L.Aspect;
        if (a > sa) { double cut = (1 - t - b) * (1 - sa / a) / 2; t += cut; b += cut; }
        else { double cut = (1 - l - r) * (1 - a / sa) / 2; l += cut; r += cut; }
        L.Aspect = 0;
        L.CropL = l; L.CropT = t; L.CropR = r; L.CropB = b;
        var (bw2, _) = OverlayRenderer.BoxSize(L);
        double f = bwA / Math.Max(1e-6, bw2);
        L.Scale *= f;
        foreach (var key in L.Keys ?? new()) key.Scale *= f;
    }

    /// Changes the layer's crop; the content on screen stays in place (center shifts, size relative to the cropped box). Applied to keyframes
    /// too. W×H: layer canvas (its aspect matters). Aspect must be 0 (Normalize).
    public static void SetKeep(OverlayLayer L, double nl, double nt, double nr, double nb, double W, double H)
    {
        W = Math.Max(1, W); H = Math.Max(1, H);
        double K = OverlayRenderer.DesignK(W, H);
        var (bw, bh) = OverlayRenderer.BoxSize(L);
        var (l, t, r, b) = OverlayRenderer.CropOf(L);
        L.CropL = nl; L.CropT = nt; L.CropR = nr; L.CropB = nb;
        var (nl2, nt2, nr2, nb2) = OverlayRenderer.CropOf(L);
        var (nbw, _) = OverlayRenderer.BoxSize(L);
        void Map(ref double x, ref double y, ref double s, double rot)
        {
            double fullW = bw * K * s / (1 - l - r), fullH = bh * K * s / (1 - t - b);   // on-screen size of the uncropped image (pixels)
            double ox = ((nl2 - nr2) - (l - r)) / 2 * fullW, oy = ((nt2 - nb2) - (t - b)) / 2 * fullH;
            double a = rot * Math.PI / 180, c = Math.Cos(a), sn = Math.Sin(a);
            x += (ox * c - oy * sn) / W; y += (ox * sn + oy * c) / H;
            s = Math.Max(0.005, fullW * (1 - nl2 - nr2) / (nbw * K));
        }
        double X = L.X, Y = L.Y, S = L.Scale;
        Map(ref X, ref Y, ref S, L.Rotation);
        L.X = X; L.Y = Y; L.Scale = S;
        foreach (var k in L.Keys ?? new())
        {
            double kx = k.X, ky = k.Y, ks = k.Scale;
            Map(ref kx, ref ky, ref ks, k.Rotation);
            k.X = kx; k.Y = ky; k.Scale = ks;
        }
        if (Math.Abs(L.CropL) + Math.Abs(L.CropT) + Math.Abs(L.CropR) + Math.Abs(L.CropB) < 1e-6) L.CropL = L.CropT = L.CropR = L.CropB = 0;
    }
}
