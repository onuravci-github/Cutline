using System.IO;
using System.Windows.Media;
using VideoEditor;
using static CutlineCli.P;

namespace CutlineCli;

/// Layer and subtitle commands. All times are OUTPUT seconds.
static partial class Program
{
    // ================================================================ adding layers
    /// Common layer options (position, size, animation, track)
    sealed class LayerOpts
    {
        public double? At, Dur, End, X, Y, Scale, Rot, Opacity, Volume;
        public string Anim, Mask, Font; public Color? Color, BgColor; public int? Track;
        public static LayerOpts Read(Args a) => new()
        {
            At = a.Time("--at", 0), Dur = a.Time("--dur", 0.05), End = a.Time("--end", 0.05),
            X = a.Num("--x", -1, 2), Y = a.Num("--y", -1, 2), Scale = a.Num("--scale", 0.01, 20), Rot = a.Num("--rot", -360, 360), Opacity = a.Num("--opacity", 0, 1),
            Volume = a.Num("--volume", 0, Check.MaxVol, "--vol"),
            Anim = a.Str("--anim") is { } an ? Choice(an, OverlayRenderer.Anims.Select(x => x.Key), "animation") : null,
            Mask = a.Str("--mask") is { } m ? Choice(m, OverlayRenderer.Masks.Select(x => x.Key), "mask") : null,
            Font = a.Str("--font"),
            Color = a.Str("--color") is { } c ? P.Color(c, "--color") : null,
            BgColor = a.Str("--bg-color") is { } b ? P.Color(b, "--bg-color") : null,
            Track = a.Int("--track", 2, Tracks.Max + 2),   // V2…V21 (same limit as the app)
        };

        public void ApplyLook(OverlayLayer L, bool template = false)
        {
            if (X != null) L.X = X.Value; if (Y != null) L.Y = Y.Value; if (Rot != null) L.Rotation = Rot.Value; if (Opacity != null) L.Opacity = Opacity.Value;
            if (Anim != null) L.Anim = Anim; if (Mask != null) L.Mask = Mask;
            if (Font != null)
            {
                if (!Check.FontOk(Font)) Out.Warn($"Font \"{Font}\" is not installed on this computer; another font will be used instead.");
                L.Font = Font;
            }
            if (Color != null) { if (template) L.C1 = Color.Value; else L.TextColor = Color.Value; }
            if (BgColor is { } bc) { L.Bg = true; L.Outline = false; L.BgColor = System.Windows.Media.Color.FromRgb(bc.R, bc.G, bc.B); L.BgOpacity = bc.A / 255.0; }
            // volume does not touch HasAudio: HasAudio is only the file's real audio stream (IP4); muting is done with Mute
            if (Volume != null && L.Kind == LayerKind.Video) L.Volume = Volume.Value;
        }
    }

    static async Task<int> AddLayer(string path, OverlayLayer L, LayerOpts lo, double defDur, double maxDur = double.MaxValue)
    {
        var o = await Proj.Open(path);
        double tot = o.OutTotal;
        if (lo.Dur != null && lo.End != null) throw new CliError("--dur and --end cannot be used together.", null, 2);
        double at = lo.At ?? 0;
        if (at >= tot - 0.05) throw new CliError($"--at {F(at)}: the video is {F(tot)} s long (output duration). The layer must start inside the video.", "Clip boundaries and output duration: cutline-cli show <project>");
        double end = lo.End ?? at + Math.Min(lo.Dur ?? defDur, maxDur);
        if (end <= at) throw new CliError($"--end ({F(end)}) must be greater than --at ({F(at)}).", null, 2);
        if (lo.End == null && lo.Dur == null && at + defDur > tot) end = tot;
        if (end > tot + 1e-3) { Out.Warn($"The layer went past the end of the video ({F(tot)} s); it was shortened to end at {F(tot)} s."); end = tot; }
        L.Start = at; L.End = end;
        if (LayerLink.ClampVideoEnd(L, tot) && end - L.End > 0.01) Out.Warn($"The video ends at {F(LayerLink.VideoEnd(L))} s (end of the source); the layer was shortened to end there.");
        var p = o.P; p.Layers ??= new(); p.Tracks ??= new();
        // track: without --track, the first track free at that time (from V2 up; as in Cutline). If the given track is busy then, the first free track above it.
        int want = lo.Track is { } tr ? tr - 2 : 0;   // --track 2 = V2
        L.Track = Tracks.FirstFree(p.Layers, L.Start, L.End, want);
        if (lo.Track != null && L.Track != want) Out.Warn($"{Tracks.Name(want)} is busy at that time; the layer was put on track {Tracks.Name(L.Track)} (layers on the same track do not overlap).");
        if (Tracks.IsLocked(p.Tracks, L.Track)) Out.Warn($"{Tracks.Name(L.Track)} is locked in Cutline.");
        p.Layers.Add(L);
        int placed = L.Track;
        Tracks.Tidy(p.Layers, p.Tracks);   // higher tracks are drawn on top (stable sort), empty tracks are compacted
        if (lo.Track != null && placed == want && L.Track != want) Out.Warn($"The layer was put on track {Tracks.Name(L.Track)} so that no empty track is left in between (empty tracks are compacted).");
        int no = p.Layers.IndexOf(L);
        Proj.Save(path, p);
        Out.Say($"Added: layer {no + 1}, {L.Kind} {Tracks.Name(L.Track)}, output {T(L.Start)}–{T(L.End)} s: {LayerWhat(L)}");
        Out.Put("layer", LayerObj(L, no, p.Tracks));
        return 0;
    }

