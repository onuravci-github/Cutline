using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VideoEditor;

/// Clip transition (from one clip to the next). In the project file At = index of the clip the transition leads into.
public class TransDto
{
    public int At;
    public string Kind = "none";
    public double Dur = 0.8;
}

/// Scene transitions. Frames are produced pixel by pixel with TransitionFx: the last RAW frames of the outgoing clip and the first of the
/// incoming one (cuts, speed, reverse; NO color / LUT / effect / rotation / crop) are extracted, the transition is computed, written to a
/// lossless intermediate video and on export overlaid on the joined edit BEFORE the picture settings: LUT, effect, color, stabilization, AI
/// and crop also apply to the transition frames (consistency-8). Same in the preview: frames are drawn inside the video (VideoHost), LUT and
/// effect are applied to the transition frames separately (PreviewFrames post), color and rotation together with the video.
/// The cut point stays in place and the total duration doesn't change (subtitles / music / layers don't shift).
public static class Transitions
{
    public record Kind(string Key, string Name);

    public static readonly Kind[] All =
    {
        new("none", Loc.T("trans.kind.none")),
        new("burn_up", Loc.T("trans.kind.burn_up")),
        new("burn", Loc.T("trans.kind.burn")),
        new("zoom_in", Loc.T("trans.kind.zoom_in")),
        new("zoom_out", Loc.T("trans.kind.zoom_out")),
        new("whip_left", Loc.T("trans.kind.whip_left")),
        new("whip_right", Loc.T("trans.kind.whip_right")),
        new("whip_up", Loc.T("trans.kind.whip_up")),
        new("whip_down", Loc.T("trans.kind.whip_down")),
        new("spin", Loc.T("trans.kind.spin")),
        new("glitch", Loc.T("trans.kind.glitch")),
        new("flash", Loc.T("trans.kind.flash")),
        new("light_leak", Loc.T("trans.kind.light_leak")),
        new("blur", Loc.T("trans.kind.blur")),
        new("fade", Loc.T("trans.kind.fade")),
        new("fadeblack", Loc.T("trans.kind.fadeblack")),
    };

    /// Maps keys from older versions to the current ones
    public static string Norm(string key) => key switch
    {
        null or "" => "none",
        "flame_up" or "flame_down" => "burn_up",
        "slideup" or "smoothup" or "wipeup" => "whip_up",
        "slidedown" or "smoothdown" => "whip_down",
        "slideleft" => "whip_left",
        "slideright" => "whip_right",
        "fadewhite" => "flash",
        "circleopen" or "radial" or "zoomin" => "zoom_in",
        "dissolve" or "pixelize" => "glitch",
        _ => All.Any(k => k.Key == key) ? key : "none",
    };

    public static Kind Get(string key) => All.First(k => k.Key == Norm(key));
    public static bool IsNone(string key) => Norm(key) == "none";

    // ================================================================ planning
    public sealed class Plan
    {
        public int Clip;            // clip the transition leads into
        public string Kind;
        public double Cut;          // cut in output time
        public int Na, Nb;          // A and B frame counts
        public double Fps;
        public double Start => Cut - Na / Fps;
        public double Dur => (Na + Nb) / Fps;
    }

    /// Timing plan of the transitions (output time)
    public static List<Plan> Plans(List<ClipRef> clips, List<Seg> segs, Look g, double fps)
    {
        var res = new List<Plan>();
        if (clips == null || clips.Count < 2) return res;
        double total = SegOps.OutTotal(segs, g);
        for (int c = 1; c < clips.Count; c++)
        {
            if (IsNone(clips[c].TransKind)) continue;
            double cut = SegOps.OutTime(segs, clips[c].Off, g);
            double lenA = cut - SegOps.OutTime(segs, clips[c - 1].Off, g);
            double lenB = SegOps.OutTime(segs, clips[c].End, g) - cut;
            if (cut <= 0.05 || cut >= total - 0.05 || lenA < 0.1 || lenB < 0.1) continue;
            double d = Math.Clamp(clips[c].TransDur, 0.2, 3);
            d = Math.Min(d, Math.Min(lenA, lenB));
            int half = Math.Max(2, (int)Math.Round(d / 2 * fps));
            res.Add(new Plan { Clip = c, Kind = Norm(clips[c].TransKind), Cut = cut, Na = half, Nb = half, Fps = fps });
        }
        return res;
    }

