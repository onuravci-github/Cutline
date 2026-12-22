using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using System.Windows.Media;

namespace VideoEditor;

public class MediaInfo
{
    public double Duration, Fps = 30;
    public int Width, Height;
    public string VCodec = "", ACodec = "";
    public bool HasVideo, HasAudio;
    public long Size;
    public int BFrames;
    public string ColorSpace = "", ColorRange = "", ColorPrimaries = "", ColorTrc = "";
    public bool Fragmented;   // DASH / fragmented MP4
    /// File types where the Windows hardware decoder stalls or gives green frames
    public bool RiskyForPreview => Fragmented || (VCodec == "h264" && BFrames >= 4);
}

public static class FF
{
    public static string FFmpeg { get; private set; } = FfmpegSetup.Find("ffmpeg");
    public static string FFprobe { get; private set; } = FfmpegSetup.Find("ffprobe");
    /// Search again after ffmpeg has been downloaded
    public static void Refresh() { FFmpeg = FfmpegSetup.Find("ffmpeg"); FFprobe = FfmpegSetup.Find("ffprobe"); }
    public static readonly string TempDir = AppPaths.Temp;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string F(double v) => TimeFmt.F(v);

    public static bool Available => FFmpeg != null && FFprobe != null;

    /// GPU (NVDEC) decoding only for heavy formats and with an extended frame pool.
    /// H.264 always on the CPU: with reference-frame-heavy files NVDEC reports "No decoder surfaces left" and produces broken frames.
    public static bool UseHwDecode(MediaInfo mi) =>
#if MAC
        // not AV1: Macs before the M3 can't decode it, and with VideoToolbox ffmpeg doesn't fall back to its (fast) software decoder
        mi != null && mi.VCodec is "hevc" or "vp9" && (double)mi.Width * mi.Height > 2_200_000;
#else
        mi != null && mi.VCodec is "hevc" or "av1" or "vp9" && (double)mi.Width * mi.Height > 2_200_000;
#endif

#if MAC
    public static readonly string[] HwDecodeArgs = OperatingSystem.IsMacOS() ? new[] { "-hwaccel", "videotoolbox" } : Array.Empty<string>();
    /// Stabilization needs ffmpeg's vidstab filters; the build in the Mac package doesn't have them
    public static bool CanStabilize => MacFF.HasFilter("vidstabtransform");
#else
    public static readonly string[] HwDecodeArgs = { "-hwaccel", "cuda", "-extra_hw_frames", "24" };
    public const bool CanStabilize = true;
#endif