    static async Task<int> AddText(Args a)
    {
        var lo = LayerOpts.Read(a);
        double sc = a.Num("--scale", 0.01, 20) ?? 1;
        bool nobg = a.Flag("--nobg");
        var p0 = a.Pos(2, 2, "project and text");
        if (string.IsNullOrWhiteSpace(p0[1])) throw new CliError("The text is empty.", null, 2);
        var L = new OverlayLayer { Kind = LayerKind.Text, Name = Loc.T("sel.text_layer_name"), Text = Text(p0[1]), X = 0.5, Y = 0.8, Scale = lo.Scale ?? sc, Bg = !nobg, Outline = nobg };
        lo.ApplyLook(L);
        if (nobg && lo.BgColor != null) throw new CliError("--nobg and --bg-color cannot be used together.", null, 2);
        return await AddLayer(p0[0], L, lo, 3);
    }

    static async Task<int> AddTitle(Args a)
    {
        var lo = LayerOpts.Read(a);
        string sub = a.Str("--sub");
        var p0 = a.Pos(3, 3, "project, template and text");
        var key = Choice(p0[1], Templates.All.Select(d => d.Key), "title template");
        var def = Templates.All.First(d => d.Key == key);
        var L = Templates.NewTemplate(def);
        L.Text = Text(p0[2]);
        if (sub != null) { if (!def.UsesSub) Out.Warn($"Template \"{def.Key}\" does not show a second line; --sub is ignored."); L.Sub = Text(sub); }
        if (lo.Scale != null) L.Scale = lo.Scale.Value;
        lo.ApplyLook(L, true);
        return await AddLayer(p0[0], L, lo, 3);
    }

    static async Task<int> AddImage(Args a)
    {
        var lo = LayerOpts.Read(a);
        string layout = a.Str("--layout") is { } ly ? Choice(ly, Layouts.Keys, "layout") : "pip";
        var p0 = a.Pos(2, 2, "project and image");
        var file = FullPath(p0[1], "Image");
        if (OverlayRenderer.LoadImage(file) == null) throw new CliError("Could not open the image: " + Path.GetFileName(file), "PNG, JPG, WEBP and BMP are supported.");
        var o = await Proj.Open(p0[0]);
        var L = new OverlayLayer { Kind = LayerKind.Image, ImagePath = file, Name = Path.GetFileName(file), Shadow = false, Bg = false };
        Layouts.Apply(L, layout, o.W, o.H);
        if (lo.Scale != null) L.Scale *= lo.Scale.Value;
        lo.ApplyLook(L);
        return await AddLayer(p0[0], L, lo, 4);
    }

    static async Task<int> AddVideo(Args a)
    {
        var lo = LayerOpts.Read(a);
        string layout = a.Str("--layout") is { } ly ? Choice(ly, Layouts.Keys, "layout") : "full";
        double srcIn = a.Time("--in", 0) ?? 0;
        double speed = a.Num("--speed", SegOps.MinSpeed, SegOps.MaxSpeed) ?? 1;
        bool cut = a.Flag("--cut"), mute = a.Flag("--mute"), rev = a.Flag("--reverse");
        var p0 = a.Pos(2, 2, "project and video");
        var (file, mi) = await ProbeVideo(p0[1]);
        if (srcIn >= mi.Duration - 0.1) throw new CliError($"--in {F(srcIn)}: the video is {F(mi.Duration)} s long.", null, 2);
        if (cut && !AiService.Available) throw new CliError("--cut needs AI, but the optional component is not installed (Python 3 + torch, transformers, pillow, numpy; script: <install folder>\\ai\\cutline_ai.py).", "README: Optional components");
        if (!mi.HasAudio && (mute || lo.Volume != null)) Out.Warn($"{Path.GetFileName(file)} has no audio; audio settings change nothing.");
        var o = await Proj.Open(p0[0]);
        // HasAudio = the file's real audio stream; --mute turns the audio off (Mute), the volume level is kept (as in the app, IP4)
        var L = new OverlayLayer { Kind = LayerKind.Video, VideoPath = file, Name = Path.GetFileName(file), ClipDur = mi.Duration, VW0 = mi.Width, VH0 = mi.Height, HasAudio = mi.HasAudio, Mute = mute, Volume = 1, Shadow = false, Bg = false, Anim = "none", SrcIn = srcIn, AiCut = cut, Speed = Math.Abs(speed - 1) < 1e-9 ? 1 : speed, Reverse = rev };
        Layouts.Apply(L, layout, o.W, o.H);
        if (lo.Scale != null) L.Scale *= lo.Scale.Value;
        lo.ApplyLook(L);
        double len = (mi.Duration - srcIn) / speed;   // output seconds: duration × speed is read from the clip
        if (lo.Dur > len + 0.01) Out.Warn($"From {F(srcIn)} s on, the video lasts only {F(len)} s{(Math.Abs(speed - 1) > 1e-9 ? $" at {F(speed)}x speed" : "")}; the layer lasts that long.");
        int r = await AddLayer(p0[0], L, lo, len, len);
        if (cut) Out.Say("Note: the person is separated during export (the first time can take a few minutes).");
        if (rev) Out.Say("Note: reverse playback is applied on export (the Cutline preview plays it forward).");
        return r;
    }

    // ================================================================ editing layers
    static List<int> LayerNos(List<OverlayLayer> L, IEnumerable<string> xs)
    {
        if (L.Count == 0) throw new CliError("The project has no layers.");
        var r = new List<int>();
        foreach (var x in xs)
        {
            if (x == "all") return Enumerable.Range(0, L.Count).ToList();
            r.Add(Int(x, "layer number", 1, L.Count) - 1);
        }
        return r.Distinct().ToList();
    }

