using System.Globalization;

namespace VideoEditor;

public class Seg
{
    public double Start, End;
    // part-specific settings (null = the "whole video" setting is used)
    public double? Speed, Bright, Contrast, Sat, Gamma, Volume;
    public bool Mute;                    // the part's audio is off (independent of Volume: turning it back on restores the old level)
    public bool Reverse;                 // play reversed (in export)
    /// UX round 2: the part's look on the canvas (edge mode, scale, position, rotate, mirror); null = default. IMMUTABLE object: assign a new one when changing
    /// (undo copies share it). Main track output frame = first clip's size; a clip with a different aspect is placed by SegView.Fill or the project's edge setting.
    public SegView View;
    /// UX round 2: fade in / out of the part's audio (s, output time; 0 = none). Dropped on the cut side (With).
    public double AFadeIn, AFadeOut;
    /// UX round 2: pitch changes with speed too (false = "keep pitch", atempo; true = asetrate)
    public bool PitchShift;
    public Seg(double s, double e) { Start = s; End = e; }
    public double Len => End - Start;
    public Seg Clone() => (Seg)MemberwiseClone();
    /// Copy with a changed range; the cut side's audio fade in / out is dropped (split, ramp, window)
    public Seg With(double s, double e)
    {
        var c = Clone(); c.Start = s; c.End = e;
        if (s > Start + 1e-6) c.AFadeIn = 0;
        if (e < End - 1e-6) c.AFadeOut = 0;
        return c;
    }
    public bool HasOverride => Speed.HasValue || Bright.HasValue || Contrast.HasValue || Sat.HasValue || Gamma.HasValue || Volume.HasValue || Mute;
    public void ClearOverride() { Speed = Bright = Contrast = Sat = Gamma = Volume = null; Mute = false; }
    public Look Eff(Look g) => new()
    {
        Bright = Bright ?? g.Bright, Contrast = Contrast ?? g.Contrast, Sat = Sat ?? g.Sat,
        Gamma = Gamma ?? g.Gamma, Speed = Speed ?? g.Speed, Volume = Mute ? 0 : Volume ?? g.Volume,
    };
}

/// UX round 2: the look of a main-track part (clip) on the canvas. Edge mode + scale + position + 90° rotation + mirroring.
/// Treated as IMMUTABLE (Seg.Clone / undo copies share the same object): changing code takes Copy() and assigns the new one.
public sealed class SegView
{
    /// null = project edge setting (ProjectFile.Fill); "crop" fill (overflow cut), "black" fit (black edges), "blur" fit (blurred edges)
    public string Fill;
    /// Scale: 1 = size fitted per edge mode (0.1–5)
    public double Zoom = 1;
    /// Center offset: as a fraction of the output frame width / height (0 = centered; 0.5 = half a frame right / down)
    public double X, Y;
    /// Clockwise 0, 90, 180, 270
    public int Rot;
    public bool FlipH, FlipV;
    /// DD1: free angle (degrees, clockwise, −180…180): after Rot and mirroring, rotates around the center of the visible region (preview
    /// RotateTransform, export ffmpeg rotate). Rot changes the box aspect, Angle does not (CapCut's rotate handle).
    public double Angle;
    /// DD1: crop from the clip image: fraction of the rotated / mirrored image's width (L, R) and height (T, B) (0 = none).
    /// The remaining area stays in place in the frame (scale / position relative to the uncropped image). ClipFrame.CropOf clamps.
    public double CropL, CropT, CropR, CropB;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasCrop => CropL + CropT + CropR + CropB > 1e-6;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsPlain => Fill == null && Math.Abs(Zoom - 1) < 1e-6 && Math.Abs(X) < 1e-6 && Math.Abs(Y) < 1e-6 && NormRot(Rot) == 0 && !FlipH && !FlipV
        && Math.Abs(Angle) < 1e-6 && !HasCrop;
    public SegView Copy() => (SegView)MemberwiseClone();
    public static int NormRot(int r) => ((r % 360) + 360) % 360 / 90 * 90;
    /// Normalizes the angle into (−180, 180]
    public static double NormAngle(double a) { a = ((a + 180) % 360 + 360) % 360 - 180; return Math.Abs(a + 180) < 1e-9 ? 180 : a; }
    /// null if null or default (so it is not written to the project file)
    public static SegView OrNull(SegView v) => v == null || v.IsPlain ? null : v;
}

