using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using VideoEditor;
using static CutlineCli.P;

namespace CutlineCli;

/// Info commands: info, show, parts, layers, subs, keys, validate, get, history
static partial class Program
{
    static async Task<int> Info(Args a)
    {
        var files = a.Pos(1, int.MaxValue, "file");
        var list = new List<object>();
        foreach (var f in files)
        {
            var full = FullPath(f, "File");
            MediaInfo mi;
            try { mi = await FF.Probe(full); }
            catch (Exception e) { throw new CliError($"Cannot read {Path.GetFileName(full)}: {StripProbePrefix(e.Message)}", "Is it really a video or audio file?"); }
            string what = mi.HasVideo ? $"{mi.Width}x{mi.Height}, {F(mi.Fps)} fps, {mi.VCodec}" : "audio only";
            Out.Say($"{Path.GetFileName(full)}: {F(mi.Duration)} s ({Clock(mi.Duration)}), {what}, audio: {(mi.HasAudio ? mi.ACodec : "none")}, {TimeFmt.Size(mi.Size)}");
            list.Add(new { path = full, duration = R(mi.Duration), hasVideo = mi.HasVideo, width = mi.HasVideo ? mi.Width : (int?)null, height = mi.HasVideo ? mi.Height : (int?)null, fps = mi.HasVideo ? R(mi.Fps) : (double?)null, vcodec = mi.HasVideo ? mi.VCodec : null, hasAudio = mi.HasAudio, acodec = mi.HasAudio ? mi.ACodec : null, size = mi.Size });
        }
        Out.Put("files", list);
        return 0;
    }

    // ---------------------------------------------------------------- helpers
    /// Probe error text without its localized "could not read file:" first line
    static string StripProbePrefix(string m)
    {
        m ??= "";
        int k = m.IndexOf(":\n");
        if (k >= 0 && k < 60) m = m[(k + 1)..];
        return m.Trim();
    }

    static double OutT(Headless.Opened o, double src) => SegOps.OutTime(o.Segs, src, o.G);
    static double SrcT(Headless.Opened o, double outT) => SegOps.SrcTime(o.Segs, outT, o.G);
    static int ClipOf(Headless.Opened o, double src) { for (int i = 0; i < o.Clips.Count; i++) if (src < o.Clips[i].End - 1e-4) return i; return o.Clips.Count - 1; }

    static object ClipObj(Headless.Opened o, int i)
    {
        var c = o.Clips[i];
        return new { no = i + 1, path = c.Path, duration = R(c.Dur), width = c.Info.Width, height = c.Info.Height, sourceStart = R(c.Off), sourceEnd = R(c.End), outStart = R(OutT(o, c.Off)), outEnd = R(OutT(o, c.End)), transition = i > 0 && !Transitions.IsNone(c.TransKind) ? new { kind = c.TransKind, dur = R(c.TransDur) } : null };
    }

    static object PartObj(Headless.Opened o, int i)
    {
        var s = o.Segs[i]; int ci = ClipOf(o, s.Start); var c = o.Clips[ci];
        var v = SegView.OrNull(s.View);
        return new
        {
            no = i + 1, clip = ci + 1, clipStart = R(s.Start - c.Off), clipEnd = R(s.End - c.Off), sourceStart = R(s.Start), sourceEnd = R(s.End), outStart = R(OutT(o, s.Start)), outEnd = R(OutT(o, s.End)),
            speed = s.Speed, reverse = s.Reverse ? true : (bool?)null, mute = s.Mute ? true : (bool?)null, volume = s.Volume, bright = s.Bright, contrast = s.Contrast, sat = s.Sat, gamma = s.Gamma,
            fadeIn = s.AFadeIn > 0 ? R(s.AFadeIn) : (double?)null, fadeOut = s.AFadeOut > 0 ? R(s.AFadeOut) : (double?)null, pitchShift = s.PitchShift ? true : (bool?)null,
            fill = ClipFill(o, s),
            view = v == null ? null : new { fill = v.Fill, zoom = R(v.Zoom), x = R(v.X), y = R(v.Y), rot = SegView.NormRot(v.Rot), flipH = v.FlipH ? true : (bool?)null, flipV = v.FlipV ? true : (bool?)null,
                angle = Math.Abs(v.Angle) > 1e-6 ? R(SegView.NormAngle(v.Angle)) : (double?)null, crop = v.HasCrop ? CropObj(v.CropL, v.CropT, v.CropR, v.CropB) : null },
        };
    }