    static async Task<int> LayerSet(Args a)
    {
        var lo = LayerOpts.Read(a);
        string text = a.Str("--text"), sub = a.Str("--sub");
        bool? bg = a.OnOff("--bg", "--nobg"), aicut = a.OnOff("--cut", "--no-cut"), vis = a.OnOff("--show", "--hide");
        // video layer (IP4 / UI2 / UX round 2): speed, source in point, audio, reverse, color; animation in / out (NoAnimIn / NoAnimOut)
        double? speed = a.Num("--speed", SegOps.MinSpeed, SegOps.MaxSpeed), srcIn = a.Time("--in", 0);
        bool? mute = a.OnOff("--mute", "--unmute"), rev = a.OnOff("--reverse", "--no-reverse");
        double? br = a.Num("--bright", -1, 1), co = a.Num("--contrast", 0, 3), sa = a.Num("--sat", 0, 3), ga = a.Num("--gamma", 0.1, 3);
        bool? animIn = a.OnOff("--anim-in", "--no-anim-in"), animOut = a.OnOff("--anim-out", "--no-anim-out");
        // DD1: crop of an image / video layer (Crop tool, layer mode); the remaining area stays in place on screen
        (double l, double t, double r, double b)? crop = a.Str("--crop") is { } cs ? P.Crop(cs, "--crop") : null;
        if (a.Flag("--no-crop")) { if (crop != null) throw new CliError("--crop and --no-crop cannot be used together.", null, 2); crop = (0, 0, 0, 0); }
        var p0 = a.Pos(2, 2, "project and layer number (or all)");
        var o = await Proj.Open(p0[0]);
        var p = o.P; var L = p.Layers ?? new();
        var idx = LayerNos(L, new[] { p0[1] });
        double tot = o.OutTotal;
        if (lo.Dur != null && lo.End != null) throw new CliError("--dur and --end cannot be used together.", null, 2);
        var targets = idx.Select(i => L[i]).ToList();
        bool videoOnly = speed != null || srcIn != null || mute != null || rev != null || br != null || co != null || sa != null || ga != null || lo.Volume != null;
        if (crop != null && !targets.Any(l => l.Maskable))
            throw new CliError("Text cannot be cropped: --crop works only on image and video layers.", "Layer types: cutline-cli layers <project>", 2);
        if (videoOnly && !targets.Any(l => l.Kind == LayerKind.Video))
            throw new CliError("--speed, --in, --volume, --mute, --reverse and the color settings exist only on video layers.", "Layer types: cutline-cli layers <project>", 2);
        foreach (var l in targets)
        {
            int no = L.IndexOf(l) + 1;
            bool vid = l.Kind == LayerKind.Video;
            if (videoOnly && !vid && p0[1] != "all") Out.Warn($"Layer {no} is not a video; the video settings were ignored.");
            // speed (the app's SetLayersSpeed): start fixed, duration × old/new; limited by the next layer (same track), the end of the source and the end of the video; keyframes scale proportionally
            if (speed != null && vid)
            {
                double old = LayerLink.SpeedOf(l), k = old / speed.Value;
                double d = (l.End - l.Start) * k;
                l.Speed = Math.Abs(speed.Value - 1) < 1e-9 ? 1 : speed.Value;
                double next = L.Where(x => x != l && x.Track == l.Track && x.Start >= l.Start + 1e-6).Select(x => x.Start).DefaultIfEmpty(double.MaxValue).Min();
                double end = Math.Min(Math.Min(l.Start + d, tot), Math.Min(LayerLink.VideoEnd(l), next));
                l.End = Math.Max(l.Start + 0.1, end);
                if (l.Keys?.Count > 0) foreach (var key in l.Keys) key.T = Math.Clamp(key.T * k, 0, l.End - l.Start);
            }
            if (lo.At != null)
            {
                if (lo.At >= tot - 0.05) throw new CliError($"--at {F(lo.At.Value)}: the video is {F(tot)} s long.", null, 2);
                double d = l.End - l.Start; l.Start = lo.At.Value; l.End = l.Start + d;
            }
            if (lo.Dur != null) l.End = l.Start + lo.Dur.Value;
            if (lo.End != null) { if (lo.End <= l.Start) throw new CliError($"Layer {no}: --end ({F(lo.End.Value)}) must be greater than the start ({F(l.Start)}).", null, 2); l.End = lo.End.Value; }
            // source in point (Alt+drag / Source slider in Cutline): the layer stays in place, a different moment of the video shows
            if (srcIn != null && vid)
            {
                if (l.ClipDur > 0 && srcIn > l.ClipDur - 0.1) throw new CliError($"Layer {no}: --in {F(srcIn.Value)}: the video is {F(l.ClipDur)} s long.", null, 2);
                l.SrcIn = srcIn.Value;
            }
            if (vid)
            {
                double e0 = l.End;
                if (LayerLink.ClampVideoEnd(l, double.MaxValue) && e0 - l.End > 0.01)
                    Out.Warn($"The video of layer {no} ends at {F(LayerLink.VideoEnd(l))} s (end of the source); the layer was shortened to end there.");
                if (mute != null) l.Mute = mute.Value;   // Volume is kept
                if (rev != null) l.Reverse = rev.Value;
                if (br != null) l.Bright = br.Value; if (co != null) l.Contrast = co.Value; if (sa != null) l.Sat = sa.Value; if (ga != null) l.Gamma = ga.Value;
                if (!l.HasAudio && (mute != null || lo.Volume != null)) Out.Warn($"The video of layer {no} has no audio; audio settings change nothing.");
            }
            if (animIn != null) l.NoAnimIn = !animIn.Value;
            if (animOut != null) l.NoAnimOut = !animOut.Value;
            if (l.End > tot + 1e-3) { Out.Warn($"Layer {no} went past the end of the video; it was shortened to end at {F(tot)} s."); l.End = tot; }
            if (crop is { } c)
            {
                if (!l.Maskable) { if (p0[1] != "all") Out.Warn($"Layer {no} is text; crop ignored."); }
                else { LayerCrop.Normalize(l); LayerCrop.SetKeep(l, c.l, c.t, c.r, c.b, o.W, o.H); }
            }
            if (lo.Scale != null) l.Scale = lo.Scale.Value;
            if (l.Keys?.Count > 0 && (lo.X != null || lo.Y != null || lo.Scale != null || lo.Rot != null || lo.Opacity != null))
                Out.Warn($"Layer {no} has keyframes; position/size/rotation/opacity come from them. To change them use layer-key or layer-key --clear.");
            lo.ApplyLook(l, l.Kind == LayerKind.Template);
            if (text != null) { if (!l.UsesText) throw new CliError($"Layer {no} has no text ({l.Kind}).", null, 2); l.Text = Text(text); }
            if (sub != null) { if (!l.UsesSub) Out.Warn($"Layer {no} does not show a second line."); l.Sub = Text(sub); }
            if (bg != null) { if (!l.UsesText) Out.Warn($"Layer {no} is not text; --bg/--nobg ignored."); else { l.Bg = bg.Value; l.Outline = !bg.Value; } }
            if (aicut != null) { if (l.Kind != LayerKind.Video) throw new CliError($"Layer {no} is not a video; --cut works only on video layers.", null, 2); l.AiCut = aicut.Value; }
            if (vis != null) l.Visible = vis.Value;
            if (lo.Track != null)
            {
                int want = lo.Track.Value - 2;
                l.Track = Tracks.FirstFree(L, l.Start, l.End, want, new[] { l });
                if (l.Track != want) Out.Warn($"Layer {no}: {Tracks.Name(want)} is busy at that time; put on track {Tracks.Name(l.Track)}.");
            }
            else if (!Tracks.Free(L, l.Track, l.Start, l.End, new[] { l })) Out.Warn($"Layer {no} overlaps another layer on track {Tracks.Name(l.Track)}; move it to another track with --track.");
            if (Tracks.IsLocked(p.Tracks, l.Track)) Out.Warn($"Layer {no} is on a track locked in Cutline ({Tracks.Name(l.Track)}); changed anyway.");
        }
        p.Layers = L; p.Tracks ??= new();
        Tracks.Tidy(p.Layers, p.Tracks);
        Proj.Save(p0[0], p);
        foreach (var l in targets) Out.Say(LayerLine(l, p.Layers.IndexOf(l), p.Tracks).TrimStart());
        Out.Put("layers", targets.Select(l => LayerObj(l, p.Layers.IndexOf(l), p.Tracks)));
        if (lo.Track != null) Out.Say("Note: layer numbers can change when the track changes (cutline-cli layers).");
        return 0;
    }