/// UX round 2: placement of a main-track clip in the output frame (SHARED by export FF.BuildExport, transition frames, preview and cutline-cli).
/// Output frame W×H = first clip's size. The clip is rotated / mirrored first, then scaled per edge mode:
/// crop = fills the frame (overflow cut), black / blur = fully visible (empty edges black or a blurred enlarged copy of the clip).
/// Without an explicit choice: a clip with the same aspect (6%) fills (as before), a different aspect uses the project's edge setting (default blurred).
public static class ClipFrame
{
    public const string DefaultFill = "blur";
    static string N(double d) => d.ToString("0.######", CultureInfo.InvariantCulture);

    public static string NormFill(string f) => f is "crop" or "black" or "blur" ? f : null;

    public static bool NearAspect(double sw, double sh, double W, double H) =>
        sw > 0 && sh > 0 && W > 0 && H > 0 && Math.Abs(sw / sh / (W / H) - 1) < 0.06;

    /// Effective edge mode: the part's own choice, else "crop" (same / close aspect), else the project's setting (else "blur")
    public static string Mode(SegView v, string projFill, double sw, double sh, double W, double H)
    {
        if (NormFill(v?.Fill) is { } f) return f;
        int r = SegView.NormRot(v?.Rot ?? 0);
        if (r is 90 or 270) (sw, sh) = (sh, sw);
        if (NearAspect(sw, sh, W, H)) return "crop";
        return NormFill(projFill) ?? DefaultFill;
    }

    /// Does the clip sit in this frame as is (same size, default look)
    public static bool Identity(SegView v, double sw, double sh, double W, double H) =>
        (v == null || v.IsPlain) && Math.Abs(sw - W) < 0.5 && Math.Abs(sh - H) < 0.5;

    /// Rectangle of the rotated clip in the output frame (pixels; even size / even corner). x, y can be negative or the size larger than the frame.
    public static (int x, int y, int w, int h) Rect(double sw, double sh, double W, double H, SegView v, string mode)
    {
        int r = SegView.NormRot(v?.Rot ?? 0);
        if (r is 90 or 270) (sw, sh) = (sh, sw);
        if (sw <= 0 || sh <= 0) return (0, 0, (int)W, (int)H);
        double z = Math.Clamp(v?.Zoom ?? 1, 0.1, 5);
        double s = (mode == "crop" ? Math.Max(W / sw, H / sh) : Math.Min(W / sw, H / sh)) * z;
        int Ev(double x) => Math.Max(2, (int)Math.Round(x / 2) * 2);
        int fw = Ev(sw * s), fh = Ev(sh * s);
        // if it fits exactly, leave no rounding margin (1–2 px strip)
        if (Math.Abs(fw - W) <= 2 && Math.Abs(z - 1) < 1e-6) fw = (int)W;
        if (Math.Abs(fh - H) <= 2 && Math.Abs(z - 1) < 1e-6) fh = (int)H;
        int x = (int)Math.Round(((W - fw) / 2 + (v?.X ?? 0) * W) / 2) * 2;
        int y = (int)Math.Round(((H - fh) / 2 + (v?.Y ?? 0) * H) / 2) * 2;
        return (x, y, fw, fh);
    }

    /// DD1: crop fractions (left, top, right, bottom), clamped: each 0–0.95, at least 5% remains
    public static (double l, double t, double r, double b) CropOf(SegView v)
    {
        if (v == null || !v.HasCrop) return (0, 0, 0, 0);
        double l = Math.Clamp(v.CropL, 0, 0.95), t = Math.Clamp(v.CropT, 0, 0.95);
        double r = Math.Clamp(v.CropR, 0, 0.95 - l), b = Math.Clamp(v.CropB, 0, 0.95 - t);
        return (l, t, r, b);
    }

    /// DD1: visible region (after crop) in the output frame (pixels; even size, even corner). Same as Rect without crop.
    public static (int x, int y, int w, int h) VisRect(double sw, double sh, double W, double H, SegView v, string mode)
    {
        var (x, y, fw, fh) = Rect(sw, sh, W, H, v, mode);
        var (l, t, r, b) = CropOf(v);
        if (l + t + r + b < 1e-6) return (x, y, fw, fh);
        int Ev(double q) => Math.Max(2, (int)Math.Round(q / 2) * 2);
        int vx = x + (int)Math.Round(fw * l / 2) * 2, vy = y + (int)Math.Round(fh * t / 2) * 2;
        return (vx, vy, Ev(fw * (1 - l - r)), Ev(fh * (1 - t - b)));
    }

