using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VideoEditor;

/// One subtitle line. Times are seconds of the SOURCE video (they adapt automatically when cuts and speed change).
public class SubCue : System.ComponentModel.INotifyPropertyChanged
{
    double _s, _e; string _t = "";
    public double Start { get => _s; set { _s = value; Notify(nameof(Start)); Notify(nameof(TimeLabel)); } }
    public double End { get => _e; set { _e = value; Notify(nameof(End)); Notify(nameof(TimeLabel)); } }
    public string Text { get => _t; set { _t = value ?? ""; Notify(nameof(Text)); } }
    public bool Italic { get; set; }
    public string TimeLabel => TimeFmt.Fmt(Start) + "  →  " + TimeFmt.Fmt(End);
    public string OneLine => string.Join("  ", (Text ?? "").Split('\n'));
    public SubCue Clone() { var c = (SubCue)MemberwiseClone(); c.PropertyChanged = null; return c; }
    public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
    void Notify(string n) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(n));
}

public class SubStyle
{
    public const string DefaultName = "Classic";
    string _name = DefaultName;
    /// Preset id (Classic, Netflix, Boxed, Yellow, Social, Cinema, Neon, Minimal) or Custom. Old Kesit names are converted when read.
    public string Name { get => _name; set => _name = NormalizeName(value); }

    // legacy: preset names stored by Kesit in project and style files
    static readonly Dictionary<string, string> LegacyNames = new()
    {
        ["Klasik"] = "Classic", ["Kutulu"] = "Boxed", ["Sar\u0131"] = "Yellow", ["Sosyal"] = "Social", ["Sinema"] = "Cinema", ["\u00d6zel"] = "Custom",
    };
    public static string NormalizeName(string n) => n != null && LegacyNames.TryGetValue(n, out var e) ? e : n;
    public string Font = "Segoe UI Semibold";
    public double Size = 54;                 // size at 1080 px height
    public Color Fill = Colors.White, OutlineColor = Colors.Black, BoxColor = Colors.Black;
    public double Outline = 3.5;             // outline thickness (px at 1080)
    public double BoxOpacity = 0.6;
    public bool Bold, Shadow = true, Box, Upper;
    public string Pos = "bottom";            // bottom | middle | top
    public double Margin = 0.06;             // distance from the edge (fraction of height)
    public double MaxW = 0.86;               // line width limit (fraction of width)
    public SubStyle Clone() => (SubStyle)MemberwiseClone();

    // preset ids are stored in project / style files: never rename them
    public static readonly SubStyle[] Presets =
    {
        new() { Name = "Classic" },
        new() { Name = "Netflix", Font = "Segoe UI", Size = 50, Outline = 1.6, Shadow = true },
        new() { Name = "Boxed", Font = "Segoe UI Semibold", Size = 48, Outline = 0, Shadow = false, Box = true, BoxOpacity = 0.62 },
        new() { Name = "Yellow", Font = "Arial", Size = 54, Bold = true, Fill = Color.FromRgb(0xFF, 0xE0, 0x3D), Outline = 3.2 },
        new() { Name = "Social", Font = "Segoe UI Black", Size = 72, Upper = true, Outline = 6, Margin = 0.22, MaxW = 0.8, Shadow = true },
        new() { Name = "Cinema", Font = "Georgia", Size = 46, Outline = 1.2, Shadow = true, Margin = 0.05, Fill = Color.FromRgb(0xF4, 0xF1, 0xE8) },
        new() { Name = "Neon", Font = "Bahnschrift", Size = 58, Bold = true, Fill = Color.FromRgb(0x7B, 0xF7, 0xFF), OutlineColor = Color.FromRgb(0x2A, 0x10, 0x6A), Outline = 4, Shadow = false },
        new() { Name = "Minimal", Font = "Segoe UI", Size = 42, Outline = 0, Shadow = true, Box = false },
    };