    /// Splits a layer at the given OUTPUT times (Cutline's S / Split with a layer selected). The rule is in shared code: LayerLink.Split
    /// (on a video layer the right piece continues from the same point; on a reversed layer the left piece shows the end of the source; keyframes are split).
    static async Task<int> LayerSplit(Args a)
    {
        var p0 = a.Pos(3, int.MaxValue, "project, layer number and time");
        var o = await Proj.Open(p0[0]);
        var p = o.P; var L = p.Layers ?? new();
        int i = LayerNos(L, new[] { p0[1] })[0];
        var l = L[i];
        var ts = p0.Skip(2).Select(x => Time(x, "time", 0)).Distinct().OrderByDescending(x => x).ToList();
        foreach (var t in ts)
            if (t <= l.Start + 0.05 || t >= l.End - 0.05)
                throw new CliError($"{F(t)} s is not inside layer {i + 1} ({T(l.Start)}–{T(l.End)}; it cannot be closer than 0.05 s to its ends).", "Times are OUTPUT seconds: cutline-cli layers <project>", 2);
        if (Tracks.IsLocked(p.Tracks, l.Track)) Out.Warn($"{Tracks.Name(l.Track)} is locked in Cutline; split anyway.");
        var pieces = new List<OverlayLayer> { l };
        foreach (var t in ts)   // from last to first: each time the left piece (l) is split and the right piece goes right after it
        {
            var r = LayerLink.Split(l, t);
            L.Insert(L.IndexOf(l) + 1, r);
            pieces.Insert(1, r);
        }
        p.Layers = L; p.Tracks ??= new();
        Tracks.Tidy(p.Layers, p.Tracks);
        Proj.Save(p0[0], p);
        Out.Say($"Layer {i + 1} was split into {pieces.Count} pieces ({LayerWhat(l)}):");
        foreach (var x in pieces) Out.Say(LayerLine(x, p.Layers.IndexOf(x), p.Tracks).TrimStart());
        Out.Put("layers", pieces.Select(x => LayerObj(x, p.Layers.IndexOf(x), p.Tracks)));
        Out.Say("Note: layer numbers changed (cutline-cli layers).");
        return 0;
    }