    /// Crop (DD1): edges as a fraction of the picture's width / height
    static object CropObj(double l, double t, double r, double b) => new { left = R(l), top = R(t), right = R(r), bottom = R(b) };
    static string CropText(double l, double t, double r, double b) => $"crop {F(l)},{F(t)},{F(r)},{F(b)}";

    /// The part's effective edge mode (ClipFrame.Mode: its own choice, fill when the ratio is close, otherwise the project setting)
    static string ClipFill(Headless.Opened o, Seg s)
    {
        var c = o.Clips[ClipOf(o, s.Start)];
        int w = o.Info.Width, h = o.Info.Height;
        return ClipFrame.Mode(s.View, o.P.Fill, c.Info.Width, c.Info.Height, w, h);
    }

    static readonly Dictionary<string, string> FillNames = new() { ["crop"] = "fill", ["black"] = "black edges", ["blur"] = "blurred edges" };

    static string PartLine(Headless.Opened o, int i)
    {
        var s = o.Segs[i]; int ci = ClipOf(o, s.Start); var c = o.Clips[ci];
        var ex = new List<string>();
        if (s.Speed is { } sp) ex.Add($"speed {F(sp)}x" + (s.PitchShift ? " (pitch changes)" : ""));
        if (s.Reverse) ex.Add("reverse");
        if (s.Mute) ex.Add("muted" + (s.Volume is { } mv ? $" (unmuted {Pct(mv)})" : ""));
        else if (s.Volume is { } v) ex.Add("volume " + Pct(v));
        if (s.AFadeIn > 0) ex.Add($"audio fade-in {F(s.AFadeIn)} s");
        if (s.AFadeOut > 0) ex.Add($"audio fade-out {F(s.AFadeOut)} s");
        if (s.Bright.HasValue || s.Contrast.HasValue || s.Sat.HasValue || s.Gamma.HasValue) ex.Add("color adjusted");
        if (SegView.OrNull(s.View) is { } vw)
        {
            var g = new List<string>();
            if (vw.Fill != null) g.Add(FillNames.GetValueOrDefault(vw.Fill, vw.Fill));
            if (Math.Abs(vw.Zoom - 1) > 1e-6) g.Add("scale " + Pct(vw.Zoom));
            if (Math.Abs(vw.X) > 1e-6 || Math.Abs(vw.Y) > 1e-6) g.Add($"position {F(vw.X)},{F(vw.Y)}");
            if (SegView.NormRot(vw.Rot) != 0) g.Add($"rotation {SegView.NormRot(vw.Rot)}°");
            if (vw.FlipH) g.Add("flipped horizontally"); if (vw.FlipV) g.Add("flipped vertically");
            if (Math.Abs(vw.Angle) > 1e-6) g.Add($"angle {F(SegView.NormAngle(vw.Angle))}°");
            if (vw.HasCrop) g.Add(CropText(vw.CropL, vw.CropT, vw.CropR, vw.CropB));
            ex.Add("picture: " + string.Join(" ", g));
        }
        else if (ClipFill(o, s) != "crop") ex.Add(FillNames[ClipFill(o, s)] + " (different ratio)");
        return $"  {i + 1,2}. output {T(OutT(o, s.Start))}–{T(OutT(o, s.End))}   ← clip {ci + 1} {T(s.Start - c.Off)}–{T(s.End - c.Off)} s{(ex.Count > 0 ? "   " + string.Join(", ", ex) : "")}";
    }

    static string LayerWhat(OverlayLayer l) => l.Kind switch
    {
        LayerKind.Video => Path.GetFileName(l.VideoPath),
        LayerKind.Image => Path.GetFileName(l.ImagePath),
        LayerKind.Template => $"[{l.Key}] " + OneLine(l.Text) + (l.UsesSub && !string.IsNullOrEmpty(l.Sub) ? " | " + OneLine(l.Sub) : ""),
        _ => "\"" + OneLine(l.Text) + "\"",
    };

    /// Track state text: "hidden, muted, locked" (empty: default)
    static string TrackFlags(List<TrackState> tr, int track)
    {
        var s = Tracks.Get(tr, track);
        if (s == null) return "";
        var f = new List<string>();
        if (s.Hidden) f.Add("hidden"); if (s.Muted) f.Add("muted"); if (s.Locked) f.Add("locked");
        return string.Join(", ", f);
    }