    /// Bounding box size of the free-angle region (even pixels; ffmpeg rotate ow / oh)
    public static (int w, int h) RotatedSize(int w, int h, double deg)
    {
        double a = deg * Math.PI / 180, c = Math.Abs(Math.Cos(a)), s = Math.Abs(Math.Sin(a));
        int Ev(double q) => Math.Max(2, (int)Math.Ceiling(q / 2 - 1e-6) * 2);
        return (Ev(w * c + h * s), Ev(w * s + h * c));
    }

    /// ffmpeg filter graph: inL → outL (places the clip in the W×H frame). pre: filters prepended (fps / format). uid: label prefix.
    public static string Graph(string inL, string outL, double sw, double sh, int W, int H, SegView v, string projFill, string pre, string uid)
    {
        var f = new List<string>();
        if (!string.IsNullOrEmpty(pre)) f.Add(pre);
        int r = SegView.NormRot(v?.Rot ?? 0);
        if (r == 90) f.Add("transpose=1"); else if (r == 270) f.Add("transpose=2"); else if (r == 180) { f.Add("hflip"); f.Add("vflip"); }
        if (v?.FlipH == true) f.Add("hflip");
        if (v?.FlipV == true) f.Add("vflip");
        string mode = Mode(v, projFill, sw, sh, W, H);
        var (x, y, fw, fh) = Rect(sw, sh, W, H, v, mode);
        string head = inL + (f.Count > 0 ? string.Join(",", f) + "," : "");
        double ang = SegView.NormAngle(v?.Angle ?? 0);
        bool angled = Math.Abs(ang) > 0.01;
        if (v != null && (v.HasCrop || angled))
        {
            // DD1: cropped and / or free-angle clip: background (blur: from the whole image; fill / black: black) + the visible region
            // (crop → scale → rotate, transparent corners) overlaid at its center. Preview (Clips.ApplyClipFrame) uses the same math.
            var (l, t, cr, cb) = CropOf(v);
            var (vx, vy, vw, vh) = VisRect(sw, sh, W, H, v, mode);
            var fg = new List<string>();
            if (l + t + cr + cb > 1e-6) fg.Add($"crop=w=iw*{N(1 - l - cr)}:h=ih*{N(1 - t - cb)}:x=iw*{N(l)}:y=ih*{N(t)}");
            fg.Add($"scale={vw}:{vh}");
            fg.Add("setsar=1");
            int ow = vw, oh = vh;
            if (angled)
            {
                (ow, oh) = RotatedSize(vw, vh, ang);
                fg.Add($"format=rgba,rotate=a={N(ang * Math.PI / 180)}:ow={ow}:oh={oh}:c=none");
            }
            int ox = (int)Math.Round(vx + vw / 2.0 - ow / 2.0), oy = (int)Math.Round(vy + vh / 2.0 - oh / 2.0);
            string bg2 = mode == "blur"
                ? $"scale={W}:{H}:force_original_aspect_ratio=increase,crop={W}:{H},boxblur={Math.Clamp(Math.Min(W, H) / 40, 4, 40)}:2,eq=brightness=-0.05"
                : $"scale={W}:{H}:force_original_aspect_ratio=increase,crop={W}:{H},drawbox=c=black:t=fill";
            return $"{head}split=2[{uid}a][{uid}b];[{uid}a]{bg2},setsar=1[{uid}g];[{uid}b]{string.Join(",", fg)}[{uid}f];[{uid}g][{uid}f]overlay={ox}:{oy},setsar=1{outL}";
        }
        if (fw == W && fh == H && x == 0 && y == 0) return $"{head}scale={W}:{H},setsar=1{outL}";
        bool inside = x >= 0 && y >= 0 && x + fw <= W && y + fh <= H, covers = x <= 0 && y <= 0 && x + fw >= W && y + fh >= H;
        if (covers) return $"{head}scale={fw}:{fh},crop={W}:{H}:{-x}:{-y},setsar=1{outL}";
        if (inside && mode != "blur") return $"{head}scale={fw}:{fh},pad={W}:{H}:{x}:{y}:black,setsar=1{outL}";
        string bg = mode == "blur"
            ? $"scale={W}:{H}:force_original_aspect_ratio=increase,crop={W}:{H},boxblur={Math.Clamp(Math.Min(W, H) / 40, 4, 40)}:2,eq=brightness=-0.05"
            : $"scale={W}:{H}:force_original_aspect_ratio=increase,crop={W}:{H},drawbox=c=black:t=fill";
        return $"{head}split=2[{uid}a][{uid}b];[{uid}a]{bg},setsar=1[{uid}g];[{uid}b]scale={fw}:{fh},setsar=1[{uid}f];[{uid}g][{uid}f]overlay={x}:{y},setsar=1{outL}";
    }
}