    /// Freezes a frame of a video layer (Cutline's Freeze with a video layer selected): the current frame becomes an image layer of --dur s
    /// on the same track with the same position / size / crop / mask; the layer is split, the right piece and later layers on the track shift. Shared code: LayerLink.Freeze.
    static async Task<int> LayerFreeze(Args a)
    {
        double dur = a.Num("--dur", 0.2, 30) ?? 2;
        var p0 = a.Pos(3, 3, "project, layer number and time");
        var o = await Proj.Open(p0[0]);
        var p = o.P; var L = p.Layers ?? new();
        int i = LayerNos(L, new[] { p0[1] })[0];
        var l = L[i];
        if (l.Kind != LayerKind.Video) throw new CliError($"Layer {i + 1} is not a video ({l.Kind}); frames can only be frozen on video layers.", "On the main video: cutline-cli freeze <project> <sec>", 2);
        if (string.IsNullOrEmpty(l.VideoPath) || !File.Exists(l.VideoPath)) throw new CliError($"The video of layer {i + 1} was not found: {l.VideoPath}");
        double t = Time(p0[2], "time", 0), shown = LayerLink.ShownEnd(l), tot = o.OutTotal;
        if (t < l.Start + 0.02 || t > shown - 0.02) throw new CliError($"{F(t)} s is not inside layer {i + 1} ({T(l.Start)}–{T(shown)}).", "Times are OUTPUT seconds: cutline-cli layers <project>", 2);
        double d = LayerLink.FreezeRoom(L, l, t, dur, tot);
        if (d < 0.1) throw new CliError("No room left at the end of the video: could not freeze (the right piece and later layers on the track shift).");
        var (_, mi) = await ProbeVideo(l.VideoPath);
        string dir = Path.Combine(Path.GetDirectoryName(Proj.PathOf(p0[0])), Loc.T("tl.freeze.folder"));   // "Frozen frames"; follows the app language (same as TlInlineUI)
        Directory.CreateDirectory(dir);
        string png = LayerLink.FreezePngPath(l, t, dir);
        Out.Log("grabbing the frame");
        var r = await FF.Run(LayerLink.FreezeFrameArgs(l, t, mi.Fps, png), 0, null, default);
        if (r.code != 0 || !File.Exists(png)) throw new CliError("Could not grab the frame: " + Tail(r.err));
        if (Tracks.IsLocked(p.Tracks, l.Track)) Out.Warn($"{Tracks.Name(l.Track)} is locked in Cutline; frozen anyway.");
        if (d < dur - 1e-3) Out.Warn($"Little room at the end of the video: the frame was frozen for {F(d)} s.");
        var img = LayerLink.Freeze(L, l, t, d, tot, png, (x, at) => { var rr = LayerLink.Split(x, at); L.Insert(L.IndexOf(x) + 1, rr); return rr; });
        p.Layers = L; p.Tracks ??= new();
        Tracks.Tidy(p.Layers, p.Tracks);
        Proj.Save(p0[0], p);
        int no = p.Layers.IndexOf(img);
        Out.Say($"Frame frozen: layer {no + 1} (image, {Tracks.Name(img.Track)}) output {T(img.Start)}–{T(img.End)} s · {png}");
        Out.Say("Note: layer numbers changed (cutline-cli layers).");
        Out.Put("layer", LayerObj(img, no, p.Tracks)); Out.Put("png", png); Out.Put("dur", R(d));
        return 0;
    }

    static Task<int> LayerKey(Args a)
    {
        double? x = a.Num("--x", -1, 2), y = a.Num("--y", -1, 2), sc = a.Num("--scale", 0.01, 20), rot = a.Num("--rot", -3600, 3600), op = a.Num("--opacity", 0, 1);
        bool clear = a.Flag("--clear");
        var p0 = a.Pos(2, 3, "project, layer number and time");
        var p = Proj.Read(p0[0]);
        var L = p.Layers ?? new();
        int i = LayerNos(L, new[] { p0[1] })[0];
        var l = L[i];
        if (clear)
        {
            int n = l.Keys?.Count ?? 0; l.Keys = new();
            Proj.Save(p0[0], p);
            Out.Say($"Removed {n} keyframes from layer {i + 1} (the layer is static).");
            return Task.FromResult(0);
        }
        if (p0.Count < 3) throw new CliError("The keyframe time (output seconds) is missing.", a.Usage, 2);
        double t = Time(p0[2], "time", 0);
        if (t < l.Start - 1e-3 || t > l.End + 1e-3) throw new CliError($"{F(t)} s is outside the layer ({T(l.Start)}–{T(l.End)}).", "The keyframe time is in OUTPUT seconds and must be inside the layer.", 2);
        if (x == null && y == null && sc == null && rot == null && op == null) throw new CliError("No value given (--x, --y, --scale, --rot, --opacity).", a.Usage, 2);
        double rel = Math.Clamp(t - l.Start, 0, l.End - l.Start);
        l.Keys ??= new();
        bool first = l.Keys.Count == 0;
        if (first && rel > 0.02)
        {
            // motion starts from the layer's own values
            l.Keys.Add(new LayerKey { T = 0, X = l.X, Y = l.Y, Scale = l.Scale, Rotation = l.Rotation, Opacity = l.Opacity });
            Out.Say($"A keyframe with the current values was also added at the start of the layer ({T(l.Start)} s).");
        }
        var cur = l.Clone(); KeyAnim.Apply(cur, rel);
        var k = l.Keys.FirstOrDefault(q => Math.Abs(q.T - rel) <= 0.02);
        if (k == null) { k = new LayerKey { T = rel, X = cur.X, Y = cur.Y, Scale = cur.Scale, Rotation = cur.Rotation, Opacity = cur.Opacity }; l.Keys.Add(k); }
        if (x != null) k.X = x.Value; if (y != null) k.Y = y.Value; if (sc != null) k.Scale = sc.Value; if (rot != null) k.Rotation = rot.Value; if (op != null) k.Opacity = op.Value;
        l.Keys.Sort((q, w) => q.T.CompareTo(w.T));
        Proj.Save(p0[0], p);
        Out.Say($"Layer {i + 1}, {T(t)} s: position {F(k.X)},{F(k.Y)} scale {F(k.Scale)} rotation {F(k.Rotation)} opacity {F(k.Opacity)} · {l.Keys.Count} keyframes");
        if (l.Keys.Count == 1) Out.Say("Motion needs at least two keyframes.");
        Out.Put("layer", LayerObj(l, i));
        return Task.FromResult(0);
    }

