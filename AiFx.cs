using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VideoEditor;

/// Effects based on the person mask (project setting)
public class AiFx
{
    public string Prompt = "a person.";
    public string Bg = "none";            // none | blur | gray | dim | color | image
    public string BgColor = "#00B140";
    public string BgImage;
    public bool Glow;
    public string GlowColor = "#FFD23F";
    public List<string> Orbit = new();
    public double OrbitSpeed = 0.35;      // turns / second
    public bool Reframe;                  // 9:16 smart crop

    [JsonIgnore] public bool Any => Bg != "none" || Glow || (Orbit?.Count > 0) || Reframe;
    // filled in at export time
    [JsonIgnore] public string Mask, OrbitFront, OrbitBack, ReframeX;
    [JsonIgnore] public int ReframeW;
    public AiFx Clone() { var c = (AiFx)MemberwiseClone(); c.Orbit = Orbit?.ToList() ?? new(); return c; }

    public static readonly (string key, string name)[] Bgs =
    {
        ("none", Loc.T("ai.bg.none")), ("blur", Loc.T("ai.bg.blur")), ("gray", Loc.T("ai.bg.gray")),
        ("dim", Loc.T("ai.bg.dim")), ("color", Loc.T("ai.bg.color")), ("image", Loc.T("ai.bg.image")),
    };

    /// Before export: analysis + orbiting images + smart crop
    public static async Task Prepare(string input, MediaInfo info, EditState es, int W, int H, string dir, Action<string> log, CancellationToken ct)
    {
        var ai = es.Ai;
        if (ai == null || !ai.Any) return;
        var an = await AiService.Analyze(input, info, es, ai.Prompt, log, ct);
        ai.Mask = an.Mask;
        double fps = info.Fps > 0 ? info.Fps : 30, outDur = SegOps.OutTotal(es.Segs, es.G);
        if (ai.Orbit?.Count > 0)
        {
            log?.Invoke(Loc.T("ai.orbit_rendering"));
            Directory.CreateDirectory(dir);
            ai.OrbitFront = Path.Combine(dir, "orbit_front.mkv"); ai.OrbitBack = Path.Combine(dir, "orbit_bg.mkv");
            var imgs = ai.Orbit.Where(File.Exists).ToList();
            Exception err = null;
            var th = new Thread(() => { try { RenderOrbit(an, imgs, ai.OrbitSpeed, W, H, fps, outDur, ai.OrbitFront, ai.OrbitBack); } catch (Exception ex) { err = ex; } });
            th.SetApartmentState(ApartmentState.STA); th.IsBackground = true; th.Start();
            await Task.Run(() => th.Join(), ct);
            if (err != null) throw err;
        }
        if (ai.Reframe) (ai.ReframeX, ai.ReframeW) = ReframeExpr(an, W, H);
    }

