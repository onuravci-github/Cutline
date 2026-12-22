using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VideoEditor;

/// Local AI (optional component: <app>\ai\cutline_ai.py + Python 3 + torch, transformers, pillow, numpy): person mask + tracking, speech transcription.
/// Analysis runs on the edit's output (cuts, speed, order, rotation, effects, stabilization included; crop and layers excluded),
/// so the mask lines up exactly with output time. The result is cached by edit signature.
public static class AiService
{
    public static string Script
    {
        get
        {
            foreach (var d in new[] { FF.AiDir })
            {
                var p = Path.Combine(d, "cutline_ai.py");
                if (File.Exists(p)) return Path.GetFullPath(p);
            }
            return null;
        }
    }

    /// True if the script, Python and the required packages exist. The package check runs once in the background (torch is only located, not imported).
    public static bool Available
    {
        get
        {
            if (Script == null || Python == null) return false;
            var t = _probe ??= Task.Run(ProbePackages);
            try { return t.Wait(4000) && t.Result; } catch { return false; }
        }
    }
    static Task<bool> _probe;
    /// Called at app startup: start the package check in the background so the first Available call doesn't wait
    public static void Warmup() { if (Script != null && Python != null) _probe ??= Task.Run(ProbePackages); }

    /// Are the Python packages installed (without importing: importlib.util.find_spec)
    static bool ProbePackages()
    {
        try
        {
            var psi = new ProcessStartInfo(Python) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            if (Path.GetFileName(Python).Equals("py.exe", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add("-3");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("import importlib.util as u,sys; sys.exit(0 if all(u.find_spec(m) for m in ('torch','transformers','PIL','numpy')) else 3)");
            using var p = Process.Start(psi);
            p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
            if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return false; }
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    static string _py;
    /// Python interpreter: the py launcher (Windows) or python on PATH
    public static string Python
    {
        get
        {
            if (_py != null) return _py;
#if MAC
            return _py = MacFF.Python();
#else
            foreach (var c in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "py.exe") })
                if (File.Exists(c)) return _py = c;
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try { foreach (var n in new[] { "py.exe", "python.exe" }) { var c = Path.Combine(dir.Trim(), n); if (File.Exists(c) && !c.Contains("WindowsApps")) return _py = c; } } catch { }
            }
            return null;
#endif
        }
    }