    /// Track name: V2, v3, 4 (= V4), V1, music / A
    static int TrackOf(string s)
    {
        var t = s.Trim().ToLowerInvariant();
        if (t is "music" or "a" or "a1") return Tracks.Music;
        if (t.StartsWith("v")) t = t[1..];
        if (!int.TryParse(t, out int n) || n < 1 || n > Tracks.Max + 2) throw new CliError($"Could not parse the track name: {s}", $"V1 (main video), V2…V{Tracks.Max + 2} (layer tracks) or music", 2);
        return n == 1 ? Tracks.Main : n - 2;
    }

    /// Track state: hide / mute / lock (Cutline's track header buttons). Without options it lists the tracks.
    static Task<int> TrackCmd(Args a)
    {
        bool? hide = a.OnOff("--hide", "--show"), mute = a.OnOff("--mute", "--unmute"), lck = a.OnOff("--lock", "--unlock");
        var p0 = a.Pos(1, 2, "project [and track]");
        var p = Proj.Read(p0[0]);
        p.Layers ??= new(); p.Tracks ??= new();
        if (p0.Count == 1 || (hide == null && mute == null && lck == null))
        {
            var rows = new List<object>();
            int top = p.Layers.Count == 0 ? -1 : p.Layers.Max(l => l.Track);
            for (int t = top; t >= Tracks.Music; t--)
            {
                if (t == Tracks.Music && string.IsNullOrEmpty(p.Mp3)) continue;
                int n = t >= 0 ? p.Layers.Count(l => l.Track == t) : 0;
                var s = Tracks.Get(p.Tracks, t);
                bool m = t == Tracks.Main ? p.Mute : s?.Muted == true;
                string what = t == Tracks.Main ? "main video" : t == Tracks.Music ? Path.GetFileName(p.Mp3) : $"{n} layers";
                var f = new List<string>();
                if (s?.Hidden == true) f.Add("hidden"); if (m) f.Add("muted"); if (s?.Locked == true) f.Add("locked");
                Out.Say($"  {Tracks.Name(t),-6} {what}{(f.Count > 0 ? "  · " + string.Join(", ", f) : "")}");
                rows.Add(new { track = Tracks.Name(t), layers = t >= 0 ? n : (int?)null, hidden = s?.Hidden == true, muted = m, locked = s?.Locked == true });
            }
            Out.Put("tracks", rows);
            return Task.FromResult(0);
        }
        int tr = TrackOf(p0[1]);
        string name = Tracks.Name(tr);
        if (tr >= 0 && !p.Layers.Any(l => l.Track == tr)) throw new CliError($"{name} is empty (no layers on this track).", "To see the tracks: cutline-cli track <project>");
        if (tr == Tracks.Main && hide != null) throw new CliError("V1 (main video) cannot be hidden.", "To mute the video audio: --mute", 2);
        if (tr == Tracks.Music && (hide != null || lck != null)) throw new CliError("Only --mute / --unmute work on the music track.", null, 2);
        if (tr == Tracks.Music && string.IsNullOrEmpty(p.Mp3)) throw new CliError("The project has no music.");
        if (tr == Tracks.Main && mute != null) { p.Mute = mute.Value; mute = null; }   // V1 speaker = the videos' audio (Mute)
        if (hide != null || mute != null || lck != null)
            Tracks.Set(p.Tracks, tr, s => { if (hide != null) s.Hidden = hide.Value; if (mute != null) s.Muted = mute.Value; if (lck != null) s.Locked = lck.Value; });
        Proj.Save(p0[0], p);
        var st = Tracks.Get(p.Tracks, tr);
        var flags = new List<string>();
        if (st?.Hidden == true) flags.Add("hidden (invisible in preview and export)");
        if ((tr == Tracks.Main ? p.Mute : st?.Muted == true)) flags.Add("muted");
        if (st?.Locked == true) flags.Add("locked (cannot be moved / deleted in Cutline)");
        Out.Say($"{name}: " + (flags.Count > 0 ? string.Join(", ", flags) : "visible, audible, unlocked"));
        Out.Put("track", name); Out.Put("hidden", st?.Hidden == true); Out.Put("muted", tr == Tracks.Main ? p.Mute : st?.Muted == true); Out.Put("locked", st?.Locked == true);
        return Task.FromResult(0);
    }

    static Task<int> RemoveLayer(Args a)
    {
        var p0 = a.Pos(2, int.MaxValue, "project and layer number (or all)");
        var p = Proj.Read(p0[0]);
        var L = p.Layers ?? new();
        var idx = LayerNos(L, p0.Skip(1)).OrderByDescending(i => i).ToList();
        var gone = idx.Select(i => $"{i + 1}. {LayerWhat(L[i])}").Reverse().ToList();
        foreach (var i in idx) L.RemoveAt(i);
        p.Layers = L;
        Proj.Save(p0[0], p);
        Out.Say($"Removed: {string.Join(", ", gone)}. {L.Count} layers left" + (L.Count > 0 ? " (numbers changed: cutline-cli layers)" : ""));
        Out.Put("removed", idx.Count); Out.Put("remaining", L.Count);
        return Task.FromResult(0);
    }

