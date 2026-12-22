using System.IO;
using System.Security.Cryptography;
using System.Text;
using VideoEditor;
using static CutlineCli.P;

namespace CutlineCli;

/// Output commands: export, preview, frames, fx-sheet
static partial class Program
{
    /// All media files the project uses (so export never overwrites them, and for the cache key)
    static IEnumerable<string> MediaOf(ProjectFile p)
    {
        foreach (var c in p.Clips ?? new()) yield return c;
        if (!string.IsNullOrEmpty(p.Mp3)) yield return p.Mp3;
        if (!string.IsNullOrEmpty(p.Lut)) yield return p.Lut;
        if (!string.IsNullOrEmpty(p.SubFile)) yield return p.SubFile;
        foreach (var l in p.Layers ?? new()) { if (l.VideoPath != null) yield return l.VideoPath; if (l.ImagePath != null) yield return l.ImagePath; }
        if (p.Ai != null) { if (p.Ai.BgImage != null) yield return p.Ai.BgImage; foreach (var o in p.Ai.Orbit ?? new()) yield return o; }
    }

    static IProgress<(double, double)> Progress()
    {
        int last = -1;
        return new Progress<(double f, double sp)>(v =>
        {
            int pc = (int)(v.f * 10) * 10;
            if (pc > last && !Out.Quiet) { last = pc; Console.Error.WriteLine($"{pc}%" + (v.sp > 0 ? $"  ({F(v.sp)}x)" : "")); }
        });
    }

    static async Task<int> Export(Args a)
    {
        var s = AppSettings.Cur;
        bool cpu = a.Flag("--cpu");
        var eo = new ExportOpts { Gpu = s.ExGpu && !cpu, Codec = s.ExCodec, Cq = s.ExCq, Height = s.ExHeight, Fps = s.ExFps, AudioKbps = s.ExAudioKbps };
#if MAC
        if (eo.Gpu && !MacFF.Gpu(eo.Codec)) eo.Gpu = false;
#endif
        if (a.Int("--height", 144, 4320) is { } h) eo.Height = h;
        if (a.Num("--fps", 1, 240) is { } f) eo.Fps = f;
        if (a.Int("--cq", 0, 51) is { } q) eo.Cq = q;
        if (a.Str("--codec") is { } c) eo.Codec = Choice(c, new[] { "h264", "hevc", "av1" }, "codec");
        var p0 = a.Pos(2, 2, "project and output file");
        string outPath = FullPath(p0[1], "Output", false);
        var ext = Path.GetExtension(outPath).TrimStart('.').ToLowerInvariant();
        if (ext == "") { outPath += ".mp4"; ext = "mp4"; }
        eo.Format = Choice(ext, new[] { "mp4", "mkv", "mov", "mp3" }, "output type");
        var o = await Proj.Open(p0[0]);
        if (MediaOf(o.P).Any(m => string.Equals(Path.GetFullPath(m), outPath, StringComparison.OrdinalIgnoreCase)) || string.Equals(outPath, Path.GetFullPath(o.Path), StringComparison.OrdinalIgnoreCase))
            throw new CliError("The output would overwrite a file the project uses: " + outPath, "Use another name, e.g. <job name>_FINAL.mp4");
        foreach (var (err, m) in Check.Run(o.P, false).Where(x => x.error)) Out.Warn(m);
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Out.Log($"exporting: {o.W}x{o.H} → {(eo.Height > 0 ? eo.Height + "p" : "original size")}, {eo.Codec}, {(eo.Gpu ? "GPU" : "CPU")}");
        var r = await Headless.Export(o, eo, outPath, Progress(), Out.Log);
        if (r.code != 0 || !File.Exists(outPath)) throw new CliError("Export failed (ffmpeg):\n" + Tail(r.err), cpu ? null : "Possibly a GPU problem: try with --cpu.");
        var size = new FileInfo(outPath).Length;
        Out.Say($"{outPath}  ({TimeFmt.Size(size)}, {F(o.OutTotal)} s, took {F(sw.Elapsed.TotalSeconds)} s, {r.enc})");
        Out.Put("path", outPath); Out.Put("size", size); Out.Put("duration", R(o.OutTotal)); Out.Put("seconds", R(sw.Elapsed.TotalSeconds)); Out.Put("encoder", r.enc);
        return 0;
    }