    static string LayerLine(OverlayLayer l, int i, List<TrackState> tr = null)
    {
        var ex = new List<string>();
        if (l.Anim != "fade") ex.Add("anim " + l.Anim + (l.NoAnimIn && l.NoAnimOut ? " (in/out off)" : l.NoAnimIn ? " (out only)" : l.NoAnimOut ? " (in only)" : ""));
        if ((l.Mask ?? "none") != "none") ex.Add("mask " + l.Mask);
        if (Math.Abs(l.Rotation) > 0.01) ex.Add($"rotation {F(l.Rotation)}°");
        if (l.Opacity < 0.999) ex.Add("opacity " + Pct(l.Opacity));
        if (l.AiCut) ex.Add("person-cutout");
        if (l.HasCrop) ex.Add(CropText(l.CropL, l.CropT, l.CropR, l.CropB));
        if (l.Keys?.Count > 0) ex.Add($"{l.Keys.Count} keyframe(s)");
        if (!l.Visible) ex.Add("HIDDEN");
        if (l.Kind == LayerKind.Video)
        {
            if (Math.Abs(LayerLink.SpeedOf(l) - 1) > 1e-6) ex.Add($"speed {F(LayerLink.SpeedOf(l))}x");
            if (l.SrcIn > 1e-3) ex.Add($"from {F(l.SrcIn)} s of the video");
            if (l.Reverse) ex.Add("reverse");
            if (l.HasColor) ex.Add("color adjusted");
            if (!l.HasAudio) ex.Add("video has no audio");
            else if (l.Mute) ex.Add("muted" + (Math.Abs(l.Volume - 1) > 1e-3 ? $" (unmuted {Pct(l.Volume)})" : ""));
            else if (l.Volume <= 0.001) ex.Add("volume 0%");
            else if (Math.Abs(l.Volume - 1) > 1e-3) ex.Add("volume " + Pct(l.Volume));
            if (l.ClipDur > 0 && l.End > LayerLink.VideoEnd(l) + 0.05) ex.Add($"video ends at {T(LayerLink.VideoEnd(l))}");
        }
        string tf = TrackFlags(tr, l.Track);
        if (tf.Length > 0) ex.Add("track " + tf);
        return $"  {i + 1,2}. {l.Kind,-8} V{Math.Max(0, l.Track) + 2}  {T(l.Start)}–{T(l.End)} s  {LayerWhat(l)}   position {F(l.X)},{F(l.Y)} size {F(l.Scale)}{(ex.Count > 0 ? "  " + string.Join(", ", ex) : "")}";
    }

    static object LayerObj(OverlayLayer l, int i, List<TrackState> tr = null) => new
    {
        no = i + 1, kind = l.Kind.ToString(), track = Math.Max(0, l.Track) + 2, start = R(l.Start), end = R(l.End),
        trackHidden = Tracks.IsHidden(tr, l.Track) ? true : (bool?)null, trackMuted = Tracks.IsMuted(tr, l.Track) ? true : (bool?)null, trackLocked = Tracks.IsLocked(tr, l.Track) ? true : (bool?)null,
        animIn = l.NoAnimIn ? false : (bool?)null, animOut = l.NoAnimOut ? false : (bool?)null,
        text = l.UsesText ? l.Text : null, sub = l.UsesSub ? l.Sub : null, template = l.Kind == LayerKind.Template ? l.Key : null,
        file = l.Kind == LayerKind.Video ? l.VideoPath : l.Kind == LayerKind.Image ? l.ImagePath : null,
        x = R(l.X), y = R(l.Y), scale = R(l.Scale), rotation = R(l.Rotation), opacity = R(l.Opacity), anim = l.Anim, mask = l.Mask,
        font = l.UsesText ? l.Font : null, color = l.UsesText ? Hex(l.TextColor) : null, bg = l.UsesText ? l.Bg : (bool?)null,
        aiCut = l.AiCut ? true : (bool?)null, visible = l.Visible, crop = l.HasCrop ? CropObj(l.CropL, l.CropT, l.CropR, l.CropB) : null, srcIn = l.Kind == LayerKind.Video ? R(l.SrcIn) : (double?)null,
        speed = l.Kind == LayerKind.Video ? R(LayerLink.SpeedOf(l)) : (double?)null,
        volume = l.Kind == LayerKind.Video ? R(l.Volume) : (double?)null, mute = l.Kind == LayerKind.Video ? l.Mute : (bool?)null,
        hasAudio = l.Kind == LayerKind.Video ? l.HasAudio : (bool?)null, reverse = l.Kind == LayerKind.Video && l.Reverse ? true : (bool?)null,
        videoColor = l.Kind == LayerKind.Video && l.HasColor ? new { bright = R(l.Bright), contrast = R(l.Contrast), sat = R(l.Sat), gamma = R(l.Gamma) } : null,
        clipDur = l.Kind == LayerKind.Video ? R(l.ClipDur) : (double?)null,
        videoEnd = l.Kind == LayerKind.Video && l.ClipDur > 0 ? R(LayerLink.VideoEnd(l)) : (double?)null,
        keys = l.Keys?.Count > 0 ? l.Keys.Select(k => new { t = R(l.Start + k.T), x = R(k.X), y = R(k.Y), scale = R(k.Scale), rotation = R(k.Rotation), opacity = R(k.Opacity) }) : null,
    };