    // ================================================================ subtitles
    static (double s, double e) SubRange(Headless.Opened o, double s, double e)
    {
        double tot = o.OutTotal;
        if (e <= s) throw new CliError($"End ({F(e)}) must be greater than start ({F(s)}).", null, 2);
        if (s >= tot - 0.05) throw new CliError($"Start ({F(s)}) is past the end of the video (output duration {F(tot)} s).", null, 2);
        if (e > tot) { Out.Warn($"End moved to the end of the video ({F(tot)} s)."); e = tot; }
        return (SrcT(o, s) - o.P.SubOffset, SrcT(o, e) - o.P.SubOffset);
    }

    static async Task<int> AddSub(Args a)
    {
        var p0 = a.Pos(4, 4, "project, start, end and text");
        var o = await Proj.Open(p0[0]);
        var p = o.P; p.Subs ??= new();
        double s = Time(p0[1], "start", 0), e = Time(p0[2], "end", 0);
        var (ss, se) = SubRange(o, s, e);
        if (string.IsNullOrWhiteSpace(p0[3])) throw new CliError("The text is empty.", null, 2);
        var cue = new SubCue { Start = ss, End = se, Text = Text(p0[3]) };
        foreach (var c in p.Subs) if (c.Start < se - 1e-3 && c.End > ss + 1e-3) { Out.Warn($"Overlaps the line \"{OneLine(c.Text)}\"; both are shown, one above the other."); break; }
        if (p.Subs.Count == 0) p.SubBurn = true;
        p.Subs.Add(cue);
        p.Subs = p.Subs.OrderBy(c => c.Start).ToList();
        Proj.Save(p0[0], p);
        Out.Say($"Subtitle added: line {p.Subs.IndexOf(cue) + 1}, output {T(s)}–{T(Math.Min(e, o.OutTotal))} ({p.Subs.Count} lines)" + (p.SubBurn ? "" : "  · WARNING: SubBurn is off, it is not burned into the video"));
        Out.Put("no", p.Subs.IndexOf(cue) + 1); Out.Put("count", p.Subs.Count);
        return 0;
    }

    static List<int> SubNos(List<SubCue> S, IEnumerable<string> xs)
    {
        if (S.Count == 0) throw new CliError("The project has no subtitles.");
        var r = new List<int>();
        foreach (var x in xs)
        {
            if (x == "all") return Enumerable.Range(0, S.Count).ToList();
            r.Add(Int(x, "subtitle number", 1, S.Count) - 1);
        }
        return r.Distinct().ToList();
    }

    static async Task<int> SubSet(Args a)
    {
        string text = a.Str("--text"); double? s = a.Time("--start", 0), e = a.Time("--end", 0);
        var p0 = a.Pos(2, 2, "project and subtitle number");
        var o = await Proj.Open(p0[0]);
        var S = o.P.Subs ?? new();
        int i = SubNos(S, new[] { p0[1] })[0];
        if (text == null && s == null && e == null) throw new CliError("Nothing to change was given (--text, --start, --end).", a.Usage, 2);
        var cur = SubOut(o, S, i);
        double ns = s ?? cur?.a ?? 0, ne = e ?? cur?.b ?? ns + 1;
        if (s != null || e != null) { var (a0, b0) = SubRange(o, ns, ne); S[i].Start = a0; S[i].End = b0; }
        if (text != null) S[i].Text = Text(text);
        var c = S[i];
        o.P.Subs = S.OrderBy(x => x.Start).ToList();
        Proj.Save(p0[0], o.P);
        Out.Say($"Subtitle {o.P.Subs.IndexOf(c) + 1}: output {T(ns)}–{T(ne)}  {OneLine(c.Text)}");
        return 0;
    }

    static Task<int> RemoveSub(Args a)
    {
        var p0 = a.Pos(1, int.MaxValue, "project");
        var p = Proj.Read(p0[0]);
        var S = p.Subs ?? new();
        var xs = p0.Count == 1 ? new List<string> { "all" } : p0.Skip(1).ToList();   // legacy clear-subs: project only
        if (S.Count == 0) { Out.Say("The project already has no subtitles."); return Task.FromResult(0); }
        var idx = SubNos(S, xs).OrderByDescending(i => i).ToList();
        foreach (var i in idx) S.RemoveAt(i);
        p.Subs = S;
        Proj.Save(p0[0], p);
        Out.Say($"{idx.Count} subtitle lines removed, {S.Count} left.");
        return Task.FromResult(0);
    }

    static async Task<int> ImportSubs(Args a)
    {
        bool outTime = a.Flag("--output-time"), append = a.Flag("--append");
        var p0 = a.Pos(2, 2, "project and subtitle file");
        var f = FullPath(p0[1], "Subtitle file");
        if (!SubIO.IsSub(f)) throw new CliError("Supported subtitle types: " + string.Join(", ", SubIO.Ext), null, 2);
        var cues = SubIO.Load(f);
        if (cues.Count == 0) throw new CliError("No subtitle lines found in the file: " + Path.GetFileName(f));
        var o = await Proj.Open(p0[0]);
        var p = o.P;
        if (outTime) foreach (var c in cues) { c.Start = SrcT(o, c.Start) - p.SubOffset; c.End = SrcT(o, c.End) - p.SubOffset; }
        int had = p.Subs?.Count ?? 0;
        if (!append && had > 0) Out.Warn($"Replaced the previous {had} lines (a backup was made; use --append to merge).");
        p.Subs = (append ? (p.Subs ?? new()).Concat(cues) : cues).OrderBy(c => c.Start).ToList();
        p.SubFile = f; p.SubBurn = true;
        Proj.Save(p0[0], p);
        int hidden = Enumerable.Range(0, p.Subs.Count).Count(i => SubOut(o, p.Subs, i) == null);
        Out.Say($"{cues.Count} lines loaded (in {(outTime ? "finished-video" : "source-video")} time)." + (hidden > 0 ? $" {hidden} lines fall into cut regions (not visible)." : ""));
        Out.Put("count", p.Subs.Count); Out.Put("hidden", hidden);
        return 0;
    }