/// Settings that can apply to both the whole video and a part
public class Look
{
    public double Bright = 0, Contrast = 1, Sat = 1, Gamma = 1, Speed = 1, Volume = 1;
    public bool HasEq => Math.Abs(Bright) > 1e-3 || Math.Abs(Contrast - 1) > 1e-3 || Math.Abs(Sat - 1) > 1e-3 || Math.Abs(Gamma - 1) > 1e-3;
    public bool Same(Look o) => o != null && Bright == o.Bright && Contrast == o.Contrast && Sat == o.Sat && Gamma == o.Gamma && Speed == o.Speed && Volume == o.Volume;
}

public enum LoopMode { Off, Range, Transition }

public static class TimeFmt
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Fmt(double t)
    {
        if (double.IsNaN(t) || t < 0) t = 0;
        long cs = (long)Math.Round(t * 100);
        long h = cs / 360000, m = cs / 6000 % 60, s = cs / 100 % 60, c = cs % 100;
        return h > 0 ? $"{h}:{m:00}:{s:00}.{c:00}" : $"{m:00}:{s:00}.{c:00}";
    }

    public static string Tick(double t, double step)
    {
        long ms = (long)Math.Round(t * 1000);
        long h = ms / 3600000, m = ms / 60000 % 60, s = ms / 1000 % 60, f = ms % 1000;
        string b = h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
        if (step < 0.1) return b + "." + (f / 10).ToString("00");
        if (step < 1) return b + "." + (f / 100).ToString("0");
        return b;
    }

    /// Converts inputs like "75.5", "1:15.5", "0:01:15,5" to seconds
    public static bool TryParse(string txt, out double sec)
    {
        sec = 0;
        if (string.IsNullOrWhiteSpace(txt)) return false;
        var parts = txt.Trim().Replace(',', '.').Split(':');
        double acc = 0;
        foreach (var p in parts)
        {
            if (!double.TryParse(p.Trim(), NumberStyles.Float, Inv, out var v) || v < 0) return false;
            acc = acc * 60 + v;
        }
        sec = acc;
        return true;
    }

    public static string F(double v) => v.ToString("0.######", Inv);

    public static string Size(long bytes)
    {
        if (bytes > 1L << 30) return (bytes / (double)(1L << 30)).ToString("0.00", Inv) + " GB";
        if (bytes > 1L << 20) return (bytes / (double)(1L << 20)).ToString("0.0", Inv) + " MB";
        return (bytes / 1024.0).ToString("0", Inv) + " KB";
    }
}

public static class SegOps
{
    const double Eps = 1e-4;

    public static List<Seg> Clone(List<Seg> s) => s.Select(x => x.Clone()).ToList();

    public static int IndexAt(List<Seg> segs, double t)
    {
        for (int i = 0; i < segs.Count; i++)
            if (t >= segs[i].Start - Eps && t < segs[i].End - Eps) return i;
        return -1;
    }

    public static double Total(List<Seg> segs) => segs.Sum(s => s.Len);

    /// Speed limit: the same for main-track part, whole video and video layer (preview player, export, cutline-cli)
    public const double MinSpeed = 0.1, MaxSpeed = 10;
    public static double ClampSpeed(double v) => Math.Clamp(v, MinSpeed, MaxSpeed);