    /// Output range of a subtitle line (null if it falls in a cut region)
    static (double a, double b)? SubOut(Headless.Opened o, List<SubCue> cues, int i)
    {
        var pcs = SubIO.OutPieces(new List<SubCue> { cues[i] }, o.P.SubOffset, o.Segs, o.G);
        return pcs.Count == 0 ? null : (pcs.Min(x => x.a), pcs.Max(x => x.b));
    }

    // ---------------------------------------------------------------- show
    static async Task<int> Show(Args a)
    {
        var path = a.Pos(1, 1, "project")[0];
        var o = await Proj.Open(path);
        var p = o.P; double tot = o.OutTotal;
        Out.Say($"Project: {Path.GetFullPath(path)}");
        Out.Say($"Output: {o.W}x{o.H}, {F(tot)} s ({Clock(tot)}), {F(o.Info.Fps)} fps   (source total {F(o.Dur)} s)");
        if (AspectText(o) is { } at) Out.Say("Aspect: " + at);
        Out.Say("Clips:");
        for (int i = 0; i < o.Clips.Count; i++)
        {
            var c = o.Clips[i];
            if (i > 0 && !Transitions.IsNone(c.TransKind)) Out.Say($"       ↧ transition: {c.TransKind} {F(c.TransDur)} s");
            Out.Say($"  {i + 1,2}. {Path.GetFileName(c.Path)}  {F(c.Dur)} s, {c.Info.Width}x{c.Info.Height}   in output {T(OutT(o, c.Off))}–{T(OutT(o, c.End))}");
        }
        bool cut = !Proj.Plain(o);
        if (cut) { Out.Say($"Parts ({o.Segs.Count}):"); for (int i = 0; i < o.Segs.Count; i++) Out.Say(PartLine(o, i)); }
        else Out.Say("Parts: no cuts (videos start to end)");
        if (!string.IsNullOrEmpty(p.Mp3)) Out.Say("Music: " + MusicText(p, tot) + (Tracks.IsMuted(p.Tracks, Tracks.Music) ? "  · music track muted (not heard)" : "") + (File.Exists(p.Mp3) ? "" : "  (FILE MISSING)"));
        var audio = new List<string>();
        if (p.Mute) audio.Add("video audio muted");
        if (Math.Abs(o.G.Volume - 1) > 1e-3) audio.Add("volume " + Pct(o.G.Volume));
        if (p.Denoise) audio.Add("denoise"); if (p.Normalize) audio.Add("−14 LUFS normalize"); if (p.Duck) audio.Add("duck music under speech");
        if (audio.Count > 0) Out.Say("Audio: " + string.Join(", ", audio));
        var look = new List<string>();
        if ((p.FxKey ?? "none") != "none") look.Add($"effect {p.FxKey} ({Pct(p.FxK)})");
        if (o.G.HasEq) look.Add($"brightness {F(o.G.Bright)} contrast {F(o.G.Contrast)} saturation {F(o.G.Sat)} gamma {F(o.G.Gamma)}");
        if (Math.Abs(o.G.Speed - 1) > 1e-3) look.Add($"overall speed {F(o.G.Speed)}x");
        if (p.Rot != 0) look.Add($"rotation {p.Rot}°"); if (p.FlipH) look.Add("flipped horizontally"); if (p.FlipV) look.Add("flipped vertically");
        if (p.CropW > 0) look.Add($"crop {p.CropW}x{p.CropH}+{p.CropX}+{p.CropY}");
        if (p.Fill != null || o.Clips.Any(c => !ClipFrame.NearAspect(c.Info.Width, c.Info.Height, o.Info.Width, o.Info.Height)))
            look.Add("clips with a different ratio: " + FillNames.GetValueOrDefault(ClipFrame.NormFill(p.Fill) ?? ClipFrame.DefaultFill, p.Fill));
        if (p.FadeIn > 0) look.Add($"fade in {F(p.FadeIn)} s"); if (p.FadeOut > 0) look.Add($"fade out {F(p.FadeOut)} s");
        if (p.Stabilize) look.Add("stabilize"); if (!string.IsNullOrEmpty(p.Lut)) look.Add("LUT " + Path.GetFileName(p.Lut));
        if (look.Count > 0) Out.Say("Look: " + string.Join(", ", look));
        if (p.Ai?.Any == true || p.Ai?.Orbit?.Count > 0)
            Out.Say("AI: " + string.Join(", ", new[] { p.Ai.Bg != "none" ? "background " + p.Ai.Bg : null, p.Ai.Glow ? "glow" : null, p.Ai.Orbit?.Count > 0 ? $"{p.Ai.Orbit.Count} orbiting image(s)" : null, p.Ai.Reframe ? "9:16 smart crop" : null }.Where(x => x != null)));
        var L = p.Layers ?? new();
        if (L.Count > 0) { Out.Say($"Layers ({L.Count}, times in output seconds; higher V is drawn on top):"); for (int i = 0; i < L.Count; i++) Out.Say(LayerLine(L[i], i, p.Tracks)); }
        var trs = (p.Tracks ?? new()).Where(t => t != null && !t.IsDefault).ToList();
        if (trs.Count > 0) Out.Say("Tracks: " + string.Join(" · ", trs.Select(t => $"{Tracks.Name(t.Track)} {TrackFlags(p.Tracks, t.Track)}")));
        var S = p.Subs ?? new();
        if (S.Count > 0)
        {
            Out.Say($"Subtitles ({S.Count}, style {p.SubStyle?.Name ?? SubStyle.DefaultName}, {(p.SubBurn ? "burned into the video" : "NOT burned")}, times in output seconds):");
            for (int i = 0; i < S.Count; i++) { var r = SubOut(o, S, i); Out.Say($"  {i + 1,2}. {(r == null ? "  (in a cut region, not visible)  " : $"{T(r.Value.a)}–{T(r.Value.b)}")}  {OneLine(S[i].Text)}"); }
        }
        var issues = Check.Run(p, false);
        foreach (var (err, m) in issues) Out.Warn((err ? "ERROR: " : "") + m);
        Out.Put("project", Path.GetFullPath(path));
        Out.Put("output", new
        {
            width = o.W, height = o.H, duration = R(tot), fps = R(o.Info.Fps), sourceDuration = R(o.Dur),
            aspect = AspectName(o.W, o.H), videoWidth = o.VW, videoHeight = o.VH, videoX = o.VX, videoY = o.VY,
            canvas = p.CanvasA > 0 && p.Ai?.Reframe != true ? new { aspect = Math.Round(p.CanvasA, 4), bg = p.CanvasBg == "blur" ? "blur" : "black" } : null,
            reframe = p.Ai?.Reframe == true ? true : (bool?)null,
        });
        Out.Put("clips", Enumerable.Range(0, o.Clips.Count).Select(i => ClipObj(o, i)));
        Out.Put("parts", Enumerable.Range(0, o.Segs.Count).Select(i => PartObj(o, i)));
        Out.Put("music", string.IsNullOrEmpty(p.Mp3) ? null : MusicObj(p, tot));
        Out.Put("audio", new { mute = p.Mute, volume = R(o.G.Volume), denoise = p.Denoise, normalize = p.Normalize, duck = p.Duck });
        Out.Put("look", new { fx = p.FxKey, fxK = R(p.FxK), bright = R(o.G.Bright), contrast = R(o.G.Contrast), sat = R(o.G.Sat), gamma = R(o.G.Gamma), speed = R(o.G.Speed), rot = p.Rot, flipH = p.FlipH, flipV = p.FlipV, fadeIn = R(p.FadeIn), fadeOut = R(p.FadeOut), stabilize = p.Stabilize, lut = p.Lut, crop = p.CropW > 0 ? new[] { p.CropX, p.CropY, p.CropW, p.CropH } : null, fill = ClipFrame.NormFill(p.Fill) ?? ClipFrame.DefaultFill });
        Out.Put("ai", p.Ai);
        Out.Put("layers", L.Select((l, i) => LayerObj(l, i, p.Tracks)));
        Out.Put("tracks", trs.Select(t => new { track = Tracks.Name(t.Track), hidden = t.Hidden, muted = t.Muted, locked = t.Locked }));
        Out.Put("subs", S.Select((c, i) => { var r = SubOut(o, S, i); return new { no = i + 1, outStart = r?.a is { } x ? R(x) : (double?)null, outEnd = r?.b is { } y ? R(y) : (double?)null, text = c.Text }; }));
        Out.Put("subStyle", p.SubStyle?.Name ?? SubStyle.DefaultName);
        Out.Put("subBurn", p.SubBurn);
        Out.Put("issues", issues.Select(x => new { error = x.error, message = x.msg }));
        return 0;
    }

