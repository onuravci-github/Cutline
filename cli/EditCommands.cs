using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using VideoEditor;
using static CutlineCli.P;
using System.Windows.Media;

namespace CutlineCli;

/// Project, editing and audio commands
static partial class Program
{
    // ================================================================ project
    static async Task<int> New(Args a)
    {
        string mp3 = a.Str("--mp3"); bool mute = a.Flag("--mute");
        var p0 = a.Pos(2, int.MaxValue, "project and at least one video");
        var path = Proj.PathOf(p0[0]);
        if (!AppPaths.IsProject(path)) throw new CliError("Project file extension must be .cutline (or legacy .kesit): " + path, null, 2);
        if (File.Exists(path) && !Proj.Force) throw new CliError($"Project already exists: {path}", "Add --force to overwrite it (the old one is backed up), or add videos to the existing project with: cutline-cli add-clip");
        var p = new ProjectFile { Mute = mute };
        foreach (var f in p0.Skip(1))
        {
            var (full, mi) = await ProbeVideo(f);
            p.Clips.Add(full); p.ClipDurs.Add(mi.Duration);
        }
        p.Media = p.Clips.ToList();
        if (mp3 != null) p.Mp3 = await ProbeAudio(mp3);
        Proj.Save(path, p);
        Out.Say($"{path}: {p.Clips.Count} clips, {F(p.ClipDurs.Sum())} s" + (mp3 != null ? ", with music" : "") + (mute ? ", video audio muted" : ""));
        Out.Put("clips", p.Clips.Count); Out.Put("duration", R(p.ClipDurs.Sum()));
        return 0;
    }

    /// Probe error text without its leading "could not read file:" line
    static string ProbeError(Exception e)
    {
        var m = e.Message ?? "";
        int k = m.IndexOf(":\n");
        if (k >= 0 && k < 60) m = m[(k + 1)..];
        return m.Trim();
    }

    static async Task<(string full, MediaInfo mi)> ProbeVideo(string f)
    {
        var full = FullPath(f, "Video");
        MediaInfo mi;
        try { mi = await FF.Probe(full); } catch (Exception e) { throw new CliError($"Could not open video: {Path.GetFileName(full)} ({ProbeError(e)})"); }
        if (!mi.HasVideo) throw new CliError($"File has no video stream: {Path.GetFileName(full)}", "For music use --mp3 or cutline-cli music.");
        if (mi.Duration <= 0.05) throw new CliError($"Could not read the video duration: {Path.GetFileName(full)}");
        return (full, mi);
    }

    static async Task<string> ProbeAudio(string f)
    {
        var full = FullPath(f, "Music");
        MediaInfo mi;
        try { mi = await FF.Probe(full); } catch (Exception e) { throw new CliError($"Could not open music: {Path.GetFileName(full)} ({ProbeError(e)})"); }
        if (!mi.HasAudio) throw new CliError($"File has no audio: {Path.GetFileName(full)}");
        return full;
    }

    static Task<int> SetField(Args a)
    {
        var p0 = a.Pos(3, 3, "project, field and value");
        var proj = Proj.Read(p0[0]);
        var root = JsonNode.Parse(JsonSerializer.Serialize(proj, ProjectFile.Json)) as JsonObject;
        var (parent, key, idx, type, norm) = FieldPath.Resolve(root, p0[1], true);
        var val = FieldPath.Value(p0[2], type, norm);
        if (key != null) parent[key] = val; else parent.AsArray()[idx] = val;
        ProjectFile np;
        try { np = JsonSerializer.Deserialize<ProjectFile>(root.ToJsonString(), ProjectFile.Json); }
        catch (JsonException e) { throw new CliError($"Value does not fit field {norm}: {e.Message.Split(" Path:")[0]}", $"{norm} type: {TypeName(type)}", 2); }
        np.Layers ??= new();
        var order0 = np.Layers.ToList(); var tracks0 = np.Layers.Select(l => l.Track).ToList();
        Proj.Save(p0[0], np);
        bool tidied = !order0.SequenceEqual(np.Layers) || !tracks0.SequenceEqual(np.Layers.Select(l => l.Track));
        // the saved (normalized) value
        var back = JsonNode.Parse(JsonSerializer.Serialize(np, ProjectFile.Json)) as JsonObject;
        var (bp, bk, bi, _, _) = FieldPath.Resolve(back, norm, false);
        var nv = bk != null ? bp[bk] : bp.AsArray()[bi];
        Out.Say($"{norm} = {nv?.ToJsonString(Out.Opts) ?? "null"}");
        Out.Put("field", norm); Out.Put("value", nv?.DeepClone());
        if (tidied)
        {
            Out.Say("Note: layer tracks were tidied (sorted by start within a track, empty tracks compacted); layer numbers may have changed. Current list: cutline-cli layers");
            Out.Put("tracksTidied", true);
        }
        return Task.FromResult(0);
    }