    /// Renders a transition's frames (W×H, BGRA; at the scale of the main video's unrotated full frame). edit: project settings (only cuts / speed /
    /// reverse are used). matrix: YUV → RGB conversion in the preview (same as the player); null on export (same as ffmpeg's overlay conversion).
    public static async Task<List<byte[]>> RenderFrames(string input, MediaInfo info, EditState edit, Plan pl, int W, int H, string work, CancellationToken ct, string matrix = null)
    {
        Directory.CreateDirectory(work);
        var clips = edit.Clips;
        double margin = 1.5 / pl.Fps;
        // A: the part before the cut, B: the part after it (output time → source)
        var g = edit.G;
        double a0 = SegOps.SrcTime(edit.Segs, Math.Max(0, pl.Cut - pl.Na / pl.Fps - margin), g);
        double b1 = SegOps.SrcTime(edit.Segs, pl.Cut + pl.Nb / pl.Fps + margin, g);
        double off = clips[pl.Clip].Off;
        var segA = SegOps.Keep(edit.Segs, a0, off);
        var segB = SegOps.Keep(edit.Segs, off, b1);
        var A = await Snippet(input, info, edit, segA, W, H, Path.Combine(work, $"a{pl.Clip}.mp4"), ct, matrix);
        var B = await Snippet(input, info, edit, segB, W, H, Path.Combine(work, $"b{pl.Clip}.mp4"), ct, matrix);
        if (A.Count == 0 || B.Count == 0) throw new Exception(Loc.T("trans.no_frames"));
        // last Na frames of A, first Nb frames of B; if short, the end frame is repeated
        var fa = Enumerable.Range(0, pl.Na).Select(i => A[Math.Clamp(A.Count - pl.Na + i, 0, A.Count - 1)]).ToList();
        var fb = Enumerable.Range(0, pl.Nb).Select(i => B[Math.Min(i, B.Count - 1)]).ToList();
        int n = pl.Na + pl.Nb;
        // frames are in raw (unrotated) orientation, but the transition is computed in OUTPUT orientation (a left whip goes left in a rotated
        // video too, flames come from the bottom): frames are rotated / mirrored, the effect is computed, the result is turned back to raw (FF applies the transform later)
        int rot = ((edit.Rotate % 360) + 360) % 360;
        bool xf = rot != 0 || edit.FlipH || edit.FlipV;
        int OW = rot is 90 or 270 ? H : W, OH = rot is 90 or 270 ? W : H;
        var ctx = TransitionFx.Prepare(pl.Kind, OW, OH);
        var outF = new List<byte[]>(n);
        await Task.Run(() =>
        {
            var ta = new Dictionary<byte[], byte[]>(ReferenceEqualityComparer.Instance);
            byte[] Out(byte[] f) { if (!xf) return f; if (!ta.TryGetValue(f, out var r)) ta[f] = r = Orient(f, W, H, rot, edit.FlipH, edit.FlipV, false); return r; }
            for (int i = 0; i < n; i++)
            {
                ct.ThrowIfCancellationRequested();
                // per frame: when A's real frames run out its last frame freezes, B holds its first frame before it starts
                var a = Out(fa[Math.Min(i, pl.Na - 1)]);
                var b = Out(fb[Math.Max(0, i - pl.Na)]);
                var dst = new byte[OW * OH * 4];
                TransitionFx.Render(pl.Kind, a, b, dst, OW, OH, i, n, ctx);
                outF.Add(xf ? Orient(dst, W, H, rot, edit.FlipH, edit.FlipV, true) : dst);
            }
        }, ct);
        return outF;
    }