    // ---------------------------------------------------------------- aspect and music texts (show, aspect, music)
    /// Names in Cutline's aspect menu (same as ShellUI.AspectPresets)
    internal static readonly (string name, double a)[] AspectPresets = { ("16:9", 16 / 9.0), ("9:16", 9 / 16.0), ("1:1", 1.0), ("4:5", 0.8), ("4:3", 4 / 3.0), ("21:9", 21 / 9.0) };

    static string AspectName(double w, double h)
    {
        if (w <= 0 || h <= 0) return null;
        double r = w / h;
        foreach (var (n, a) in AspectPresets) if (Math.Abs(r - a) / a < 0.015) return n;
        return F(r);
    }

    /// e.g. "9:16 · blurred edges (canvas 1280x2276, video 1280x720)"; null without canvas / crop / smart crop
    static string AspectText(Headless.Opened o)
    {
        var p = o.P;
        if (p.Ai?.Reframe == true && o.W != o.FW) return $"9:16 smart crop (follows the person), {o.W}x{o.H}";
        if (p.CanvasA > 0 && (o.W != o.VW || o.H != o.VH))
            return $"{AspectName(o.W, o.H)} · {(p.CanvasBg == "blur" ? "blurred" : "black")} edges (canvas {o.W}x{o.H}, video {o.VW}x{o.VH} centered)";
        if (p.CropW > 0) return $"{AspectName(o.W, o.H)} · crop (fill), {o.W}x{o.H}";
        return null;
    }