    static bool HfCached()
    {
        try
        {
            var hub = Environment.GetEnvironmentVariable("HF_HUB_CACHE") is { Length: > 0 } h ? h
                : Path.Combine(Environment.GetEnvironmentVariable("HF_HOME") is { Length: > 0 } hh ? hh : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "huggingface"), "hub");
            return new[] { "models--IDEA-Research--grounding-dino-base", "models--facebook--sam2.1-hiera-large", "models--openai--whisper-large-v3-turbo" }
                .All(m => Directory.Exists(Path.Combine(hub, m)));
        }
        catch { return false; }
    }

    public static string CacheDir => Path.Combine(AppPaths.Cache, "ai");

    /// Runs the script and forwards its lines to log. Returns the exit code and the last lines.
    public static async Task<(int code, string tail)> Run(IEnumerable<string> args, Action<string> log, CancellationToken ct)
    {
        if (!Available) throw new Exception(Loc.T("ai.optional_missing"));
        var psi = new ProcessStartInfo(Python) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(Script) };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        // the script uses the same ffmpeg as the app (also works with the shared ffmpeg folder)
        if (FF.FFmpeg != null) psi.Environment["CUTLINE_FFMPEG"] = FF.FFmpeg;
        if (FF.FFprobe != null) psi.Environment["CUTLINE_FFPROBE"] = FF.FFprobe;
        // offline (fast) if the models are in the Hugging Face cache; otherwise they are downloaded on the first run
        if (HfCached()) psi.Environment["HF_HUB_OFFLINE"] = "1";
        if (Path.GetFileName(Python).Equals("py.exe", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add("-3");
        psi.ArgumentList.Add(Script);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        var tail = new Queue<string>();
        void Add(string l) { if (l == null) return; lock (tail) { tail.Enqueue(l); if (tail.Count > 30) tail.Dequeue(); } }
        var o = Task.Run(async () => { string l; while ((l = await p.StandardOutput.ReadLineAsync()) != null) { Add(l); log?.Invoke(l); } });
        var e = Task.Run(async () => { string l; while ((l = await p.StandardError.ReadLineAsync()) != null) Add(l); });
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        await Task.WhenAll(o, e);
        lock (tail) return (p.ExitCode, string.Join("\n", tail));
    }

    /// Plain picture of the edit for analysis (no text, layers, transitions, music, crop or AI effect)
    public static EditState BaseEdit(EditState es)
    {
        var e = es.Clone();
        e.Overlays = new(); e.SubList = null; e.Trans = new(); e.Mp3 = null; e.Mute = true; e.FadeIn = e.FadeOut = 0;
        e.CropW = e.CropH = 0; e.CanvasW = e.CanvasH = 0; e.Ai = null; e.StabDetect = false;
        return e;
    }

    /// Edit signature (everything that changes the picture)
    public static string Signature(EditState e)
    {
        var sb = new StringBuilder();
        if (e.Clips != null) foreach (var c in e.Clips) sb.Append(c.Path).Append(File.Exists(c.Path) ? File.GetLastWriteTimeUtc(c.Path).Ticks : 0).Append('|');
        foreach (var s in e.Segs) sb.Append($"{s.Start:0.###}-{s.End:0.###}:{s.Speed}:{s.Reverse}:{s.Bright}{s.Contrast}{s.Sat}{s.Gamma};");
        sb.Append($"{e.Bright}{e.Contrast}{e.Sat}{e.Gamma}{e.Speed}|{e.Rotate}{e.FlipH}{e.FlipV}|{e.FxKey}{e.FxK}|{e.Lut}|{e.Stabilize}");
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }

    public sealed class Analysis
    {
        public string Mask, Track;
        public double Fps;
        public List<TrackFrame> Frames;
        public int W, H;
    }

    public sealed class TrackFrame { public double x0 { get; set; } public double y0 { get; set; } public double x1 { get; set; } public double y1 { get; set; } public double cx { get; set; } public double cy { get; set; } public double hx { get; set; } public double hy { get; set; } public double area { get; set; } }
    sealed class TrackFile { public double fps { get; set; } public int w { get; set; } public int h { get; set; } public List<TrackFrame> frames { get; set; } }

    public static Analysis Load(string dir)
    {
        var m = Path.Combine(dir, "mask.mkv"); var t = Path.Combine(dir, "track.json");
        if (!File.Exists(m) || !File.Exists(t)) return null;
        var tf = JsonSerializer.Deserialize<TrackFile>(File.ReadAllText(t));
        return new Analysis { Mask = m, Track = t, Fps = tf.fps, Frames = tf.frames ?? new(), W = tf.w, H = tf.h };
    }

    /// Person analysis (returned directly if cached)
    public static async Task<Analysis> Analyze(string input, MediaInfo info, EditState es, string prompt, Action<string> log, CancellationToken ct)
    {
        var be = BaseEdit(es);
        string key = Signature(be) + "_" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(prompt ?? "")))[..6];
        string dir = Path.Combine(CacheDir, key);
        var hit = Load(dir);
        if (hit != null) return hit;
        Directory.CreateDirectory(dir);
        log?.Invoke(Loc.T("ai.preparing_edit"));
        var basePath = Path.Combine(dir, "base.mp4");
        var eo = new ExportOpts { Format = "mp4", Codec = "h264", Gpu = true, Cq = 18 };
        var args = FF.BuildExport(input, info, be, eo, basePath, true, out var dur, out _);
        var r = await FF.Run(args, dur, null, ct);
        if (r.code != 0 && FF.LooksLikeGpuFail(r.err)) { args = FF.BuildExport(input, info, be, eo, basePath, false, out dur, out _); r = await FF.Run(args, dur, null, ct); }
        if (r.code != 0) throw new Exception(Loc.F("ai.analysis_video_failed", r.err));
        log?.Invoke(Loc.T("ai.tracking"));
        var (code, tail) = await Run(new[] { "segment", basePath, Path.Combine(dir, "mask.mkv"), Path.Combine(dir, "track.json"), "--prompt", prompt ?? "a person." }, l => log?.Invoke(Loc.F("ai.log_line", l)), ct);
        try { File.Delete(basePath); } catch { }
        if (code != 0) throw new Exception(Loc.F("ai.analysis_error", tail));
        return Load(dir) ?? throw new Exception(Loc.T("ai.analysis_output_unreadable"));
    }

    /// Person analysis on a file itself (video layer: cut out person). The mask is aligned with the source frames.
    public static async Task<Analysis> AnalyzeFile(string path, string prompt, Action<string> log, CancellationToken ct)
    {
        string key = "f_" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(path + File.GetLastWriteTimeUtc(path).Ticks + prompt)))[..16];
        string dir = Path.Combine(CacheDir, key);
        var hit = Load(dir);
        if (hit != null) return hit;
        Directory.CreateDirectory(dir);
        log?.Invoke(Loc.T("ai.cutting_layer"));
        var (code, tail) = await Run(new[] { "segment", path, Path.Combine(dir, "mask.mkv"), Path.Combine(dir, "track.json"), "--prompt", prompt ?? "a person." }, l => log?.Invoke(Loc.F("ai.log_line", l)), ct);
        if (code != 0) throw new Exception(Loc.F("ai.cut_failed", tail));
        return Load(dir) ?? throw new Exception(Loc.T("ai.analysis_output_unreadable"));
    }

    /// Prepares masks for video layers marked "cut out person" (file → mask)
    public static async Task<Dictionary<string, string>> PrepareCuts(IEnumerable<OverlayLayer> layers, Action<string> log, CancellationToken ct)
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in layers.Where(l => l.Visible && l.AiCut && l.Kind == LayerKind.Video && File.Exists(l.VideoPath)).Select(l => l.VideoPath).Distinct(StringComparer.OrdinalIgnoreCase))
            res[p] = (await AnalyzeFile(p, "a person.", log, ct)).Mask;
        return res;
    }

    /// Audio to transcribe: the edit's timing as is (cuts, speed, reverse) but raw audio: lowered/muted segments, whole-video volume,
    /// V1 mute, fades, music and layers are ignored (audio-19: even if the user adds music and lowers speech, subtitles come from the speech)
    public static EditState TranscribeState(EditState es)
    {
        var e = es.Clone();
        e.Overlays = new(); e.SubList = null; e.Trans = new(); e.Mp3 = null; e.Mute = false; e.Ai = null; e.Duck = false; e.Normalize = false;
        e.Volume = 1; e.FadeIn = e.FadeOut = 0;
        e.Segs = (es.Segs ?? new()).Select(s => { var c = s.Clone(); c.Volume = null; c.Mute = false; return c; }).ToList();
        return e;
    }

    /// Transcribes the edit's audio; returned word times are OUTPUT times. lang null = auto-detect the language.
    public static async Task<List<(string w, double s, double e)>> Transcribe(string input, MediaInfo info, EditState es, string lang, Action<string> log, CancellationToken ct)
    {
        string dir = Path.Combine(CacheDir, "asr_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var e = TranscribeState(es);
            var wav = Path.Combine(dir, "audio.mp3");
            var args = FF.BuildExport(input, info, e, new ExportOpts { Format = "mp3", AudioKbps = 128 }, wav, false, out var dur, out _);
            log?.Invoke(Loc.T("ai.preparing_audio"));
            var r = await FF.Run(args, dur, null, ct);
            if (r.code != 0) throw new Exception(Loc.F("ai.audio_extract_failed", r.err));
            // from cache if the same audio was transcribed before
            string hash = Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(wav)))[..16];
            var cached = Path.Combine(CacheDir, $"asr_{hash}_{(string.IsNullOrEmpty(lang) ? "auto" : lang)}.json");
            var outJ = Path.Combine(dir, "words.json");
            if (File.Exists(cached)) { log?.Invoke(Loc.T("ai.transcript_cached")); File.Copy(cached, outJ, true); }
            else
            {
                log?.Invoke(Loc.T("ai.transcribing"));
                // empty --lang = the script auto-detects the language
                var (code, tail) = await Run(new[] { "transcribe", wav, outJ, "--lang", lang ?? "" }, null, ct);
                if (code != 0 || !File.Exists(outJ)) throw new Exception(Loc.F("ai.transcribe_failed", tail));
                try { File.Copy(outJ, cached, true); } catch { }
            }
            using var doc = JsonDocument.Parse(File.ReadAllText(outJ));
            var list = new List<(string, double, double)>();
            foreach (var w in doc.RootElement.GetProperty("words").EnumerateArray())
            {
                double ws = w.GetProperty("s").GetDouble(), we = w.GetProperty("e").GetDouble();
                // Whisper may give the first word after a silence the silence's start: a single word lasts at most ~1.2 s
                if (we - ws > 1.5) ws = we - Math.Min(1.2, 0.35 + 0.08 * (w.GetProperty("w").GetString()?.Length ?? 4));
                list.Add((w.GetProperty("w").GetString(), ws, we));
            }
            return list;
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