    /// Raw frame (W×H) ↔ frame in output orientation: same as FF.AddTransform (transpose=1 is 90° clockwise, transpose=2 counter-clockwise, 180 = two flips;
    /// then horizontal / vertical flip). back = false: raw → output; true: turns a frame in output orientation (rotated W×H) back to raw.
    static byte[] Orient(byte[] src, int W, int H, int rot, bool fh, bool fv, bool back)
    {
        int OW = rot is 90 or 270 ? H : W, OH = rot is 90 or 270 ? W : H;
        var dst = new byte[W * H * 4];
        var s32 = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(src);
        var d32 = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(dst.AsSpan());
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                // raw (x, y) → output (u, v)
                int u, v;
                switch (rot)
                {
                    case 90: u = H - 1 - y; v = x; break;
                    case 270: u = y; v = W - 1 - x; break;
                    case 180: u = W - 1 - x; v = H - 1 - y; break;
                    default: u = x; v = y; break;
                }
                if (fh) u = OW - 1 - u;
                if (fv) v = OH - 1 - v;
                if (back) d32[y * W + x] = s32[v * OW + u];
                else d32[v * OW + u] = s32[y * W + x];
            }
        return dst;
    }

    /// Extracts and reads the RAW frames of part of the project (cuts, speed, reverse; no color / LUT / effect / rotation / crop / audio / layers)
    static async Task<List<byte[]>> Snippet(string input, MediaInfo info, EditState edit, List<Seg> segs, int W, int H, string path, CancellationToken ct, string matrix = null)
    {
        if (segs.Count == 0) return new();
        var raw = segs.Select(x => { var c = x.Clone(); c.Bright = c.Contrast = c.Sat = c.Gamma = null; return c; }).ToList();
        var e = new EditState { Clips = edit.Clips, Segs = raw, Speed = edit.Speed, Volume = 1, Mute = true, Fill = edit.Fill };   // UX round 2: clip placement (ClipFrame) in transitions too
        // x264 won't open odd sizes: scale to an even height (frames are read at W×H anyway)
        var eo = new ExportOpts { Format = "mp4", Codec = "h264", Gpu = false, Cq = 10, Height = (info.Width % 2 != 0 || info.Height % 2 != 0) ? info.Height & ~1 : 0 };
        var args = FF.BuildExport(input, info, e, eo, path, false, out var dur, out _);
        var r = await FF.Run(args, dur, null, ct);
        if (r.code != 0) throw new Exception(Loc.F("trans.snippet_failed", r.err));
        var frames = new List<byte[]>();
        var psi = new ProcessStartInfo(FF.FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        string sc = $"scale={W}:{H}:flags=bicubic" + (matrix != null ? $":in_color_matrix={matrix}" : "");
        foreach (var x in new[] { "-hide_banner", "-loglevel", "error", "-i", path, "-vf", sc, "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" }) psi.ArgumentList.Add(x);
        using var p = Process.Start(psi);
        _ = p.StandardError.ReadToEndAsync();
        var s = p.StandardOutput.BaseStream;
        int size = W * H * 4;
        while (true)
        {
            var buf = new byte[size];
            int got = 0;
            while (got < size) { int k = await s.ReadAsync(buf.AsMemory(got, size - got), ct); if (k <= 0) break; got += k; }
            if (got < size) break;
            frames.Add(buf);
        }
        await p.WaitForExitAsync(ct);
        try { File.Delete(path); } catch { }
        return frames;
    }

    /// Writes frames to a lossless intermediate video (overlaid on export)
    static async Task WriteVideo(List<byte[]> frames, int W, int H, double fps, string path, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(FF.FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var x in new[] { "-y", "-hide_banner", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{W}x{H}", "-r", TimeFmt.F(fps), "-i", "pipe:0", "-c:v", "ffv1", "-pix_fmt", "bgr0", path }) psi.ArgumentList.Add(x);
        using var p = Process.Start(psi);
        var err = p.StandardError.ReadToEndAsync();
        _ = p.StandardOutput.ReadToEndAsync();
        var s = p.StandardInput.BaseStream;
        foreach (var f in frames) await s.WriteAsync(f, ct);
        s.Close();
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0) throw new Exception(Loc.F("trans.write_failed", await err));
    }

    /// Prepares all transitions before export; the returned list goes into EditState.Trans
    /// from–to (output s): only transitions touching this range (frame capture / output preview)
    public static async Task<List<TransRender>> PrepareForExport(string input, MediaInfo info, EditState edit, int W, int H, string dir, Action<string> log, CancellationToken ct,
        double from = 0, double to = double.MaxValue)
    {
        var res = new List<TransRender>();
        if (edit.Clips == null || edit.Clips.Count < 2) return res;
        double fps = info.Fps > 0 ? info.Fps : 30;
        var plans = Plans(edit.Clips, edit.Segs, edit.G, fps).Where(p => p.Start < to && p.Start + p.Dur > from).ToList();
        Directory.CreateDirectory(dir);
        int k = 0;
        foreach (var pl in plans)
        {
            log?.Invoke(Loc.F("trans.preparing", ++k, plans.Count));
            var frames = await RenderFrames(input, info, edit, pl, W, H, dir, ct);
            var path = Path.Combine(dir, $"t{pl.Clip:000}.mkv");
            await WriteVideo(frames, W, H, fps, path, ct);
            res.Add(new TransRender { Video = path, Start = pl.Start, Dur = pl.Dur });
        }
        return res;
    }

    /// Preview frames (small size, frozen bitmaps). LUT and effect are applied to the raw transition frames here (in the preview player's
    /// order); color and rotation are applied together with the video in the preview (VideoHost). matrix: the player's YUV matrix.
    public static async Task<List<BitmapSource>> PreviewFrames(string input, MediaInfo info, EditState edit, Plan pl, int W, int H, CancellationToken ct, string matrix = null)
    {
        var dir = Path.Combine(FF.TempDir, "trp_" + Guid.NewGuid().ToString("N"));
        try
        {
            var frames = await RenderFrames(input, info, edit, pl, W, H, dir, ct, matrix);
            frames = await Grade(frames, W, H, edit.Lut, edit.FxKey, edit.FxK, ct);
            return frames.Select(f =>
            {
                var bs = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgr32, null, f, W * 4);
                bs.Freeze();
                return bs;
            }).ToList();
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    /// Applies LUT → effect to raw BGRA frames (same order as the preview player's graph; FFPlayer.Graph). If neither is set, frames are returned as is.
    public static async Task<List<byte[]>> Grade(List<byte[]> frames, int W, int H, string lut, string fx, double fk, CancellationToken ct)
    {
        bool hasLut = !string.IsNullOrEmpty(lut) && File.Exists(lut), hasFx = !string.IsNullOrEmpty(fx) && fx != "none" && fk > 0.001;
        if (frames.Count == 0 || (!hasLut && !hasFx)) return frames;
        string g = "[0:v]format=gbrp" + (hasLut ? "," + FF.LutFilter(lut) : "") + ",scale=out_color_matrix=bt709:out_range=tv,format=yuv420p[e0];"
                 + (hasFx ? Effects.Graph(fx, fk, "e0", "e1", W, H) : "[e0]null[e1]") + ";[e1]scale=in_color_matrix=bt709:in_range=tv,format=bgra[v]";
        var psi = new ProcessStartInfo(FF.FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var x in new[] { "-hide_banner", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{W}x{H}", "-r", "30", "-i", "pipe:0",
                                  "-filter_complex", g, "-map", "[v]", "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" }) psi.ArgumentList.Add(x);
        using var p = Process.Start(psi);
        _ = p.StandardError.ReadToEndAsync();
        var write = Task.Run(async () =>
        {
            var si = p.StandardInput.BaseStream;
            try { foreach (var f in frames) await si.WriteAsync(f, ct); } catch { }
            try { si.Close(); } catch { }
        }, ct);
        var res = new List<byte[]>(frames.Count);
        var s = p.StandardOutput.BaseStream;
        int size = W * H * 4;
        while (true)
        {
            var buf = new byte[size];
            int got = 0;
            while (got < size) { int k = await s.ReadAsync(buf.AsMemory(got, size - got), ct); if (k <= 0) break; got += k; }
            if (got < size) break;
            res.Add(buf);
        }
        await write;
        await p.WaitForExitAsync(ct);
        return res.Count == frames.Count ? res : frames;
    }
}

public class TransRender
{
    public string Video;
    public double Start, Dur;
}

/// Draws the transition frame over the video in the preview (same frames as export, at a small size)
public class TransitionVisual : FrameworkElement
{
    public ImageSource Frame;
    public TransitionVisual() { IsHitTestVisible = false; }
    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth > 0 ? ActualWidth : Width, H = ActualHeight > 0 ? ActualHeight : Height;
        if (Frame != null) dc.DrawImage(Frame, new Rect(0, 0, W, H));
    }
}