    static double Sp(Seg s, Look g) => Math.Clamp(s.Speed ?? g?.Speed ?? 1, MinSpeed, MaxSpeed);
    /// Effective speed of a part (the whole video's if the part has none)
    public static double SpeedOf(Seg s, Look g) => Sp(s, g);
    public static double OutTotal(List<Seg> segs, Look g) => segs.Sum(s => s.Len / Sp(s, g));

    /// Converts output time to source time. preferNext: exactly where two parts meet, the start of the next part
    /// (for the start of something), otherwise the end of the previous part (for an end).
    public static double SrcTime(List<Seg> segs, double o, Look g, bool preferNext)
    {
        double acc = 0;
        for (int i = 0; i < segs.Count; i++)
        {
            var s = segs[i];
            double ol = s.Len / Sp(s, g);
            bool inside = preferNext ? o < acc + ol - 1e-9 : o <= acc + ol + 1e-9;
            if (inside) return s.Start + Math.Clamp(o - acc, 0, ol) * Sp(s, g);
            acc += ol;
        }
        return segs.Count > 0 ? segs[^1].End : 0;
    }

    /// Converts source time to output time (dropped parts and part speeds accounted for)
    public static double OutTime(List<Seg> segs, double t, Look g)
    {
        double acc = 0;
        foreach (var s in segs)
        {
            if (t >= s.End) acc += s.Len / Sp(s, g);
            else { if (t > s.Start) acc += (t - s.Start) / Sp(s, g); break; }
        }
        return acc;
    }

    public static double SrcTime(List<Seg> segs, double o, Look g)
    {
        double acc = 0;
        foreach (var s in segs)
        {
            double ol = s.Len / Sp(s, g);
            if (o <= acc + ol) return s.Start + Math.Max(0, o - acc) * Sp(s, g);
            acc += ol;
        }
        return segs.Count > 0 ? segs[^1].End : 0;
    }

    /// Converts source time to output time (dropped parts subtracted)
    public static double OutTime(List<Seg> segs, double t)
    {
        double acc = 0;
        foreach (var s in segs)
        {
            if (t >= s.End) acc += s.Len;
            else { if (t > s.Start) acc += t - s.Start; break; }
        }
        return acc;
    }

    /// Converts output time to source time
    public static double SrcTime(List<Seg> segs, double o)
    {
        double acc = 0;
        foreach (var s in segs)
        {
            if (o <= acc + s.Len) return s.Start + Math.Max(0, o - acc);
            acc += s.Len;
        }
        return segs.Count > 0 ? segs[^1].End : 0;
    }

    public static bool Split(List<Seg> segs, double t, double minLen, out int rightIndex)
    {
        rightIndex = -1;
        int i = IndexAt(segs, t);
        if (i < 0) return false;
        var s = segs[i];
        if (t - s.Start < minLen || s.End - t < minLen) return false;
        segs[i] = s.With(s.Start, t);
        segs.Insert(i + 1, s.With(t, s.End));
        rightIndex = i + 1;
        return true;
    }

    public static List<Seg> Keep(List<Seg> segs, double a, double b)
    {
        var r = new List<Seg>();
        foreach (var s in segs)
        {
            double st = Math.Max(s.Start, a), en = Math.Min(s.End, b);
            if (en - st > Eps) r.Add(s.With(st, en));
        }
        return r;
    }

    public static List<Seg> Remove(List<Seg> segs, double a, double b)
    {
        var r = new List<Seg>();
        foreach (var s in segs)
        {
            if (s.End <= a || s.Start >= b) { r.Add(s.Clone()); continue; }
            if (a - s.Start > Eps) r.Add(s.With(s.Start, a));
            if (s.End - b > Eps) r.Add(s.With(b, s.End));
        }
        return r;
    }

    public static IEnumerable<(double a, double b)> Gaps(List<Seg> segs, double dur)
    {
        double prev = 0;
        foreach (var s in segs)
        {
            if (s.Start > prev + Eps) yield return (prev, s.Start);
            prev = Math.Max(prev, s.End);
        }
        if (dur > prev + Eps) yield return (prev, dur);
    }
}

/// One of the videos joined end to end; Off = its start on the combined timeline
public class ClipRef
{
    public string Path;
    public MediaInfo Info;
    public double Off;
    // scene transition into this clip (from the previous clip); unused on the first clip
    public string TransKind = "none";
    public double TransDur = 0.8;
    public double Dur => Info?.Duration ?? 0;
    public double End => Off + Dur;
    // timeline visuals (preview)
    public List<System.Windows.Media.Imaging.BitmapSource> Thumbs;
    public double ThumbInterval = 1;
    public float[] Peaks;
}