    // ================================================================ ffmpeg graph
    /// Called before the crop. cur: current video label. dw×dh: current frame size.
    public static void Graph(List<string> g, ref string cur, AiFx ai, int inMask, int inBg, int inOF, int inOB, int dw, int dh, double fps, double outDur)
    {
        static string F(double v) => TimeFmt.F(v);
        static string Hex(string c) { try { var col = (Color)ColorConverter.ConvertFromString(c); return $"0x{col.R:X2}{col.G:X2}{col.B:X2}"; } catch { return "0x00B140"; } }
        bool bg = ai.Bg != "none" && (ai.Bg != "image" || inBg >= 0), orb = inOF >= 0 && inOB >= 0;
        int uses = (bg ? 1 : 0) + (ai.Glow ? 1 : 0) + (orb ? 1 : 0);
        if (uses == 0 || inMask < 0) return;
        var ml = Enumerable.Range(0, uses).Select(i => $"[aim{i}]").ToList();
        g.Add($"[{inMask}:v]format=gray,scale={dw}:{dh},setpts=PTS-STARTPTS" + (uses > 1 ? $",split={uses}" : "") + string.Concat(ml));
        int mi = 0;
        if (bg)
        {
            g.Add($"{cur}split[aio][aib]");
            string bgc = ai.Bg switch
            {
                "blur" => "[aib]gblur=sigma=26,eq=saturation=0.9[aibg]",
                "gray" => "[aib]hue=s=0,eq=contrast=1.06[aibg]",
                "dim" => "[aib]eq=brightness=-0.22:saturation=0.55,gblur=sigma=4[aibg]",
                "color" => $"[aib]drawbox=x=0:y=0:w=iw:h=ih:color={Hex(ai.BgColor)}@1:t=fill[aibg]",
                _ => $"[aib]nullsink;[{inBg}:v]scale={dw}:{dh}:force_original_aspect_ratio=increase,crop={dw}:{dh},setsar=1,format=yuv420p,trim=duration={F(outDur + 0.2)}[aibg]",
            };
            g.Add(bgc);
            g.Add($"[aio]{ml[mi++]}alphamerge[aifg]");
            g.Add($"[aibg][aifg]overlay=format=auto:shortest=1[vaibg]");
            cur = "[vaibg]";
        }
        if (ai.Glow)
        {
            // soft halo outside the person (blurred mask − mask)
            g.Add($"{ml[mi++]}split[agm1][agm2]");
            g.Add("[agm1]gblur=sigma=14[agmb]");
            g.Add("[agmb][agm2]blend=all_expr='clip((A-B)*3.2,0,255)'[ahalo]");
            g.Add($"color=c={Hex(ai.GlowColor)}:s={dw}x{dh}:r={F(fps)}:d={F(outDur + 0.2)},format=yuva420p[agc]");
            g.Add("[agc][ahalo]alphamerge[agca]");
            g.Add($"{cur}[agca]overlay=shortest=1[vglow]");
            cur = "[vglow]";
        }
        if (orb)
        {
            // images behind → person on top again → images in front
            g.Add($"{cur}split[aop0][aop1]");
            g.Add($"[aop1]{ml[mi++]}alphamerge[aopfg]");
            g.Add($"[{inOB}:v]setpts=PTS-STARTPTS,format=rgba[aob]");
            g.Add($"[{inOF}:v]setpts=PTS-STARTPTS,format=rgba[aof]");
            g.Add("[aop0][aob]overlay=eof_action=pass[aox1]");
            g.Add("[aox1][aopfg]overlay[aox2]");
            g.Add("[aox2][aof]overlay=eof_action=pass[vorb]");
            cur = "[vorb]";
        }
    }

    // ================================================================ orbiting images
    static List<AiService.TrackFrame> Smooth(List<AiService.TrackFrame> f, int r)
    {
        var res = new List<AiService.TrackFrame>(f.Count);
        for (int i = 0; i < f.Count; i++)
        {
            int a = Math.Max(0, i - r), b = Math.Min(f.Count - 1, i + r), n = 0;
            var s = new AiService.TrackFrame();
            for (int k = a; k <= b; k++)
            {
                var t = f[k]; if (t == null || t.area < 0.01) continue; n++;
                s.x0 += t.x0; s.y0 += t.y0; s.x1 += t.x1; s.y1 += t.y1; s.cx += t.cx; s.cy += t.cy; s.hx += t.hx; s.hy += t.hy; s.area += t.area;
            }
            if (n == 0) { res.Add(res.Count > 0 ? res[^1] : null); continue; }   // when lost, keep the last position
            s.x0 /= n; s.y0 /= n; s.x1 /= n; s.y1 /= n; s.cx /= n; s.cy /= n; s.hx /= n; s.hy /= n; s.area /= n;
            res.Add(s);
        }
        return res;
    }