    static async Task<int> ExportSrt(Args a)
    {
        var p0 = a.Pos(2, 2, "project and output file");
        var o = await Proj.Open(p0[0]);
        var S = o.P.Subs ?? new();
        if (S.Count == 0) throw new CliError("The project has no subtitles.");
        var outp = FullPath(p0[1], "Output", false);
        if (!outp.EndsWith(".srt", StringComparison.OrdinalIgnoreCase)) throw new CliError("The output must have the .srt extension.", null, 2);
        var items = SubIO.OutPieces(S, o.P.SubOffset, o.Segs, o.G).Select(x => (x.a, x.b, S[x.idx])).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(outp));
        SubIO.SaveSrt(outp, items);
        Out.Say($"{outp}  ({items.Count} lines, in finished-video time)");
        Out.Put("path", outp); Out.Put("count", items.Count);
        return 0;
    }

    static Task<int> SubStyleCmd(Args a)
    {
        string pos = a.Str("--pos") is { } ps ? Choice(ps, new[] { "bottom", "middle", "top" }, "position") : null;
        double? size = a.Num("--size", 10, 200);
        string font = a.Str("--font"); string color = a.Str("--color");
        bool? upper = a.OnOff("--upper", "--no-upper"), burn = a.OnOff("--burn", "--no-burn");
        var p0 = a.Pos(1, 2, "project");
        var p = Proj.Read(p0[0]);
        if (p0.Count == 2)
        {
            var presets = SubStyle.Presets.Select(x => x.Name).ToList();
            var name = Choice(p0[1], presets, "subtitle style");
            p.SubStyle = SubStyle.Presets.First(x => x.Name == name).Clone();
        }
        else if (pos == null && size == null && font == null && color == null && upper == null && burn == null) throw new CliError("Give a style name or a setting to change.", a.Usage, 2);
        p.SubStyle ??= new SubStyle();
        if (pos != null) p.SubStyle.Pos = pos;
        if (size != null) p.SubStyle.Size = size.Value;
        if (font != null) { if (!Check.FontOk(font)) Out.Warn($"Font \"{font}\" is not installed on this computer."); p.SubStyle.Font = font; }
        if (color != null) p.SubStyle.Fill = P.Color(color, "--color");
        if (upper != null) p.SubStyle.Upper = upper.Value;
        if (burn != null) p.SubBurn = burn.Value;
        Proj.Save(p0[0], p);
        var st = p.SubStyle;
        Out.Say($"Subtitle style: {st.Name}, {st.Pos}, size {F(st.Size)}, {st.Font}{(st.Upper ? ", UPPERCASE" : "")}, {(p.SubBurn ? "burned into the video" : "NOT burned into the video")}");
        Out.Put("style", new { name = st.Name, pos = st.Pos, size = st.Size, font = st.Font, color = Hex(st.Fill), upper = st.Upper, burn = p.SubBurn });
        return Task.FromResult(0);
    }

    static async Task<int> AutoSubs(Args a)
    {
        bool shortC = a.Flag("--short");
        string lang = (a.Str("--lang") ?? "tr").Trim().ToLowerInvariant();
        var p0 = a.Pos(1, 1, "project");
        if (lang.Length is < 2 or > 3 || !lang.All(char.IsLetter)) throw new CliError($"--lang \"{lang}\" is invalid; give a two-letter language code (tr, en, de…).", null, 2);
        if (!AiService.Available) throw new CliError("Automatic subtitles need AI, but the optional component is not installed (Python 3 + torch, transformers, pillow, numpy; script: <install folder>\\ai\\cutline_ai.py).", "README: Optional components");
        var o = await Proj.Open(p0[0]);
        if (!o.Clips.Any(c => c.Info.HasAudio)) throw new CliError("The videos have no audio.");
        var es = Headless.Edit(o);
        var words = await AiService.Transcribe(o.Clips[0].Path, o.Info, es, lang, Out.Log, default);
        if (words.Count == 0) throw new CliError("No speech found.");
        var cues = SmartTools.GroupWords(words, shortC, t => SrcT(o, t), o.P.SubOffset);
        var p = o.P;
        if (p.Subs?.Count > 0) Out.Warn($"Replaced the previous {p.Subs.Count} subtitle lines (a backup was made: cutline-cli undo).");
        p.Subs = cues; p.SubBurn = true;
        Proj.Save(p0[0], p);
        Out.Say($"{cues.Count} subtitle lines written ({(shortC ? "short pieces" : "sentence by sentence")}). First lines (output seconds):");
        for (int i = 0; i < Math.Min(6, cues.Count); i++) { var r = SubOut(o, cues, i); Out.Say($"  {i + 1,2}. {(r == null ? "" : $"{T(r.Value.a)}–{T(r.Value.b)}")}  {cues[i].Text}"); }
        Out.Say("All lines: cutline-cli subs <project>. To fix one: cutline-cli sub-set <project> <no> --text \"…\"");
        Out.Put("count", cues.Count);
        Out.Put("subs", cues.Select((c, i) => { var r = SubOut(o, cues, i); return new { no = i + 1, outStart = r?.a is { } x ? R(x) : (double?)null, outEnd = r?.b is { } y ? R(y) : (double?)null, text = c.Text }; }));
        return 0;
    }
}