/// The music's place in the edit (IP8, nle-21; SHARED by app, export and cutline-cli). off = Mp3Offset (positive: starts at that second of the video,
/// negative: from that second of the song), inn = Mp3In (extra skipped), len = Mp3Len (duration measured from the off moment; 0 = unlimited).
/// At output second o the song's SongAt(o) second plays; visible range [Start, End).
public static class MusicClip
{
    public static double Start(double off) => Math.Max(0, off);
    /// Total seconds skipped from the song (song second playing at the visible start)
    public static double Skip(double off, double inn) => Math.Max(0, -off) + Math.Max(0, inn);
    public static double SongAt(double o, double off, double inn) => o - off + Math.Max(0, inn);
    /// Visible end (output s): off + len if trimmed; otherwise total when looping, else the end of the song
    public static double End(double off, double inn, double len, double songDur, bool loop, double total)
    {
        double e = len > 0 ? off + len : loop || songDur <= 0 ? total : off - Math.Max(0, inn) + songDur;
        return Math.Min(total, e);
    }
}

public class EditState
{
    public List<ClipRef> Clips;          // if 2+ videos are joined; null = single video
    public List<Seg> Segs = new();
    public double Bright = 0, Contrast = 1, Sat = 1, Gamma = 1;
    public int Rotate;
    public bool FlipH, FlipV;
    public double FadeIn, FadeOut, Speed = 1, Volume = 1;
    public bool Mute;
    public string Mp3;
    public double Mp3Vol = 1, Mp3Offset;
    public double Mp3In, Mp3Len;          // trim (same meaning as ProjectFile; MusicClip)
    public bool Mp3Loop;
    public double Mp3Dur;                 // song duration (for the fade out; 0 = unknown → end of the video)
    public double Mp3FadeIn, Mp3FadeOut;  // UX round 2: music fade in / out (s; from the music's visible start / end)
    public string Fill;                   // UX round 2: edge mode of clips with a different aspect (ProjectFile.Fill; ClipFrame)
    public List<OverlayRender> Overlays = new();
    public string FxKey = "none";
    public double FxK = 1;
    public int LayerCount;
    public int CropX, CropY, CropW, CropH;   // framing crop (in the rotated frame; W=0 = none)
    public int CanvasW, CanvasH, CanvasX, CanvasY;   // canvas with edges (IP7): video (after framing) placed at (CanvasX, CanvasY) in a CanvasW×CanvasH canvas; W=0 = none
    public string CanvasBg;                  // "black" | "blur"
    public List<TransRender> Trans = new();    // prepared transition videos (Transitions.PrepareForExport)
    public string SubList;              // ffconcat list of subtitle images (burned into the video)
    // audio tools
    public bool Denoise, Normalize, Duck;
    // image: LUT (.cube) and stabilization (vidstab; StabTrf = ready analysis, StabDetect = analysis pass)
    public string Lut;
    public bool Stabilize, StabDetect;
    public string StabTrf;
    public AiFx Ai;                      // person mask effects (in export)
    public int SubY;                    // top edge of the subtitle strip in the video
    public double TShift;               // Window: the window's start in the whole edit (for expressions tied to the whole edit's time; smart crop)

    public bool HasEq => Math.Abs(Bright) > 1e-3 || Math.Abs(Contrast - 1) > 1e-3 || Math.Abs(Sat - 1) > 1e-3 || Math.Abs(Gamma - 1) > 1e-3;
    public Look G => new() { Bright = Bright, Contrast = Contrast, Sat = Sat, Gamma = Gamma, Speed = Speed, Volume = Volume };
    public EditState Clone() { var c = (EditState)MemberwiseClone(); c.Ai = Ai?.Clone(); return c; }