    /// Images orbit on an ellipse around the person's body; the back half is drawn to a separate video (stays behind the person)
    static void RenderOrbit(AiService.Analysis an, List<string> paths, double speed, int W, int H, double fps, double outDur, string front, string back)
    {
        var imgs = paths.Select(p => OverlayRenderer.LoadImage(p)).Where(b => b != null).ToList();
        if (imgs.Count == 0) throw new Exception(Loc.T("ai.orbit_open_failed"));
        var tr = Smooth(an.Frames, (int)Math.Round(fps * 0.25));
        int n = Math.Max(1, (int)Math.Ceiling(outDur * fps));
        using var pf = Pipe(W, H, fps, front); using var pb = Pipe(W, H, fps, back);
        var buf = new byte[W * H * 4];
        double sz = Math.Min(W, H) * 0.17;
        for (int i = 0; i < n; i++)
        {
            var t = tr.Count == 0 ? null : tr[Math.Min(i, tr.Count - 1)];
            double cx = (t?.cx ?? 0.5) * W, cy = t != null ? ((t.y0 + t.y1) / 2 - 0.08 * (t.y1 - t.y0)) * H : H * 0.5;
            double bw = t != null ? (t.x1 - t.x0) * W : W * 0.4;
            double rx = Math.Clamp(bw * 0.62 + sz * 0.5, W * 0.22, W * 0.48), ry = rx * 0.26;
            double ang0 = i / fps * speed * Math.PI * 2;
            for (int layer = 0; layer < 2; layer++)
            {
                bool isFront = layer == 0;
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    // sort by depth (farthest first)
                    var items = imgs.Select((b, k) => (b, a: ang0 + Math.PI * 2 * k / imgs.Count)).OrderBy(x => Math.Sin(x.a)).ToList();
                    foreach (var (b, a) in items)
                    {
                        double depth = Math.Sin(a);   // + in front, − behind
                        if (isFront != depth >= 0) continue;
                        double s = sz * (0.78 + 0.32 * (depth + 1) / 2);
                        double ar = b.PixelWidth / (double)Math.Max(1, b.PixelHeight);
                        double w = ar >= 1 ? s : s * ar, h = ar >= 1 ? s / ar : s;
                        double x = cx + rx * Math.Cos(a) - w / 2, y = cy + ry * depth - h / 2;
                        var r = new Rect(x, y, w, h);
                        var sh = new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)); sh.Freeze();
                        dc.DrawRoundedRectangle(sh, null, new Rect(x + s * 0.03, y + s * 0.05, w, h), s * 0.08, s * 0.08);
                        dc.PushClip(new RectangleGeometry(r, s * 0.08, s * 0.08));
                        dc.PushOpacity(0.75 + 0.25 * (depth + 1) / 2);
                        dc.DrawImage(b, r);
                        dc.Pop(); dc.Pop();
                    }
                }
                var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.CopyPixels(buf, W * 4, 0);
                Unpremul(buf);
                (isFront ? pf : pb).Write(buf);
            }
        }
    }

    static void Unpremul(byte[] buf)
    {
        for (int j = 0; j < buf.Length; j += 4)
        {
            int al = buf[j + 3];
            if (al == 0 || al == 255) continue;
            buf[j] = (byte)Math.Min(255, buf[j] * 255 / al); buf[j + 1] = (byte)Math.Min(255, buf[j + 1] * 255 / al); buf[j + 2] = (byte)Math.Min(255, buf[j + 2] * 255 / al);
        }
    }

    sealed class FramePipe : IDisposable
    {
        readonly Process _p; readonly Stream _s; readonly Task<string> _err;
        public FramePipe(Process p) { _p = p; _s = p.StandardInput.BaseStream; _err = p.StandardError.ReadToEndAsync(); _ = p.StandardOutput.ReadToEndAsync(); }
        public void Write(byte[] b) => _s.Write(b, 0, b.Length);
        public void Dispose() { _s.Close(); _p.WaitForExit(); if (_p.ExitCode != 0) throw new Exception(Loc.F("ai.temp_video_failed", _err.Result)); _p.Dispose(); }
    }

    static FramePipe Pipe(int W, int H, double fps, string path)
    {
        var psi = new ProcessStartInfo(FF.FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var x in new[] { "-y", "-hide_banner", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{W}x{H}", "-r", TimeFmt.F(fps), "-i", "pipe:0", "-c:v", "ffv1", "-pix_fmt", "bgra", path }) psi.ArgumentList.Add(x);
        return new FramePipe(Process.Start(psi));
    }

    // ================================================================ smart crop
    /// Horizontal position of the 9:16 crop following the person (ffmpeg expression of t)
    static (string expr, int w) ReframeExpr(AiService.Analysis an, int W, int H)
    {
        int cw = Math.Max(2, (int)Math.Round(H * 9.0 / 16 / 2) * 2);
        if (cw >= W) return (null, 0);
        double fps = an.Fps > 0 ? an.Fps : 30;
        var tr = Smooth(an.Frames, (int)Math.Round(fps * 0.3));
        double step = tr.Count / fps > 60 ? 1.0 : 0.5;
        var pts = new List<(double t, double x)>();
        for (double t = 0; t <= tr.Count / fps + 1e-6; t += step)
        {
            var f = tr[Math.Min(tr.Count - 1, (int)(t * fps))];
            double cx = (f != null ? (f.x0 + f.x1) / 2 * 0.6 + f.hx * 0.4 : 0.5) * W;   // box center + head (so it doesn't drift when an arm is stretched out)
            pts.Add((t, Math.Clamp(cx - cw / 2.0, 0, W - cw)));
        }
        static string F(double v) => TimeFmt.F(Math.Round(v, 2));
        var sb = new StringBuilder();
        int close = 0;
        for (int i = 0; i < pts.Count - 1; i++)
        {
            var (t0, x0) = pts[i]; var (t1, x1) = pts[i + 1];
            sb.Append($"if(lt(t,{F(t1)}),{F(x0)}+({F(x1 - x0)})*(t-{F(t0)})/{F(t1 - t0)},");
            close++;
        }
        sb.Append(F(pts[^1].x)).Append(new string(')', close));
        return (sb.ToString(), cw);
    }
}
