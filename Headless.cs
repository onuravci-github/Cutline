using System.IO;
using System.Text.Json;

namespace VideoEditor;

/// Headless operation (cutline-cli): opens a project file and processes it with the app's own export pipeline.
/// Subtitles, layers and flames are drawn with WPF, so the calling thread must be STA.
public static class Headless
{
    public sealed class Opened
    {
        public string Path;
        public ProjectFile P;
        public MediaInfo Info;              // main (first) video
        public List<ClipRef> Clips = new();
        public List<Seg> Segs = new();
        public Look G;
        public int W, H;                    // output frame (after rotation + crop or smart 9:16 crop): canvas for layers and subtitles
        public int FW, FH;                  // rotated full frame (uncropped)
        public int VW, VH, VX, VY;          // video size (after crop) and its position on the edged canvas (without a canvas VW×VH = W×H, 0, 0)
        public List<double> Shift = new();  // per clip: offset in the edit − offset in the file (via ClipDurs)
        public List<int> ClipIndex = new(); // Clips[i] → index in ProjectFile.Clips (missing clips are dropped)
        public List<int> Missing = new();   // ProjectFile.Clips indices of clips that weren't found
        public double OutTotal => SegOps.OutTotal(Segs, G);
        public double Dur => Clips.Count > 0 ? Clips[^1].End : 0;
    }