    static string MusicText(ProjectFile p, double tot)
    {
        var x = new List<string> { Path.GetFileName(p.Mp3), "volume " + Pct(p.Mp3Vol) };
        double st = MusicClip.Start(p.Mp3Offset), skip = MusicClip.Skip(p.Mp3Offset, p.Mp3In);
        x.Add(st > 0 ? $"starts at {F(st)} s of the video" : "starts at the beginning of the video");
        if (skip > 1e-3) x.Add($"from {Clock(skip)} of the song");
        if (p.Mp3Len > 0) { double e = Math.Min(tot, p.Mp3Offset + p.Mp3Len); x.Add($"lasts {F(Math.Max(0, e - st))} s (output {F(st)}–{F(e)})"); }
        if (p.Mp3FadeIn > 0) x.Add($"fade in {F(p.Mp3FadeIn)} s");
        if (p.Mp3FadeOut > 0) x.Add($"fade out {F(p.Mp3FadeOut)} s");
        if (p.Mp3Loop) x.Add("loop");
        if (p.Duck) x.Add("ducked under speech");
        return string.Join(", ", x);
    }

    static object MusicObj(ProjectFile p, double tot) => new
    {
        path = p.Mp3, volume = R(p.Mp3Vol), offset = R(p.Mp3Offset), loop = p.Mp3Loop, exists = File.Exists(p.Mp3),
        start = R(MusicClip.Start(p.Mp3Offset)), songStart = R(MusicClip.Skip(p.Mp3Offset, p.Mp3In)), songIn = R(p.Mp3In),
        length = p.Mp3Len > 0 ? R(Math.Max(0, Math.Min(tot, p.Mp3Offset + p.Mp3Len) - MusicClip.Start(p.Mp3Offset))) : (double?)null, end = p.Mp3Len > 0 ? R(Math.Min(tot, p.Mp3Offset + p.Mp3Len)) : (double?)null, fadeIn = R(p.Mp3FadeIn), fadeOut = R(p.Mp3FadeOut),
        duck = p.Duck, muted = Tracks.IsMuted(p.Tracks, Tracks.Music) ? true : (bool?)null,
    };

    static async Task<int> Parts(Args a)
    {
        var o = await Proj.Open(a.Pos(1, 1, "project")[0]);
        Out.Say($"{o.Segs.Count} part(s), output {F(o.OutTotal)} s:");
        for (int i = 0; i < o.Segs.Count; i++) Out.Say(PartLine(o, i));
        Out.Put("parts", Enumerable.Range(0, o.Segs.Count).Select(i => PartObj(o, i)));
        Out.Put("duration", R(o.OutTotal));
        return 0;
    }