    /// The [o0, o1) output range of the edit as a separate edit (frame capture, range preview; consistency-17/19). Parts are cut in the source
    /// (from the source end for reversed parts), layers / transitions / music shift to the window start; a layer running at the window start has no in
    /// animation, one running at the end no out animation. The subtitle list (SubList) must be redrawn by the caller with the window's parts.
    /// Things computed on the whole edit are not applied in the window: opening / closing fades, stabilization, AI mask effects.
    public EditState Window(double o0, double o1)
    {
        var e = Clone();
        var g = G;
        e.Segs = new();
        double acc = 0;
        foreach (var s in Segs)
        {
            double sp = SegOps.SpeedOf(s, g), ol = s.Len / sp;
            double x0 = Math.Max(o0, acc), x1 = Math.Min(o1, acc + ol);
            if (x1 - x0 > 1e-6)
            {
                double u0 = (x0 - acc) * sp, u1 = (x1 - acc) * sp;
                e.Segs.Add(s.Reverse ? s.With(s.End - u1, s.End - u0) : s.With(s.Start + u0, s.Start + u1));
            }
            acc += ol;
        }
        double len = SegOps.OutTotal(e.Segs, g);
        e.Overlays = new();
        foreach (var ov in Overlays ?? new())
        {
            double st = ov.Start - o0, en = ov.End - o0;
            if (en <= 1e-4 || st >= len) continue;
            var c = ov.Clone();
            if (st < 0)
            {
                // started before the window: start at the window start, video source and keyframes stay in place in the content
                if (c.IsVideo) c.SrcIn += -st * (c.Speed > 0 ? c.Speed : 1);
                if (c.Keys != null) foreach (var k in c.Keys) k.T += st;
                c.AnimIn = false;
                st = 0;
            }
            if (en > len + 1e-4) c.AnimOut = false;
            c.Start = st; c.End = en;
            e.Overlays.Add(c);
        }
        e.Trans = (Trans ?? new()).Where(t => t.Start - o0 + t.Dur > 0 && t.Start - o0 < len).Select(t => new TransRender { Video = t.Video, Start = t.Start - o0, Dur = t.Dur }).ToList();
        if (Mp3Offset - o0 < 0) e.Mp3FadeIn = 0;   // window starts in the middle of the music
        e.Mp3Offset = Mp3Offset - o0;   // Mp3In / Mp3Len do not change with the shift (Mp3Len is measured from the Mp3Offset moment)
        e.FadeIn = e.FadeOut = 0;
        e.Stabilize = false; e.StabTrf = null; e.StabDetect = false;
        // the AI mask lives in the whole edit's time: no mask effects in the window; smart 9:16 crop (canvas size and person-tracking x) is kept
        if (e.Ai != null && e.Ai.ReframeX == null) e.Ai = null;
        else if (e.Ai != null) { e.Ai.Bg = "none"; e.Ai.Glow = false; e.Ai.Orbit = new(); e.Ai.OrbitFront = e.Ai.OrbitBack = null; }
        e.TShift = TShift + o0;
        e.SubList = null;
        return e;
    }
    public bool HasTransitions => Clips != null && Clips.Skip(1).Any(c => !Transitions.IsNone(c.TransKind));
    public bool HasVisualChanges => HasTransitions || (FxKey != "none" && FxK > 0.001) || Segs.Any(x => x.HasOverride) || HasEq || Rotate != 0 || FlipH || FlipV || FadeIn > 0 || FadeOut > 0 || Math.Abs(Speed - 1) > 1e-3 || LayerCount > 0 || SubList != null || CropW > 0 || CanvasW > 0 || Stabilize || (Ai?.Any ?? false) || !string.IsNullOrEmpty(Lut) || Segs.Any(x => x.Reverse);
    public bool HasAudioChanges => Math.Abs(Volume - 1) > 1e-3 || Mp3 != null || Denoise || Normalize;
}

public class ExportOpts
{
    public string Format = "mp4";   // mp4 mkv mov mp3
    public string Codec = "h264";   // h264 hevc av1
    public bool Gpu = true;
    public int Cq = 20;
    public int Height;              // 0 = original
    public double Fps;              // 0 = original
    public int AudioKbps = 192;
    public bool Copy;
    public double Mbps;                 // 0 = automatic (CQ)
    public double Upscale = 1;          // AI upscale factor
    public string UpModel = "anim";     // only "anim" (DD3: large "real" model removed; "real" in old settings is read but ignored)
    public double InterpFps;            // AI target frame rate (0 = off, RIFE)
    public bool Ai => Upscale > 1.001 || InterpFps > 0;
    public ExportOpts Clone() => (ExportOpts)MemberwiseClone();
}