    static string TypeName(Type t)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        return t == typeof(double) ? "number" : t == typeof(int) ? "integer" : t == typeof(bool) ? "true/false" : t == typeof(string) ? "text" : t == typeof(Color) ? "color (#RRGGBB)" : t.IsEnum ? string.Join("/", Enum.GetNames(t)) : t.IsGenericType ? "list (JSON array)" : "object (JSON)";
    }

    static Task<int> UndoCmd(Args a)
    {
        var path = a.Pos(1, 1, "project")[0];
        var label = Proj.Undo(path);
        Out.Say($"Undone: project restored to its state from {label}. To redo: cutline-cli redo");
        Out.Put("restored", label);
        return Task.FromResult(0);
    }

    static Task<int> RedoCmd(Args a)
    {
        Proj.Redo(a.Pos(1, 1, "project")[0]);
        Out.Say("Redone");
        return Task.FromResult(0);
    }

    static Task<int> TemplatesCmd(Args a)
    {
        a.Pos(0, 0);
        var list = ProjectTemplate.List().ToList();
        if (list.Count == 0) Out.Say($"No templates ({ProjectTemplate.Dir}). To save one: cutline-cli save-template <project> <name>");
        var res = new List<object>();
        foreach (var f in list)
        {
            int slots = 0; try { slots = Headless.Read(f).Clips.Count; } catch { }
            Out.Say($"  {Path.GetFileNameWithoutExtension(f)}  ({slots} video slots)");
            res.Add(new { name = Path.GetFileNameWithoutExtension(f), path = f, slots });
        }
        Out.Put("templates", res);
        return Task.FromResult(0);
    }

    static string TemplatePath(string nameOrPath, bool mustExist)
    {
        if (nameOrPath.Contains('\\') || nameOrPath.Contains('/') || AppPaths.IsTemplate(nameOrPath) || AppPaths.IsProject(nameOrPath))
            return FullPath(nameOrPath, "Template", mustExist);
        var f = Path.Combine(ProjectTemplate.Dir, nameOrPath + AppPaths.TemplateExt);
        var old = Path.Combine(ProjectTemplate.Dir, nameOrPath + AppPaths.LegacyTemplateExt);
        if (!File.Exists(f) && File.Exists(old)) f = old;
        if (mustExist && !File.Exists(f))
        {
            var names = ProjectTemplate.List().Select(Path.GetFileNameWithoutExtension).ToList();
            throw new CliError($"Template not found: {nameOrPath}", names.Count > 0 ? "Templates: " + string.Join(", ", names) : "No templates yet: cutline-cli save-template <project> <name>");
        }
        return f;
    }

    static Task<int> SaveTemplate(Args a)
    {
        var p0 = a.Pos(2, 2, "project and template name");
        var p = Proj.Read(p0[0]);
        var f = TemplatePath(p0[1], false);
        if (File.Exists(f) && !Proj.Force) throw new CliError("A template with this name already exists: " + f, "Add --force to overwrite it");
        ProjectTemplate.Save(p, f);
        Out.Say($"Template saved: {f} ({p.Clips.Count} video slots)");
        Out.Put("template", f); Out.Put("slots", p.Clips.Count);
        return Task.FromResult(0);
    }

    static async Task<int> FromTemplate(Args a)
    {
        var p0 = a.Pos(3, int.MaxValue, "template, new project and videos");
        var tf = TemplatePath(p0[0], true);
        var path = Proj.PathOf(p0[1]);
        if (File.Exists(path) && !Proj.Force) throw new CliError($"Project already exists: {path}", "Add --force to overwrite it");
        ProjectFile p;
        try { p = Headless.Read(tf); } catch (Exception e) { throw new CliError("Could not read template: " + e.Message); }
        if (p.Clips.Count == 0) throw new CliError("The template has no video slots.");
        var files = new List<string>(); var durs = new List<double>();
        foreach (var f in p0.Skip(2)) { var (full, mi) = await ProbeVideo(f); files.Add(full); durs.Add(mi.Duration); }
        int slots = p.Clips.Count;
        if (files.Count > slots) Out.Warn($"The template has {slots} video slots; {files.Count - slots} extra videos were not used.");
        if (files.Count < slots) Out.Warn($"The template has {slots} video slots; {slots - files.Count} slots were left empty (their cuts and transitions are dropped).");
        p = ProjectTemplate.Fill(p, files, durs);
        Proj.Save(path, p);
        Out.Say($"{path}: {p.Clips.Count} clips from the template, output ≈ {F(Check.OutTotal(p))} s. Layer times were kept as in the template: check them with cutline-cli layers.");
        return 0;
    }

    // ================================================================ clips
    sealed class ClipBox { public string Path; public double Dur; public List<SegDto> Segs; public List<SubCue> Subs = new(); public TransDto Trans; public int Old = -1; }

    static async Task EnsureDurs(ProjectFile p)
    {
        p.ClipDurs ??= new();
        for (int i = 0; i < p.Clips.Count; i++)
        {
            if (i < p.ClipDurs.Count && p.ClipDurs[i] > 0) continue;
            double d = 0;
            if (File.Exists(p.Clips[i])) try { d = (await FF.Probe(p.Clips[i])).Duration; } catch { }
            if (i < p.ClipDurs.Count) p.ClipDurs[i] = d; else p.ClipDurs.Add(d);
        }
        while (p.ClipDurs.Count > p.Clips.Count) p.ClipDurs.RemoveAt(p.ClipDurs.Count - 1);
    }

    static List<ClipBox> Boxes(ProjectFile p)
    {
        var res = new List<ClipBox>(); double off = 0;
        bool all = p.Segs == null || p.Segs.Count == 0;
        for (int i = 0; i < p.Clips.Count; i++)
        {
            double d = p.ClipDurs[i];
            var b = new ClipBox { Path = p.Clips[i], Dur = d, Old = i, Trans = p.Trans?.FirstOrDefault(t => t.At == i) };
            if (!all)
            {
                b.Segs = new();
                foreach (var s in p.Segs)
                {
                    double x0 = Math.Max(s.Start, off), x1 = Math.Min(s.End, off + d);
                    if (x1 - x0 > 1e-4) b.Segs.Add(new SegDto { Start = x0 - off, End = x1 - off, Speed = s.Speed, Bright = s.Bright, Contrast = s.Contrast, Sat = s.Sat, Gamma = s.Gamma, Volume = s.Volume, Mute = s.Mute, Reverse = s.Reverse, View = SegView.OrNull(s.View), AFadeIn = s.AFadeIn, AFadeOut = s.AFadeOut, PitchShift = s.PitchShift });
                }
            }
            bool lastClip = i == p.Clips.Count - 1;
            foreach (var c in p.Subs ?? new())
            {
                double t = c.Start + p.SubOffset;
                if (t >= off - 1e-6 && (t < off + d || lastClip) || (i == 0 && t < 0))
                    b.Subs.Add(new SubCue { Start = c.Start - off, End = c.End - off, Text = c.Text, Italic = c.Italic });
            }
            res.Add(b);
            off += d;
        }
        return res;
    }

    static void Unbox(ProjectFile p, List<ClipBox> boxes)
    {
        bool all = boxes.All(b => b.Segs == null);
        p.Clips = boxes.Select(b => b.Path).ToList();
        p.ClipDurs = boxes.Select(b => b.Dur).ToList();
        p.Segs = new(); p.Subs = new(); p.Trans = new();
        double off = 0;
        for (int i = 0; i < boxes.Count; i++)
        {
            var b = boxes[i];
            if (!all) foreach (var s in b.Segs ?? new() { new SegDto { Start = 0, End = b.Dur } }) p.Segs.Add(new SegDto { Start = s.Start + off, End = s.End + off, Speed = s.Speed, Bright = s.Bright, Contrast = s.Contrast, Sat = s.Sat, Gamma = s.Gamma, Volume = s.Volume, Mute = s.Mute, Reverse = s.Reverse, View = SegView.OrNull(s.View), AFadeIn = s.AFadeIn, AFadeOut = s.AFadeOut, PitchShift = s.PitchShift });
            foreach (var c in b.Subs) p.Subs.Add(new SubCue { Start = c.Start + off, End = c.End + off, Text = c.Text, Italic = c.Italic });
            if (i > 0 && b.Trans != null) p.Trans.Add(new TransDto { At = i, Kind = b.Trans.Kind, Dur = b.Trans.Dur });
            off += b.Dur;
        }
        foreach (var c in p.Clips) if (!(p.Media ??= new()).Contains(c, StringComparer.OrdinalIgnoreCase)) p.Media.Add(c);
    }

    /// Start/end of each clip in output time (file level, without probing)
    static List<(double a, double b)> ClipOutRanges(ProjectFile p)
    {
        var g = p.G ?? new Look();
        double total = p.ClipDurs.Sum();
        var segs = p.Segs?.Count > 0 ? p.Segs.Select(s => new Seg(s.Start, s.End) { Speed = s.Speed }).ToList() : new List<Seg> { new(0, total) };
        var r = new List<(double, double)>(); double off = 0;
        foreach (var d in p.ClipDurs) { r.Add((SegOps.OutTime(segs, off, g), SegOps.OutTime(segs, off + d, g))); off += d; }
        return r;
    }

    /// Keeps layers attached to their clips after a clip operation
    static void FollowClips(ProjectFile p, List<(double a, double b)> before, List<ClipBox> boxes)
    {
        var after = ClipOutRanges(p);
        var L = p.Layers ?? new();
        for (int i = 0; i < L.Count; i++)
        {
            var l = L[i];
            int k = before.FindIndex(r => l.Start >= r.a - 1e-4 && l.Start < r.b - 1e-4);
            if (k < 0) k = before.Count - 1;
            int nk = boxes.FindIndex(b => b.Old == k);
            if (nk < 0) { Out.Warn($"Layer {i + 1} was over the removed clip; its time is unchanged ({T(l.Start)}–{T(l.End)}). Use layer-set or remove-layer if needed."); continue; }
            double d = after[nk].a - before[k].a;
            if (Math.Abs(d) > 1e-4) { l.Start = Math.Max(0, l.Start + d); l.End = Math.Max(l.Start + 0.1, l.End + d); }
        }
    }

    static async Task<int> AddClip(Args a)
    {
        int? at = a.Int("--at", 1);
        var p0 = a.Pos(2, int.MaxValue, "project and video");
        var p = Proj.Read(p0[0]);
        await EnsureDurs(p);
        var before = ClipOutRanges(p);
        var boxes = Boxes(p);
        int pos = Math.Min(at ?? boxes.Count + 1, boxes.Count + 1) - 1;
        bool hadCuts = boxes.Any(b => b.Segs != null);
        var added = new List<string>();
        foreach (var f in p0.Skip(1))
        {
            var (full, mi) = await ProbeVideo(f);
            boxes.Insert(pos++, new ClipBox { Path = full, Dur = mi.Duration, Segs = hadCuts ? new() { new SegDto { Start = 0, End = mi.Duration } } : null });
            added.Add(Path.GetFileName(full));
        }
        Unbox(p, boxes);
        FollowClips(p, before, boxes);
        Proj.WarnMainLocked(p);
        Proj.Save(p0[0], p);
        Out.Say($"Added: {string.Join(", ", added)} → from position {pos - added.Count + 1}. Project: {p.Clips.Count} clips, output ≈ {F(Check.OutTotal(p))} s");
        Out.Put("clips", p.Clips.Count); Out.Put("duration", R(Check.OutTotal(p)));
        return 0;
    }

    static async Task<int> RemoveClip(Args a)
    {
        var p0 = a.Pos(2, 2, "project and clip position");
        var p = Proj.Read(p0[0]);
        int no = Int(p0[1], "clip position", 1, p.Clips.Count);
        if (p.Clips.Count == 1) throw new CliError("The only clip in the project cannot be removed.", "For another video create a new project: cutline-cli new");
        await EnsureDurs(p);
        var before = ClipOutRanges(p);
        var boxes = Boxes(p);
        var gone = boxes[no - 1];
        boxes.RemoveAt(no - 1);
        if (gone.Subs.Count > 0) Out.Warn($"The clip's {gone.Subs.Count} subtitle lines were removed too.");
        Unbox(p, boxes);
        FollowClips(p, before, boxes);
        Proj.WarnMainLocked(p);
        Proj.Save(p0[0], p);
        Out.Say($"Clip {no} removed: {Path.GetFileName(gone.Path)}. Project: {p.Clips.Count} clips, output ≈ {F(Check.OutTotal(p))} s");
        return 0;
    }

    static async Task<int> MoveClip(Args a)
    {
        var p0 = a.Pos(3, 3, "project, clip position and new position");
        var p = Proj.Read(p0[0]);
        int from = Int(p0[1], "clip position", 1, p.Clips.Count), to = Int(p0[2], "new position", 1, p.Clips.Count);
        await EnsureDurs(p);
        var before = ClipOutRanges(p);
        var boxes = Boxes(p);
        var b = boxes[from - 1]; boxes.RemoveAt(from - 1); boxes.Insert(to - 1, b);
        Unbox(p, boxes);
        FollowClips(p, before, boxes);
        Proj.WarnMainLocked(p);
        Proj.Save(p0[0], p);
        Out.Say($"{Path.GetFileName(b.Path)}: moved from position {from} to {to}. Transitions moved with the clip (its incoming transition).");
        return 0;
    }

    // ================================================================ cuts
    /// Saves the parts; layers move with the content (unless layersStay)
    static void SaveSegs(string path, Headless.Opened o, List<Seg> segs, bool layersStay)
    {
        if (segs.Count == 0) throw new CliError("This operation leaves nothing of the edit.", "To go back: cutline-cli reset-cuts");
        var p = o.P;
        double before = o.OutTotal;
        bool moved = false;
        if (!layersStay && p.Layers?.Count > 0)
        {
            // same mapping as the app (EditTools.cs LayerLink): a layer stays over its content, one inside a cut range is not deleted,
            // one left past the end snaps to the end of the remaining video, a video layer whose head is cut is trimmed from inside
            var clips = o.Clips.Select(c => ((object)c, c.Off, c.Dur)).ToList();
            var b0 = new LayerLink.Base(clips, o.Segs, o.G);
            var b1 = new LayerLink.Base(clips, segs, o.G);
            LayerLink.Ensure(p.Layers, b0);
            var r = LayerLink.Apply(p.Layers, b0, b1);
            moved = r.Changed;
            foreach (var i in r.Collapsed)
            {
                var l = p.Layers[i];
                Out.Warn($"Layer {i + 1} was inside the cut range; it was placed at {T(l.Start)} s for {F(l.End - l.Start)} s (remove-layer {i + 1} if needed).");
            }
        }
        p.Segs = Headless.ToDto(o, segs);
        Proj.WarnMainLocked(p);
        Proj.Save(path, p);
        double after = SegOps.OutTotal(segs, o.G);
        // part count as in the file (also split at clip boundaries; same as cutline-cli parts)
        Out.Say($"Output duration {F(before)} → {F(after)} s, {p.Segs.Count} parts" + (p.Layers?.Count > 0 ? (layersStay ? " (layers stayed in place)" : moved ? " (layers moved with the content)" : "") : ""));
        Out.Put("durationBefore", R(before)); Out.Put("duration", R(after)); Out.Put("parts", p.Segs.Count);
    }

    static (double a, double b) Range(Headless.Opened o, string s0, string s1, bool src)
    {
        double max = src ? o.Dur : o.OutTotal;
        double t0 = Time(s0, "start", 0), t1 = Time(s1, "end", 0);
        if (t1 <= t0) throw new CliError($"End ({F(t1)}) must be greater than start ({F(t0)}).", null, 2);
        if (t0 >= max) throw new CliError($"Start ({F(t0)}) is past the end of the video ({(src ? "source" : "output")} duration {F(max)} s).", null, 2);
        t1 = Math.Min(t1, max);
        return src ? (t0, t1) : (SrcT(o, t0), SrcT(o, t1));
    }

    static async Task<int> KeepRange(Args a)
    {
        bool src = a.Flag("--source"), stay = a.Flag("--layers-stay");
        var p0 = a.Pos(3, 3, "project, start and end");
        var o = await Proj.Open(p0[0]);
        var (x, y) = Range(o, p0[1], p0[2], src);
        SaveSegs(p0[0], o, SegOps.Keep(o.Segs, x, y), stay);
        return 0;
    }

    static async Task<int> CutRange(Args a)
    {
        bool src = a.Flag("--source"), stay = a.Flag("--layers-stay");
        var p0 = a.Pos(3, 3, "project, start and end");
        var o = await Proj.Open(p0[0]);
        var (x, y) = Range(o, p0[1], p0[2], src);
        SaveSegs(p0[0], o, SegOps.Remove(o.Segs, x, y), stay);
        return 0;
    }

    static async Task<int> SplitCmd(Args a)
    {
        bool src = a.Flag("--source");
        var p0 = a.Pos(2, int.MaxValue, "project and at least one time");
        var o = await Proj.Open(p0[0]);
        var segs = SegOps.Clone(o.Segs);
        int n = 0;
        foreach (var s in p0.Skip(1))
        {
            double t = Time(s, "time", 0);
            double st = src ? t : SrcT(o, t);
            if (SegOps.Split(segs, st, 0.04, out _)) n++;
            else Out.Warn($"{s}: cannot split here (too close to a part boundary, or inside a cut region).");
        }
        if (n == 0) throw new CliError("Nothing was split.");
        SaveSegs(p0[0], o, segs, true);
        Out.Say($"Split at {n} points. Parts: cutline-cli parts");
        return 0;
    }

    static List<int> PartNos(Headless.Opened o, IEnumerable<string> xs)
    {
        var r = new List<int>();
        foreach (var x in xs)
        {
            if (x == "all") return Enumerable.Range(0, o.Segs.Count).ToList();
            r.Add(Int(x, "part number", 1, o.Segs.Count) - 1);
        }
        return r.Distinct().OrderBy(i => i).ToList();
    }

    static async Task<int> PartSet(Args a)
    {
        double? speed = a.Num("--speed", SegOps.MinSpeed, SegOps.MaxSpeed), vol = a.Num("--volume", 0, Check.MaxVol, "--vol"), br = a.Num("--bright", -1, 1), co = a.Num("--contrast", 0, 3), sa = a.Num("--sat", 0, 3), ga = a.Num("--gamma", 0.1, 3);
        bool? rev = a.OnOff("--reverse", "--no-reverse"), mute = a.OnOff("--mute", "--unmute"), pitch = a.OnOff("--pitch", "--keep-pitch");
        double? fin = a.Num("--fade-in", 0, 30), fout = a.Num("--fade-out", 0, 30);
        // view (UX round 2: SegView): fill, scale, position, rotation, flip
        string fill = a.Str("--fill") is { } fl ? Choice(fl, new[] { "crop", "black", "blur", "auto" }, "fill mode") : null;
        double? zoom = a.Num("--zoom", 0.1, 5), vx = a.Num("--x", -1, 1), vy = a.Num("--y", -1, 1);
        int? rot = a.Int("--rot", -270, 270);
        bool? fh = a.OnOff("--flip-h", "--no-flip-h"), fv = a.OnOff("--flip-v", "--no-flip-v");
        // DD1: free angle (the rotation handle in the preview) and clip crop (Crop tool, clip mode)
        double? angle = a.Num("--angle", -360, 360);
        (double l, double t, double r, double b)? crop = a.Str("--crop") is { } cs ? P.Crop(cs, "--crop") : null;
        if (a.Flag("--no-crop")) { if (crop != null) throw new CliError("--crop and --no-crop cannot be used together.", null, 2); crop = (0, 0, 0, 0); }
        bool clear = a.Flag("--clear"), resetView = a.Flag("--reset-view"), stay = a.Flag("--layers-stay");
        var p0 = a.Pos(2, 2, "project and part number (or all)");
        if (rot != null && rot % 90 != 0) throw new CliError($"--rot must be a multiple of 90 (0, 90, 180, 270; got {rot}).", null, 2);
        var o = await Proj.Open(p0[0]);
        var idx = PartNos(o, new[] { p0[1] });
        bool view = fill != null || zoom != null || vx != null || vy != null || rot != null || fh != null || fv != null || angle != null || crop != null;
        if (!clear && !resetView && !view && speed == null && vol == null && br == null && co == null && sa == null && ga == null && rev == null && mute == null && pitch == null && fin == null && fout == null)
            throw new CliError("No setting to change was given.", a.Usage, 2);
        var segs = SegOps.Clone(o.Segs);
        foreach (var i in idx)
        {
            var s = segs[i];
            if (clear) { s.ClearOverride(); s.Reverse = false; s.View = null; s.AFadeIn = s.AFadeOut = 0; s.PitchShift = false; }
            if (resetView) s.View = null;
            if (speed != null) s.Speed = Math.Abs(speed.Value - 1) < 1e-6 ? null : speed;
            if (vol != null) s.Volume = vol; if (br != null) s.Bright = br; if (co != null) s.Contrast = co; if (sa != null) s.Sat = sa; if (ga != null) s.Gamma = ga;
            if (rev != null) s.Reverse = rev.Value;
            if (mute != null) s.Mute = mute.Value;   // Volume is kept (unmuting restores the old level; as in the app)
            if (pitch != null) s.PitchShift = pitch.Value;
            if (view)
            {
                var v = (s.View ?? new SegView()).Copy();   // SegView is treated as immutable: change a copy and assign the new one
                if (fill != null) v.Fill = fill == "auto" ? null : fill;
                if (zoom != null) v.Zoom = zoom.Value;
                if (vx != null) v.X = vx.Value; if (vy != null) v.Y = vy.Value;
                if (rot != null) v.Rot = SegView.NormRot(rot.Value);
                if (fh != null) v.FlipH = fh.Value; if (fv != null) v.FlipV = fv.Value;
                if (angle != null) v.Angle = SegView.NormAngle(angle.Value);
                if (crop is { } c) { v.CropL = c.l; v.CropT = c.t; v.CropR = c.r; v.CropB = c.b; }
                s.View = SegView.OrNull(v);
            }
        }
        // audio fade in / out: at most half of the part's duration after speed (the app's SetSegsAudioFade)
        if (fin != null || fout != null)
            foreach (var i in idx)
            {
                var s = segs[i];
                double half = s.Len / SegOps.SpeedOf(s, o.G) / 2;
                if (fin != null) s.AFadeIn = Math.Clamp(fin.Value, 0, half);
                if (fout != null) s.AFadeOut = Math.Clamp(fout.Value, 0, half);
                if (fin > half + 1e-3 || fout > half + 1e-3) Out.Warn($"Part {i + 1} is {F(half * 2)} s: the audio fade in / out can be at most {F(half)} s; set to that.");
            }
        SaveSegs(p0[0], o, segs, stay);
        if (rev == true) Out.Say("Note: reverse playback is applied on export (the Cutline preview plays it forward).");
        if (mute == true && vol == null) Out.Say("Part audio muted (the volume level is kept; --unmute to restore it).");
        return 0;
    }

    static async Task<int> PartDelete(Args a)
    {
        bool stay = a.Flag("--layers-stay");
        var p0 = a.Pos(2, int.MaxValue, "project and part number");
        var o = await Proj.Open(p0[0]);
        var idx = PartNos(o, p0.Skip(1));
        var segs = o.Segs.Where((s, i) => !idx.Contains(i)).Select(s => s.Clone()).ToList();
        SaveSegs(p0[0], o, segs, stay);
        return 0;
    }

    static async Task<int> RampCmd(Args a)
    {
        bool stay = a.Flag("--layers-stay");
        var p0 = a.Pos(3, 3, "project, part number and ramp type");
        var o = await Proj.Open(p0[0]);
        int i = PartNos(o, new[] { p0[1] })[0];
        var key = Choice(p0[2], SmartTools.Ramps.Select(r => r.key), "ramp");
        var parts = SmartTools.Ramp(o.Segs[i], key) ?? throw new CliError("The part is too short for a ramp (at least 0.3 s).");
        var segs = SegOps.Clone(o.Segs);
        segs.RemoveAt(i); segs.InsertRange(i, parts);
        SaveSegs(p0[0], o, segs, stay);
        Out.Say($"Speed ramp on part {i + 1}: {SmartTools.Ramps.First(r => r.key == key).name}. The part was split into 12 sub-parts.");
        return 0;
    }

    static async Task<int> ResetCuts(Args a)
    {
        bool stay = a.Flag("--layers-stay");
        var o = await Proj.Open(a.Pos(1, 1, "project")[0]);
        SaveSegs(o.Path, o, new List<Seg> { new(0, o.Dur) }, stay);
        return 0;
    }

    static async Task<int> CutSilence(Args a)
    {
        double db = a.Num("--db", -80, -5) ?? -35, min = a.Num("--min", 0.2, 10) ?? 0.6, pad = a.Num("--pad", 0, 1) ?? 0.12;
        bool dry = a.Flag("--dry"), stay = a.Flag("--layers-stay");
        var o = await Proj.Open(a.Pos(1, 1, "project")[0]);
        if (!o.Clips.Any(c => c.Info.HasAudio)) throw new CliError("The videos have no audio; silence cannot be detected.");
        if (o.P.Mute) Out.Warn("Video audio is muted (Mute); cutting by speech anyway.");
        Out.Log("searching for silences");
        var cuts = SmartTools.SilenceCuts(o.Clips, db, min, pad);
        // only the parts still in the edit
        var segs = SegOps.Clone(o.Segs);
        var shown = new List<object>();
        foreach (var (x, y) in cuts)
        {
            var kept = SegOps.Keep(o.Segs, x, y);
            if (kept.Count == 0) continue;
            double oa = OutT(o, kept[0].Start), ob = OutT(o, kept[^1].End);
            shown.Add(new { outStart = R(oa), outEnd = R(ob), length = R(ob - oa) });
            Out.Say($"  silence: output {T(oa)}–{T(ob)} ({F(ob - oa)} s)");
            segs = SegOps.Remove(segs, x, y);
        }
        Out.Put("silences", shown);
        if (shown.Count == 0) { Out.Say("No silence to cut was found" + (min > 0.6 ? "" : " (for shorter gaps try --min 0.4, for a quieter threshold --db -40)")); return 0; }
        double left = segs.Count == 0 ? 0 : SegOps.OutTotal(segs, o.G) / Math.Max(0.001, o.OutTotal);
        if (left < 0.4) Out.Warn($"With this threshold {Pct(1 - left)} of the video counts as silent (there may be background music or hum). Lower the threshold: currently --db {F(db)}, try --db {F(db - 10)}.");
        if (dry) { Out.Say($"{shown.Count} silences found (--dry: nothing was cut)"); return 0; }
        if (left < 0.4 && !Proj.Force) throw new CliError($"Not cut: only {Pct(left)} of the video would remain.", "To cut anyway use --force; check with --dry first.");
        SaveSegs(o.Path, o, segs, stay);
        Out.Say($"{shown.Count} silences cut. To undo: cutline-cli undo");
        return 0;
    }

    static async Task<int> Beats(Args a)
    {
        int every = a.Int("--every", 1, 64) ?? 1;
        bool split = a.Flag("--split"), video = a.Flag("--video");
        var o = await Proj.Open(a.Pos(1, 1, "project")[0]);
        var p = o.P; double tot = o.OutTotal;
        var outs = new List<double>();
        string from;
        if (!video && !string.IsNullOrEmpty(p.Mp3) && File.Exists(p.Mp3))
        {
            from = "music: " + Path.GetFileName(p.Mp3);
            Out.Log("detecting beats in the music");
            foreach (var b in SmartTools.DetectBeats(p.Mp3)) { double t = b + p.Mp3Offset; if (t > 0.05 && t < tot - 0.05) outs.Add(t); }
        }
        else
        {
            from = "video audio";
            if (!o.Clips.Any(c => c.Info.HasAudio)) throw new CliError("There is neither music nor video audio; beats cannot be detected.", "To add music: cutline-cli music <project> <music>");
            Out.Log("detecting beats in the video audio");
            foreach (var c in o.Clips.Where(c => c.Info.HasAudio))
                foreach (var b in SmartTools.DetectBeats(c.Path))
                {
                    double s = c.Off + b;
                    if (SegOps.IndexAt(o.Segs, s) < 0) continue;   // cut region
                    double t = OutT(o, s); if (t > 0.05 && t < tot - 0.05) outs.Add(t);
                }
            outs.Sort();
        }
        outs = outs.Where((t, i) => i % every == 0).Select(R).ToList();
        Out.Say($"{outs.Count} beats ({from}{(every > 1 ? $", 1 in every {every}" : "")}), output seconds:");
        Out.Say("  " + string.Join(" ", outs.Select(F)));
        if (outs.Count > 1) { double bpm = 60.0 * every / ((outs[^1] - outs[0]) / (outs.Count - 1)); Out.Say($"  beat rate ≈ {Math.Round(bpm)} / min (approx.)"); Out.Put("bpm", Math.Round(bpm)); }
        Out.Put("beats", outs); Out.Put("source", from);
        if (split && outs.Count > 0)
        {
            var segs = SegOps.Clone(o.Segs); int n = 0;
            foreach (var t in outs) if (SegOps.Split(segs, SrcT(o, t), 0.08, out _)) n++;
            SaveSegs(o.Path, o, segs, true);
            Out.Say($"Edit split at {n} beats. Remove unwanted parts with part-delete.");
        }
        return 0;
    }

    static async Task<int> SetTrans(Args a)
    {
        var p0 = a.Pos(3, 4, "project, position and transition type");
        var p = Proj.Read(p0[0]);
        if (p.Clips.Count < 2) throw new CliError("A transition needs at least two clips.", "To add clips: cutline-cli add-clip");
        string kind = Choice(p0[2], Transitions.All.Select(k => k.Key), "transition");
        double dur = p0.Count > 3 ? Num(p0[3], "transition duration", 0.1, 5) : 0.8;
        var ats = p0[1] == "all" ? Enumerable.Range(1, p.Clips.Count - 1).ToList() : new List<int> { Int(p0[1], "transition position", 1, p.Clips.Count - 1) };
        p.Trans ??= new();
        foreach (var at in ats)
        {
            p.Trans.RemoveAll(t => t.At == at);
            if (!Transitions.IsNone(kind)) p.Trans.Add(new TransDto { At = at, Kind = kind, Dur = dur });
        }
        p.Trans = p.Trans.OrderBy(t => t.At).ToList();
        // a transition does not fit into very short clips
        await EnsureDurs(p);
        foreach (var at in ats.Where(_ => !Transitions.IsNone(kind)))
        {
            var r = ClipOutRanges(p);
            if (r[at - 1].b - r[at - 1].a < dur || r[at].b - r[at].a < dur) Out.Warn($"Transition {at} ({F(dur)} s) is longer than one of its neighbouring clips; keep it short.");
        }
        Proj.Save(p0[0], p);
        Out.Say(Transitions.IsNone(kind) ? $"{ats.Count} transitions removed (hard cut)" : $"{ats.Count} transitions: {kind} {F(dur)} s ({string.Join(", ", ats.Select(x => $"{x}→{x + 1}"))})");
        return 0;
    }

    // ================================================================ music
    static async Task<int> Music(Args a)
    {
        double? vol = a.Num("--volume", 0, Check.MaxVol, "--vol");
        double? start = a.Time("--start", 0), at = a.Time("--at", 0);
        double? inn = a.Time("--in", 0), len = a.Time("--len", 0), fin = a.Num("--fade-in", 0, 30), fout = a.Num("--fade-out", 0, 30);
        bool? loop = a.OnOff("--loop", "--no-loop"), duck = a.OnOff("--duck", "--no-duck"), muteV = a.OnOff("--mute-video", "--unmute-video");
        var p0 = a.Pos(1, 2, "project");
        if (start != null && at != null) throw new CliError("--start and --at cannot be used together (the music starts either inside the song or inside the video).", null, 2);
        var p = Proj.Read(p0[0]);
        if (p0.Count == 2 && p0[1].Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(p.Mp3)) Out.Say("The project already has no music.");
            p.Mp3 = null; p.Mp3Offset = 0; p.Mp3Loop = false; p.Duck = false; p.Mp3In = p.Mp3Len = 0; p.Mp3FadeIn = p.Mp3FadeOut = 0;
            Proj.Save(p0[0], p);
            Out.Say("Music removed");
            return 0;
        }
        if (p0.Count == 2)
        {
            var full = await ProbeAudio(p0[1]);
            if (!string.Equals(full, p.Mp3, StringComparison.OrdinalIgnoreCase)) { p.Mp3In = p.Mp3Len = 0; if (start == null && at == null) p.Mp3Offset = 0; }   // a new song does not inherit the old one's trim (IP8)
            p.Mp3 = full;
        }
        else if (string.IsNullOrEmpty(p.Mp3)) throw new CliError("The project has no music; give a file.", a.Usage, 2);
        if (vol != null) p.Mp3Vol = vol.Value;
        // on-video duration of trimmed music (Mp3Len is measured from Mp3Offset; the app's TrimMusicTo): keep it when the start changes
        double? visLen = p.Mp3Len > 0 ? p.Mp3Offset + p.Mp3Len - MusicClip.Start(p.Mp3Offset) : null;
        if (start != null) { p.Mp3Offset = -start.Value; p.Mp3In = 0; }   // --start / --at redefine the head of the trim (IP8: Mp3In)
        if (at != null) p.Mp3Offset = at.Value;
        if (visLen > 0 && len == null) p.Mp3Len = Math.Max(0.1, MusicClip.Start(p.Mp3Offset) + visLen.Value - p.Mp3Offset);
        if (loop != null) p.Mp3Loop = loop.Value;
        if (duck != null) p.Duck = duck.Value;
        if (muteV != null) p.Mute = muteV.Value;
        // trim (IP8, nle-21): --in = EXTRA seconds skipped from the song start (on top of --start), --len = on-video duration of the music (0 = to the end)
        if (inn != null) p.Mp3In = inn.Value;
        if (len != null) p.Mp3Len = len.Value <= 0 ? 0 : MusicClip.Start(p.Mp3Offset) + len.Value - p.Mp3Offset;   // --len: on-video duration (0 = to the end)
        if (fin != null) p.Mp3FadeIn = fin.Value;
        if (fout != null) p.Mp3FadeOut = fout.Value;
        var mi = await FF.Probe(p.Mp3);
        double skip = MusicClip.Skip(p.Mp3Offset, p.Mp3In);
        if (skip >= mi.Duration - 0.05) throw new CliError($"The song is {Clock(mi.Duration)} long; it cannot start at {Clock(skip)}.", "--start / --in must be inside the song.", 2);
        double tot = Check.OutTotal(p);
        if (p.Mp3Len > 0 && p.Mp3Offset + p.Mp3Len > tot + 0.05) Out.Warn($"--len goes past the end of the video; the music ends at the end of the video ({F(tot)} s).");
        Proj.Save(p0[0], p);
        double left = mi.Duration - skip;
        double want = (p.Mp3Len > 0 ? Math.Min(p.Mp3Offset + p.Mp3Len, tot) : tot) - MusicClip.Start(p.Mp3Offset);
        if (!p.Mp3Loop && left < want - 0.5) Out.Warn($"The music ends before the video ({F(left)} s of music, {F(want)} s of video). Use --loop to loop it.");
        Out.Say("Music: " + MusicText(p, tot) + (p.Mute ? "; video audio muted" : ""));
        Out.Put("music", MusicObj(p, tot)); Out.Put("muteVideo", p.Mute);
        return 0;
    }

    // ================================================================ aspect (Cutline's aspect menu: ShellUI.SetOutputAspect / SetAspectFill)
    static double ParseAspect(string s)
    {
        var t = s.Trim().ToLowerInvariant();
        if (t is "original" or "none" or "0") return 0;
        var m = System.Text.RegularExpressions.Regex.Match(t, @"^(\d+(?:[.,]\d+)?)\s*[:/x]\s*(\d+(?:[.,]\d+)?)$");
        if (m.Success)
        {
            double w = Num(m.Groups[1].Value, "aspect"), h = Num(m.Groups[2].Value, "aspect");
            if (w > 0 && h > 0) return w / h;
        }
        else if (double.TryParse(t.Replace(',', '.'), System.Globalization.NumberStyles.Float, Inv, out var v) && v > 0) return v;
        throw new CliError($"Could not parse the aspect ratio: {s}", "Examples: 9:16, 16:9, 1:1, 4:5, 0.5625 or original", 2);
    }

    /// The layer canvas in pixels of the rotated full frame (the app's PreviewUI.LayerCanvasRect): the crop rect or the full frame;
    /// on a padded canvas it extends beyond the video. Not called while smart 9:16 reframe is on (aspect refuses then).
    static (double x, double y, double w, double h) CanvasRect(ProjectFile p, double fw, double fh)
    {
        double vx = 0, vy = 0, vw = fw, vh = fh;
        if (p.CropW > 0 && p.CropH > 0) { vx = p.CropX; vy = p.CropY; vw = p.CropW; vh = p.CropH; }
        if (p.CanvasA > 0)
        {
            var c = CanvasMap.CanvasSize((int)Math.Round(vw), (int)Math.Round(vh), p.CanvasA);
            return (vx - c.x, vy - c.y, c.w, c.h);
        }
        return (vx, vy, vw, vh);
    }

    /// Sets the output aspect (same as the app's SetOutputAspect): a = 0 original; crop = the largest centered crop; black / blur = the whole
    /// frame fits onto a canvas of aspect a (no canvas if the video already has that aspect)
    static void ApplyAspect(ProjectFile p, double a, string fill, double fw, double fh)
    {
        if (a <= 0) { p.CropX = p.CropY = p.CropW = p.CropH = 0; p.CanvasA = 0; return; }
        bool natural = Math.Abs(fw / Math.Max(1, fh) - a) / a < 0.01;
        if (fill == "crop")
        {
            p.CanvasA = 0;
            double w = Math.Min(fw, fh * a), h = w / a;
            double x = fw / 2 - w / 2, y = fh / 2 - h / 2;
            // Crop.SetCrop: clamp, even pixels
            w = Math.Clamp(w, 16, fw); h = Math.Clamp(h, 16, fh);
            x = Math.Clamp(x, 0, fw - w); y = Math.Clamp(y, 0, fh - h);
            x = Math.Floor(x / 2) * 2; y = Math.Floor(y / 2) * 2; w = Math.Max(16, Math.Floor(w / 2) * 2); h = Math.Max(16, Math.Floor(h / 2) * 2);
            if (w >= fw - 1 && h >= fh - 1) p.CropX = p.CropY = p.CropW = p.CropH = 0;   // the video already has this aspect
            else { p.CropX = x; p.CropY = y; p.CropW = w; p.CropH = h; }
        }
        else
        {
            p.CropX = p.CropY = p.CropW = p.CropH = 0;
            p.CanvasA = natural ? 0 : a; p.CanvasBg = fill;
        }
    }

    static async Task<int> AspectCmd(Args a)
    {
        string fill = a.Str("--fill") is { } fl ? Choice(fl, new[] { "crop", "black", "blur" }, "fill mode") : null;
        var p0 = a.Pos(1, 2, "project [and aspect]");
        var o = await Proj.Open(p0[0]);
        var p = o.P;
        double fw = o.FW, fh = o.FH;
        double curA = p.CanvasA > 0 ? p.CanvasA : p.CropW > 0 && p.CropH > 0 ? p.CropW / p.CropH : 0;
        string curFill = p.CanvasA > 0 ? (p.CanvasBg == "blur" ? "blur" : "black") : p.CropW > 0 ? "crop" : ClipFrame.NormFill(p.Fill) ?? ClipFrame.DefaultFill;
        if (p0.Count == 1 && fill == null)
        {
            Out.Say($"Output {o.W}x{o.H} ({AspectName(o.W, o.H)}): " + (AspectText(o) ?? "original aspect") + $". Fill for clips of a different aspect: {FillNames[ClipFrame.NormFill(p.Fill) ?? ClipFrame.DefaultFill]}");
            Out.Put("width", o.W); Out.Put("height", o.H); Out.Put("aspect", AspectName(o.W, o.H)); Out.Put("mode", p.Ai?.Reframe == true ? "reframe" : p.CanvasA > 0 ? "canvas" : p.CropW > 0 ? "crop" : "original");
            Out.Put("fill", curFill);
            return 0;
        }
        double? want = p0.Count == 2 ? ParseAspect(p0[1]) : null;
        if (want is > 0 and (< 0.1 or > 10)) throw new CliError($"The aspect must be between 0.1 and 10 (got {F(want.Value)}).", null, 2);
        if (p.Ai?.Reframe == true && (want > 0 || curA > 0))
            throw new CliError("Smart 9:16 reframe is on: it sets the aspect (it follows the person).", "For another aspect turn it off first: cutline-cli set <project> Ai.Reframe false", 2);
        var before = CanvasRect(p, fw, fh);
        if (want == null)
        {
            // fill only (SetAspectFill): the fill for clips of a different aspect; if an aspect is set, it is rebuilt with this fill
            p.Fill = fill;
            if (curA > 0 && fill != curFill) ApplyAspect(p, curA, fill, fw, fh);
        }
        else
        {
            // without --fill, use the project's "Fill" setting (blur if unset), as in the app
            string f = fill ?? ClipFrame.NormFill(p.Fill) ?? ClipFrame.DefaultFill;
            if (fill != null) p.Fill = fill;
            ApplyAspect(p, want.Value, f, fw, fh);
        }
        // layers and subtitles stay in place on the video content (PreviewUI.RemapForCanvas; Cutline setting "layers follow the crop")
        var after = CanvasRect(p, fw, fh);
        int outside = 0;
        if (AppSettings.Cur.LayersFollowCrop && !CanvasMap.Same(before.x, before.y, before.w, before.h, after.x, after.y, after.w, after.h))
        {
            outside = CanvasMap.Layers(p.Layers, before.x, before.y, before.w, before.h, after.x, after.y, after.w, after.h);
            double k = CanvasMap.SizeRatio(before.w, before.h, after.w, after.h);
            if (Math.Abs(k - 1) > 1e-3) { p.SubStyle ??= new SubStyle(); p.SubStyle.Size = Math.Clamp(Math.Round(p.SubStyle.Size * k, 2), 8, 240); }
        }
        Proj.Save(p0[0], p);
        var o2 = await Headless.Open(Proj.PathOf(p0[0]));
        Out.Say($"Output {o2.W}x{o2.H} ({AspectName(o2.W, o2.H)}): " + (AspectText(o2) ?? "original aspect") + $". Fill for clips of a different aspect: {FillNames[ClipFrame.NormFill(p.Fill) ?? ClipFrame.DefaultFill]}"
            + (outside > 0 ? $". {outside} layers ended up outside the canvas (cutline-cli layers)" : ""));
        if (want > 0 && p.CanvasA <= 0 && p.CropW <= 0) Out.Say("The video already has this aspect.");
        Out.Put("width", o2.W); Out.Put("height", o2.H); Out.Put("aspect", AspectName(o2.W, o2.H)); Out.Put("mode", p.CanvasA > 0 ? "canvas" : p.CropW > 0 ? "crop" : "original");
        Out.Put("fill", ClipFrame.NormFill(p.Fill) ?? ClipFrame.DefaultFill); Out.Put("layersOutside", outside);
        return 0;
    }

    // ================================================================ freeze frame (Cutline's "Freeze": ShellUI.FreezeFrame + Clips.InsertClipsAt)
    static SegDto CutDto(SegDto s, double a, double b) => new()
    {
        Start = a, End = b, Speed = s.Speed, Bright = s.Bright, Contrast = s.Contrast, Sat = s.Sat, Gamma = s.Gamma, Volume = s.Volume, Mute = s.Mute, Reverse = s.Reverse,
        View = SegView.OrNull(s.View), PitchShift = s.PitchShift,
        AFadeIn = a > s.Start + 1e-6 ? 0 : s.AFadeIn, AFadeOut = b < s.End - 1e-6 ? 0 : s.AFadeOut,   // Seg.With: the audio fade on the cut side is dropped
    };

    static async Task<int> FreezeCmd(Args a)
    {
        double dur = a.Num("--dur", 0.2, 30) ?? 2;
        var p0 = a.Pos(2, 2, "project and time");
        var o = await Proj.Open(p0[0]);
        var p = o.P; double tot = o.OutTotal;
        double t = Time(p0[1], "time", 0);
        if (t > tot + 1e-3) throw new CliError($"{F(t)}: the video is {F(tot)} s long (output duration).", null, 2);
        t = Math.Min(t, tot);
        double src = SegOps.SrcTime(o.Segs, t, o.G, t < tot - 1e-6);
        int ci = ClipOf(o, src); var c = o.Clips[ci];
        if (!c.Info.HasVideo) throw new CliError("This clip has no video.");
        double st = Math.Clamp(src - c.Off, 0, Math.Max(0, c.Dur - 0.05));
        double fps = c.Info.Fps > 1 ? c.Info.Fps : 30;
        // clip file: the "Frozen frames" folder next to the project; folder and file names follow the app language (same as ShellUI.FreezeFrame)
        string projPath = Proj.PathOf(p0[0]);
        string dir = Path.Combine(Path.GetDirectoryName(projPath), Loc.T("shell.freeze_folder"));
        string baseName = $"{Path.GetFileNameWithoutExtension(c.Path)}_{Loc.T("shell.freeze_file_tag")}_{TimeFmt.Fmt(st).Replace(":", "-").Replace(".", "_")}";
        string outp = Path.Combine(dir, baseName + ".mp4");
        for (int n = 2; File.Exists(outp); n++) outp = Path.Combine(dir, $"{baseName}_{n}.mp4");
        string png = Path.Combine(FF.TempDir, "freeze_" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            Directory.CreateDirectory(dir); Directory.CreateDirectory(FF.TempDir);
            Out.Log("grabbing the frame");
            var r = await FF.Run(new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-ss", TimeFmt.F(st), "-i", c.Path, "-frames:v", "1", png }, 0, null, default);
            if (r.code != 0 || !File.Exists(png)) throw new CliError("Could not grab the frame: " + Tail(r.err));
            r = await FF.Run(new List<string>
            {
                "-y", "-hide_banner", "-loglevel", "error", "-loop", "1", "-framerate", TimeFmt.F(fps), "-t", TimeFmt.F(dur), "-i", png,
                "-f", "lavfi", "-t", TimeFmt.F(dur), "-i", "anullsrc=r=48000:cl=stereo",
                "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2,setsar=1,format=yuv420p", "-r", TimeFmt.F(fps),
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "14", "-c:a", "aac", "-b:a", "128k", "-shortest", "-movflags", "+faststart", outp,
            }, dur, null, default);
            if (r.code != 0 || !File.Exists(outp)) throw new CliError("Could not write the freeze-frame clip: " + Tail(r.err));
        }
        finally { try { File.Delete(png); } catch { } }
        var (full, mi) = await ProbeVideo(outp);
        // insert the clip: if the point is inside a clip, the clip is split (its second half is a new copy of the same file); at a boundary it goes before / after
        await EnsureDurs(p);
        var ranges = ClipOutRanges(p);
        var boxes = Boxes(p);
        int k = o.ClipIndex[ci];
        var B = boxes[k];
        double tl = src - c.Off, eps = Math.Max(0.5 / fps, 1e-3);
        var bsegs = B.Segs ?? new List<SegDto> { new() { Start = 0, End = B.Dur } };
        bool before = bsegs.Any(s => s.Start < tl - eps), after = bsegs.Any(s => s.End > tl + eps);
        var N = new ClipBox { Path = full, Dur = mi.Duration };
        double oIns; bool split = false;
        if (!before) { boxes.Insert(k, N); oIns = ranges[k].a; }
        else if (!after) { boxes.Insert(k + 1, N); oIns = ranges[k].b; }
        else
        {
            split = true;
            var first = new List<SegDto>(); var second = new List<SegDto>();
            foreach (var s in bsegs)
            {
                if (s.End <= tl + 1e-6) first.Add(s);
                else if (s.Start >= tl - 1e-6) second.Add(s);
                else { first.Add(CutDto(s, s.Start, tl)); second.Add(CutDto(s, tl, s.End)); }
            }
            var D = new ClipBox { Path = B.Path, Dur = B.Dur, Segs = second };   // continuation of the same video: no transition
            B.Segs = first;
            D.Subs = B.Subs.Where(q => q.Start + p.SubOffset >= tl - 1e-6).ToList();
            B.Subs = B.Subs.Except(D.Subs).ToList();
            boxes.Insert(k + 1, N); boxes.Insert(k + 2, D);
            oIns = OutT(o, src);
        }
        Unbox(p, boxes);
        // layers move with the content: those starting after the point move forward by the freeze length, those spanning it get longer (the app's anchor behaviour)
        double added = mi.Duration / SegOps.ClampSpeed((p.G ?? new Look()).Speed);
        foreach (var L in p.Layers ?? new())
        {
            if (L.Start >= oIns - 1e-4) { L.Start += added; L.End += added; }
            else if (L.End > oIns + 1e-4)
            {
                L.End += added;
                foreach (var key in L.Keys ?? new()) if (L.Start + key.T >= oIns - 1e-4) key.T += added;
                LayerLink.ClampVideoEnd(L);
            }
        }
        Proj.WarnMainLocked(p);
        Proj.Save(p0[0], p);
        Out.Say($"Frame frozen: the frame at output {T(t)} s holds for {F(mi.Duration)} s ({(split ? "clip split" : "placed at a clip boundary")}). Output {F(tot)} → {F(Check.OutTotal(p))} s. File: {full}");
        Out.Put("clip", full); Out.Put("at", R(oIns)); Out.Put("duration", R(Check.OutTotal(p))); Out.Put("split", split);
        return 0;
    }
}