    static async Task<int> ListLayers(Args a)
    {
        var o = await Proj.Open(a.Pos(1, 1, "project")[0]);
        var L = o.P.Layers ?? new();
        if (L.Count == 0) Out.Say("No layers");
        else Out.Say($"{L.Count} layer(s) (times in output seconds, video {F(o.OutTotal)} s):");
        for (int i = 0; i < L.Count; i++)
        {
            Out.Say(LayerLine(L[i], i, o.P.Tracks));
            if (L[i].Keys?.Count > 0) Out.Say("        keyframes: " + string.Join("  ", L[i].Keys.Select(k => $"{T(L[i].Start + k.T)}→({F(k.X)},{F(k.Y)} ×{F(k.Scale)})")));
        }
        Out.Put("layers", L.Select((l, i) => LayerObj(l, i, o.P.Tracks)));
        return 0;
    }

    static async Task<int> ListSubs(Args a)
    {
        var o = await Proj.Open(a.Pos(1, 1, "project")[0]);
        var S = o.P.Subs ?? new();
        if (S.Count == 0) Out.Say("No subtitles");
        else Out.Say($"{S.Count} subtitle line(s) (output seconds), style {o.P.SubStyle?.Name ?? SubStyle.DefaultName}, {(o.P.SubBurn ? "burned into the video" : "NOT burned")}:");
        var list = new List<object>();
        for (int i = 0; i < S.Count; i++)
        {
            var r = SubOut(o, S, i);
            Out.Say($"  {i + 1,2}. {(r == null ? "(in a cut region)" : $"{T(r.Value.a)}–{T(r.Value.b)}")}  {OneLine(S[i].Text)}");
            list.Add(new { no = i + 1, outStart = r?.a is { } x ? R(x) : (double?)null, outEnd = r?.b is { } y ? R(y) : (double?)null, sourceStart = R(S[i].Start), sourceEnd = R(S[i].End), text = S[i].Text });
        }
        Out.Put("subs", list);
        return 0;
    }

    static Task<int> Keys(Args a)
    {
        a.Pos(0, 0);
        var k = new (string title, string key, IEnumerable<string> vals)[]
        {
            ("Effects (set FxKey)", "effects", Effects.All.Select(d => d.Key)),
            ("Transitions (set-trans)", "transitions", Transitions.All.Select(x => x.Key)),
            ("Layer animations (--anim)", "anims", OverlayRenderer.Anims.Select(x => x.Key)),
            ("Masks (--mask)", "masks", OverlayRenderer.Masks.Select(x => x.Key)),
            ("Layouts (--layout)", "layouts", Layouts.Keys),
            ("Title templates (add-title)", "templates", Templates.All.Select(d => d.Key)),
            ("Subtitle styles (sub-style)", "subStyles", SubStyle.Presets.Select(s => s.Name)),
            ("Speed ramps (ramp)", "ramps", SmartTools.Ramps.Select(r => r.key)),
            ("AI background (Ai.Bg)", "aiBg", AiFx.Bgs.Select(b => b.key)),
            ("Aspect ratios (aspect)", "aspects", AspectPresets.Take(4).Select(x => x.name).Append("original")),
            ("Edges (aspect --fill, part-set --fill, Fill)", "fills", new[] { "crop", "black", "blur" }),
        };
        foreach (var (t, key, vals) in k) { Out.Say($"{t}: {string.Join(", ", vals)}"); Out.Put(key, vals.ToList()); }
        if (!Out.Json)
        {
            Out.Say();
            Out.Say("Template ids: " + string.Join(", ", Templates.All.Select(d => d.Key)));
            Out.Say("Effect names: " + string.Join(", ", Effects.All.Select(d => $"{d.Key} ({d.Name})")));
            Out.Say("Ramps: " + string.Join("; ", SmartTools.Ramps.Select(r => $"{r.key} = {r.name}")));
        }
        return Task.FromResult(0);
    }