    /// Internal name of a style that matches no preset (written to project / style files; do not change)
    public const string CustomName = "Custom";

    /// Display name of a style. Ids (Classic, Boxed, Yellow…) never change because project files and cutline-cli use them.
    public static string DisplayName(string name) => name switch
    {
        "Classic" => Loc.T("subs.style.classic"),
        "Boxed" => Loc.T("subs.style.boxed"),
        "Yellow" => Loc.T("subs.style.yellow"),
        "Social" => Loc.T("subs.style.social"),
        "Cinema" => Loc.T("subs.style.cinema"),
        CustomName => Loc.T("subs.style.custom"),
        _ => name,   // Netflix, Neon, Minimal: same in both languages
    };

    public bool SameLook(SubStyle o) =>
        Font == o.Font && Size == o.Size && Fill == o.Fill && OutlineColor == o.OutlineColor && BoxColor == o.BoxColor &&
        Outline == o.Outline && BoxOpacity == o.BoxOpacity && Bold == o.Bold && Shadow == o.Shadow && Box == o.Box &&
        Upper == o.Upper && Pos == o.Pos && Margin == o.Margin && MaxW == o.MaxW;
}

public static class SubIO
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static readonly string[] Ext = { ".srt", ".vtt", ".ass", ".ssa" };
    public static bool IsSub(string p) => Ext.Contains(Path.GetExtension(p).ToLowerInvariant());

    /// Falls back to the Turkish Windows code page (1254) if the file is not valid UTF-8
    public static string ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'); }
        catch
        {
            try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); return Encoding.GetEncoding(1254).GetString(bytes); }
            catch { return Encoding.Latin1.GetString(bytes); }
        }
    }

    public static List<SubCue> Load(string path)
    {
        var txt = ReadText(path).Replace("\r\n", "\n").Replace('\r', '\n');
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var list = ext is ".ass" or ".ssa" ? ParseAss(txt) : ParseSrtVtt(txt);
        list = list.Where(c => c.End > c.Start && !string.IsNullOrWhiteSpace(c.Text)).OrderBy(c => c.Start).ToList();
        return list;
    }

    static readonly Regex TimeRx = new(@"^\s*((?:\d+:)?\d{1,2}:\d{1,2}(?:[.,]\d+)?)\s*-->\s*((?:\d+:)?\d{1,2}:\d{1,2}(?:[.,]\d+)?)", RegexOptions.Compiled);

    static bool ParseTime(string s, out double t)
    {
        t = 0;
        var parts = s.Trim().Replace(',', '.').Split(':');
        foreach (var p in parts)
        {
            if (!double.TryParse(p, NumberStyles.Float, Inv, out var v)) return false;
            t = t * 60 + v;
        }
        return true;
    }

    static List<SubCue> ParseSrtVtt(string txt)
    {
        var list = new List<SubCue>();
        var lines = txt.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var m = TimeRx.Match(lines[i]);
            if (!m.Success) continue;
            if (!ParseTime(m.Groups[1].Value, out var a) || !ParseTime(m.Groups[2].Value, out var b)) continue;
            var sb = new List<string>();
            int j = i + 1;
            for (; j < lines.Length && lines[j].Trim().Length > 0; j++)
            {
                if (TimeRx.IsMatch(lines[j])) break;
                sb.Add(lines[j]);
            }
            // in SRT, don't let the next cue's number leak into the text
            if (j < lines.Length && TimeRx.IsMatch(lines[j]) && sb.Count > 0 && int.TryParse(sb[^1].Trim(), out _)) sb.RemoveAt(sb.Count - 1);
            var raw = string.Join("\n", sb);
            list.Add(new SubCue { Start = a, End = b, Italic = Regex.IsMatch(raw, @"<i>|\{\\i1\}", RegexOptions.IgnoreCase), Text = Clean(raw) });
            i = j - 1;
        }
        return list;
    }

    static List<SubCue> ParseAss(string txt)
    {
        var list = new List<SubCue>();
        foreach (var line in txt.Split('\n'))
        {
            if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Substring(9).Split(',', 10);
            if (parts.Length < 10) continue;
            if (!ParseTime(parts[1], out var a) || !ParseTime(parts[2], out var b)) continue;
            var raw = parts[9].Replace("\\N", "\n").Replace("\\n", "\n").Replace("\\h", " ");
            list.Add(new SubCue { Start = a, End = b, Italic = raw.Contains("\\i1"), Text = Clean(raw) });
        }
        return list;
    }

    public static string Clean(string s)
    {
        s = Regex.Replace(s ?? "", @"\{[^}]*\}", "");
        s = Regex.Replace(s, @"<[^>]*>", "");
        s = s.Replace("&nbsp;", " ").Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"");
        var lines = s.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
        return string.Join("\n", lines);
    }

    static string SrtTime(double t)
    {
        long ms = (long)Math.Round(Math.Max(0, t) * 1000);
        return $"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00},{ms % 1000:000}";
    }

    public static void SaveSrt(string path, IEnumerable<(double a, double b, SubCue c)> items)
    {
        var sb = new StringBuilder();
        int n = 1;
        foreach (var (a, b, c) in items)
        {
            sb.Append(n++).Append('\n');
            sb.Append(SrtTime(a)).Append(" --> ").Append(SrtTime(b)).Append('\n');
            sb.Append(c.Italic ? "<i>" + c.Text + "</i>" : c.Text).Append("\n\n");
        }
        File.WriteAllText(path, sb.ToString().Replace("\n", "\r\n"), new UTF8Encoding(true));
    }

    // ---------------------------------------------------------------- source → output time
    /// Each cue's pieces in the output (after cuts + speed); pieces in removed areas are dropped
    public static List<(double a, double b, int idx)> OutPieces(List<SubCue> cues, double offset, List<Seg> segs, Look g)
    {
        var r = new List<(double a, double b, int idx)>();
        for (int i = 0; i < cues.Count; i++)
        {
            double cs = cues[i].Start + offset, ce = cues[i].End + offset;
            double pa = -1, pb = -1;
            foreach (var s in segs)
            {
                double a = Math.Max(cs, s.Start), b = Math.Min(ce, s.End);
                if (b - a < 1e-3) continue;
                double oa = SegOps.OutTime(segs, a, g), ob = SegOps.OutTime(segs, b, g);
                if (pb >= 0 && Math.Abs(oa - pb) < 1e-3) pb = ob;   // one piece across adjacent parts
                else { if (pb > pa) r.Add((pa, pb, i)); pa = oa; pb = ob; }
            }
            if (pb > pa) r.Add((pa, pb, i));
        }
        return r.OrderBy(x => x.a).ToList();
    }

    /// Splits the output timeline into sets of simultaneous cues (overlapping cues are merged into one image)
    public static List<(double a, double b, string text, bool italic)> Timeline(List<SubCue> cues, double offset, List<Seg> segs, Look g, double total)
    {
        var pcs = OutPieces(cues, offset, segs, g);
        var bounds = pcs.SelectMany(p => new[] { p.a, p.b }).Where(t => t >= 0 && t <= total + 1e-6).Distinct().OrderBy(t => t).ToList();
        var res = new List<(double a, double b, string text, bool italic)>();
        for (int k = 0; k + 1 < bounds.Count; k++)
        {
            double a = bounds[k], b = Math.Min(bounds[k + 1], total), mid = (a + b) / 2;
            if (b - a < 1e-3) continue;
            var act = pcs.Where(p => p.a <= mid && p.b > mid).Select(p => p.idx).Distinct().OrderBy(i => i).ToList();
            if (act.Count == 0) continue;
            string t = string.Join("\n", act.Select(i => cues[i].Text));
            bool it = act.All(i => cues[i].Italic);
            if (res.Count > 0 && Math.Abs(res[^1].b - a) < 1e-3 && res[^1].text == t) res[^1] = (res[^1].a, b, t, it);
            else res.Add((a, b, t, it));
        }
        return res;
    }

    // ---------------------------------------------------------------- export images
    /// Draws the subtitles into transparent PNGs and writes an ffmpeg concat list (single input, in output time)
    public static string RenderForExport(List<SubCue> cues, double offset, SubStyle st, List<Seg> segs, Look g, double total, int W, int H, string dir, out int bandY, Action<double> prog = null)
    {
        bandY = 0;
        var tl = Timeline(cues, offset, segs, g, total);
        if (tl.Count == 0) return null;
        Directory.CreateDirectory(dir);
        // horizontal band covered by all cues: PNGs are drawn only at this band's height (fast)
        double top = H, bot = 0;
        var probe = new SubVisual { St = st };
        foreach (var x in tl.Select(x => (x.text, x.italic)).Distinct())
        {
            probe.Text = x.text; probe.Italic = x.italic;
            var vb = probe.VerticalBounds(W, H);
            if (vb == null) continue;
            top = Math.Min(top, vb.Value.top); bot = Math.Max(bot, vb.Value.bottom);
        }
        int y0 = Math.Clamp((int)Math.Floor(top), 0, H - 2), y1 = Math.Clamp((int)Math.Ceiling(bot), y0 + 2, H);
        if (y1 <= y0 + 1) { y0 = 0; y1 = H; }
        bandY = y0;
        var files = new Dictionary<string, string>();
        var jobs = new List<(string text, bool it, string file)>();
        string Png(string text, bool it)
        {
            string key = (it ? "i|" : "n|") + text;
            if (files.TryGetValue(key, out var f)) return f;
            f = $"s{files.Count:00000}.png";
            jobs.Add((text, it, Path.Combine(dir, f)));
            files[key] = f;
            return f;
        }
        string blank = Png("", false);
        var sb = new StringBuilder("ffconcat version 1.0\n");
        double t = 0;
        void Add(string f, double d) { sb.Append("file '").Append(f).Append("'\n").Append("duration ").Append(d.ToString("0.######", Inv)).Append('\n'); }
        for (int i = 0; i < tl.Count; i++)
        {
            var (a, b, text, it) = tl[i];
            if (a > t + 1e-4) Add(blank, a - t);
            Add(Png(text, it), b - Math.Max(a, t));
            t = b;
        }
        Add(blank, Math.Max(0.1, total - t + 1));
        sb.Append("file '").Append(blank).Append("'\n");   // concat ignores the last file's duration

        // draw the images on a few STA threads
        int done = 0, next = -1, bh = y1 - y0;
        Exception err = null;
        int nt = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);
        if (jobs.Count < 8) nt = 1;
        var ths = new List<System.Threading.Thread>();
        for (int k = 0; k < nt; k++)
        {
            void Work()
            {
                try
                {
                    int j;
                    while (err == null && (j = System.Threading.Interlocked.Increment(ref next)) < jobs.Count)
                    {
                        RenderPng(jobs[j].text, jobs[j].it, st, W, H, y0, bh, jobs[j].file);
                        int d = System.Threading.Interlocked.Increment(ref done);
                        if (d % 10 == 0) prog?.Invoke((double)d / jobs.Count);
                    }
                }
                catch (Exception ex) { err = ex; }
            }
#if MAC
            if (nt == 1) { Work(); break; }   // drawing works on every thread here: nothing to wait for
#endif
            ths.Add(DrawOnThread(Work));
        }
        foreach (var th in ths) th.Join();
        if (err != null) throw err;
        var list = Path.Combine(dir, "subs.ffconcat");
        File.WriteAllText(list, sb.ToString(), new UTF8Encoding(false));
        return list;
    }

    public static void RenderPng(string text, bool italic, SubStyle st, int W, int H, int bandY, int bandH, string path)
    {
        var v = new SubVisual { St = st, Text = text, Italic = italic, Width = W, Height = H };
        var host = new Canvas { Width = W, Height = bandH };
        host.Children.Add(v);
        Canvas.SetTop(v, -bandY);
        host.Measure(new Size(W, bandH));
        host.Arrange(new Rect(0, 0, W, bandH));
        host.UpdateLayout();
        var rtb = new RenderTargetBitmap(W, bandH, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(host);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}

/// Draws a subtitle at the video's pixel size. Preview and export use the same class.
public class SubVisual : DrawnElement
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    public SubStyle St = new();
    public string Text = "";
    public bool Italic;

    public SubVisual() { IsHitTestVisible = false; SnapsToDevicePixels = false; }

    static SolidColorBrush B(Color c, double op = 1) { var b = new SolidColorBrush(c) { Opacity = op }; b.Freeze(); return b; }

    FormattedText Ft(string s, Typeface tf, double size) => new(s, Tr, FlowDirection.LeftToRight, tf, size, Brushes.White, 1.0);

    /// Wraps long lines at word boundaries
    List<string> Wrap(string text, Typeface tf, double size, double maxW)
    {
        var res = new List<string>();
        foreach (var para in text.Split('\n'))
        {
            var words = para.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string cur = "";
            foreach (var w in words)
            {
                string cand = cur.Length == 0 ? w : cur + " " + w;
                if (cur.Length > 0 && Ft(cand, tf, size).WidthIncludingTrailingWhitespace > maxW) { res.Add(cur); cur = w; }
                else cur = cand;
            }
            if (cur.Length > 0) res.Add(cur);
        }
        return res;
    }

    /// Line piece: plain text or a single emoji drawn in color
    record Piece(string S, int Cp, double W);
    record LineL(List<Piece> P, double Width);

    List<Piece> Pieces(string line, Typeface tf, double size)
    {
        var res = new List<Piece>();
        var sb = new System.Text.StringBuilder();
        void Flush() { if (sb.Length > 0) { var s = sb.ToString(); res.Add(new Piece(s, 0, Ft(s, tf, size).WidthIncludingTrailingWhitespace)); sb.Clear(); } }
        var e = StringInfo.GetTextElementEnumerator(line);
        while (e.MoveNext())
        {
            string el = (string)e.Current;
            int cp = char.ConvertToUtf32(el, 0);
            double adv = ColorEmoji.Advance(cp, size);
            if (adv > 0) { Flush(); res.Add(new Piece(el, cp, adv)); }
            else sb.Append(el);
        }
        Flush();
        return res;
    }

    record Lay(List<LineL> Lines, Typeface Tf, double Baseline, double K, double Size, double Lh, double PadX, double PadY, double Gap, double Y0, double BlockH);

    Lay Layout(double W, double H)
    {
        if (string.IsNullOrWhiteSpace(Text) || !(W > 0) || !(H > 0)) return null;
        var st = St;
        double k = Math.Min(W, H) / 1080.0;
        double size = Math.Max(4, st.Size * k);
        var tf = new Typeface(new FontFamily(st.Font), Italic ? FontStyles.Italic : FontStyles.Normal, st.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        string text = st.Upper ? Loc.Upper(Text) : Text;
        var lines = Wrap(text, tf, size, Math.Max(50, st.MaxW * W));
        if (lines.Count == 0) return null;
        var ls = lines.Select(l => { var p = Pieces(l, tf, size); return new LineL(p, p.Sum(x => x.W)); }).ToList();
        var refFt = Ft("\u00C7\u011E\u0130\u00D6\u015E\u00DCgy", tf, size);   // sample with tall accented capitals and descenders: measures the full line height (keep as is)
        double lh = refFt.Height;
        double padX = st.Box ? size * 0.38 : 0, padY = st.Box ? size * 0.12 : 0;
        double gap = st.Box ? size * 0.06 : 0;
        double blockH = lines.Count * (lh + 2 * padY) + (lines.Count - 1) * gap;
        double y0 = st.Pos switch
        {
            "top" => st.Margin * H,
            "middle" => (H - blockH) / 2,   // middle: the margin is not used
            _ => H - st.Margin * H - blockH,
        };
        return new Lay(ls, tf, refFt.Baseline, k, size, lh, padX, padY, gap, y0, blockH);
    }

    /// Vertical bounds of the drawn area (including outline and shadow); null if empty
    public (double top, double bottom)? VerticalBounds(double W, double H)
    {
        var L = Layout(W, H);
        if (L == null) return null;
        double pad = St.Outline * L.K + 8 * L.K + L.Size * 0.25 + 2;
        return (L.Y0 - pad, L.Y0 + L.BlockH + pad);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth > 0 ? ActualWidth : Width, H = ActualHeight > 0 ? ActualHeight : Height;
        var L = Layout(W, H);
        if (L == null) return;
        var st = St;
        double k = L.K, size = L.Size, lh = L.Lh, padX = L.PadX, padY = L.PadY, gap = L.Gap, y0 = L.Y0;

        double ow = st.Outline * k;
        var geos = new List<Geometry>();      // text (fill + outline + shadow)
        var emoGeos = new List<Geometry>();   // emoji silhouettes (outline + shadow only)
        var emojis = new List<(int cp, Point origin)>();
        for (int i = 0; i < L.Lines.Count; i++)
        {
            var ln = L.Lines[i];
            double lw = ln.Width;
            double y = y0 + i * (lh + 2 * padY + gap);
            double x = (W - lw) / 2;
            if (st.Box)
            {
                var r = new Rect(x - padX, y, lw + 2 * padX, lh + 2 * padY);
                dc.DrawRoundedRectangle(B(st.BoxColor, st.BoxOpacity), null, r, size * 0.14, size * 0.14);
            }
            double top = y + padY, baseY = top + L.Baseline;
            foreach (var p in ln.P)
            {
                if (p.Cp != 0)
                {
                    var o = new Point(x, baseY);
                    emojis.Add((p.Cp, o));
                    var eg = ColorEmoji.Silhouette(p.Cp, size, o);
                    if (eg != null) emoGeos.Add(eg);
                }
                else
                {
                    var geo = Ft(p.S, L.Tf, size).BuildGeometry(new Point(x, top));
                    geo.Freeze();
                    geos.Add(geo);
                }
                x += p.W;
            }
        }
        var all = geos.Concat(emoGeos).ToList();
        if (st.Shadow)
        {
            double off = Math.Max(1, 2.6 * k);
            dc.PushTransform(new TranslateTransform(off * 0.6, off));
            var sp = new Pen(B(Colors.Black, 0.45), Math.Max(1.5 * k, ow * 2 + 3 * k)) { LineJoin = PenLineJoin.Round };
            foreach (var g in all) { dc.DrawGeometry(B(Colors.Black, 0.45), sp, g); }
            dc.Pop();
        }
        if (ow > 0.05)
        {
            var pen = new Pen(B(st.OutlineColor), ow * 2) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            foreach (var g in all) dc.DrawGeometry(null, pen, g);
        }
        var fill = B(st.Fill);
        foreach (var g in geos) dc.DrawGeometry(fill, null, g);
        foreach (var (cp, o) in emojis) ColorEmoji.Draw(dc, cp, size, o, st.Fill);
    }
}

#if !MAC   // the Mac version (Apple Color Emoji) is in Mac\Text.cs
/// Draws Segoe UI Emoji's COLR/CPAL layers in color with WPF GlyphRun (WPF cannot render color fonts itself).
public static class ColorEmoji
{
    static readonly object Lk = new();
    static bool _init;
    static GlyphTypeface _gt;
    static Dictionary<ushort, (ushort first, ushort n)> _base;
    static (ushort gid, ushort pal)[] _layers;
    static Color[] _pal;

    static bool Init()
    {
        lock (Lk)
        {
            if (_init) return _gt != null;
            _init = true;
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf");
                if (!File.Exists(path)) return false;
                var data = File.ReadAllBytes(path);
                int U16(int o) => (data[o] << 8) | data[o + 1];
                int U32(int o) => (data[o] << 24) | (data[o + 1] << 16) | (data[o + 2] << 8) | data[o + 3];
                int colr = -1, cpal = -1, nt = U16(4);
                for (int i = 0; i < nt; i++)
                {
                    int r = 12 + i * 16;
                    string tag = System.Text.Encoding.ASCII.GetString(data, r, 4);
                    if (tag == "COLR") colr = U32(r + 8);
                    else if (tag == "CPAL") cpal = U32(r + 8);
                }
                if (colr < 0 || cpal < 0) return false;
                int nb = U16(colr + 2), bOff = colr + U32(colr + 4), lOff = colr + U32(colr + 8), nl = U16(colr + 12);
                var bas = new Dictionary<ushort, (ushort, ushort)>(nb);
                for (int i = 0; i < nb; i++) { int o = bOff + i * 6; bas[(ushort)U16(o)] = ((ushort)U16(o + 2), (ushort)U16(o + 4)); }
                var lay = new (ushort, ushort)[nl];
                for (int i = 0; i < nl; i++) { int o = lOff + i * 4; lay[i] = ((ushort)U16(o), (ushort)U16(o + 2)); }
                int ne = U16(cpal + 2), cOff = cpal + U32(cpal + 8), first = U16(cpal + 12);
                var pal = new Color[ne];
                for (int i = 0; i < ne; i++) { int o = cOff + (first + i) * 4; pal[i] = Color.FromArgb(data[o + 3], data[o + 2], data[o + 1], data[o]); }
                _base = bas; _layers = lay; _pal = pal;
                _gt = new GlyphTypeface(new Uri(path));
                return true;
            }
            catch { _gt = null; return false; }
        }
    }

    static ushort Gid(int cp) => Init() && _gt.CharacterToGlyphMap.TryGetValue(cp, out var g) && _base.ContainsKey(g) ? g : (ushort)0;

    /// Horizontal advance if it is an emoji that can be drawn in color, otherwise 0
    public static double Advance(int cp, double size)
    {
        if (cp < 0x2000) return 0;
        var g = Gid(cp);
        return g == 0 ? 0 : _gt.AdvanceWidths[g] * size;
    }

    static GlyphRun Run(ushort gid, double size, Point o) =>
        new(_gt, 0, false, size, 1.0f, new[] { gid }, o, new[] { _gt.AdvanceWidths[gid] * size }, null, null, null, null, null, null);

    /// Emoji outline geometry for outline and shadow
    public static Geometry Silhouette(int cp, double size, Point o)
    {
        var g = Gid(cp);
        if (g == 0) return null;
        var (first, n) = _base[g];
        var grp = new GeometryGroup();
        for (int i = first; i < first + n; i++) grp.Children.Add(Run(_layers[i].gid, size, o).BuildGeometry());
        grp.Freeze();
        return grp;
    }

    public static void Draw(DrawingContext dc, int cp, double size, Point o, Color fg)
    {
        var g = Gid(cp);
        if (g == 0) return;
        var (first, n) = _base[g];
        for (int i = first; i < first + n; i++)
        {
            var (lg, pi) = _layers[i];
            var c = pi == 0xFFFF || pi >= _pal.Length ? fg : _pal[pi];
            var b = new SolidColorBrush(c); b.Freeze();
            dc.DrawGlyphRun(b, Run(lg, size, o));
        }
    }
}
#endif