    static string Tail(string err) { var l = (err ?? "").Trim().Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - 12))); }

    /// Low-resolution preview (from the cache while the project and media are unchanged)
    static async Task<string> LowRes(Headless.Opened o, int height)
    {
        var sb = new StringBuilder(File.ReadAllText(o.Path));
        foreach (var m in MediaOf(o.P).Distinct()) { sb.Append('|').Append(m); if (File.Exists(m)) sb.Append(File.GetLastWriteTimeUtc(m).Ticks).Append(new FileInfo(m).Length); }
        sb.Append('|').Append(height).Append('|').Append(File.GetLastWriteTimeUtc(Environment.ProcessPath ?? "").Ticks);
        string key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
        string dir = Path.Combine(FF.TempDir, "cli_preview");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, key + ".mp4");
        if (File.Exists(file)) { Out.Log("preview from cache"); File.SetLastWriteTimeUtc(file, DateTime.UtcNow); return file; }
        string tmp = Path.Combine(dir, key + ".writing.mp4");
        var eo = new ExportOpts { Gpu = AppSettings.Cur.ExGpu, Height = Math.Min(height, o.H), Cq = 24, Codec = "h264" };
        Out.Log($"preparing preview ({eo.Height}p)");
        var r = await Headless.Export(o, eo, tmp, Progress(), Out.Log);
        if (r.code != 0 || !File.Exists(tmp)) throw new CliError("Could not create the preview (ffmpeg):\n" + Tail(r.err));
        File.Move(tmp, file, true);
        foreach (var old in new DirectoryInfo(dir).GetFiles("*.mp4").OrderByDescending(x => x.LastWriteTimeUtc).Skip(8)) try { old.Delete(); } catch { }
        return file;
    }

    static async Task<int> Preview(Args a)
    {
        double? from = a.Time("--from", 0), to = a.Time("--to", 0);
        int h = a.Int("--height", 144, 2160) ?? 480;
        var p0 = a.Pos(2, 2, "project and output file");
        var outp = FullPath(p0[1], "Output", false);
        if (!outp.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) throw new CliError("The preview must be .mp4.", null, 2);
        var o = await Proj.Open(p0[0]);
        if (MediaOf(o.P).Any(m => string.Equals(Path.GetFullPath(m), outp, StringComparison.OrdinalIgnoreCase))) throw new CliError("The output would overwrite a file the project uses: " + outp);
        double tot = o.OutTotal;
        if (from >= tot) throw new CliError($"--from {F(from.Value)}: the video is {F(tot)} s.", null, 2);
        if (to != null && to <= (from ?? 0)) throw new CliError("--to must be greater than --from.", null, 2);
        var src = await LowRes(o, h);
        Directory.CreateDirectory(Path.GetDirectoryName(outp));
        if (from == null && to == null) File.Copy(src, outp, true);
        else
        {
            var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-ss", TimeFmt.F(from ?? 0), "-i", src };
            if (to != null) { args.Add("-t"); args.Add(TimeFmt.F(Math.Min(to.Value, tot) - (from ?? 0))); }
            args.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", "24", "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart", outp });
            var r = await FF.Run(args, 0, null, default);
            if (r.code != 0) throw new CliError("Could not trim the preview: " + Tail(r.err));
        }
        double len = Math.Min(to ?? tot, tot) - (from ?? 0);
        Out.Say($"{outp}  ({F(len)} s, {Math.Min(h, o.H)}p preview)");
        Out.Put("path", outp); Out.Put("duration", R(len));
        return 0;
    }

    static async Task<int> Frames(Args a)
    {
        int h = a.Int("--height", 144, 2160) ?? 640;
        double? every = a.Time("--every", 0.1);
        string sheet = a.Str("--sheet");
        var p0 = a.Pos(2, int.MaxValue, "project and folder");
        var o = await Proj.Open(p0[0]);
        double tot = o.OutTotal;
        var dir = FullPath(p0[1], "Folder", false);
        if (File.Exists(dir)) throw new CliError("A file was given instead of a frames folder: " + dir, "frames <project> <folder> <sec>...", 2);
        var times = p0.Skip(2).Select(x => Time(x, "time", 0)).ToList();
        if (every != null) for (double t = 0; t < tot - 0.02; t += every.Value) times.Add(Math.Round(t, 3));
        if (times.Count == 0)
        {
            times = Enumerable.Range(0, 6).Select(i => Math.Round(Math.Min(tot - 0.05, 0.3 + i * (tot - 0.6) / 5), 2)).ToList();
            Out.Say($"No times given; taking 6 frames spread over the video: {string.Join(" ", times.Select(F))}");
        }
        times = times.Distinct().OrderBy(t => t).ToList();
        foreach (var t in times.Where(t => t >= tot)) Out.Warn($"{F(t)} s is after the end of the video (output {F(tot)} s); the last frame is taken.");
        var src = await LowRes(o, h);
        Directory.CreateDirectory(dir);
        var pngs = new List<(double t, string png)>();
        foreach (var t0 in times)
        {
            double t = Math.Min(t0, Math.Max(0, tot - 0.04));
            string png = Path.Combine(dir, $"frame_{t0.ToString("0.00", Inv)}.png");
            var rr = await FF.Run(new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-ss", t.ToString("0.###", Inv), "-i", src, "-frames:v", "1", "-update", "1", png }, 0, null, default);
            if (rr.code == 0 && File.Exists(png)) { pngs.Add((t0, png)); Out.Say(png); }
            else Out.Warn($"{F(t0)} s: could not grab the frame.");
        }
        Out.Put("frames", pngs.Select(x => new { t = R(x.t), path = x.png }));
        if (sheet != null && pngs.Count > 0)
        {
            var sp = FullPath(sheet, "Frame sheet", false);
            if (!sp.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) sp += ".png";
            await Sheet(pngs, sp);
            Out.Say("Frame sheet: " + sp);
            Out.Put("sheet", sp);
        }
        return 0;
    }

    /// Collects the frames into one labeled image
    static async Task Sheet(List<(double t, string png)> pngs, string outp)
    {
        int n = pngs.Count, cols = n <= 3 ? n : n <= 8 ? 4 : n <= 15 ? 5 : 6, th = n <= 4 ? 480 : 320;
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error" };
        foreach (var (_, png) in pngs) { args.Add("-i"); args.Add(png); }
        var g = new StringBuilder();
        for (int i = 0; i < n; i++)
            g.Append($"[{i}:v]scale=-2:{th},setsar=1,drawtext=text='{F(pngs[i].t)} s':x=8:y=8:fontsize={th / 14}:fontcolor=white:box=1:boxcolor=black@0.65:boxborderw=6:fontfile='C\\:/Windows/Fonts/segoeui.ttf'[v{i}];");
        if (n == 1) g.Append("[v0]null[o]");
        else
        {
            // empty cells are filled with fill=black
            g.Append(string.Concat(Enumerable.Range(0, n).Select(i => $"[v{i}]")));
            g.Append($"xstack=inputs={n}:layout=" + string.Join("|", Enumerable.Range(0, n).Select(i => $"{(i % cols == 0 ? "0" : string.Join("+", Enumerable.Repeat("w0", i % cols)))}_{(i / cols == 0 ? "0" : string.Join("+", Enumerable.Repeat("h0", i / cols)))}")) + ":fill=black[o]");
        }
        string gs = g.ToString();
        args.AddRange(new[] { "-filter_complex", gs, "-map", "[o]", "-frames:v", "1", "-update", "1", outp });
        Directory.CreateDirectory(Path.GetDirectoryName(outp));
        var r = await FF.Run(args, 0, null, default);
        if (r.code != 0) throw new CliError("Could not create the frame sheet: " + Tail(r.err));
    }

    /// Draws all look effects side by side on one frame
    static async Task<int> FxSheet(Args a)
    {
        double k = a.Num("--k", 0, 1) ?? 1;
        var p0 = a.Pos(3, 3, "video, time and output image");
        var (video, mi) = await ProbeVideo(p0[0]);
        double t = Time(p0[1], "time", 0, mi.Duration);
        var outp = FullPath(p0[2], "Output", false);
        if (!outp.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) throw new CliError("The output must be .png.", null, 2);
        int w = 240, h = Math.Max(2, (int)Math.Round(240.0 * mi.Height / Math.Max(1, mi.Width) / 2) * 2);
        string dir = Path.Combine(FF.TempDir, "fx_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        var tiles = new List<string>();
        try
        {
            foreach (var d in Effects.All)
            {
                string png = Path.Combine(dir, d.Key + ".png");
                string g = $"[0:v]scale={w}:{h},setsar=1,format=yuv420p[i];" + Effects.Graph(d.Key, k, "i", "o", w, h) +
                    $";[o]drawtext=text='{d.Key} · {d.Name.Replace("'", "").Replace(":", "")}':x=6:y=h-22:fontsize=14:fontcolor=white:box=1:boxcolor=black@0.6:boxborderw=4:fontfile='C\\:/Windows/Fonts/segoeui.ttf'[t]";
                var r = await FF.Run(new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-ss", TimeFmt.F(t), "-i", video, "-filter_complex", g, "-map", "[t]", "-frames:v", "1", png }, 0, null, default);
                if (r.code != 0) { Out.Warn($"{d.Key}: {Tail(r.err)}"); continue; }
                tiles.Add(png);
            }
            if (tiles.Count == 0) throw new CliError("No effect could be drawn.");
            int cols = 5, cells = (tiles.Count + cols - 1) / cols * cols;
            var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error" };
            foreach (var tl in tiles) { args.Add("-i"); args.Add(tl); }
            string layout = string.Join("|", Enumerable.Range(0, tiles.Count).Select(i => $"{i % cols * w}_{i / cols * h}"));
            args.AddRange(new[] { "-filter_complex", string.Concat(Enumerable.Range(0, tiles.Count).Select(i => $"[{i}:v]")) + $"xstack=inputs={tiles.Count}:layout={layout}:fill=black", "-frames:v", "1", "-update", "1", outp });
            Directory.CreateDirectory(Path.GetDirectoryName(outp));
            var rr = await FF.Run(args, 0, null, default);
            if (rr.code != 0) throw new CliError("Could not assemble the effect sheet: " + Tail(rr.err));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
        Out.Say($"{outp}  ({tiles.Count} effects; each tile shows its key at the bottom: set <project> FxKey <key>)");
        Out.Put("path", outp); Out.Put("effects", tiles.Count);
        return 0;
    }
}