    static async Task<int> Validate(Args a)
    {
        var path = a.Pos(1, 1, "project")[0];
        var p = Proj.Read(path);
        var issues = Check.Run(p, true);
        // actually open the files: durations, layer videos
        if (p.Clips?.Count > 0 && File.Exists(p.Clips[0]))
        {
            for (int i = 0; i < p.Clips.Count; i++)
            {
                if (!File.Exists(p.Clips[i])) continue;
                try
                {
                    var mi = await FF.Probe(p.Clips[i]);
                    if (!mi.HasVideo) issues.Add((true, $"Clip {i + 1} has no video stream: {p.Clips[i]}"));
                    if (p.ClipDurs != null && i < p.ClipDurs.Count && Math.Abs(p.ClipDurs[i] - mi.Duration) > 0.05)
                        issues.Add((false, $"Clip {i + 1}: stored duration ({F(p.ClipDurs[i])}) differs from the actual duration ({F(mi.Duration)}); the file may have changed, cuts may shift."));
                }
                catch (Exception e) { issues.Add((true, $"Cannot open clip {i + 1}: {e.Message}")); }
            }
            if (!string.IsNullOrEmpty(p.Mp3) && File.Exists(p.Mp3))
            {
                try
                {
                    var mi = await FF.Probe(p.Mp3);
                    double skip = MusicClip.Skip(p.Mp3Offset, p.Mp3In);
                    if (mi.Duration > 0 && skip >= mi.Duration - 0.05) issues.Add((true, $"Music starts at {Clock(skip)} of the song but the song is {Clock(mi.Duration)}: the music is not heard (Mp3Offset / Mp3In)."));
                }
                catch (Exception e) { issues.Add((true, $"Cannot open the music: {e.Message}")); }
            }
            foreach (var L in (p.Layers ?? new()).Where(l => l.Kind == LayerKind.Video && File.Exists(l.VideoPath ?? "")))
            {
                try
                {
                    var mi = await FF.Probe(L.VideoPath);
                    int n = p.Layers.IndexOf(L) + 1;
                    if (L.ClipDur > 0 && Math.Abs(L.ClipDur - mi.Duration) > 0.05) issues.Add((false, $"Layer {n}: stored video duration ({F(L.ClipDur)}) differs from the actual duration ({F(mi.Duration)})."));
                    if (L.HasAudio && !mi.HasAudio) issues.Add((false, $"Layer {n}: the video has no audio (HasAudio is wrong; export probes the file, so this is harmless)."));
                }
                catch { }
            }
            var o = await Headless.Open(Proj.PathOf(path));
            var S = p.Subs ?? new();
            int hidden = Enumerable.Range(0, S.Count).Count(i => SubOut(o, S, i) == null);
            if (hidden > 0) issues.Add((false, $"{hidden} subtitle line(s) fall in cut regions (not visible)."));
        }
        int errs = issues.Count(x => x.error);
        if (issues.Count == 0) Out.Say("No problems ✓");
        foreach (var (err, m) in issues) Out.Say((err ? "ERROR:   " : "warning: ") + m);
        if (issues.Count > 0) Out.Say($"{errs} error(s), {issues.Count - errs} warning(s)");
        Out.Put("valid", errs == 0);
        Out.Put("issues", issues.Select(x => new { error = x.error, message = x.msg }));
        return errs > 0 ? 1 : 0;
    }

    static Task<int> GetField(Args a)
    {
        var p = a.Pos(1, 2, "project");
        var proj = Proj.Read(p[0]);
        var root = JsonNode.Parse(JsonSerializer.Serialize(proj, ProjectFile.Json)) as JsonObject;
        JsonNode val = root; string norm = "";
        if (p.Count == 2)
        {
            var (parent, key, idx, _, n) = FieldPath.Resolve(root, p[1], false);
            val = key != null ? parent[key] : parent.AsArray()[idx]; norm = n;
        }
        var txt = val?.ToJsonString(Out.Opts) ?? "null";
        if (Out.Json) { Out.Put("field", norm); Out.Put("value", val?.DeepClone()); }
        else Console.WriteLine(txt);
        return Task.FromResult(0);
    }

    static Task<int> History(Args a)
    {
        var path = Proj.PathOf(a.Pos(1, 1, "project")[0]);
        var list = ProjectHistory.Entries(path);
        if (list.Count == 0) Out.Say("No backups.");
        else
        {
            Out.Say($"{list.Count} backup(s) (newest first) · folder: {ProjectHistory.Dir(path)}");
            foreach (var f in list) Out.Say($"  {ProjectHistory.Label(f)}   {f}");
            Out.Say("To undo the last change: cutline-cli undo <project>. To return to a specific backup, copy that file over the project.");
        }
        Out.Put("dir", ProjectHistory.Dir(path));
        Out.Put("backups", list.Select(f => new { time = ProjectHistory.Label(f), path = f }));
        return Task.FromResult(0);
    }
}