    /// Reads a project file. Layer tracks are tidied as in the app (a free track for layers without one, order by track = draw order,
    /// empty tracks compacted): layer numbers and V names match what Cutline shows.
    public static ProjectFile Read(string path)
    {
        var p = JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(path), ProjectFile.Json) ?? throw new Exception("Could not read the project.");
        p.Layers ??= new(); p.Tracks ??= new();
        ProjectPaths.Relocate(p, path);
        Tracks.Tidy(p.Layers, p.Tracks);
        return p;
    }

    public static void Write(string path, ProjectFile p)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)));
        File.WriteAllText(path, JsonSerializer.Serialize(p, ProjectFile.Json));
    }

    /// Builds the project as the app does (missing clips are dropped with their segments)
    public static async Task<Opened> Open(string path)
    {
        var p = Read(path);
        if (p.Clips == null || p.Clips.Count == 0) throw new Exception("The project has no videos.");
        var o = new Opened { Path = path, P = p };
        double o2 = 0;
        var segOff = new List<(double a, double b, double shift)>();
        for (int i = 0; i < p.Clips.Count; i++)
        {
            MediaInfo inf = null;
            if (File.Exists(p.Clips[i])) try { inf = await FF.Probe(p.Clips[i]); } catch { }
            if (i == 0 && inf == null) throw new Exception("Main video not found: " + p.Clips[0]);
            double dur = p.ClipDurs != null && i < p.ClipDurs.Count && p.ClipDurs[i] > 0 ? p.ClipDurs[i] : inf?.Duration ?? 0;
            if (inf != null)
            {
                var c = new ClipRef { Path = p.Clips[i], Info = inf, Off = o.Clips.Count > 0 ? o.Clips[^1].End : 0 };
                var tr = p.Trans?.FirstOrDefault(x => x.At == i);
                if (tr != null) { c.TransKind = Transitions.Norm(tr.Kind); c.TransDur = tr.Dur > 0 ? tr.Dur : 0.8; }
                segOff.Add((o2, o2 + dur, c.Off - o2));
                o.Clips.Add(c); o.Shift.Add(c.Off - o2); o.ClipIndex.Add(i);
            }
            else o.Missing.Add(i);
            o2 += dur;
        }
        o.Info = o.Clips[0].Info;
        foreach (var s in p.Segs ?? new())
            foreach (var (a, b, sh) in segOff)
            {
                double x0 = Math.Max(s.Start, a), x1 = Math.Min(s.End, b);
                if (x1 - x0 > 1e-3) o.Segs.Add(new Seg(x0 + sh, x1 + sh) { Speed = s.Speed, Bright = s.Bright, Contrast = s.Contrast, Sat = s.Sat, Gamma = s.Gamma, Volume = s.Volume, Mute = s.Mute, Reverse = s.Reverse, View = SegView.OrNull(s.View), AFadeIn = s.AFadeIn, AFadeOut = s.AFadeOut, PitchShift = s.PitchShift });
            }
        if (o.Segs.Count == 0) o.Segs.Add(new Seg(0, o.Dur));
        o.Segs = o.Segs.OrderBy(s => s.Start).ToList();
        o.G = p.G ?? new Look();
        int w = o.Info.Width > 0 ? o.Info.Width : 1280, h = o.Info.Height > 0 ? o.Info.Height : 720;
        if (((p.Rot % 360) + 360) % 360 is 90 or 270) (w, h) = (h, w);
        o.FW = w; o.FH = h;
        int rfw = ReframeWidth(p, w, h);
        if (rfw > 0) w = rfw;   // smart 9:16 crop: the user's crop is ignored (same as FF), canvas is ReframeW × full height (consistency-6)
        else if (p.CropW > 0 && p.CropH > 0) { w = (int)p.CropW; h = (int)p.CropH; }
        o.VW = w; o.VH = h;
        if (rfw <= 0 && p.CanvasA > 0) { var c = CanvasMap.CanvasSize(w, h, p.CanvasA); w = c.w; h = c.h; o.VX = c.x; o.VY = c.y; }   // edged canvas
        o.W = w; o.H = h;
        return o;
    }

    /// Output width of the smart 9:16 crop (same formula as AiFx.ReframeExpr; 0 = no crop). fw × fh: rotated full frame.
    public static int ReframeWidth(ProjectFile p, int fw, int fh)
    {
        if (p?.Ai?.Reframe != true) return 0;
        int W = fw & ~1, H = fh & ~1;
        int cw = Math.Max(2, (int)Math.Round(H * 9.0 / 16 / 2) * 2);
        return cw >= W ? 0 : cw;
    }

    /// Converts edit segments (Opened.Segs space) to source time as stored in the file
    public static List<SegDto> ToDto(Opened o, IEnumerable<Seg> segs)
    {
        var r = new List<SegDto>();
        foreach (var s0 in segs)
            for (int i = 0; i < o.Clips.Count; i++)
            {
                var c = o.Clips[i];
                double a = Math.Max(s0.Start, c.Off), b = Math.Min(s0.End, c.End);
                if (b - a < 1e-4) continue;
                double sh = o.Shift[i];
                r.Add(new SegDto { Start = Math.Round(a - sh, 6), End = Math.Round(b - sh, 6), Speed = s0.Speed, Bright = s0.Bright, Contrast = s0.Contrast, Sat = s0.Sat, Gamma = s0.Gamma, Volume = s0.Volume, Mute = s0.Mute, Reverse = s0.Reverse, View = SegView.OrNull(s0.View), AFadeIn = s0.AFadeIn, AFadeOut = s0.AFadeOut, PitchShift = s0.PitchShift });
            }
        return r;
    }

    public static EditState Edit(Opened o) => new()
    {
        Clips = o.Clips.Count > 1 ? o.Clips : null,
        Segs = SegOps.Clone(o.Segs),
        Bright = o.G.Bright, Contrast = o.G.Contrast, Sat = o.G.Sat, Gamma = o.G.Gamma, Speed = o.G.Speed, Volume = o.G.Volume,
        Rotate = o.P.Rot, FlipH = o.P.FlipH, FlipV = o.P.FlipV, Mute = o.P.Mute,
        FadeIn = o.P.FadeIn, FadeOut = o.P.FadeOut,
        FxKey = o.P.FxKey ?? "none", FxK = o.P.FxK,
        CropX = (int)o.P.CropX, CropY = (int)o.P.CropY, CropW = (int)o.P.CropW, CropH = (int)o.P.CropH,
        CanvasW = o.W != o.VW || o.H != o.VH ? o.W : 0, CanvasH = o.W != o.VW || o.H != o.VH ? o.H : 0, CanvasX = o.VX, CanvasY = o.VY, CanvasBg = o.P.CanvasBg,
        Mp3 = !string.IsNullOrEmpty(o.P.Mp3) && File.Exists(o.P.Mp3) && !Tracks.IsMuted(o.P.Tracks, Tracks.Music) ? o.P.Mp3 : null,   // no music if the music track is muted
        Mp3Vol = o.P.Mp3Vol, Mp3Offset = o.P.Mp3Offset, Mp3Loop = o.P.Mp3Loop, Mp3In = o.P.Mp3In, Mp3Len = o.P.Mp3Len, Mp3FadeIn = o.P.Mp3FadeIn, Mp3FadeOut = o.P.Mp3FadeOut, Fill = o.P.Fill,
        Denoise = o.P.Denoise, Normalize = o.P.Normalize, Duck = o.P.Duck, Stabilize = o.P.Stabilize,
        Ai = o.P.Ai?.Any == true ? o.P.Ai.Clone() : null,
        Lut = !string.IsNullOrEmpty(o.P.Lut) && File.Exists(o.P.Lut) ? o.P.Lut : null,
    };

    /// Exports the project. Returns: ffmpeg exit code, error text, encoder used.
    public static async Task<(int code, string err, string enc)> Export(Opened o, ExportOpts eo, string outPath, IProgress<(double, double)> prog, Action<string> log, CancellationToken ct = default)
    {
        var es = Edit(o);
        string work = System.IO.Path.Combine(FF.TempDir, "cli_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            bool video = eo.Format != "mp3" && o.Info.HasVideo;
            double tot = o.OutTotal;
            if (video && o.P.SubBurn && o.P.Subs is { Count: > 0 })
            {
                log?.Invoke("drawing subtitles");
                es.SubList = SubIO.RenderForExport(o.P.Subs, o.P.SubOffset, o.P.SubStyle ?? new SubStyle(), o.Segs, o.G, tot, o.W, o.H, System.IO.Path.Combine(work, "sub"), out int y);
                es.SubY = y;
            }
            if (o.P.Layers is { Count: > 0 })
            {
                // video layer files are probed: is there really an audio stream (the HasAudio field is unreliable in old projects; tracks-20)
                var probes = new Dictionary<string, MediaInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (var L in o.P.Layers.Where(l => l.Kind == LayerKind.Video && !string.IsNullOrEmpty(l.VideoPath) && File.Exists(l.VideoPath)))
                    if (!probes.ContainsKey(L.VideoPath)) { try { probes[L.VideoPath] = await FF.Probe(L.VideoPath); } catch { } }
                if (video)
                {
                    log?.Invoke("drawing layers");
                    var cuts = await AiService.PrepareCuts(o.P.Layers, log, ct);
                    es.Overlays = Layers(o, tot, System.IO.Path.Combine(work, "ov"), probes, cuts);
                }
                else es.Overlays = Layers(o, tot, System.IO.Path.Combine(work, "ov"), probes, null, true);   // MP3: audio of videos on upper tracks
                es.LayerCount = es.Overlays.Count;
            }
            if (es.Stabilize && !FF.CanStabilize) log?.Invoke("stabilization skipped: this ffmpeg has no vidstab filter");
            else if (video && es.Stabilize)
            {
                log?.Invoke("analyzing for stabilization");
                es.StabTrf = await ExportPrep.Stabilize(o.Clips[0].Path, o.Info, es, System.IO.Path.Combine(work, "stab"), ct);
            }
            if (video && es.Ai?.Any == true)
            {
                int aw = o.Info.Width, ah = o.Info.Height;
                if (((o.P.Rot % 360) + 360) % 360 is 90 or 270) (aw, ah) = (ah, aw);
                await AiFx.Prepare(o.Clips[0].Path, o.Info, es, aw & ~1, ah & ~1, System.IO.Path.Combine(work, "ai"), log, ct);
            }
            if (video && es.HasTransitions)
                // raw frames at the main video's own size (FF overlays them before picture settings and crop; consistency-8)
                es.Trans = await Transitions.PrepareForExport(o.Clips[0].Path, o.Info, es, o.Info.Width, o.Info.Height, System.IO.Path.Combine(work, "tr"), log, ct);
            if (es.Mp3 != null && es.Mp3FadeOut > 0 && es.Mp3Len <= 0 && !es.Mp3Loop)
                try { es.Mp3Dur = (await FF.Probe(es.Mp3)).Duration; } catch { }   // UX round 2: the music fade-out is at the end of the song
            log?.Invoke("encoding");
            var args = FF.BuildExport(o.Clips[0].Path, o.Info, es, eo, outPath, eo.Gpu, out var outDur, out var enc);
            var r = await FF.Run(args, outDur, prog, ct);
            if (r.code > 0 && eo.Gpu && FF.LooksLikeGpuFail(r.err))
            {
                log?.Invoke("GPU encoder could not be opened, retrying on the CPU");
                args = FF.BuildExport(o.Clips[0].Path, o.Info, es, eo, outPath, false, out outDur, out enc);
                r = await FF.Run(args, outDur, prog, ct);
            }
            return (r.code, r.err, enc);
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    /// Layers to export (same rules as RenderOverlaysForExport in the app). audioOnly: MP3, only the audio of video layers.
    static List<OverlayRender> Layers(Opened o, double tot, string dir, Dictionary<string, MediaInfo> probes, Dictionary<string, string> cuts = null, bool audioOnly = false)
    {
        Directory.CreateDirectory(dir);
        var list = new List<OverlayRender>();
        int W = o.W, H = o.H;
        for (int i = 0; i < o.P.Layers.Count; i++)
        {
            var L = o.P.Layers[i];
            if (!Tracks.Shown(o.P.Tracks, L) || L.End <= L.Start || L.Start >= tot) continue;   // hidden layer or hidden track
            if (L.Kind == LayerKind.Video)
            {
                if (string.IsNullOrEmpty(L.VideoPath) || !File.Exists(L.VideoPath)) continue;
                bool fileAudio = probes != null && probes.TryGetValue(L.VideoPath, out var pi) ? pi.HasAudio : L.HasAudio;
                string am = L.AiCut && cuts != null && cuts.TryGetValue(L.VideoPath, out var cm) ? cm : null;
                var r = OverlayRenderer.VideoForExport(L, W, H, tot, dir, i, fileAudio, Tracks.Audible(o.P.Tracks, L), am, audioOnly);   // a muted track isn't heard
                if (r != null) list.Add(r);
                continue;
            }
            if (audioOnly) continue;
            if (KeyAnim.Has(L)) { var kr = OverlayRenderer.KeyedForExport(L, W, H, tot, System.IO.Path.Combine(dir, $"k{i:000}.png")); if (kr != null) list.Add(kr); continue; }
            var png = System.IO.Path.Combine(dir, $"l{i:000}.png");
            var rr = OverlayRenderer.RenderPng(L, W, H, png);
            if (rr.IsEmpty) continue;
            list.Add(new OverlayRender { Png = png, X = rr.X, Y = rr.Y, W = rr.Width, H = rr.Height, Start = L.Start, End = Math.Min(L.End, tot), Anim = L.Anim, AnimIn = !L.NoAnimIn, AnimOut = !L.NoAnimOut, VW = W, VH = H });
        }
        return list;
    }
}