    static ProcessStartInfo Psi(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    // ---------------------------------------------------------------- probe
    public static async Task<MediaInfo> Probe(string path)
    {
        using var p = Process.Start(Psi(FFprobe, new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path }));
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        await Task.WhenAll(o, e);
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new Exception(Loc.F("ff.read_failed", e.Result.Trim()));

        var mi = new MediaInfo();
        try { mi.Size = new FileInfo(path).Length; } catch { }
        using var doc = JsonDocument.Parse(o.Result);
        var root = doc.RootElement;
        if (root.TryGetProperty("format", out var fmt) && fmt.TryGetProperty("duration", out var d))
            mi.Duration = Num(d.GetString());
        if (fmt.ValueKind == JsonValueKind.Object && fmt.TryGetProperty("tags", out var ftags))
        {
            var brands = (Str(ftags, "compatible_brands") + Str(ftags, "major_brand")).ToLowerInvariant();
            mi.Fragmented = brands.Contains("dash") || brands.Contains("iso5") || brands.Contains("iso6") || brands.Contains("cmfc");
        }
        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var st in streams.EnumerateArray())
            {
                var type = Str(st, "codec_type");
                if (type == "video" && !mi.HasVideo)
                {
                    if (st.TryGetProperty("disposition", out var disp) && disp.TryGetProperty("attached_pic", out var ap) && ap.GetInt32() == 1) continue;
                    mi.HasVideo = true;
                    mi.VCodec = Str(st, "codec_name");
                    if (st.TryGetProperty("has_b_frames", out var hb) && hb.ValueKind == JsonValueKind.Number) mi.BFrames = hb.GetInt32();
                    mi.ColorSpace = Str(st, "color_space"); mi.ColorRange = Str(st, "color_range");
                    mi.ColorPrimaries = Str(st, "color_primaries"); mi.ColorTrc = Str(st, "color_transfer");
                    mi.Width = st.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                    mi.Height = st.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                    double fps = Rate(Str(st, "avg_frame_rate"));
                    if (fps <= 0 || fps > 240) fps = Rate(Str(st, "r_frame_rate"));
                    if (fps > 0 && fps <= 240) mi.Fps = fps;
                    double rot = 0;
                    if (st.TryGetProperty("side_data_list", out var sdl))
                        foreach (var sd in sdl.EnumerateArray())
                            if (sd.TryGetProperty("rotation", out var r)) rot = r.ValueKind == JsonValueKind.Number ? r.GetDouble() : Num(r.GetString());
                    if (st.TryGetProperty("tags", out var tags) && tags.TryGetProperty("rotate", out var tr)) rot = Num(tr.GetString());
                    if (Math.Abs(Math.Abs(rot) % 180 - 90) < 1) (mi.Width, mi.Height) = (mi.Height, mi.Width);
                    if (mi.Duration <= 0) mi.Duration = Num(Str(st, "duration"));
                }
                else if (type == "audio" && !mi.HasAudio)
                {
                    mi.HasAudio = true;
                    mi.ACodec = Str(st, "codec_name");
                    if (mi.Duration <= 0) mi.Duration = Num(Str(st, "duration"));
                }
            }
        }
        if (mi.Duration <= 0) throw new Exception(Loc.T("ff.no_duration"));
        return mi;
    }

    static string Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
    static double Num(string s) => double.TryParse(s, NumberStyles.Float, Inv, out var v) ? v : 0;
    static double Rate(string s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        var p = s.Split('/');
        if (p.Length == 2 && Num(p[1]) > 0) return Num(p[0]) / Num(p[1]);
        return Num(s);
    }

    // ---------------------------------------------------------------- general runner
    public static async Task<(int code, string err)> Run(List<string> args, double total, IProgress<(double frac, double speed)> prog, CancellationToken ct, bool low = false)
    {
        using var p = Process.Start(Psi(FFmpeg, args));
        if (low) try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        var tail = new Queue<string>();
        var tOut = Task.Run(async () =>
        {
            string line; double sp = 0;
            while ((line = await p.StandardOutput.ReadLineAsync()) != null)
            {
                if (line.StartsWith("out_time_us=") || line.StartsWith("out_time_ms="))
                {
                    if (long.TryParse(line[12..], out var us) && total > 0)
                        prog?.Report((Math.Clamp(us / 1e6 / total, 0, 1), sp));
                }
                else if (line.StartsWith("speed="))
                    double.TryParse(line[6..].Trim().TrimEnd('x'), NumberStyles.Float, Inv, out sp);
            }
        });
        var tErr = Task.Run(async () =>
        {
            string line;
            while ((line = await p.StandardError.ReadLineAsync()) != null)
                lock (tail) { tail.Enqueue(line); if (tail.Count > 40) tail.Dequeue(); }
        });
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            await p.WaitForExitAsync();
        }
        await Task.WhenAll(tOut, tErr);
        lock (tail) return (ct.IsCancellationRequested ? -1 : p.ExitCode, string.Join("\n", tail));
    }

    public static bool LooksLikeGpuFail(string err)
    {
        var e = err.ToLowerInvariant();
#if MAC
        if (e.Contains("videotoolbox") || e.Contains("error while opening encoder")) return true;
#endif
        return e.Contains("nvenc") || e.Contains("cuda") || e.Contains("nvcuda") || e.Contains("no capable devices")
               || e.Contains("openencodesession") || e.Contains("cannot load") || e.Contains("hwaccel");
    }

    // ---------------------------------------------------------------- thumbnails
    public static async Task<(List<BitmapSource> imgs, double interval)> Thumbs(string path, double dur, CancellationToken ct)
    {
        int n = (int)Math.Clamp(dur * 2, 30, 300);
        double interval = dur / n;
        var dir = Path.Combine(TempDir, "th_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var a = new List<string> { "-hide_banner", "-loglevel", "error", "-nostats" };
            if (dur > 90) a.AddRange(new[] { "-skip_frame", "nokey" });
            a.AddRange(new[] { "-i", path, "-an", "-sn", "-vf", $"fps=1/{F(interval)},scale=-2:84", "-q:v", "5", Path.Combine(dir, "%05d.jpg") });
            var r = await Run(a, 0, null, ct, low: true);
            ct.ThrowIfCancellationRequested();
            var files = Directory.GetFiles(dir, "*.jpg").OrderBy(f => f).ToList();
            var list = new List<BitmapSource>();
            foreach (var f in files) list.Add(Picture(File.ReadAllBytes(f)));
            if (list.Count > 0) interval = dur / list.Count;
            return (list, interval);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // ---------------------------------------------------------------- waveform
    public static async Task<float[]> Peaks(string path, int binsPerSec, CancellationToken ct)
    {
        const int rate = 8000;
        int per = rate / binsPerSec;
        using var p = Process.Start(Psi(FFmpeg, new[] { "-hide_banner", "-loglevel", "error", "-nostats", "-i", path, "-vn", "-sn", "-ac", "1", "-ar", rate.ToString(), "-f", "s16le", "-" }));
        _ = p.StandardError.ReadToEndAsync();
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var list = new List<float>();
        var s = p.StandardOutput.BaseStream;
        var buf = new byte[65536];
        int cnt = 0, max = 0, carry = -1;
        int read;
        while ((read = await s.ReadAsync(buf, 0, buf.Length)) > 0)
        {
            int i = 0;
            if (carry >= 0) { Feed((short)(carry | (buf[0] << 8))); i = 1; carry = -1; }
            for (; i + 1 < read; i += 2) Feed((short)(buf[i] | (buf[i + 1] << 8)));
            if (i < read) carry = buf[i];
        }
        await p.WaitForExitAsync();
        ct.ThrowIfCancellationRequested();
        if (cnt > 0) list.Add(max / 32768f);
        return list.ToArray();

        void Feed(short v)
        {
            int a = v == short.MinValue ? 32767 : Math.Abs(v);
            if (a > max) max = a;
            if (++cnt >= per) { list.Add(max / 32768f); cnt = 0; max = 0; }
        }
    }

    // ---------------------------------------------------------------- preview proxy
    /// Color tags written to the preview proxy: the source's if present, otherwise by resolution (HD → BT.709)
    static string[] ColorTags(MediaInfo mi)
    {
        bool hd = mi == null || mi.Width >= 1280 || mi.Height >= 720;
        string Ok(string v, string fb) => string.IsNullOrEmpty(v) || v == "unknown" ? fb : v;
        string sp = Ok(mi?.ColorSpace, hd ? "bt709" : "smpte170m");
        string pr = Ok(mi?.ColorPrimaries, hd ? "bt709" : "smpte170m");
        string tr = Ok(mi?.ColorTrc, hd ? "bt709" : "smpte170m");
        string rg = Ok(mi?.ColorRange, "tv");
        return new[] { "-colorspace", sp, "-color_primaries", pr, "-color_trc", tr, "-color_range", rg };
    }

    public static async Task<string> MakeProxy(string input, double dur, IProgress<(double, double)> prog, CancellationToken ct, MediaInfo mi = null)
    {
        Directory.CreateDirectory(TempDir);
        string key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(input + "|" + File.GetLastWriteTimeUtc(input).Ticks)))[..16];
        string outp = Path.Combine(TempDir, "proxy3_" + key + ".mp4");
        if (File.Exists(outp) && new FileInfo(outp).Length > 0) return outp;
        string tmp = outp + ".part.mp4";
        foreach (bool gpu in new[] { true, false })
        {
            var a = new List<string> { "-y", "-hide_banner", "-nostats", "-loglevel", "error", "-progress", "pipe:1" };

            a.AddRange(new[] { "-i", input, "-map", "0:v:0", "-map", "0:a:0?", "-vf", "scale='if(gte(iw,ih),min(1920,iw),-2)':'if(gte(iw,ih),-2,min(1920,ih))':flags=lanczos,format=yuv420p" });
#if MAC
            if (gpu && !MacFF.Gpu("h264")) continue;
            if (gpu) { a.AddRange(MacFF.Encoder("h264", 19, 0, 12000)); a.AddRange(new[] { "-g", "12", "-bf", "0" }); }
#else
            if (gpu) a.AddRange(new[] { "-c:v", "h264_nvenc", "-preset", "p3", "-cq", "19", "-g", "12", "-bf", "0" });
#endif
            else a.AddRange(new[] { "-c:v", "libx264", "-preset", "ultrafast", "-crf", "19", "-g", "12", "-bf", "0" });
            a.AddRange(ColorTags(mi));
            a.AddRange(new[] { "-c:a", "aac", "-b:a", "128k", tmp });
            var r = await Run(a, dur, prog, ct);
            ct.ThrowIfCancellationRequested();
            if (r.code == 0) { File.Move(tmp, outp, true); return outp; }
            if (!gpu) throw new Exception(Loc.F("ff.proxy_failed", r.err));
        }
        return null;
    }

    // ---------------------------------------------------------------- effect thumbnails
    public static async Task<byte[]> EffectThumb(string input, double t, string key, int w, int h, CancellationToken ct)
    {
        string g = $"[0:v:0]scale={w}:{h},format=yuv420p[t0];" + Effects.Graph(key, 1, "t0", "t1", w, h, "tf") + ";[t1]scale=in_color_matrix=bt709:in_range=tv,format=rgb24[v]";
        var psi = Psi(FFmpeg, new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-ss", F(t), "-i", input, "-frames:v", "1", "-filter_complex", g, "-map", "[v]", "-f", "image2pipe", "-vcodec", "png", "-" });
        using var p = Process.Start(psi);
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        _ = p.StandardError.ReadToEndAsync();
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        using var ms = new MemoryStream();
        await p.StandardOutput.BaseStream.CopyToAsync(ms);
        await p.WaitForExitAsync();
        return ms.Length > 0 ? ms.ToArray() : null;
    }

    // ---------------------------------------------------------------- frame capture
    /// Writes a single frame of the edit to PNG / JPEG through THE SAME pipeline as export (color, LUT, effect, crop, canvas, layers, subtitles)
    /// (consistency-19). e: the edit cut with Window(o, 1 frame) (layer / subtitle times relative to the window).
    public static async Task<(bool ok, string err)> Snapshot(string input, MediaInfo info, EditState e, string output, CancellationToken ct = default)
    {
        var eo = new ExportOpts { Format = "mkv", Gpu = false };
        e = e.Clone(); e.Mute = true; e.Mp3 = null; e.FadeIn = e.FadeOut = 0;
        e.Overlays = (e.Overlays ?? new()).Select(o => { var c = o.Clone(); c.Audio = false; return c; }).ToList();
        var a = BuildExport(input, info, e, eo, output, false, out _, out _);
        // a single image instead of an encoder: the "-map [vout] … output" part is rewritten
        int mi = a.IndexOf("[vout]");
        if (mi < 0) return (false, Loc.T("ff.no_picture"));
        a.RemoveRange(mi + 1, a.Count - mi - 1);
        a.AddRange(new[] { "-frames:v", "1", "-update", "1" });
        if (output.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || output.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)) a.AddRange(new[] { "-q:v", "2" });
        a.Add(output);
        var r = await Run(a, 0, null, ct);
        return (r.code == 0 && File.Exists(output), r.err);
    }

    /// Reads one pixel's color from the video frame at that moment (with rotation, LUT, effect and color applied; same order as export).
    /// e.G: the current segment's color settings. x, y: in the rotated full frame.
    public static async Task<Color?> PickColor(string input, double t, EditState e, int x, int y)
    {
        var vf = new List<string>();
        AddTransform(vf, e);
        if (!string.IsNullOrEmpty(e.Lut) && File.Exists(e.Lut)) vf.Add(LutFilter(e.Lut));
        string g = "[0:v:0]" + (vf.Count > 0 ? string.Join(",", vf) + "," : "") + "format=yuv420p[p0];";
        if (e.FxKey != "none" && e.FxK > 0.001)
        {
            var info = await Probe(input);
            int dw = info.Width, dh = info.Height;
            if (((e.Rotate % 360) + 360) % 360 is 90 or 270) (dw, dh) = (dh, dw);
            g += Effects.Graph(e.FxKey, e.FxK, "p0", "p1", dw, dh) + ";";
        }
        else g += "[p0]null[p1];";
        var eq = new List<string>();
        AddEq(eq, e.G);
        g += "[p1]" + (eq.Count > 0 ? eq[0] + "," : "") + $"crop=1:1:{x}:{y},format=rgb24[c]";
        using var p = Process.Start(Psi(FFmpeg, new[] { "-hide_banner", "-loglevel", "error", "-ss", F(t), "-i", input, "-frames:v", "1", "-filter_complex", g, "-map", "[c]", "-f", "rawvideo", "-" }));
        _ = p.StandardError.ReadToEndAsync();
        var buf = new byte[3];
        int n = 0, r;
        while (n < 3 && (r = await p.StandardOutput.BaseStream.ReadAsync(buf, n, 3 - n)) > 0) n += r;
        await p.WaitForExitAsync();
        return n == 3 ? Color.FromRgb(buf[0], buf[1], buf[2]) : null;
    }

    static void AddEq(List<string> vf, Look l)
    {
        if (l.HasEq) vf.Add($"eq=brightness={F(l.Bright)}:contrast={F(l.Contrast)}:saturation={F(l.Sat)}:gamma={F(l.Gamma)}");
    }

    static void AddTransform(List<string> vf, EditState e)
    {
        switch (((e.Rotate % 360) + 360) % 360)
        {
            case 90: vf.Add("transpose=1"); break;
            case 180: vf.Add("hflip"); vf.Add("vflip"); break;
            case 270: vf.Add("transpose=2"); break;
        }
        if (e.FlipH) vf.Add("hflip");
        if (e.FlipV) vf.Add("vflip");
    }

    /// Video layer speed (OverlayRender.Speed; 0 / old = 1; 0.1–10 SegOps.MaxSpeed)
    static double LSp(OverlayRender ov) => ov.Speed > 0 ? SegOps.ClampSpeed(ov.Speed) : 1;

    /// Does the video layer's audio go into the mix (file has audio, track audible, not muted, level > 0)
    static bool LayerAudible(OverlayRender ov) => ov.IsVideo && ov.Audio && !ov.Mute && ov.Volume >= 0.001;

    /// Time-dependent ffmpeg expression from keyframes (same as KeyAnim.Apply in the preview: u*u*(3-2u) easing between keys,
    /// first value before the first key, last value after the last). tv: time variable (overlay/scale/rotate "t", geq "T"), st: layer start.
    static string KeyExpr(List<LayerKey> keys, double st, Func<LayerKey, double> val, string tv = "t")
    {
        double v0 = val(keys[0]);
        if (keys.All(k => Math.Abs(val(k) - v0) < 1e-9)) return $"({F(v0)})";
        // piece j (0..n-2): between keys[j] → keys[j+1], for t < keys[j+1]; last piece: last key. Balanced tree (person tracking gives
        // 10 keys per second: hundreds of nested ifs made ffmpeg's expression parser go deep)
        int n = keys.Count;
        var th = new double[n - 1];
        var body = new string[n];
        for (int i = 0; i < n - 1; i++)
        {
            double ta = st + keys[i].T, tb = st + keys[i + 1].T, va = val(keys[i]), vb = val(keys[i + 1]);
            th[i] = tb;
            if (tb - ta < 1e-6 || Math.Abs(vb - va) < 1e-9) body[i] = $"({F(Math.Abs(vb - va) < 1e-9 ? va : vb)})";
            else
            {
                string u = $"clip(({tv}-({F(ta)}))/{F(tb - ta)},0,1)";
                body[i] = $"({F(va)}+({F(vb - va)})*{u}*{u}*(3-2*{u}))";
            }
        }
        body[n - 1] = $"({F(val(keys[^1]))})";
        return Tree(th, body, 0, n - 1, tv);
    }

    /// Balanced if tree: pieces lo..hi; piece j applies for t &lt; th[j] (and above the previous threshold); the last piece has no threshold
    static string Tree(double[] th, string[] body, int lo, int hi, string tv)
    {
        if (lo == hi) return body[lo];
        int mid = (lo + hi) / 2;
        return $"if(lt({tv},{F(th[mid])}),{Tree(th, body, lo, mid, tv)},{Tree(th, body, mid + 1, hi, tv)})";
    }

    /// Per-segment color settings in a single eq filter (output-time dependent; adjacent segments with equal values merge). null if no settings.
    public static string EqFilter(List<Seg> segs, Look g)
    {
        var parts = new List<(double t0, Look l)>();
        double acc = 0;
        foreach (var s in segs)
        {
            var l = s.Eff(g);
            if (parts.Count == 0 || !SameEq(parts[^1].l, l)) parts.Add((acc, l));
            acc += s.Len / SegOps.SpeedOf(s, g);
        }
        if (parts.Count == 0 || parts.All(p => !p.l.HasEq)) return null;
        if (parts.Count == 1) { var l = parts[0].l; return $"eq=brightness={F(l.Bright)}:contrast={F(l.Contrast)}:saturation={F(l.Sat)}:gamma={F(l.Gamma)}"; }
        var th = parts.Skip(1).Select(p => p.t0).ToArray();
        string P(Func<Look, double> f)
        {
            double v0 = f(parts[0].l);
            if (parts.All(p => Math.Abs(f(p.l) - v0) < 1e-9)) return F(v0);
            return "'" + Tree(th, parts.Select(p => F(f(p.l))).ToArray(), 0, parts.Count - 1, "t") + "'";
        }
        return $"eq=eval=frame:brightness={P(l => l.Bright)}:contrast={P(l => l.Contrast)}:saturation={P(l => l.Sat)}:gamma={P(l => l.Gamma)}";
    }
    static bool SameEq(Look a, Look b) => a.Bright == b.Bright && a.Contrast == b.Contrast && a.Sat == b.Sat && a.Gamma == b.Gamma;

    /// LUT (.cube) filter: the same for the preview player (SetExtra), transition preview and export
    public static string LutFilter(string lut) => $"lut3d=file='{FPath(lut)}':interp=tetrahedral";
    /// Noise reduction: on segment audio on export, on the main video's audio stream in the preview
    public const string DenoiseFilter = "afftdn=nr=14:nf=-32";
    /// Stabilization zoom (vidstabtransform zoom=3 → 3%): the same scale in the preview (consistency-17)
    public const double StabZoom = 1.03;

    /// Duration of a PNG input: the layer's visible duration (+ one frame of margin)
    static double PngLen(OverlayRender ov, double outDur) => Math.Max(0.05, Math.Min(outDur, ov.End) - ov.Start) + 0.1;

    // ---------------------------------------------------------------- edit inputs (consistency-12)
    /// A piece of the edit in concat order: a segment (Seg) or a block of a long reversed segment. A–B: the clip's own seconds.
    sealed class Piece { public int Seg, Run, Sub; public double A, B; public bool Rev, First = true, Last = true; }
    /// A single ffmpeg input: range A–B in one clip; Count pieces are cut from it
    sealed class InRun { public int Clip; public double A, B; public int Count; public bool Rev; }

    /// Longest duration of a reversed segment that fits in memory as one block (the reverse filter holds all frames of the block; ~1.2 GB yuv420p)
    public static double MaxReverseBlock(int w, int h, double fps) =>
        Math.Clamp(1.2e9 / (Math.Max(64.0 * 64, (double)w * h) * 1.5) / Math.Max(1, fps), 1.5, 30);
    /// If the gap within the same file is this long or shorter, pieces are cut from one input (decoding is cheaper than opening a new decoder)
    const double RunGap = 6;
    const int RunMax = 64;

    static List<Piece> Pieces(List<Seg> segs, List<int> segClip, List<ClipRef> clips, MediaInfo info)
    {
        var res = new List<Piece>();
        for (int i = 0; i < segs.Count; i++)
        {
            var s = segs[i];
            double off = clips != null ? clips[segClip[i]].Off : 0;
            double a = s.Start - off, b = s.End - off;
            var ci = clips != null ? clips[segClip[i]].Info ?? info : info;
            double blk = s.Reverse ? MaxReverseBlock(Math.Max(ci.Width, info.Width), Math.Max(ci.Height, info.Height), ci.Fps > 0 ? ci.Fps : 30) : double.MaxValue;
            if (!s.Reverse || b - a <= blk + 1e-3) { res.Add(new Piece { Seg = i, A = a, B = b, Rev = s.Reverse }); continue; }
            // long reversed segment: blocks from end to start (the block at the end of the source comes first in the output); each block from its own input
            int k = (int)Math.Ceiling((b - a) / blk);
            double bl = (b - a) / k;
            for (int j = 0; j < k; j++)
                res.Add(new Piece { Seg = i, A = j == k - 1 ? a : b - (j + 1) * bl, B = b - j * bl, Rev = true, First = j == 0, Last = j == k - 1 });
        }
        return res;
    }

    /// Groups pieces into inputs: non-reversed pieces in the same clip, moving forward in the source, at most RunGap s apart share one input
    static List<InRun> Runs(List<Piece> pieces, List<int> segClip, List<ClipRef> clips)
    {
        var runs = new List<InRun>();
        foreach (var p in pieces)
        {
            int c = clips != null ? segClip[p.Seg] : 0;
            var last = runs.Count > 0 ? runs[^1] : null;
            if (last != null && !p.Rev && !last.Rev && last.Clip == c && p.A >= last.B - 1e-4 && p.A - last.B <= RunGap && last.Count < RunMax)
            {
                p.Run = runs.Count - 1; p.Sub = last.Count++;
                last.B = Math.Max(last.B, p.B);
                continue;
            }
            runs.Add(new InRun { Clip = c, A = p.A, B = p.B, Count = 1, Rev = p.Rev });
            p.Run = runs.Count - 1; p.Sub = 0;
        }
        return runs;
    }

    static bool RunHasAudio(InRun r, List<ClipRef> clips, MediaInfo info) => clips == null ? info.HasAudio : clips[r.Clip].Info?.HasAudio == true;

    /// Very long filter graph (the Windows command line is limited to 32,767 characters): written to a file, ffmpeg reads it with "-/filter_complex file"
    static void AddGraph(List<string> a, string graph)
    {
        int len = a.Sum(x => x.Length + 3) + graph.Length;
        if (len < 24000) { a.Add("-filter_complex"); a.Add(graph); return; }
        var dir = Path.Combine(TempDir, "graph");
        Directory.CreateDirectory(dir);
        try { foreach (var old in new DirectoryInfo(dir).GetFiles("*.txt").Where(x => x.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))) old.Delete(); } catch { }
        var path = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, graph);
        a.Add("-/filter_complex"); a.Add(path);
    }

    static bool KeyVaries(List<LayerKey> keys, Func<LayerKey, double> val) => keys != null && keys.Count > 1 && keys.Any(k => Math.Abs(val(k) - val(keys[0])) > 1e-6);

    /// Video layer timestamps: rebase to zero, compress / stretch by speed, shift to the layer's start
    /// UX round 2: video layer reverse playback and color (on source frames, before speed and scale)
    static string LayerPre(OverlayRender ov)
    {
        string s = LCrop(ov) + (ov.Reverse ? "reverse," : "");
        bool eq = Math.Abs(ov.Bright) > 1e-3 || Math.Abs(ov.Contrast - 1) > 1e-3 || Math.Abs(ov.Sat - 1) > 1e-3 || Math.Abs(ov.Gamma - 1) > 1e-3;
        if (eq) s += $"eq=brightness={F(ov.Bright)}:contrast={F(ov.Contrast)}:saturation={F(ov.Sat)}:gamma={F(ov.Gamma)},";
        return s;
    }

    /// DD1: source crop of a video layer (OverlayLayer.CropL…): same region as CroppedContent in the preview
    static string LCrop(OverlayRender ov)
    {
        var (l, t, r, b) = ov.Crop;
        if (l + t + r + b < 1e-6) return "";
        return $"crop=w=iw*{F(1 - l - r)}:h=ih*{F(1 - t - b)}:x=iw*{F(l)}:y=ih*{F(t)},";
    }

    static string LPts(OverlayRender ov, double st) => Math.Abs(LSp(ov) - 1) < 1e-6 ? $"setpts=PTS-STARTPTS+{F(st)}/TB" : $"setpts=(PTS-STARTPTS)/{F(LSp(ov))}+{F(st)}/TB";

    /// UX round 2: pitch changes together with speed ("keep pitch" off; like a record). The preview FFPlayer uses the same filter.
    public static IEnumerable<string> PitchSpeed(double sp)
    {
        if (Math.Abs(sp - 1) < 1e-3) yield break;
        yield return "aresample=48000";
        yield return $"asetrate={F(Math.Round(48000 * sp))}";
        yield return "aresample=48000";
    }

    static IEnumerable<string> Atempo(double sp)
    {
        if (Math.Abs(sp - 1) < 1e-3) yield break;
        while (sp < 0.5) { yield return "atempo=0.5"; sp /= 0.5; }
        while (sp > 2) { yield return "atempo=2"; sp /= 2; }
        yield return $"atempo={F(sp)}";
    }

    // ---------------------------------------------------------------- export (re-encoding)
    /// Layer in/out animation: offset and scale expressions from K (0→1 eased progress)
    static (string dx, string dy, string sc) AnimExpr(string anim, string K, double VW, double VH)
    {
        string inv = $"(1-({K}))";
        return anim switch
        {
            "up" => (null, $"{inv}*{F(0.08 * VH)}", null),
            "down" => (null, $"-{inv}*{F(0.08 * VH)}", null),
            "left" => ($"-{inv}*{F(0.12 * VW)}", null, null),
            "right" => ($"{inv}*{F(0.12 * VW)}", null, null),
            "fly_left" => ($"-{inv}*{F(0.8 * VW)}", null, null),
            "fly_right" => ($"{inv}*{F(0.8 * VW)}", null, null),
            "fly_up" => (null, $"{inv}*{F(0.8 * VH)}", null),
            "fly_down" => (null, $"-{inv}*{F(0.8 * VH)}", null),
            "pop" => (null, null, $"0.6+0.4*({K})"),
            "zoom" => (null, null, $"1+0.6*{inv}"),
            "bounce" => (null, null, $"0.3+0.7*({K})+0.28*sin(PI*({K}))"),
            _ => (null, null, null),
        };
    }

    /// File path inside an ffmpeg filter graph (C\:/folder/file)
    public static string FPath(string p) => (p ?? "").Replace('\\', '/').Replace(":", "\\:").Replace("'", "\\'");

    /// Do two videos' aspect ratios differ by less than 6% (filled by cropping when joining)
    public static bool NearAspect(MediaInfo a, MediaInfo b)
    {
        if (a == null || b == null || a.Width <= 0 || a.Height <= 0 || b.Width <= 0 || b.Height <= 0) return false;
        double ra = (double)a.Width / a.Height, rb = (double)b.Width / b.Height;
        return Math.Abs(ra / rb - 1) < 0.06;
    }

    public static List<string> BuildExport(string input, MediaInfo info, EditState e, ExportOpts o, string output, bool gpu, out double outDur, out string encName)
    {
        var a = new List<string> { "-y", "-hide_banner", "-nostats", "-loglevel", "error", "-progress", "pipe:1" };
        bool audioOnly = o.Format == "mp3";
        bool wantV = !audioOnly && info.HasVideo;
        var gl = e.G;
        var clips = e.Clips != null && e.Clips.Count > 1 ? e.Clips : null;
        bool origA = (clips != null ? clips.Any(c => c.Info?.HasAudio == true) : info.HasAudio) && !e.Mute;
        bool mp3 = !string.IsNullOrEmpty(e.Mp3);
        bool layerA = (e.Overlays ?? new()).Any(LayerAudible);   // audio of videos on upper tracks (in MP3 too; consistency-11)
        if (!wantV && !origA && !mp3 && !layerA) throw new Exception(Loc.T("ff.nothing_to_export"));
        // when joining, segments are split at clip boundaries (the output stays the same; the preview's gain map uses the same split)
        var segs = AudioMix.SplitAtClips(e.Segs, clips, out var segClip);
        int n = segs.Count;
        if (n == 0) throw new Exception(Loc.T("ff.no_segments"));
        outDur = SegOps.OutTotal(segs, gl);
        bool anySpeed = segs.Any(x => Math.Abs(x.Eff(gl).Speed - 1) > 1e-3);

        // inputs (consistency-12): consecutive nearby pieces in the same file are cut from ONE input (split + trim); not every piece opens
        // its own decoder (hundreds of pieces after silence cutting / beat splitting). A long reversed segment is split into blocks (reverse holds all frames).
        var pieces = Pieces(segs, segClip, clips, info);
        var runs = Runs(pieces, segClip, clips);
        int np = pieces.Count;
        for (int r = 0; r < runs.Count; r++)
        {
            var run = runs[r];
            var ci = clips != null ? clips[run.Clip].Info : info;
            if (gpu && wantV && runs.Count <= 8 && UseHwDecode(ci)) a.AddRange(HwDecodeArgs);
            a.AddRange(new[] { "-ss", F(run.A), "-t", F(run.B - run.A), "-i", clips != null ? clips[run.Clip].Path : input });
        }
        int mi = runs.Count;
        if (mp3)
        {
            if (e.Mp3Loop) a.AddRange(new[] { "-stream_loop", "-1" });
            a.AddRange(new[] { "-i", e.Mp3 });
        }
        // without picture (MP3) only audible video layers become inputs
        var ovs = wantV ? (e.Overlays ?? new()) : (e.Overlays ?? new()).Where(LayerAudible).ToList();
        int nextIn = mi + (mp3 ? 1 : 0);
        string ofps = F(o.Fps > 0 ? o.Fps : info.Fps);
        var inV = new int[ovs.Count]; var inM = new int[ovs.Count]; var inB = new int[ovs.Count]; var inA = new int[ovs.Count];
        for (int i = 0; i < ovs.Count; i++)
        {
            var ov = ovs[i];
            inM[i] = inB[i] = inA[i] = -1;
            if (ov.IsVideo)
            {
                // layer speed: for len s of output, len × speed s are read from the clip (UI2)
                double len = Math.Max(0.05, Math.Min(outDur, ov.End) - ov.Start) * LSp(ov);
                if (!wantV) { a.AddRange(new[] { "-vn", "-ss", F(ov.SrcIn), "-t", F(len), "-i", ov.Video }); inV[i] = nextIn++; continue; }
                a.AddRange(new[] { "-ss", F(ov.SrcIn), "-t", F(len), "-i", ov.Video }); inV[i] = nextIn++;
                if (ov.MaskPng != null) { a.AddRange(new[] { "-loop", "1", "-framerate", ofps, "-t", F(PngLen(ov, outDur)), "-i", ov.MaskPng }); inM[i] = nextIn++; }
                if (ov.BorderPng != null) { a.AddRange(new[] { "-loop", "1", "-framerate", ofps, "-t", F(PngLen(ov, outDur)), "-i", ov.BorderPng }); inB[i] = nextIn++; }
                if (ov.AiMask != null && File.Exists(ov.AiMask)) { a.AddRange(new[] { "-ss", F(ov.SrcIn), "-t", F(len), "-i", ov.AiMask }); inA[i] = nextIn++; }
            }
            // image / text: the PNG is decoded only for the layer's own duration, its timestamps are shifted to the layer start in the graph (consistency-20;
            // it used to be re-read every frame from the start of the video to the end of the layer)
            else { a.AddRange(new[] { "-loop", "1", "-framerate", ofps, "-t", F(PngLen(ov, outDur)), "-i", ov.Png }); inV[i] = nextIn++; }
        }
        bool subs = wantV && !string.IsNullOrEmpty(e.SubList);
        int si = nextIn;
        if (subs) { a.AddRange(new[] { "-f", "concat", "-safe", "0", "-i", e.SubList }); nextIn++; }
        // AI: person mask, background image, orbiting images
        var aiFx = wantV && e.Ai != null && e.Ai.Mask != null && File.Exists(e.Ai.Mask) ? e.Ai : null;
        int inMask = -1, inAiBg = -1, inOF = -1, inOB = -1;
        if (aiFx != null)
        {
            a.AddRange(new[] { "-i", aiFx.Mask }); inMask = nextIn++;
            if (aiFx.Bg == "image" && File.Exists(aiFx.BgImage)) { a.AddRange(new[] { "-loop", "1", "-framerate", ofps, "-t", F(outDur + 0.5), "-i", aiFx.BgImage }); inAiBg = nextIn++; }
            if (aiFx.OrbitFront != null && File.Exists(aiFx.OrbitFront) && File.Exists(aiFx.OrbitBack)) { a.AddRange(new[] { "-i", aiFx.OrbitBack }); inOB = nextIn++; a.AddRange(new[] { "-i", aiFx.OrbitFront }); inOF = nextIn++; }
        }
        // prepared transition videos (overlaid on the cut)
        var trs = wantV ? (e.Trans ?? new()).Where(f => f.Video != null).ToList() : new();
        var inT = new int[trs.Count];
        for (int i = 0; i < trs.Count; i++)
        {
            a.AddRange(new[] { "-i", trs[i].Video });
            inT[i] = nextIn++;
        }

        var g = new List<string>();
        // audio smoothing at segment edges: clip boundary with a transition (audio-20) and discontinuous cut (click); the preview uses the same rule
        var aEdges = AudioMix.Edges(segs, segClip, clips, gl);
        // input with multiple pieces: video / audio are split into branches, each piece trims its own range
        for (int r = 0; r < runs.Count; r++)
        {
            int m = runs[r].Count;
            if (m < 2) continue;
            if (wantV) g.Add($"[{r}:v]split={m}" + string.Concat(Enumerable.Range(0, m).Select(j => $"[rv{r}_{j}]")));
            if (origA && RunHasAudio(runs[r], clips, info)) g.Add($"[{r}:a]asplit={m}" + string.Concat(Enumerable.Range(0, m).Select(j => $"[ra{r}_{j}]")));
        }
        // each piece with its own speed / reverse / audio settings. Color (eq) is NOT here: after joining, after LUT and effect, as one
        // time-dependent filter (same order as the preview: LUT → effect → color; consistency-9)
        for (int q = 0; q < np; q++)
        {
            var p = pieces[q];
            var run = runs[p.Run];
            bool multi = run.Count > 1;
            var lk = segs[p.Seg].Eff(gl);
            string trimV = multi ? $"trim=start={F(p.A - run.A)}:end={F(p.B - run.A)},setpts=PTS-STARTPTS" : null;
            string trimA = multi ? $"atrim=start={F(p.A - run.A)}:end={F(p.B - run.A)},asetpts=PTS-STARTPTS" : null;
            if (wantV)
            {
                var pv = new List<string>();
                string pin = multi ? $"[rv{p.Run}_{p.Sub}]" : $"[{p.Run}:v]";
                // UX round 2: placement of the clip in the output frame (ClipFrame: edge mode, scale, position, rotate, mirror). Other sizes / frame rates
                // are brought to the main video's size; with the same aspect (6%) it fills, otherwise the segment's or project's edge setting (blurred edges by default).
                var ci = clips != null ? clips[run.Clip].Info : info;
                var view = segs[p.Seg].View;
                if (clips != null || !ClipFrame.Identity(view, info.Width, info.Height, info.Width, info.Height))
                {
                    if (trimV != null) { g.Add($"{pin}{trimV}[tv{q}]"); pin = $"[tv{q}]"; }
                    string pre = clips != null ? $"fps={F(info.Fps)},format=yuv420p" : "format=yuv420p";
                    if (clips != null && ClipFrame.Identity(view, ci.Width, ci.Height, info.Width, info.Height)) g.Add($"{pin}setsar=1,{pre}[fv{q}]");
                    else g.Add(ClipFrame.Graph(pin, $"[fv{q}]", ci.Width, ci.Height, info.Width, info.Height, view, e.Fill, pre, $"cf{q}"));
                    pin = $"[fv{q}]";
                }
                else if (trimV != null) pv.Add(trimV);
                if (p.Rev) pv.Add("reverse");
                if (Math.Abs(lk.Speed - 1) > 1e-3) pv.Add($"setpts=PTS/{F(lk.Speed)}");
                if (pv.Count == 0) pv.Add("null");
                g.Add(pin + string.Join(",", pv) + $"[sv{q}]");
            }
            if (origA)
            {
                if (!RunHasAudio(run, clips, info))
                {
                    g.Add($"anullsrc=r=48000:cl=stereo:d={F((p.B - p.A) / lk.Speed)},aformat=sample_fmts=fltp:channel_layouts=stereo[sa{q}]");
                    continue;
                }
                var pa = new List<string>();
                if (trimA != null) pa.Add(trimA);
                if (clips != null) pa.Add("aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo");
                if (Math.Abs(lk.Volume - 1) > 1e-3) pa.Add($"volume={F(lk.Volume)}");
                if (e.Denoise) pa.Add(DenoiseFilter);
                if (p.Rev) pa.Add("areverse");
                pa.AddRange(segs[p.Seg].PitchShift ? PitchSpeed(lk.Speed) : Atempo(lk.Speed));
                double fin = p.First ? aEdges[p.Seg].fin : 0, fout = p.Last ? aEdges[p.Seg].fout : 0;
                if (fin > 0 || fout > 0)
                {
                    // after atempo: duration in output seconds
                    double ol = (p.B - p.A) / lk.Speed;
                    pa.Add("asetpts=PTS-STARTPTS");
                    if (fin > 0) pa.Add($"afade=t=in:st=0:d={F(fin)}");
                    if (fout > 0) pa.Add($"afade=t=out:st={F(Math.Max(0, ol - fout))}:d={F(fout)}");
                }
                if (pa.Count == 0) pa.Add("anull");
                g.Add((multi ? $"[ra{p.Run}_{p.Sub}]" : $"[{p.Run}:a]") + string.Join(",", pa) + $"[sa{q}]");
            }
        }
        if (np == 1)
        {
            if (wantV) g.Add("[sv0]null[vc]");
            if (origA) g.Add("[sa0]anull[ac]");
        }
        else
        {
            var sb = new StringBuilder();
            for (int q = 0; q < np; q++) { if (wantV) sb.Append($"[sv{q}]"); if (origA) sb.Append($"[sa{q}]"); }
            sb.Append($"concat=n={np}:v={(wantV ? 1 : 0)}:a={(origA ? 1 : 0)}");
            if (wantV) sb.Append("[vc]");
            if (origA) sb.Append("[ac]");
            g.Add(sb.ToString());
        }

        if (wantV)
        {
            string cur = "[vc]";
            // Picture order (same as the preview; consistency-8/9): edit → scene transitions → rotate/mirror → LUT → effect → color (per segment,
            // time-dependent) → stabilization → AI → smart 9:16 / crop → edged canvas → layers → subtitles.
            // The transition video is prepared from RAW frames (cuts, speed, reverse; no color / effect / transform) and overlaid here at the main video's own size:
            // LUT, effect, color, stabilization, AI and crop also apply to the transition frames (the picture doesn't "jump" at a transition).
            // the transition start is snapped to the frame grid: overlay picks the second input's frame by ROUNDING to the main frame's time; with an
            // off-grid start the first transition frame never showed and all were shifted by one frame (the preview TransitionsUI uses the same rounding)
            double tfr = info.Fps > 0 ? info.Fps : 30;
            for (int i = 0; i < trs.Count; i++)
            {
                var tr = trs[i];
                double s0 = Math.Round(tr.Start * tfr) / tfr, q = 0.25 / tfr;
                g.Add($"[{inT[i]}:v]setpts=PTS-STARTPTS+{F(s0)}/TB[tr{i}]");
                g.Add($"{cur}[tr{i}]overlay=0:0:eof_action=pass:enable='between(t,{F(s0 - q)},{F(s0 + tr.Dur - q)})'[vtr{i}]");
                cur = $"[vtr{i}]";
            }
            var pre = new List<string>();
            AddTransform(pre, e);
            if (pre.Count > 0) { g.Add(cur + string.Join(",", pre) + "[vp]"); cur = "[vp]"; }
            int dw = info.Width, dh = info.Height;
            if (((e.Rotate % 360) + 360) % 360 is 90 or 270) (dw, dh) = (dh, dw);
            // LUT before the effect (same order as the preview player)
            if (!string.IsNullOrEmpty(e.Lut) && File.Exists(e.Lut)) { g.Add($"{cur}{LutFilter(e.Lut)}[vlut]"); cur = "[vlut]"; }
            if (e.FxKey != "none" && e.FxK > 0.001)
            {
                g.Add(Effects.Graph(e.FxKey, e.FxK, cur.Trim('[', ']'), "vfx", dw, dh));
                cur = "[vfx]";
            }
            var eq = EqFilter(segs, gl);
            if (eq != null) { g.Add($"{cur}{eq}[veq]"); cur = "[veq]"; }
            // stabilization (two-pass: analysis first, then correction)
            if (e.StabDetect) { g.Add($"{cur}vidstabdetect=shakiness=6:accuracy=12:result='{FPath(e.StabTrf)}'[vstd]"); cur = "[vstd]"; }
            else if (e.Stabilize && !string.IsNullOrEmpty(e.StabTrf) && File.Exists(e.StabTrf)) { g.Add($"{cur}vidstabtransform=input='{FPath(e.StabTrf)}':smoothing=22:zoom={F(Math.Round(StabZoom * 100 - 100, 3))}:optzoom=0,unsharp=5:5:0.5[vstb]"); cur = "[vstb]"; }
            if (aiFx != null)
            {
                AiFx.Graph(g, ref cur, aiFx, inMask, inAiBg, inOF, inOB, dw, dh, info.Fps > 0 ? info.Fps : 30, outDur);
                // smart 9:16 crop: layers and subtitles come later, drawn for the narrow frame (W = ReframeW); transitions were already overlaid on the full frame
                if (aiFx.ReframeX != null)
                {
                    // window (frame capture / range preview): the crop's x expression uses the whole edit's time
                    string sh = Math.Abs(e.TShift) > 1e-6 ? $"setpts=PTS+{F(e.TShift)}/TB," : "", shb = sh != "" ? $",setpts=PTS-{F(e.TShift)}/TB" : "";
                    g.Add($"{cur}{sh}crop={aiFx.ReframeW}:{dh}:x='{aiFx.ReframeX}':y=0{shb}[vrf]"); cur = "[vrf]";
                }
            }
            if (e.CropW > 0 && e.CropH > 0 && aiFx?.ReframeX == null) { g.Add($"{cur}crop={e.CropW}:{e.CropH}:{e.CropX}:{e.CropY}[vcrop]"); cur = "[vcrop]"; }
            // edged canvas (WP7, preview-15): the video fits the canvas, edges black or a blurred enlarged copy of the video. Transitions were overlaid
            // on the full frame (above); layers and subtitles are drawn at canvas size (below).
            if (e.CanvasW > 0 && e.CanvasH > 0 && aiFx?.ReframeX == null)
            {
                int cw = e.CanvasW, ch = e.CanvasH;
                if (e.CanvasBg == "blur")
                {
                    int br = Math.Clamp(Math.Min(cw, ch) / 40, 4, 40);
                    g.Add($"{cur}split=2[cva][cvb]");
                    g.Add($"[cva]scale={cw}:{ch}:force_original_aspect_ratio=increase,crop={cw}:{ch},boxblur={br}:2,eq=brightness=-0.05[cvc]");
                    g.Add($"[cvc][cvb]overlay={e.CanvasX}:{e.CanvasY}[vcv]");
                }
                else g.Add($"{cur}pad={cw}:{ch}:{e.CanvasX}:{e.CanvasY}:black[vcv]");
                cur = "[vcv]";
            }
            for (int i = 0; i < ovs.Count; i++)
            {
                var ov = ovs[i];
                double st = ov.Start, en = Math.Min(ov.End, outDur), d = Math.Min(0.4, (en - st) / 2);
                if (en <= st) continue;
                // on a split layer the cut side has no animation (AnimIn / AnimOut false: that side is always 1)
                string kin = ov.AnimIn ? $"clip((t-{F(st)})/{F(d)},0,1)*(2-clip((t-{F(st)})/{F(d)},0,1))" : "1";
                string kout = ov.AnimOut ? $"clip(({F(en)}-t)/{F(d)},0,1)*(2-clip(({F(en)}-t)/{F(d)},0,1))" : "1";
                string K = $"min({kin},{kout})";
                // PNG inputs (image / text / mask / border) are decoded only for the layer's duration: timestamps shifted to the layer start (consistency-20)
                string pngPts = $"setpts=PTS-STARTPTS+{F(st)}/TB";
                // keyframed image / text (consistency-13): one PNG (at the largest scale, untransformed) + time-dependent rotate / opacity /
                // scale / position expressions as for video layers; no frame-by-frame drawing
                if (ov.IsVideo || ov.Keys is { Count: > 0 })
                {
                    // source → box (center crop) → mask → rotate/opacity/animation → overlay; the border on top with the same transform
                    string vl = ov.IsVideo
                        ? $"[{inV[i]}:v]{LayerPre(ov)}{LPts(ov, st)},scale={ov.W}:{ov.H}:force_original_aspect_ratio=increase:flags=bicubic,crop={ov.W}:{ov.H},setsar=1,format=rgba"
                        : $"[{inV[i]}:v]{pngPts},format=rgba";
                    if (inA[i] >= 0)
                    {
                        // AI: cut out the person (multiplied with the shape mask if there is one)
                        g.Add(vl + $"[lvx{i}]");
                        g.Add($"[{inA[i]}:v]format=gray,{LCrop(ov)}{(ov.Reverse ? "reverse," : "")}{LPts(ov, st)},scale={ov.W}:{ov.H}:force_original_aspect_ratio=increase,crop={ov.W}:{ov.H}[lam{i}]");
                        string mk = $"[lam{i}]";
                        if (inM[i] >= 0) { g.Add($"[{inM[i]}:v]{pngPts},format=gray,scale={ov.W}:{ov.H}[lms{i}]"); g.Add($"[lam{i}][lms{i}]blend=all_mode=multiply[lmc{i}]"); mk = $"[lmc{i}]"; }
                        g.Add($"[lvx{i}]{mk}alphamerge[la{i}]");
                        vl = $"[la{i}]null";
                    }
                    else if (inM[i] >= 0)
                    {
                        g.Add(vl + $"[lv{i}]");
                        g.Add($"[{inM[i]}:v]{pngPts},format=gray,scale={ov.W}:{ov.H}[lm{i}]");
                        g.Add($"[lv{i}][lm{i}]alphamerge[la{i}]");
                        vl = $"[la{i}]null";
                    }
                    var parts = new List<(string src, string tag)> { (vl, "v") };
                    if (inB[i] >= 0) parts.Add(($"[{inB[i]}:v]{pngPts},format=rgba", "b"));
                    // keyframes (consistency-5, tracks-14): mask/border at a fixed size → rotate → opacity → scale → position (functions of t)
                    var ks = ov.Keys is { Count: > 0 } ? ov.Keys : null;
                    bool kRot = KeyVaries(ks, k => k.Rotation), kOp = KeyVaries(ks, k => k.Opacity), kSc = KeyVaries(ks, k => k.Scale);
                    double ks0 = Math.Max(0.02, ov.KeyScale);
                    foreach (var (src, tag) in parts)
                    {
                        var vf2 = new List<string> { src };
                        if (ks != null && kRot)
                            vf2.Add($"rotate=a='{KeyExpr(ks, st, k => k.Rotation)}*PI/180':ow='hypot(iw,ih)':oh='hypot(iw,ih)':c=none");
                        else
                        {
                            double rot = ks != null ? ks[0].Rotation : ov.Rot, rad = rot * Math.PI / 180;
                            if (Math.Abs(rot) > 0.01) vf2.Add($"rotate=a={F(rad)}:ow='rotw({F(rad)})':oh='roth({F(rad)})':c=none");
                        }
                        if (ks != null && kOp)
                            vf2.Add($"geq=r='r(X,Y)':g='g(X,Y)':b='b(X,Y)':a='alpha(X,Y)*clip({KeyExpr(ks, st, k => k.Opacity, "T")},0,1)'");
                        else
                        {
                            double op = ks != null ? ks[0].Opacity : ov.Op;
                            if (op < 0.999) vf2.Add($"colorchannelmixer=aa={F(Math.Max(0, op))}");
                        }
                        string vx, vy, sc = null;
                        if (ks != null)
                        {
                            vx = $"{KeyExpr(ks, st, k => k.X)}*{F(ov.VW)}-overlay_w/2";
                            vy = $"{KeyExpr(ks, st, k => k.Y)}*{F(ov.VH)}-overlay_h/2";
                            // the box was drawn at the largest scale: Scale(t) / KeyScale every frame
                            double s0 = ks[0].Scale / ks0;
                            if (kSc) sc = $"{KeyExpr(ks, st, k => k.Scale)}/{F(ks0)}";
                            else if (Math.Abs(s0 - 1) > 1e-4) sc = F(s0);
                        }
                        else { vx = $"{F(ov.Cx)}-overlay_w/2"; vy = $"{F(ov.Cy)}-overlay_h/2"; }
                        if (ov.Anim != "none" && d > 0 && (ov.AnimIn || ov.AnimOut))
                        {
                            if (ov.AnimIn) vf2.Add($"fade=t=in:st={F(st)}:d={F(d)}:alpha=1");
                            if (ov.AnimOut) vf2.Add($"fade=t=out:st={F(en - d)}:d={F(d)}:alpha=1");
                            var (adx, ady, asc) = AnimExpr(ov.Anim, K, ov.VW, ov.VH);
                            if (adx != null) vx += $"+({adx})";
                            if (ady != null) vy += $"+({ady})";
                            if (asc != null) sc = sc == null ? asc : $"({sc})*({asc})";
                        }
                        if (sc != null) vf2.Add($"scale=w='max(2,iw*({sc}))':h='max(2,ih*({sc}))':eval=frame");
                        g.Add(string.Join(",", vf2) + $"[ov{i}{tag}]");
                        g.Add($"{cur}[ov{i}{tag}]overlay=x='{vx}':y='{vy}':eof_action=pass:enable='between(t,{F(st)},{F(en)})'[vo{i}{tag}]");
                        cur = $"[vo{i}{tag}]";
                    }
                    continue;
                }
                var f = new List<string> { pngPts, "format=rgba" };
                string xe = ov.X.ToString(), ye = ov.Y.ToString();
                if (ov.Anim != "none" && d > 0 && (ov.AnimIn || ov.AnimOut))
                {
                    if (ov.AnimIn) f.Add($"fade=t=in:st={F(st)}:d={F(d)}:alpha=1");
                    if (ov.AnimOut) f.Add($"fade=t=out:st={F(en - d)}:d={F(d)}:alpha=1");
                    var (adx, ady, asc) = AnimExpr(ov.Anim, K, ov.VW, ov.VH);
                    if (asc != null)
                    {
                        f.Add($"scale=w='max(2,iw*({asc}))':h='max(2,ih*({asc}))':eval=frame");
                        xe = $"{F(ov.X + ov.W / 2.0)}-overlay_w/2";
                        ye = $"{F(ov.Y + ov.H / 2.0)}-overlay_h/2";
                    }
                    if (adx != null) xe += $"+({adx})";
                    if (ady != null) ye += $"+({ady})";
                }
                g.Add($"[{inV[i]}:v]" + string.Join(",", f) + $"[ov{i}]");
                g.Add($"{cur}[ov{i}]overlay=x='{xe}':y='{ye}':eof_action=pass:enable='between(t,{F(st)},{F(en)})'[vo{i}]");
                cur = $"[vo{i}]";
            }
            if (subs)
            {
                g.Add($"[{si}:v]format=rgba[subi]");
                g.Add($"{cur}[subi]overlay=x=0:y={e.SubY}:eof_action=pass[vsub]");
                cur = "[vsub]";
            }
            var vf = new List<string>();
            if (o.Height > 0) vf.Add($"scale=-2:{o.Height}:flags=lanczos");
            if (o.Fps > 0) vf.Add($"fps={F(o.Fps)}");
            else if (anySpeed) vf.Add($"fps={F(info.Fps)}");
            if (e.FadeIn > 0) vf.Add($"fade=t=in:st=0:d={F(e.FadeIn)}");
            if (e.FadeOut > 0) vf.Add($"fade=t=out:st={F(Math.Max(0, outDur - e.FadeOut))}:d={F(e.FadeOut)}");
            vf.Add("format=yuv420p");
            g.Add(cur + string.Join(",", vf) + "[vout]");
        }

        string aLabel = null;
        if (origA)
        {
            aLabel = "[ac]";
        }
        if (mp3)
        {
            var mf = new List<string>();
            // song start (negative offset + trim: MusicClip.Skip), start in the video, trimmed end (WP8, nle-21)
            double skip = MusicClip.Skip(e.Mp3Offset, e.Mp3In), at = MusicClip.Start(e.Mp3Offset);
            if (skip > 0.0005) { mf.Add($"atrim=start={F(skip)}"); mf.Add("asetpts=PTS-STARTPTS"); }
            if (at > 0.0005) { mf.Add("asetpts=PTS-STARTPTS"); mf.Add($"asetpts=PTS+{F(at)}/TB"); mf.Add("aresample=async=1:first_pts=0"); }   // adelay drifted in MP3 (see above)
            if (e.Mp3Len > 0.0005) mf.Add($"atrim=end={F(Math.Max(at + 0.01, e.Mp3Offset + e.Mp3Len))}");
            // UX round 2: music fade in / out (timestamps are now output seconds; the preview AudioUI uses the same MusicClip bounds)
            if (e.Mp3FadeIn > 0.005 || e.Mp3FadeOut > 0.005)
            {
                double end = MusicClip.End(e.Mp3Offset, e.Mp3In, e.Mp3Len, e.Mp3Dur, e.Mp3Loop, outDur), span = Math.Max(0.01, end - at);
                if (e.Mp3FadeIn > 0.005) mf.Add($"afade=t=in:st={F(at)}:d={F(Math.Min(e.Mp3FadeIn, span))}");
                if (e.Mp3FadeOut > 0.005) { double d = Math.Min(e.Mp3FadeOut, span); mf.Add($"afade=t=out:st={F(Math.Max(at, end - d))}:d={F(d)}"); }
            }
            if (Math.Abs(e.Mp3Vol - 1) > 1e-3) mf.Add($"volume={F(e.Mp3Vol)}");
            mf.Add("apad");
            mf.Add($"atrim=0:{F(outDur)}");
            g.Add($"[{mi}:a]" + string.Join(",", mf) + "[a1]");
        }
        // duck the music under speech: the video's own audio is the sidechain
        if (mp3 && e.Duck && aLabel != null)
        {
            g.Add($"{aLabel}asplit=2[acm][acsc]");
            g.Add("[a1][acsc]sidechaincompress=threshold=0.035:ratio=9:attack=15:release=380:makeup=1[a1d]");
            aLabel = "[acm]";
        }
        var extras = new List<string>();
        if (mp3) extras.Add(e.Duck && origA ? "[a1d]" : "[a1]");
        for (int i = 0; i < ovs.Count; i++)
        {
            var ov = ovs[i];
            if (!LayerAudible(ov) || ov.Start >= outDur) continue;   // no audio chain for silent / muted / audio-less files (tracks-20)
            var lf = new List<string> { "asetpts=PTS-STARTPTS" };
            if (ov.Reverse) { lf.Add("areverse"); lf.Add("asetpts=PTS-STARTPTS"); }   // UX round 2: reversed layer
            lf.AddRange(Atempo(LSp(ov)));   // layer speed (pitch preserved)
            if (Math.Abs(ov.Volume - 1) > 1e-3) lf.Add($"volume={F(ov.Volume)}");
            // shift to the layer's start: the silence frames added by adelay have no timestamps and the MP3 muxer drops them
            // (audio started 1 s early) → shift the timestamps and let aresample fill the gap
            if (ov.Start > 0.0005) { lf.Add($"asetpts=PTS+{F(ov.Start)}/TB"); lf.Add("aresample=async=1:first_pts=0"); }
            g.Add($"[{inV[i]}:a]" + string.Join(",", lf) + $"[lau{i}]");
            extras.Add($"[lau{i}]");
        }
        if (extras.Count > 0)
        {
            if (aLabel != null) { g.Add($"{aLabel}{string.Join("", extras)}amix=inputs={1 + extras.Count}:duration=first:normalize=0:dropout_transition=0[am]"); aLabel = "[am]"; }
            else if (extras.Count == 1 && mp3) aLabel = extras[0];
            // single source: amix inputs=1 shifts timestamps in ffmpeg 9 (audio started 1 s late) → pad and trim directly
            else if (extras.Count == 1) { g.Add($"{extras[0]}apad,atrim=0:{F(outDur)}[am]"); aLabel = "[am]"; }
            else { g.Add($"{string.Join("", extras)}amix=inputs={extras.Count}:duration=longest:normalize=0:dropout_transition=0,apad,atrim=0:{F(outDur)}[am]"); aLabel = "[am]"; }
        }
        if (aLabel != null)
        {
            var ff = new List<string>();
            if (e.Normalize) ff.Add("loudnorm=I=-14:TP=-1.5:LRA=11,aresample=48000");
            if (e.FadeIn > 0) ff.Add($"afade=t=in:st=0:d={F(e.FadeIn)}");
            if (e.FadeOut > 0) ff.Add($"afade=t=out:st={F(Math.Max(0, outDur - e.FadeOut))}:d={F(e.FadeOut)}");
            if (ff.Count == 0) ff.Add("anull");
            g.Add(aLabel + string.Join(",", ff) + "[aout]");
        }

        AddGraph(a, string.Join(";", g));
        if (wantV) { a.Add("-map"); a.Add("[vout]"); }
        if (aLabel != null) { a.Add("-map"); a.Add("[aout]"); }

        encName = wantV ? AddVideoEncoder(a, o, gpu, VideoKbps(o, e.CanvasW > 0 ? e.CanvasW : e.CropW > 0 ? e.CropW : info.Width, e.CanvasH > 0 ? e.CanvasH : e.CropH > 0 ? e.CropH : info.Height, o.Fps > 0 ? o.Fps : info.Fps, Complexity(info))) : "";
        if (aLabel != null)
        {
            if (audioOnly) a.AddRange(new[] { "-c:a", "libmp3lame", "-b:a", o.AudioKbps + "k" });
            else a.AddRange(new[] { "-c:a", "aac", "-b:a", o.AudioKbps + "k" });
        }
        if (o.Format is "mp4" or "mov") a.AddRange(new[] { "-movflags", "+faststart" });
        a.Add(output);
        return a;
    }

    /// Video encoder arguments (CQ or constant bitrate). kbps: estimate for this picture (only for Macs whose encoder has no constant quality)
    public static string AddVideoEncoder(List<string> a, ExportOpts o, bool gpu, double kbps = 0)
    {
#if MAC
        if (gpu && MacFF.Gpu(o.Codec))
        {
            a.AddRange(MacFF.Encoder(o.Codec, o.Cq, o.Mbps, kbps));
            if (o.Codec == "hevc" && o.Format != "mkv") a.AddRange(new[] { "-tag:v", "hvc1" });
            return o.Codec + "_videotoolbox" + (o.Mbps > 0 ? $" · {o.Mbps:0.#} Mbps" : $" · CQ {o.Cq}");
        }
        gpu = false;
#endif
        string cq = o.Cq.ToString(Inv);
        bool br = o.Mbps > 0;
        string b = F(o.Mbps) + "M", mx = F(o.Mbps * 1.5) + "M", buf = F(o.Mbps * 2) + "M";
        string name;
        switch (o.Codec)
        {
            case "hevc":
                name = gpu ? "hevc_nvenc" : "libx265";
                if (gpu) a.AddRange(br ? new[] { "-c:v", "hevc_nvenc", "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-b:v", b, "-maxrate", mx, "-bufsize", buf }
                                       : new[] { "-c:v", "hevc_nvenc", "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-cq", cq, "-b:v", "0" });
                else a.AddRange(br ? new[] { "-c:v", "libx265", "-preset", "medium", "-b:v", b, "-maxrate", mx, "-bufsize", buf } : new[] { "-c:v", "libx265", "-preset", "medium", "-crf", cq });
                if (o.Format != "mkv") a.AddRange(new[] { "-tag:v", "hvc1" });
                break;
            case "av1":
                name = gpu ? "av1_nvenc" : "libsvtav1";
                if (gpu) a.AddRange(br ? new[] { "-c:v", "av1_nvenc", "-preset", "p5", "-rc", "vbr", "-b:v", b, "-maxrate", mx, "-bufsize", buf }
                                       : new[] { "-c:v", "av1_nvenc", "-preset", "p5", "-rc", "vbr", "-cq", cq, "-b:v", "0" });
                else a.AddRange(br ? new[] { "-c:v", "libsvtav1", "-preset", "8", "-b:v", b } : new[] { "-c:v", "libsvtav1", "-preset", "8", "-crf", (o.Cq + 8).ToString(Inv) });
                break;
            default:
                name = gpu ? "h264_nvenc" : "libx264";
                if (gpu) a.AddRange(br ? new[] { "-c:v", "h264_nvenc", "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-b:v", b, "-maxrate", mx, "-bufsize", buf, "-spatial-aq", "1" }
                                       : new[] { "-c:v", "h264_nvenc", "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-cq", cq, "-b:v", "0", "-spatial-aq", "1" });
                else a.AddRange(br ? new[] { "-c:v", "libx264", "-preset", "medium", "-b:v", b, "-maxrate", mx, "-bufsize", buf } : new[] { "-c:v", "libx264", "-preset", "medium", "-crf", cq });
                break;
        }
        return name + (br ? $" · {o.Mbps:0.#} Mbps" : $" · CQ {o.Cq}");
    }

    // ---------------------------------------------------------------- estimated size
    // tuned from NVENC CQ measurements (1080×1920 game ad, CQ 17–26)
    static readonly Dictionary<string, double> BaseBpp = new() { ["h264"] = 0.105, ["hevc"] = 0.08, ["av1"] = 0.11 };

    /// Content complexity from the source's bits per pixel (detailed/noisy video gives bigger files)
    public static double Complexity(MediaInfo info)
    {
        if (info == null || info.Duration <= 0 || info.Width <= 0) return 1;
        double kbps = info.Size * 8 / 1000.0 / info.Duration - (info.HasAudio ? 160 : 0);
        double bpp = kbps * 1000 / ((double)info.Width * info.Height * Math.Max(1, info.Fps));
        return Math.Clamp(Math.Pow(bpp / 0.08, 0.7), 0.6, 2.0);
    }

    public static double VideoKbps(ExportOpts o, int w, int h, double fps, double complexity = 1)
    {
        if (o.Mbps > 0) return o.Mbps * 1000;
        double bpp = BaseBpp.GetValueOrDefault(o.Codec ?? "h264", 0.1) * Math.Pow(2, (23 - o.Cq) / 6.0) * complexity;
        return (double)w * h * 30 * Math.Pow(Math.Max(1, fps) / 30, 0.6) * bpp / 1000;
    }

    // ---------------------------------------------------------------- AI tools
#if MAC
    const string ExeExt = "";   // not in the Mac package yet; the export window hides them when they are missing
#else
    const string ExeExt = ".exe";
#endif
#if MAC
    public static string AiDir => new[] { Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources", "ai")), Path.Combine(AppContext.BaseDirectory, "ai") } is var d && Directory.Exists(d[0]) ? d[0] : d[1];
#else
    public static string AiDir => Path.Combine(AppContext.BaseDirectory, "ai");
#endif
    public static string EsrganExe => Path.Combine(AiDir, "realesrgan", "realesrgan-ncnn-vulkan" + ExeExt);
    public static string RifeExe => Path.Combine(AiDir, "rife", "rife-ncnn-vulkan" + ExeExt);
    public static bool HasEsrgan => File.Exists(EsrganExe);
    public static bool HasRife => File.Exists(RifeExe);

    class Prog : IProgress<(double, double)> { readonly Action<(double, double)> _a; public Prog(Action<(double, double)> a) => _a = a; public void Report((double, double) v) => _a(v); }
    static IProgress<(double, double)> Sub(IProgress<(double, double)> p, double a, double b) => new Prog(v => p?.Report((a + (b - a) * Math.Clamp(v.Item1, 0, 1), v.Item2)));

    /// Runs the ncnn tools; progress is read from the number of files in the output folder
    static async Task<(int code, string err)> RunTool(string exe, List<string> args, string outDir, int expected, IProgress<(double, double)> prog, CancellationToken ct)
    {
        var psi = Psi(exe, args);
        psi.WorkingDirectory = Path.GetDirectoryName(exe);
        using var p = Process.Start(psi);
        var tail = new Queue<string>();
        var tErr = Task.Run(async () => { string l; while ((l = await p.StandardError.ReadLineAsync()) != null) lock (tail) { tail.Enqueue(l); if (tail.Count > 30) tail.Dequeue(); } });
        var tOut = p.StandardOutput.ReadToEndAsync();
        var sw = Stopwatch.StartNew();
        while (!p.HasExited)
        {
            if (ct.IsCancellationRequested) { try { p.Kill(true); } catch { } break; }
            await Task.Delay(400);
            int done = 0;
            try { done = Directory.GetFiles(outDir).Length; } catch { }
            double f = expected > 0 ? (double)done / expected : 0;
            prog?.Report((f, done / Math.Max(0.1, sw.Elapsed.TotalSeconds)));
        }
        await p.WaitForExitAsync();
        await Task.WhenAll(tErr, tOut);
        lock (tail) return (ct.IsCancellationRequested ? -1 : p.ExitCode, string.Join("\n", tail));
    }

    static string PickWorkDir(string output, long need)
    {
        var cands = new[] { TempDir, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output)), ".cutline_tmp") };
        string best = null; long bestFree = -1;
        foreach (var c in cands)
        {
            try { long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(c))).AvailableFreeSpace; if (free > bestFree) { bestFree = free; best = c; } } catch { }
        }
        if (bestFree >= 0 && bestFree < need) throw new Exception(Loc.F("ff.disk_space", TimeFmt.Size(need), TimeFmt.Size(bestFree)));
        var dir = Path.Combine(best ?? TempDir, "ai_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// Finds scene cuts: each returned k is the (0-based) index of a new scene's first frame
    public static async Task<HashSet<int>> SceneCuts(string video, double fps, CancellationToken ct, double threshold = 0.3)
    {
        var set = new HashSet<int>();
        var psi = Psi(FFmpeg, new[] { "-hide_banner", "-nostats", "-v", "info", "-i", video, "-map", "0:v:0", "-an", "-sn",
            "-vf", $"scale=320:-2,select='gt(scene,{F(threshold)})',showinfo", "-f", "null", "-" });
        using var p = Process.Start(psi);
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        _ = p.StandardOutput.ReadToEndAsync();
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var rx = new System.Text.RegularExpressions.Regex(@"pts_time:\s*([0-9.]+)");
        string line;
        while ((line = await p.StandardError.ReadLineAsync()) != null)
        {
            if (!line.Contains("showinfo")) continue;
            var m = rx.Match(line);
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, Inv, out var pt)) set.Add((int)Math.Round(pt * fps));
        }
        await p.WaitForExitAsync();
        return set;
    }

    /// Replaces in-between frames where RIFE blended both sides of a scene cut with the nearest real frame.
    /// rife-ncnn-vulkan: output frame i corresponds to input position fx = i * nIn / nOut.
    public static int FixCuts(string inDir, string outDir, HashSet<int> cuts)
    {
        if (cuts == null || cuts.Count == 0) return 0;
        var ins = Directory.GetFiles(inDir, "*.jpg").OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var outs = Directory.GetFiles(outDir, "*.jpg").OrderBy(x => x, StringComparer.Ordinal).ToArray();
        if (ins.Length == 0 || outs.Length == 0) return 0;
        int n = 0;
        for (int i = 0; i < outs.Length; i++)
        {
            // two possible time mappings (i*nIn/nOut and the end-pinning i*(nIn-1)/(nOut-1)); fix if either falls inside a cut
            double fa = (double)i * ins.Length / outs.Length;
            double fb = outs.Length > 1 ? (double)i * (ins.Length - 1) / (outs.Length - 1) : fa;
            int pick = -1;
            foreach (var fx in new[] { fa, fb })
            {
                int x0 = (int)Math.Floor(fx);
                double al = fx - x0;
                if (al < 1e-6 || al > 1 - 1e-6) continue;
                int x1 = x0 + 1;
                if (x1 >= ins.Length || !cuts.Contains(x1)) continue;
                pick = al < 0.5 ? x0 : x1;
                break;
            }
            if (pick < 0) continue;
            File.Copy(ins[pick], outs[i], true);
            n++;
        }
        return n;
    }

    /// Experimental: edit → frames → Real-ESRGAN → RIFE → encoding
    public static async Task<(int code, string err)> ExportAi(string input, MediaInfo info, EditState e, ExportOpts o, string output, bool gpu,
        IProgress<(double, double)> prog, Action<string> stage, CancellationToken ct)
    {
        bool up = o.Upscale > 1.001 && HasEsrgan, ip = o.InterpFps > info.Fps * 1.01 && HasRife;
        double ratio = ip ? o.InterpFps / info.Fps : 1;
        double dur = SegOps.OutTotal(e.Segs, e.G);
        double fps0 = o.Fps > 0 && !ip ? o.Fps : info.Fps;
        long frames = (long)(dur * fps0) + 2;
        double px0 = (double)info.Width * info.Height, px1 = up ? px0 * Math.Pow(Math.Ceiling(o.Upscale), 2) : px0;
        long need = (long)(frames * (px0 * 0.3 + (up ? px1 * 0.3 : 0) + (ip ? px1 * 0.3 * ratio : 0))) + (200L << 20);
        string work = PickWorkDir(output, need);
        try
        {
            // 1) high-quality intermediate output of the edit (cuts, color, layers, audio included)
            stage(Loc.T("ff.stage.edit"));
            var io = o.Clone();
            io.Format = "mkv"; io.Codec = "h264"; io.Cq = 14; io.Mbps = 0;
            io.Height = up ? 0 : o.Height;
            io.Fps = ip ? 0 : o.Fps;
            var mid = Path.Combine(work, "mid.mkv");
            var args = BuildExport(input, info, e, io, mid, gpu, out var outDur, out _);
            var r = await Run(args, outDur, Sub(prog, 0, 0.08), ct);
            if (r.code != 0) return r;
            var mi = await Probe(mid);
            double fps = mi.Fps;

            // 2) frames
            stage(Loc.T("ff.stage.frames"));
            string cur = Path.Combine(work, "f0");
            Directory.CreateDirectory(cur);
            r = await Run(new List<string> { "-y", "-hide_banner", "-nostats", "-loglevel", "error", "-progress", "pipe:1", "-i", mid, "-map", "0:v:0", "-vf", "scale=in_color_matrix=bt709:out_color_matrix=bt709:out_range=pc", "-q:v", "2", Path.Combine(cur, "%08d.jpg") },
                          outDur, Sub(prog, 0.08, 0.14), ct);
            if (r.code != 0) return r;
            int n = Directory.GetFiles(cur, "*.jpg").Length;
            int cw = mi.Width, ch = mi.Height;

            // 3) AI upscaling
            if (up)
            {
                int tw0 = (int)Math.Round(mi.Width * o.Upscale / 2) * 2, th0 = (int)Math.Round(mi.Height * o.Upscale / 2) * 2;
                // the input is always processed at full resolution (source detail is preserved)
                // DD3: only the fast video model (the big "realesrgan-x4plus" option was removed; UpModel "real" from old settings is ignored)
                int sc = o.Upscale <= 2.001 ? 2 : o.Upscale <= 3.001 ? 3 : 4; string model = "realesr-animevideov3";

                async Task<(int code, string err)> Rescale(string from, string to, int w, int h, string flags)
                {
                    Directory.CreateDirectory(to);
                    return await Run(new List<string> { "-y", "-hide_banner", "-nostats", "-loglevel", "error", "-i", Path.Combine(from, "%08d.jpg"),
                        "-vf", $"scale={w}:{h}:flags={flags}", "-q:v", "2", Path.Combine(to, "%08d.jpg") }, 0, null, ct);
                }

                stage(Loc.F("ff.stage.upscale", cw, ch, cw * sc, ch * sc));
                string od = Path.Combine(work, "f1"); Directory.CreateDirectory(od);
                var swU = Stopwatch.StartNew();
                double inMp = (double)cw * ch / 1e6;
                r = await RunTool(EsrganExe, new List<string> { "-i", cur, "-o", od, "-n", model, "-s", sc.ToString(), "-f", "jpg", "-j", "2:4:4" }, od, n, Sub(prog, 0.14, ip ? 0.55 : 0.85), ct);
                if (r.code == 0 && n > 0) AiSpeed.Record("anim", swU.Elapsed.TotalSeconds / (n * inMp));
                if (r.code != 0) return (r.code, Loc.F("ff.esrgan_failed", r.err));
                try { Directory.Delete(cur, true); } catch { }
                cur = od; cw *= sc; ch *= sc;

                // later steps (interpolation, encoding) should work at the target size: shrink 8K frames right away
                if (cw != tw0 || ch != th0)
                {
                    stage(Loc.F("ff.stage.resize", tw0, th0));
                    string sd = Path.Combine(work, "f1s");
                    r = await Rescale(cur, sd, tw0, th0, "lanczos");
                    if (r.code != 0) return r;
                    try { Directory.Delete(cur, true); } catch { }
                    cur = sd; cw = tw0; ch = th0;
                }
                prog?.Report((ip ? 0.6 : 0.88, 0));
            }

            // 4) AI frame interpolation
            if (ip)
            {
                stage(Loc.T("ff.stage.scenes"));
                var cuts = await SceneCuts(mid, fps, ct);
                stage(Loc.F("ff.stage.interp", fps, o.InterpFps));
                string od = Path.Combine(work, "f2"); Directory.CreateDirectory(od);
                int target = (int)Math.Round(n * o.InterpFps / fps);
                var ra = new List<string> { "-i", cur, "-o", od, "-m", Path.Combine(Path.GetDirectoryName(RifeExe), "rife-v4.6"), "-n", target.ToString(), "-f", "%08d.jpg", "-j", "2:4:4" };
                if ((double)cw * ch > 2_500_000) ra.Add("-u");
                var swR = Stopwatch.StartNew();
                r = await RunTool(RifeExe, ra, od, target, Sub(prog, up ? 0.6 : 0.14, 0.88), ct);
                if (r.code == 0 && target > 0) AiSpeed.Record("rife", swR.Elapsed.TotalSeconds / (target * (double)cw * ch / 1e6));
                if (r.code != 0) return (r.code, Loc.F("ff.rife_failed", r.err));
                int fixedN = FixCuts(cur, od, cuts);
                stage(Loc.F("ff.stage.cuts_kept", cuts.Count, fixedN));
                try { Directory.Delete(cur, true); } catch { }
                cur = od; fps = o.InterpFps;
            }

            // 5) encoding
            stage(Loc.T("ff.stage.encoding"));
            int tw = cw, th = ch;
            if (up) { tw = (int)Math.Round(mi.Width * o.Upscale / 2) * 2; th = (int)Math.Round(mi.Height * o.Upscale / 2) * 2; }
            var eo = o.Clone();
            if (gpu && eo.Codec == "h264" && (tw > 4096 || th > 4096)) eo.Codec = "hevc";
            var fa = new List<string> { "-y", "-hide_banner", "-nostats", "-loglevel", "error", "-progress", "pipe:1",
                "-framerate", F(fps), "-i", Path.Combine(cur, "%08d.jpg"), "-i", mid, "-map", "0:v:0", "-map", "1:a:0?" };
            var vf = new List<string>();
            vf.Add($"scale={tw}:{th}:flags=lanczos:out_range=tv");
            vf.Add("format=yuv420p");
            fa.AddRange(new[] { "-vf", string.Join(",", vf) });
            string en = AddVideoEncoder(fa, eo, gpu, VideoKbps(eo, tw, th, fps));
            fa.AddRange(new[] { "-color_range", "tv", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709" });
            fa.AddRange(new[] { "-c:a", "copy", "-shortest" });
            if (o.Format is "mp4" or "mov") fa.AddRange(new[] { "-movflags", "+faststart" });
            fa.Add(output);
            r = await Run(fa, outDur, Sub(prog, 0.88, 1), ct);
            if (r.code == 0) stage($"{en} · {tw}×{th} · {fps:0.##} fps");
            return r;
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
            // legacy: ".kesit_tmp" work folders from old versions are also removed when empty
            try { var t = Path.GetDirectoryName(work); if ((t.EndsWith(".cutline_tmp") || t.EndsWith(".kesit_tmp")) && !Directory.EnumerateFileSystemEntries(t).Any()) Directory.Delete(t); } catch { }
        }
    }

    /// Speed of the AI steps on this computer (seconds / frame / megapixel); updated after every job
    public static class AiSpeed
    {
        static readonly string FilePath = Path.Combine(AppPaths.Data, AppPaths.AiSpeedFile);
        // initial estimates: live footage measured on an RTX 4090 (0.5 frames/s @ 1080×1920); the others are rough guesses, corrected after the first job
        static Dictionary<string, double> _d;
        static Dictionary<string, double> D
        {
            get
            {
                if (_d != null) return _d;
                try { if (File.Exists(FilePath)) _d = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(FilePath)); } catch { }
                _d ??= new();
                _d.TryAdd("real", 0.97); _d.TryAdd("anim", 0.08); _d.TryAdd("rife", 0.02);
                return _d;
            }
        }
        public static bool Measured(string k) => File.Exists(FilePath) && (JsonTryHas(k));
        static bool JsonTryHas(string k) { try { return JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(FilePath))?.ContainsKey(k) == true; } catch { return false; } }
        public static double Get(string k) => D.TryGetValue(k, out var v) ? v : 0.1;
        public static void Record(string k, double v)
        {
            if (v <= 0 || double.IsNaN(v)) return;
            D[k] = D.ContainsKey(k) ? D[k] * 0.3 + v * 0.7 : v;
            try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)); File.WriteAllText(FilePath, JsonSerializer.Serialize(D)); } catch { }
        }
    }

    // ---------------------------------------------------------------- fast copy (no re-encoding)
    public static async Task<(int code, string err)> ExportCopy(string input, List<Seg> segs, bool mute, string output, IProgress<(double, double)> prog, CancellationToken ct)
    {
        string ext = Path.GetExtension(output);
        List<string> One(Seg s, string outp)
        {
            var a = new List<string> { "-y", "-hide_banner", "-nostats", "-loglevel", "error", "-progress", "pipe:1",
                "-ss", F(s.Start), "-i", input, "-t", F(s.Len), "-map", "0:v:0?" };
            if (!mute) { a.Add("-map"); a.Add("0:a:0?"); }
            a.AddRange(new[] { "-c", "copy", "-avoid_negative_ts", "make_zero" });
            if (ext is ".mp4" or ".mov") a.AddRange(new[] { "-movflags", "+faststart" });
            a.Add(outp);
            return a;
        }
        if (segs.Count == 1) return await Run(One(segs[0], output), segs[0].Len, prog, ct);

        var dir = Path.Combine(TempDir, "cp_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            double total = SegOps.Total(segs), done = 0;
            var lines = new StringBuilder();
            for (int i = 0; i < segs.Count; i++)
            {
                var part = Path.Combine(dir, $"p{i:000}{ext}");
                double d0 = done, len = segs[i].Len;
                var sub = new Progress<(double f, double sp)>(v => prog?.Report(((d0 + v.f * len) / total, v.sp)));
                var r = await Run(One(segs[i], part), len, sub, ct);
                if (r.code != 0) return r;
                done += len;
                lines.Append("file '").Append(part.Replace("'", "'\\''")).Append("'\n");
            }
            var list = Path.Combine(dir, "list.txt");
            File.WriteAllText(list, lines.ToString());
            var c = new List<string> { "-y", "-hide_banner", "-nostats", "-loglevel", "error", "-f", "concat", "-safe", "0", "-i", list, "-map", "0", "-c", "copy" };
            if (ext is ".mp4" or ".mov") c.AddRange(new[] { "-movflags", "+faststart" });
            c.Add(output);
            return await Run(c, 0, null, ct);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
