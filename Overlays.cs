using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace VideoEditor;

public enum LayerKind { Text, Image, Template, Shape, Video }

/// Template / shape ids used by Kesit (Turkish). Old project and style files are converted to the English ids when read.
public static class LegacyLayerIds
{
    // legacy: Kesit template ids
    static readonly Dictionary<string, string> Templates = new()
    {
        ["alt_bant"] = "lower_third", ["etiket"] = "tag", ["sinema"] = "cinema", ["haber"] = "news", ["balon"] = "bubble",
        ["gradyan"] = "gradient", ["abone"] = "subscribe", ["vurgu"] = "highlight", ["cerceve"] = "frame", ["patlama"] = "burst",
        ["konum"] = "location", ["kutu"] = "text_box", ["alinti"] = "quote", ["numara"] = "number", ["begen"] = "like",
        ["kullanici"] = "username", ["serit"] = "stripe", ["iki_satir"] = "two_lines", ["kontur"] = "outline", ["fiyat"] = "price",
        ["yorum"] = "comment", ["alt_cizgi"] = "underline",
    };
    // legacy: Kesit shape ids
    static readonly Dictionary<string, string> Shapes = new()
    {
        ["ok"] = "arrow", ["kavisli"] = "curved_arrow", ["halka"] = "ring", ["karalama"] = "scribble", ["kutu"] = "box",
        ["dolu"] = "filled_box", ["cizgi"] = "line", ["yildiz"] = "star", ["parilti"] = "sparkle", ["kalp"] = "heart",
        ["tik"] = "check", ["carpi"] = "cross", ["unlem"] = "exclamation",
    };

    public static string Normalize(LayerKind kind, string key) =>
        key != null && (kind == LayerKind.Template ? Templates : kind == LayerKind.Shape ? Shapes : null)?.TryGetValue(key, out var n) == true ? n : key;

    /// Style-defaults dictionary key "Kind:id"
    public static string NormalizeStyleKey(string k)
    {
        var i = k.IndexOf(':');
        return i > 0 && Enum.TryParse<LayerKind>(k[..i], out var kind) ? k[..(i + 1)] + Normalize(kind, k[(i + 1)..]) : k;
    }
}

/// A single layer on top of the video. Times are output (cut + speed-adjusted) seconds.
public class OverlayLayer : System.Text.Json.Serialization.IJsonOnDeserialized
{
    /// old projects: Turkish template / shape ids → English
    void System.Text.Json.Serialization.IJsonOnDeserialized.OnDeserialized() => Key = LegacyLayerIds.Normalize(Kind, Key);

    public LayerKind Kind;
    public string Key = "";
    public string Name = "";
    public string Text = Loc.T("layers.text.default"), Sub = "";
    public string Font = "Segoe UI Black";
    public Color C1 = Color.FromRgb(0x7B, 0x6C, 0xFF), C2 = Color.FromRgb(0x11, 0x12, 0x16), TextColor = Colors.White;
    public bool Bg = true, Outline, Shadow = true;
    public Color BgColor = Colors.Black;
    public double BgOpacity = 0.6;
    public string ImagePath;
    public double X = 0.5, Y = 0.5, Scale = 1, Rotation, Opacity = 1, Start, End = 5;
    public string Anim = "fade";
    /// In / out animation off (so a split layer doesn't fade at the cut point). false in old projects: both on.
    public bool NoAnimIn, NoAnimOut;
    public bool Visible = true;
    public int Track = -1;                // timeline track (0 = V2); higher tracks draw on top, −1 = automatic (Tracks.Normalize)
    public bool AiCut;                    // video layer: separate the person from the background (AI)

    // video layer
    public string VideoPath;
    public double SrcIn, ClipDur, Volume = 1;
    /// Video layer speed (1 = normal, 0.1–10). The layer's duration is in output seconds; (End − Start) × Speed s are read from the clip.
    /// Moment the source ends: LayerLink.VideoEnd(L) = Start + (ClipDur − SrcIn) / Speed.
    public double Speed = 1;
    public int VW0, VH0;
    /// Whether the file has an audio stream (probe result only; the app rewrites it on open). Use Mute to mute.
    public bool HasAudio;
    /// Video layer audio off (IP4; Volume is kept, the old level returns on unmute). Same in preview and export.
    public bool Mute;
    /// UX round 2: video layer plays reversed (in export; forward in preview, like a reversed part on the main track)
    public bool Reverse;
    /// UX round 2: video layer color (same meaning and filter as a main-track part's color: ffmpeg eq; ColorEffect in preview)
    public double Bright, Contrast = 1, Sat = 1, Gamma = 1;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasColor => Math.Abs(Bright) > 1e-3 || Math.Abs(Contrast - 1) > 1e-3 || Math.Abs(Sat - 1) > 1e-3 || Math.Abs(Gamma - 1) > 1e-3;
    [System.Text.Json.Serialization.JsonIgnore] public ImageSource Frame;   // the preview player's image
    /// Content link anchor (LayerLink): not saved, recomputed on load and when the layer's time changes
    [System.Text.Json.Serialization.JsonIgnore] public LayerLink.Anchor Link;

    // box and mask (image + video)
    public double Aspect;                 // box aspect ratio (0 = source's own aspect); the excess is cropped from the center
    /// DD1: cropped edges of the source (image / video; fraction of source width (L, R) / height (T, B), 0 = none). The box has the
    /// remaining region's aspect (when Aspect is 0); preview, PNG and ffmpeg (crop) match. Crop mode keeps the remaining region in place (FrameEditUI).
    public double CropL, CropT, CropR, CropB;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasCrop => Maskable && CropL + CropT + CropR + CropB > 1e-6;
    public string Mask = "none";          // none circle ellipse rounded heart star hexagon diamond
    public double Feather, Corner = 0.25, BorderW;
    public double MaskX, MaskY, MaskScale = 1;   // mask offset inside the box (fraction of the box) and size
    public Color BorderColor = Colors.White;
    public bool Maskable => Kind is LayerKind.Image or LayerKind.Video;

    public List<LayerKey> Keys = new();   // keyframes (empty = static)
    public OverlayLayer Clone() { var c = (OverlayLayer)MemberwiseClone(); c.Keys = Keys?.Select(k => k.Clone()).ToList() ?? new(); return c; }

    static readonly System.Reflection.FieldInfo[] CopyFields = typeof(OverlayLayer)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
        .Where(f => !f.IsInitOnly && f.Name != nameof(Frame) && f.Name != nameof(Keys)).ToArray();

    /// Copies all settings of another layer into this object (undo: the object stays the same, video player and selection are kept)
    public void CopyFrom(OverlayLayer o)
    {
        foreach (var f in CopyFields) f.SetValue(this, f.GetValue(o));
        Keys = o.Keys?.Select(k => k.Clone()).ToList() ?? new();
    }
    public bool UsesSub => Kind == LayerKind.Template && (Templates.Get(Key)?.UsesSub ?? false);
    public bool UsesText => Kind is LayerKind.Text or LayerKind.Template;
}

public record TemplateDef(string Key, string Name, string Text, string Sub, string Font, Color C1, Color C2, Color TextColor, bool UsesSub, double Y);

public static class Templates
{
    static Color H(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    // Template / shape keys are stored ids in project files and style defaults: never rename them (old Kesit ids: LegacyLayerIds).
    public static readonly TemplateDef[] All =
    {
        new("lower_third", Loc.T("overlay.tpl.lower_third"), Loc.T("overlay.tpl.lower_third.text"), Loc.T("overlay.tpl.lower_third.sub"), "Segoe UI Black", H("#FFB547"), H("#111216"), Colors.White, true, 0.8),
        new("neon", Loc.T("overlay.tpl.neon"), Loc.T("overlay.tpl.neon.text"), "", "Segoe UI Black", H("#FF3EA5"), H("#111216"), Colors.White, false, 0.5),
        new("tag", Loc.T("overlay.tpl.tag"), Loc.T("overlay.tpl.tag.text"), "", "Segoe UI Black", H("#7B6CFF"), H("#111216"), Colors.White, false, 0.3),
        new("cinema", Loc.T("overlay.tpl.cinema"), Loc.T("overlay.tpl.cinema.text"), Loc.T("overlay.tpl.cinema.sub"), "Segoe UI Light", H("#FFB547"), H("#111216"), Colors.White, true, 0.5),
        new("news", Loc.T("overlay.tpl.news"), Loc.T("overlay.tpl.news.text"), Loc.T("overlay.tpl.news.sub"), "Segoe UI Semibold", H("#E5263A"), Colors.White, H("#111216"), true, 0.85),
        new("bubble", Loc.T("overlay.tpl.bubble"), Loc.T("overlay.tpl.bubble.text"), "", "Segoe UI Black", Colors.White, H("#111216"), H("#111216"), false, 0.35),
        new("gradient", Loc.T("overlay.tpl.gradient"), Loc.T("overlay.tpl.gradient.text"), "", "Arial Black", H("#FFB13D"), H("#FF3E8A"), Colors.White, false, 0.5),
        new("pop3d", "Retro 3D", "WOW!", "", "Segoe UI Black", H("#FFD23F"), H("#E5263A"), Colors.White, false, 0.5),
        new("subscribe", Loc.T("overlay.tpl.subscribe"), Loc.T("overlay.tpl.subscribe.text"), "", "Segoe UI Black", H("#E5263A"), H("#111216"), Colors.White, false, 0.85),
        new("highlight", Loc.T("overlay.tpl.highlight"), Loc.T("overlay.tpl.highlight.text"), "", "Segoe UI Black", H("#FFE14D"), H("#111216"), H("#111216"), false, 0.5),
        new("frame", Loc.T("overlay.tpl.frame"), Loc.T("overlay.tpl.frame.text"), "2026", "Georgia", Colors.White, H("#111216"), Colors.White, true, 0.5),
        new("burst", Loc.T("overlay.tpl.burst"), Loc.T("overlay.tpl.burst.text"), "", "Segoe UI Black", H("#FFD23F"), H("#111216"), Colors.White, false, 0.3),
        new("location", Loc.T("overlay.tpl.location"), Loc.T("overlay.tpl.location.text"), Loc.T("overlay.tpl.location.sub"), "Segoe UI Black", H("#E5263A"), H("#111216"), Colors.White, true, 0.15),
        new("text_box", Loc.T("overlay.tpl.text_box"), Loc.T("overlay.tpl.text_box.text"), "", "Segoe UI Semibold", H("#7B6CFF"), H("#111216"), Colors.White, false, 0.5),
        new("glitch", Loc.T("overlay.tpl.glitch"), "GLITCH", "", "Segoe UI Black", H("#3DE0FF"), H("#FF3EA5"), Colors.White, false, 0.5),
        new("quote", Loc.T("overlay.tpl.quote"), Loc.T("overlay.tpl.quote.text"), "Cutline", "Georgia", H("#FFB547"), H("#111216"), Colors.White, true, 0.5),
        new("number", Loc.T("overlay.tpl.number"), Loc.T("overlay.tpl.number.text"), "1", "Segoe UI Black", H("#7B6CFF"), H("#111216"), Colors.White, true, 0.25),
        new("like", Loc.T("overlay.tpl.like"), Loc.T("overlay.tpl.like.text"), "", "Segoe UI Black", H("#5E9BFF"), Colors.White, H("#5E9BFF"), false, 0.85),
        new("username", Loc.T("overlay.tpl.username"), Loc.T("overlay.tpl.username.text"), "", "Segoe UI Black", H("#FF3EA5"), H("#FFB547"), Colors.White, false, 0.88),
        new("stripe", Loc.T("overlay.tpl.stripe"), Loc.T("overlay.tpl.stripe.text"), "", "Impact", H("#FFD23F"), H("#111216"), H("#111216"), false, 0.5),
        new("two_lines", Loc.T("overlay.tpl.two_lines"), Loc.T("overlay.tpl.two_lines.text"), Loc.T("overlay.tpl.two_lines.sub"), "Segoe UI Black", H("#FFD23F"), H("#111216"), Colors.White, true, 0.5),
        new("outline", Loc.T("overlay.tpl.outline"), Loc.T("overlay.tpl.outline.text"), "", "Segoe UI Black", H("#7B6CFF"), H("#111216"), Colors.White, false, 0.5),
        new("price", Loc.T("overlay.tpl.price"), Loc.T("overlay.tpl.price.text"), "", "Segoe UI Black", H("#3DDC97"), H("#111216"), Colors.White, false, 0.3),
        new("comment", Loc.T("overlay.tpl.comment"), Loc.T("overlay.tpl.comment.text"), Loc.T("overlay.tpl.comment.sub"), "Segoe UI Semibold", H("#5E9BFF"), H("#111216"), H("#2A2E37"), true, 0.75),
        new("underline", Loc.T("overlay.tpl.underline"), Loc.T("overlay.tpl.underline.text"), Loc.T("overlay.tpl.underline.sub"), "Segoe UI Black", H("#FF8A3D"), H("#111216"), Colors.White, true, 0.5),
    };

    public static readonly (string Key, string Name)[] Shapes =
    {
        ("arrow", Loc.T("overlay.shape.arrow")), ("curved_arrow", Loc.T("overlay.shape.curved_arrow")), ("ring", Loc.T("overlay.shape.ring")), ("scribble", Loc.T("overlay.shape.scribble")), ("box", Loc.T("overlay.shape.box")), ("filled_box", Loc.T("overlay.shape.filled_box")),
        ("line", Loc.T("overlay.shape.line")), ("star", Loc.T("overlay.shape.star")), ("sparkle", Loc.T("overlay.shape.sparkle")), ("heart", Loc.T("overlay.shape.heart")), ("check", Loc.T("overlay.shape.check")), ("cross", Loc.T("overlay.shape.cross")), ("exclamation", Loc.T("overlay.shape.exclamation")),
    };

    public static readonly string[] Fonts =
    {
        "Segoe UI Black", "Segoe UI Semibold", "Segoe UI", "Segoe UI Light", "Bahnschrift", "Arial Black", "Impact",
        "Georgia", "Times New Roman", "Consolas", "Comic Sans MS", "Segoe Print", "Segoe Script", "Ink Free", "Gabriola",
    };

    public static readonly Color[] Palette =
    {
        Colors.White, H("#111216"), H("#7B6CFF"), H("#5E9BFF"), H("#3DDC97"), H("#FFE14D"),
        H("#FFB547"), H("#FF8A3D"), H("#E5263A"), H("#FF3EA5"), H("#8C93A0"), H("#2A2E37"),
    };

    public static TemplateDef Get(string key) => All.FirstOrDefault(t => t.Key == key);

    public static OverlayLayer NewTemplate(TemplateDef d) => new()
    {
        Kind = LayerKind.Template, Key = d.Key, Name = d.Name, Text = d.Text, Sub = d.Sub, Font = d.Font,
        C1 = d.C1, C2 = d.C2, TextColor = d.TextColor, Y = d.Y,
    };
}

/// Styles the user saved with "Make default" (AppPaths.Data\style_defaults.json; legacy varsayilanlar.json is migrated by AppPaths)
public static class StyleStore
{
    public class Rec
    {
        public string Font { get; set; }
        public string C1 { get; set; }
        public string C2 { get; set; }
        public string TextColor { get; set; }
        public string BgColor { get; set; }
        public bool Bg { get; set; }
        public bool Outline { get; set; }
        public bool Shadow { get; set; }
        public double BgOpacity { get; set; }
        public double Scale { get; set; }
        public string Anim { get; set; }
    }

    static readonly string FilePath = System.IO.Path.Combine(AppPaths.Data, AppPaths.StyleDefaultsFile);
    static Dictionary<string, Rec> _d;

    static Dictionary<string, Rec> D
    {
        get
        {
            if (_d != null) return _d;
            try { _d = File.Exists(FilePath) ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Rec>>(File.ReadAllText(FilePath)) : null; } catch { }
            if (_d != null) _d = _d.GroupBy(kv => LegacyLayerIds.NormalizeStyleKey(kv.Key)).ToDictionary(g => g.Key, g => g.First().Value);   // legacy ids
            return _d ??= new();
        }
    }

    static void Persist()
    {
        try { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)); File.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(D)); } catch { }
    }

    static string K(OverlayLayer L) => L.Kind + ":" + L.Key;
    static string Hx(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    static Color Cl(string s, Color fb) { try { return (Color)ColorConverter.ConvertFromString(s); } catch { return fb; } }

    public static bool Has(OverlayLayer L) => D.ContainsKey(K(L));

    public static void Save(OverlayLayer L)
    {
        D[K(L)] = new Rec
        {
            Font = L.Font, C1 = Hx(L.C1), C2 = Hx(L.C2), TextColor = Hx(L.TextColor), BgColor = Hx(L.BgColor),
            Bg = L.Bg, Outline = L.Outline, Shadow = L.Shadow, BgOpacity = L.BgOpacity, Scale = L.Scale, Anim = L.Anim,
        };
        Persist();
    }

    public static void Remove(OverlayLayer L) { if (D.Remove(K(L))) Persist(); }

    public static void Apply(OverlayLayer L)
    {
        if (!D.TryGetValue(K(L), out var r)) return;
        L.Font = r.Font ?? L.Font; L.C1 = Cl(r.C1, L.C1); L.C2 = Cl(r.C2, L.C2); L.TextColor = Cl(r.TextColor, L.TextColor);
        L.BgColor = Cl(r.BgColor, L.BgColor); L.Bg = r.Bg; L.Outline = r.Outline; L.Shadow = r.Shadow;
        L.BgOpacity = r.BgOpacity; L.Scale = r.Scale > 0 ? r.Scale : 1; L.Anim = r.Anim ?? L.Anim;
    }

    /// Resets the style to factory settings, keeping text and position
    public static void Factory(OverlayLayer L)
    {
        var f = new OverlayLayer();
        if (L.Kind == LayerKind.Template && Templates.Get(L.Key) is { } d) { f.Font = d.Font; f.C1 = d.C1; f.C2 = d.C2; f.TextColor = d.TextColor; }
        else if (L.Kind == LayerKind.Text) f.Font = "Segoe UI Semibold";
        else if (L.Kind == LayerKind.Shape) f.C1 = Color.FromRgb(0xFF, 0xD2, 0x3F);
        L.Font = f.Font; L.C1 = f.C1; L.C2 = f.C2; L.TextColor = f.TextColor; L.BgColor = f.BgColor; L.Bg = f.Bg;
        L.Outline = f.Outline; L.Shadow = true; L.BgOpacity = f.BgOpacity; L.Scale = 1; L.Anim = "fade";
    }
}

/// Outlined / filled vector text (FormattedText geometry)
public class OutlinedText : DrawnElement
{
    public string Text = "";
    public FontFamily Family = new("Segoe UI");
    public double Size = 80;
    public Brush Fill = Brushes.White;
    public Brush Stroke;
    public double StrokeThickness;
    public TextAlignment Align = TextAlignment.Center;
    Geometry _g;
    Size _sz;

    static readonly CultureInfo TextCulture = CultureInfo.GetCultureInfo("tr-TR");   // culture used for text shaping (unchanged from before)

    void Build()
    {
        var tf = new Typeface(Family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var ft = new FormattedText(string.IsNullOrEmpty(Text) ? " " : Text, TextCulture, FlowDirection.LeftToRight, tf, Size, Brushes.Black, 1.0);
        double w = Math.Max(1, ft.WidthIncludingTrailingWhitespace);
        ft.MaxTextWidth = w + 0.5;
        ft.TextAlignment = Align;
        double pad = Stroke != null ? StrokeThickness : 0;
        _g = ft.BuildGeometry(new Point(pad, pad));
#if MAC
        _ft = ft; _at = new Point(pad, pad);
#endif
        _g.Freeze();
        _sz = new Size(w + 2 * pad, ft.Height + 2 * pad);
    }

    protected override Size MeasureOverride(Size a) { Build(); return _sz; }

    protected override void OnRender(DrawingContext dc)
    {
        if (_g == null) Build();
        if (Stroke != null && StrokeThickness > 0)
            dc.DrawGeometry(null, new Pen(Stroke, StrokeThickness * 2) { LineJoin = PenLineJoin.Round }, _g);
        dc.DrawGeometry(Fill, null, _g);
#if MAC
        ColorEmoji.DrawOver(dc, _ft, Text ?? "", _at);
    }
    FormattedText _ft; Point _at;
    /// What is painted (selection frame in the preview)
    public Rect ContentBox { get { if (_g == null) Build(); return Stroke != null && StrokeThickness > 0 ? _g.GetRenderBounds(new Pen(Stroke, StrokeThickness * 2)) : _g.Bounds; } }
#else
    }
#endif
}

public static class OverlayRenderer
{
    static readonly Dictionary<string, BitmapSource> ImgCache = new();

    static SolidColorBrush B(Color c, double op = 1) { var b = new SolidColorBrush(c) { Opacity = op }; b.Freeze(); return b; }
    static Effect Sh(double blur = 26, double depth = 6, double op = 0.55) => new DropShadowEffect { BlurRadius = blur, ShadowDepth = depth, Direction = 270, Opacity = op, Color = Colors.Black };
    static OutlinedText OT(string text, string font, double size, Brush fill, Brush stroke = null, double sw = 0, TextAlignment al = TextAlignment.Center) =>
        new() { Text = text ?? "", Family = new FontFamily(font), Size = size, Fill = fill, Stroke = stroke, StrokeThickness = sw, Align = al };
    static string Up(string s) => Loc.Upper(s ?? "");
    static string Spaced(string s) => string.Join(" ", (s ?? "").ToCharArray());

    public static BitmapSource LoadImage(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (ImgCache.TryGetValue(path, out var c)) return c;
        try
        {
            var bi = Picture(File.ReadAllBytes(path));
            ImgCache[path] = bi;
            return bi;
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------- build
    public static FrameworkElement Build(OverlayLayer L)
    {
        FrameworkElement el = L.Kind switch
        {
            LayerKind.Text => BuildText(L),
            LayerKind.Image => BuildImage(L),
            LayerKind.Video => BuildVideo(L),
            LayerKind.Shape => BuildShape(L),
            _ => BuildTemplate(L),
        };
        // no background: the hit area in preview is just the visible content (preview-13; PreviewUI.cs hit-tests with the content box)
        return new Border { Child = el, Padding = new Thickness(2) };
    }

    static FrameworkElement BuildText(OverlayLayer L)
    {
        var t = OT(L.Text, L.Font, 84, B(L.TextColor), L.Outline ? B(Colors.Black) : null, L.Outline ? 6 : 0);
        FrameworkElement el = t;
        if (L.Bg) el = new Border { Background = B(L.BgColor, L.BgOpacity), CornerRadius = new CornerRadius(16), Padding = new Thickness(36, 16, 36, 20), Child = t };
        if (L.Shadow) el.Effect = Sh();
        return el;
    }

    static FrameworkElement BuildImage(OverlayLayer L)
    {
        var bi = LoadImage(L.ImagePath);
        if (bi == null) return new Border { Width = 300, Height = 200, Background = B(Colors.Gray, 0.4), Child = new TextBlock { Text = Loc.T("overlay.no_image"), Foreground = Brushes.White, FontSize = 40, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        var (bw, bh) = BoxSize(L);
        var img = new Image { Source = bi, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var el = Masked(L.HasCrop ? CroppedContent(img, L, bi.PixelWidth, bi.PixelHeight, bw, bh) : img, L, bw, bh, null);
        if (L.Shadow) el.Effect = Sh(30, 8, 0.5);
        return el;
    }

    static FrameworkElement BuildVideo(OverlayLayer L)
    {
        var (bw, bh) = BoxSize(L);
        var img = new Image { Source = L.Frame, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        // UX round 2: layer color (same math as eq in export)
        if (L.HasColor && ColorEffect.Available) SetColorEffect(img, new ColorEffect { Brightness = L.Bright, Contrast = L.Contrast, Saturation = L.Sat, Gamma = L.Gamma });
        return Masked(L.HasCrop ? CroppedContent(img, L, Math.Max(1, L.VW0), Math.Max(1, L.VH0), bw, bh) : img, L, bw, bh, B(Color.FromRgb(0x10, 0x11, 0x14)));
    }

    // ---------------------------------------------------------------- box + mask
    /// Box size of an image / video layer in design units (at Size 100%)
    public static (double w, double h) BoxSize(OverlayLayer L)
    {
        double sw, sh, cap;
        if (L.Kind == LayerKind.Video) { sw = Math.Max(1, L.VW0); sh = Math.Max(1, L.VH0); cap = 800; }
        else { var bi = LoadImage(L.ImagePath); sw = bi?.PixelWidth ?? 300; sh = bi?.PixelHeight ?? 200; cap = 700; }
        if (L.HasCrop) { var (cl, ct, cr, cb) = CropOf(L); sw = Math.Max(1, sw * (1 - cl - cr)); sh = Math.Max(1, sh * (1 - ct - cb)); }
        double a = L.Aspect > 0 ? L.Aspect : sw / sh;
        double w, h;
        if (L.Kind == LayerKind.Image && L.Aspect <= 0) { double k = Math.Min(1, cap / Math.Max(sw, sh)); w = sw * k; h = sh * k; }
        else if (a >= 1) { w = cap; h = cap / a; }
        else { h = cap; w = cap * a; }
        return (Math.Round(w, 2), Math.Round(h, 2));
    }

    public static readonly (string Key, string Name)[] Anims =
    {
        ("none", Loc.T("common.none")), ("fade", Loc.T("overlay.anim.fade")), ("up", Loc.T("overlay.anim.up")), ("down", Loc.T("overlay.anim.down")), ("left", Loc.T("overlay.anim.left")), ("right", Loc.T("overlay.anim.right")),
        ("fly_left", Loc.T("overlay.anim.fly_left")), ("fly_right", Loc.T("overlay.anim.fly_right")), ("fly_up", Loc.T("overlay.anim.fly_up")), ("fly_down", Loc.T("overlay.anim.fly_down")),
        ("pop", Loc.T("overlay.anim.pop")), ("zoom", Loc.T("overlay.anim.zoom")), ("bounce", Loc.T("overlay.anim.bounce")),
    };

    public static readonly (string Key, string Name)[] Masks =
    {
        ("none", Loc.T("common.none")), ("rounded", Loc.T("overlay.mask.rounded")), ("circle", Loc.T("overlay.mask.circle")), ("ellipse", Loc.T("overlay.mask.ellipse")),
        ("heart", Loc.T("overlay.mask.heart")), ("star", Loc.T("overlay.mask.star")), ("hexagon", Loc.T("overlay.mask.hexagon")), ("diamond", Loc.T("overlay.mask.diamond")),
    };

    /// Mask shape inside the box; d = inset from the edge
    public static Geometry MaskGeo(string key, double w, double h, double corner, double d = 0)
    {
        d = Math.Clamp(d, 0, Math.Max(0, Math.Min(w, h) / 2 - 0.5));
        double x0 = d, y0 = d, iw = w - 2 * d, ih = h - 2 * d;
        Geometry Unit(string data)
        {
            var g0 = Geometry.Parse(data).Clone();
            g0.Transform = new MatrixTransform(new Matrix(iw, 0, 0, ih, x0, y0));
            return g0;
        }
        Geometry Poly(IEnumerable<Point> pts)
        {
            var sg = new StreamGeometry();
            using (var c = sg.Open())
            {
                bool first = true;
                foreach (var p in pts) { if (first) { c.BeginFigure(p, true, true); first = false; } else c.LineTo(p, true, true); }
            }
            sg.Transform = new MatrixTransform(new Matrix(iw, 0, 0, ih, x0, y0));
            return sg;
        }
        double rr = Math.Max(0, corner * Math.Min(w, h) / 2 - d);
        Geometry g = key switch
        {
            "rounded" => new RectangleGeometry(new Rect(x0, y0, iw, ih), rr, rr),
            "circle" or "ellipse" => new EllipseGeometry(new Point(w / 2, h / 2), iw / 2, ih / 2),
            "heart" => Unit("M 0.5,0.97 C 0.22,0.76 0,0.56 0,0.31 C 0,0.13 0.13,0.02 0.28,0.02 C 0.38,0.02 0.46,0.08 0.5,0.17 C 0.54,0.08 0.62,0.02 0.72,0.02 C 0.87,0.02 1,0.13 1,0.31 C 1,0.56 0.78,0.76 0.5,0.97 Z"),
            "star" => Poly(Enumerable.Range(0, 10).Select(i =>
            {
                double r = i % 2 == 0 ? 0.5 : 0.21, a = -Math.PI / 2 + i * Math.PI / 5;
                return new Point(0.5 + r * Math.Cos(a), 0.53 + r * Math.Sin(a));
            })),
            "hexagon" => Poly(new[] { new Point(0.25, 0), new Point(0.75, 0), new Point(1, 0.5), new Point(0.75, 1), new Point(0.25, 1), new Point(0, 0.5) }),
            "diamond" => Poly(new[] { new Point(0.5, 0), new Point(1, 0.5), new Point(0.5, 1), new Point(0, 0.5) }),
            _ => new RectangleGeometry(new Rect(x0, y0, iw, ih)),
        };
        g.Freeze();
        return g;
    }

    /// Offsets / scales the mask shape inside the box (untouched without a mask)
    static Geometry Mt(Geometry g, OverlayLayer L, double w, double h)
    {
        if ((L.Mask ?? "none") == "none") return g;
        if (Math.Abs(L.MaskX) < 1e-4 && Math.Abs(L.MaskY) < 1e-4 && Math.Abs(L.MaskScale - 1) < 1e-4) return g;
        var c = g.Clone();
        var tg = new TransformGroup();
        if (g.Transform != null && !g.Transform.Value.IsIdentity) tg.Children.Add(g.Transform);
        tg.Children.Add(new MatrixTransform(new Matrix(L.MaskScale, 0, 0, L.MaskScale, w / 2 * (1 - L.MaskScale), h / 2 * (1 - L.MaskScale))));   // around the box center
        tg.Children.Add(new TranslateTransform(L.MaskX * w, L.MaskY * h));
        c.Transform = tg;
        c.Freeze();
        return c;
    }

    static Geometry BorderGeo(OverlayLayer L, double w, double h) =>
        Mt(MaskGeo((L.Mask ?? "none") == "none" ? "rect" : L.Mask, w, h, L.Corner, L.BorderW / 2 / ((L.Mask ?? "none") == "none" ? 1 : Math.Max(0.05, L.MaskScale))), L, w, h);

    /// Vector drawing of the mask (white = visible). Feather: stepped layers from the edge inward.
    public static Drawing MaskDrawing(OverlayLayer L, double w, double h)
    {
        var dg = new DrawingGroup();
        dg.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, w, h))));
        string key = L.Mask ?? "none";
        double f = Math.Max(0, L.Feather);
        if (f < 0.5)
            dg.Children.Add(new GeometryDrawing(Brushes.White, null, Mt(MaskGeo(key, w, h, L.Corner), L, w, h)));
        else
        {
            // opacity of layer m is 1/(N-m+1): stacked, they give a linear ramp from the edge inward
            const int N = 24;
            for (int i = 0; i < N; i++)
                dg.Children.Add(new GeometryDrawing(B(Colors.White, 1.0 / (N - i)), null, Mt(MaskGeo(key, w, h, L.Corner, f * i / (N - 1) / Math.Max(0.05, L.MaskScale)), L, w, h)));
        }
        dg.Freeze();
        return dg;
    }

    public static bool HasMask(OverlayLayer L) => (L.Mask ?? "none") != "none" || L.Feather >= 0.5;

    /// DD1: the layer's crop fractions (left, top, right, bottom), clamped: each 0–0.95, at least 5% remains
    public static (double l, double t, double r, double b) CropOf(OverlayLayer L)
    {
        if (L == null || !L.HasCrop) return (0, 0, 0, 0);
        double l = Math.Clamp(L.CropL, 0, 0.95), t = Math.Clamp(L.CropT, 0, 0.95);
        return (l, t, Math.Clamp(L.CropR, 0, 0.95 - l), Math.Clamp(L.CropB, 0, 0.95 - t));
    }

    /// DD1: cropped source (image or video frame) in the box: the remaining region fills the box from the center (same as UniformToFill;
    /// ffmpeg crop + scale increase + crop). sw, sh: source size in pixels. Not called without a crop (Image UniformToFill).
    static FrameworkElement CroppedContent(Image img, OverlayLayer L, double sw, double sh, double bw, double bh)
    {
        var (l, t, r, b) = CropOf(L);
        double cw = Math.Max(1, sw * (1 - l - r)), ch = Math.Max(1, sh * (1 - t - b));
        double k = Math.Max(bw / cw, bh / ch);
        img.Stretch = Stretch.Fill;
        img.HorizontalAlignment = HorizontalAlignment.Left; img.VerticalAlignment = VerticalAlignment.Top;
        img.Width = sw * k; img.Height = sh * k;
        Canvas.SetLeft(img, (bw - cw * k) / 2 - l * sw * k);
        Canvas.SetTop(img, (bh - ch * k) / 2 - t * sh * k);
        return new Canvas { Width = bw, Height = bh, ClipToBounds = true, Children = { img } };
    }

    static FrameworkElement Masked(FrameworkElement content, OverlayLayer L, double bw, double bh, Brush bg)
    {
        var inner = new Grid { Width = bw, Height = bh, ClipToBounds = true, Background = bg, Tag = "maskInner" };
        inner.Children.Add(content);
        var outer = new Grid { Width = bw, Height = bh, Tag = "maskOuter" };
        outer.Children.Add(inner);
        ApplyMask(outer, L);
        return outer;
    }

    static void ApplyMask(Grid outer, OverlayLayer L)
    {
        var inner = (Grid)outer.Children[0];
        double bw = inner.Width, bh = inner.Height;
        inner.OpacityMask = HasMask(L) ? new DrawingBrush(MaskDrawing(L, bw, bh)) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, bw, bh) }.AsBrush() : null;
        while (outer.Children.Count > 1) outer.Children.RemoveAt(1);
        if (L.BorderW > 0.2)
            outer.Children.Add(new Path { Data = BorderGeo(L, bw, bh), Stroke = B(L.BorderColor), StrokeThickness = L.BorderW * ((L.Mask ?? "none") == "none" ? 1 : L.MaskScale), StrokeLineJoin = PenLineJoin.Round, ClipToBounds = false });
        outer.ClipToBounds = true;
    }

    /// Updates the mask of the preview element without rebuilding it (while dragging)
    public static bool RefreshMask(FrameworkElement root, OverlayLayer L)
    {
        FrameworkElement e = root;
        for (int k = 0; k < 4 && e != null; k++)
        {
            if (e is Grid g && (g.Tag as string) == "maskOuter") { ApplyMask(g, L); return true; }
            e = e is Border b ? b.Child as FrameworkElement : e is Grid g2 && g2.Children.Count > 0 ? g2.Children[0] as FrameworkElement : null;
        }
        return false;
    }

    /// Renders the video mask as a grayscale PNG at pixel size (for alphamerge: white = visible)
    public static void RenderMaskPng(OverlayLayer L, int pw, int ph, string path)
    {
        var (bw, bh) = BoxSize(L);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, pw, ph));
            dc.PushTransform(new ScaleTransform(pw / bw, ph / bh));
            dc.DrawDrawing(MaskDrawing(L, bw, bh));
            dc.Pop();
        }
        SavePng(dv, pw, ph, path);
    }

    /// Renders the border as a transparent PNG
    public static void RenderBorderPng(OverlayLayer L, int pw, int ph, string path)
    {
        var (bw, bh) = BoxSize(L);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(pw / bw, ph / bh));
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, bw, bh)));
            dc.DrawGeometry(null, new Pen(B(L.BorderColor), L.BorderW * ((L.Mask ?? "none") == "none" ? 1 : L.MaskScale)) { LineJoin = PenLineJoin.Round }, BorderGeo(L, bw, bh));
            dc.Pop();
            dc.Pop();
        }
        SavePng(dv, pw, ph, path);
    }

    static void SavePng(Visual v, int pw, int ph, string path)
    {
        var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(v);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }


    static FrameworkElement BuildShape(OverlayLayer L)
    {
        var c = B(L.C1);
        FrameworkElement el = L.Key switch   // stored ids (Templates.Shapes)
        {
            "arrow" => new Path { Data = Geometry.Parse("M10,70 L330,70 M260,10 L330,70 L260,130"), Stroke = c, StrokeThickness = 18, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Width = 340, Height = 140 },
            "ring" => new Ellipse { Width = 380, Height = 250, Stroke = c, StrokeThickness = 14 },
            "box" => new Rectangle { Width = 420, Height = 260, Stroke = c, StrokeThickness = 14, RadiusX = 18, RadiusY = 18 },
            "filled_box" => new Rectangle { Width = 420, Height = 120, Fill = c, RadiusX = 10, RadiusY = 10 },
            "line" => new Rectangle { Width = 520, Height = 14, Fill = c, RadiusX = 7, RadiusY = 7 },
            "curved_arrow" => new Path { Data = Geometry.Parse("M14,170 C70,40 230,10 320,90 M262,98 L322,92 L300,36"), Stroke = c, StrokeThickness = 16, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Width = 340, Height = 190 },
            "scribble" => new Grid
            {
                Width = 400, Height = 250,
                Children =
                {
                    new Ellipse { Width = 380, Height = 220, Stroke = c, StrokeThickness = 9, RenderTransform = new RotateTransform(-5, 190, 110), Margin = new Thickness(10, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top },
                    new Ellipse { Width = 370, Height = 214, Stroke = c, StrokeThickness = 7, RenderTransform = new RotateTransform(3, 185, 107), Margin = new Thickness(18, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top },
                },
            },
            "sparkle" => new Path { Data = Star(4, 150, 34, 1), Fill = c, Width = 300, Height = 300, Stretch = Stretch.None },
            "heart" => new Path { Data = Geometry.Parse("M150,270 C30,180 0,120 0,80 C0,30 40,0 80,0 C115,0 140,20 150,45 C160,20 185,0 220,0 C260,0 300,30 300,80 C300,120 270,180 150,270 Z"), Fill = c, Width = 300, Height = 272 },
            "check" => new Path { Data = Geometry.Parse("M20,100 L95,170 L250,20"), Stroke = c, StrokeThickness = 30, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Width = 270, Height = 190 },
            "cross" => new Path { Data = Geometry.Parse("M20,20 L200,200 M200,20 L20,200"), Stroke = c, StrokeThickness = 30, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = 220, Height = 220 },
            "exclamation" => new Grid
            {
                Width = 220, Height = 220,
                Children =
                {
                    new Ellipse { Fill = c },
                    new TextBlock { Text = "!", FontFamily = new FontFamily("Segoe UI Black"), FontSize = 160, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -16, 0, 0) },
                },
            },
            _ => new Path { Data = Star(5, 170, 72, 1), Fill = c, Width = 340, Height = 340, Stretch = Stretch.None },
        };
        if (L.Shadow) el.Effect = Sh(20, 5, 0.5);
        return new Grid { Margin = new Thickness(10), Children = { el } };
    }

    static Geometry Star(int n, double ro, double ri, double ry)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            for (int i = 0; i < n * 2; i++)
            {
                double a = -Math.PI / 2 + i * Math.PI / n, r = i % 2 == 0 ? ro : ri;
                var p = new Point(ro + r * Math.Cos(a), ro * ry + r * Math.Sin(a) * ry);
                if (i == 0) c.BeginFigure(p, true, true); else c.LineTo(p, true, true);
            }
        }
        g.Freeze();
        return g;
    }

    static FrameworkElement BuildTemplate(OverlayLayer L)
    {
        var txt = B(L.TextColor);
        switch (L.Key)   // stored ids (Templates.All)
        {
            case "lower_third":
                {
                    var name = OT(L.Text, L.Font, 64, txt, al: TextAlignment.Left);
                    var sub = OT(Spaced(Up(L.Sub)), "Segoe UI Semibold", 28, B(L.C1), al: TextAlignment.Left);
                    sub.Margin = new Thickness(2, 6, 0, 0);
                    var sp = new StackPanel { Margin = new Thickness(30, 20, 44, 22), Children = { name, sub } };
                    var row = new StackPanel { Orientation = Orientation.Horizontal };
                    row.Children.Add(new Border { Width = 14, Background = B(L.C1) });
                    row.Children.Add(new Border { Background = B(L.C2, 0.9), Child = sp, CornerRadius = new CornerRadius(0, 10, 10, 0) });
                    row.Effect = Sh();
                    return row;
                }
            case "neon":
                {
                    var glow = OT(L.Text, L.Font, 120, B(L.C1), B(L.C1), 8);
                    glow.Effect = new BlurEffect { Radius = 34 };
                    var main = OT(L.Text, L.Font, 120, txt, B(L.C1), 3);
                    main.Effect = new DropShadowEffect { Color = L.C1, BlurRadius = 30, ShadowDepth = 0, Opacity = 1 };
                    return new Grid { Margin = new Thickness(40), Children = { glow, main } };
                }
            case "tag":
                {
                    var b = new Border
                    {
                        Background = B(L.C1), BorderBrush = Brushes.White, BorderThickness = new Thickness(8), CornerRadius = new CornerRadius(24),
                        Padding = new Thickness(42, 14, 42, 20), Child = OT(L.Text, L.Font, 86, txt),
                        RenderTransform = new RotateTransform(-4), RenderTransformOrigin = Centre, Effect = Sh(30, 10, 0.5),
                    };
                    return new Grid { Margin = new Thickness(30), Children = { b } };
                }
            case "cinema":
                {
                    var top = OT(Spaced(Up(L.Sub)), "Segoe UI Semibold", 28, B(L.C1));
                    top.Margin = new Thickness(0, 0, 0, 8);
                    var main = OT(Spaced(Up(L.Text)), L.Font, 104, txt);
                    var g = new Grid();
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var l1 = new Rectangle { Width = 140, Height = 3, Fill = B(L.TextColor, 0.7), Margin = new Thickness(0, 0, 30, 0), VerticalAlignment = VerticalAlignment.Center };
                    var l2 = new Rectangle { Width = 140, Height = 3, Fill = B(L.TextColor, 0.7), Margin = new Thickness(30, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(main, 1); Grid.SetColumn(l2, 2);
                    g.Children.Add(l1); g.Children.Add(main); g.Children.Add(l2);
                    return new StackPanel { Children = { top, g }, Effect = Sh(30, 4, 0.6) };
                }
            case "news":
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal };
                    row.Children.Add(new Border { Background = B(L.C1), Padding = new Thickness(26, 12, 26, 14), Child = OT(Up(L.Sub), "Segoe UI Black", 40, Brushes.White) });
                    row.Children.Add(new Border { Background = B(L.C2), Padding = new Thickness(30, 12, 44, 14), Child = OT(L.Text, L.Font, 42, txt, al: TextAlignment.Left) });
                    var strip = new Rectangle { Height = 8, Fill = B(L.C1) };
                    return new StackPanel { Children = { row, strip }, Effect = Sh() };
                }
            case "bubble":
                {
                    var b = new Border
                    {
                        Background = B(L.C1), BorderBrush = B(L.C2), BorderThickness = new Thickness(7), CornerRadius = new CornerRadius(50),
                        Padding = new Thickness(50, 26, 50, 32), Child = OT(L.Text, L.Font, 72, txt),
                    };
                    var tail = new Path
                    {
                        Data = Geometry.Parse("M0,-9 L14,70 L64,-9"), Fill = B(L.C1), Stroke = B(L.C2), StrokeThickness = 7, StrokeLineJoin = PenLineJoin.Round,
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(80, 0, 0, -60),
                    };
                    return new Grid { Margin = new Thickness(10, 10, 10, 70), Children = { b, tail }, Effect = Sh(24, 8, 0.45) };
                }
            case "gradient":
                {
                    var lg = new LinearGradientBrush(L.C1, L.C2, 90); lg.Freeze();
                    var t = OT(L.Text, L.Font, 130, lg.AsBrush(), txt, 7);
                    t.Effect = Sh(20, 10, 0.6);
                    return new Grid { Margin = new Thickness(20), Children = { t } };
                }
            case "pop3d":
                {
                    var g = new Grid { Margin = new Thickness(10, 10, 30, 30) };
                    for (int i = 12; i >= 1; i--)
                    {
                        var c = OT(L.Text, L.Font, 130, B(L.C2), B(L.C2), 7);
                        c.RenderTransform = new TranslateTransform(i * 1.6, i * 1.6);
                        g.Children.Add(c);
                    }
                    g.Children.Add(OT(L.Text, L.Font, 130, B(L.C1), txt, 7));
                    return g;
                }
            case "subscribe":
                {
                    var icon = new Grid { Width = 66, Height = 66, VerticalAlignment = VerticalAlignment.Center };
                    icon.Children.Add(new Ellipse { Fill = Brushes.White });
                    icon.Children.Add(new Path { Data = Geometry.Parse("M0,0 L24,14 L0,28 Z"), Fill = B(L.C1), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0) });
                    var t = OT(L.Text, L.Font, 54, txt);
                    t.Margin = new Thickness(18, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center;
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, t } };
                    return new Border { Background = B(L.C1), CornerRadius = new CornerRadius(60), Padding = new Thickness(18, 14, 42, 16), Child = row, Effect = Sh(26, 8, 0.5) };
                }
            case "highlight":
                {
                    var hl = new Border
                    {
                        Background = B(L.C1), CornerRadius = new CornerRadius(6), Height = 46, VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(-22, 0, -22, 6), RenderTransform = new SkewTransform(-12, -0.8), RenderTransformOrigin = Centre,
                    };
                    return new Grid { Margin = new Thickness(36, 10, 36, 10), Children = { hl, OT(L.Text, L.Font, 90, txt) } };
                }
            case "frame":
                {
                    var main = OT(Spaced(Up(L.Text)), L.Font, 76, txt);
                    var sub = OT(L.Sub, L.Font, 34, B(L.C1));
                    sub.Margin = new Thickness(0, 6, 0, 0);
                    var inner = new Border { BorderBrush = B(L.C1), BorderThickness = new Thickness(2), Padding = new Thickness(54, 24, 54, 26), Child = new StackPanel { Children = { main, sub } } };
                    return new Border { BorderBrush = B(L.C1), BorderThickness = new Thickness(5), Padding = new Thickness(10), Child = inner, Background = B(L.C2, 0.55), Effect = Sh() };
                }
            case "burst":
                {
                    var t = OT(L.Text, L.Font, 78, txt, B(L.C2), 7);
                    t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    double ro = Math.Max(190, t.DesiredSize.Width * 0.62), ri = ro * 0.84;
                    var star = new Path { Data = Star(16, ro, ri, 0.82), Fill = B(L.C1), Stroke = B(L.C2), StrokeThickness = 8, StrokeLineJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center;
                    t.RenderTransform = new RotateTransform(-8); t.RenderTransformOrigin = Centre;
                    return new Grid { Margin = new Thickness(10), Children = { star, t }, Effect = Sh(20, 8, 0.45) };
                }
            case "location":
                {
                    var pin = new Grid { Width = 86, Height = 86, VerticalAlignment = VerticalAlignment.Center };
                    pin.Children.Add(new Ellipse { Fill = B(L.C1) });
                    pin.Children.Add(new TextBlock { Text = "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 42, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                    var t = OT(L.Text, L.Font, 58, txt, al: TextAlignment.Left);
                    var s = OT(L.Sub, "Segoe UI Semibold", 32, B(L.TextColor, 0.8), al: TextAlignment.Left);
                    var sp = new StackPanel { Margin = new Thickness(20, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { t, s } };
                    return new StackPanel { Orientation = Orientation.Horizontal, Children = { pin, sp }, Effect = Sh(24, 4, 0.75) };
                }
            case "glitch":
                {
                    var a = OT(L.Text, L.Font, 120, B(L.C1)); a.RenderTransform = new TranslateTransform(-8, 3);
                    var b = OT(L.Text, L.Font, 120, B(L.C2)); b.RenderTransform = new TranslateTransform(8, -3);
                    var c = OT(L.Text, L.Font, 120, txt);
                    return new Grid { Margin = new Thickness(24), Children = { a, b, c }, Effect = Sh(20, 6, 0.5) };
                }
            case "quote":
                {
                    var q = new TextBlock { Text = "\u201C", FontFamily = new FontFamily("Georgia"), FontSize = 170, Foreground = B(L.C1), Margin = new Thickness(-6, -46, 0, -100), HorizontalAlignment = HorizontalAlignment.Left };
                    var t = OT(L.Text, L.Font, 64, txt, al: TextAlignment.Left);
                    var who = OT("— " + L.Sub, "Segoe UI Semibold", 30, B(L.C1), al: TextAlignment.Left);
                    who.Margin = new Thickness(0, 16, 0, 0);
                    return new Border { Background = B(L.C2, 0.78), CornerRadius = new CornerRadius(18), Padding = new Thickness(48, 30, 56, 34), Child = new StackPanel { Children = { q, t, who } }, Effect = Sh() };
                }
            case "number":
                {
                    var circle = new Grid { Width = 124, Height = 124, VerticalAlignment = VerticalAlignment.Center };
                    circle.Children.Add(new Ellipse { Fill = B(L.C1) });
                    var n = OT(L.Sub, "Segoe UI Black", 68, Brushes.White); n.HorizontalAlignment = HorizontalAlignment.Center; n.VerticalAlignment = VerticalAlignment.Center;
                    circle.Children.Add(n);
                    var t = OT(L.Text, L.Font, 62, txt, al: TextAlignment.Left); t.Margin = new Thickness(26, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center;
                    return new StackPanel { Orientation = Orientation.Horizontal, Children = { circle, t }, Effect = Sh(26, 4, 0.75) };
                }
            case "like":
                {
                    var icon = new TextBlock { Text = "\uE8E1", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 50, Foreground = B(L.C1), VerticalAlignment = VerticalAlignment.Center };
                    var t = OT(L.Text, L.Font, 52, txt); t.Margin = new Thickness(18, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center;
                    return new Border { Background = B(L.C2), CornerRadius = new CornerRadius(60), Padding = new Thickness(32, 16, 42, 18), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, t } }, Effect = Sh(26, 8, 0.45) };
                }
            case "username":
                {
                    var lg = new LinearGradientBrush(L.C1, L.C2, 45); lg.Freeze();
                    var ic = new Grid { Width = 86, Height = 86, VerticalAlignment = VerticalAlignment.Center };
                    ic.Children.Add(new Ellipse { Fill = lg.AsBrush() });
                    ic.Children.Add(new TextBlock { Text = "\uE77B", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 40, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                    var t = OT(L.Text, L.Font, 54, txt, al: TextAlignment.Left); t.Margin = new Thickness(18, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center;
                    return new StackPanel { Orientation = Orientation.Horizontal, Children = { ic, t }, Effect = Sh(24, 4, 0.75) };
                }
            case "stripe":
                {
                    var stripes = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(34, 34), MappingMode = BrushMappingMode.Absolute, SpreadMethod = GradientSpreadMethod.Repeat };
                    stripes.GradientStops.Add(new GradientStop(L.C1, 0)); stripes.GradientStops.Add(new GradientStop(L.C1, 0.5));
                    stripes.GradientStops.Add(new GradientStop(L.C2, 0.5)); stripes.GradientStops.Add(new GradientStop(L.C2, 1));
                    stripes.Freeze();
                    var mid = new Border { Background = B(L.C1), Padding = new Thickness(46, 6, 46, 10), Child = OT(Spaced(Up(L.Text)), L.Font, 84, txt) };
                    return new StackPanel { Children = { new Border { Height = 24, Background = stripes.AsBrush() }, mid, new Border { Height = 24, Background = stripes.AsBrush() } }, Effect = Sh(24, 8, 0.5) };
                }
            case "two_lines":
                {
                    var top = OT(Spaced(Up(L.Sub)), "Segoe UI Semibold", 38, txt);
                    var big = OT(L.Text, L.Font, 120, B(L.C1));
                    big.Margin = new Thickness(0, -6, 0, 0);
                    return new StackPanel { Children = { top, big }, Effect = Sh(26, 6, 0.6) };
                }
            case "outline":
                {
                    var t = OT(L.Text, L.Font, 140, Brushes.Transparent, txt, 3.5);
                    t.Effect = Sh(14, 3, 0.5);
                    return new Grid { Margin = new Thickness(16), Children = { t } };
                }
            case "price":
                {
                    var t = OT(L.Text, L.Font, 84, txt);
                    t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    double w = t.DesiredSize.Width + 90, h = 150;
                    var geo = new GeometryGroup { FillRule = FillRule.EvenOdd };
                    geo.Children.Add(Geometry.Parse($"M70,0 L{TimeFmt.F(w + 70)},0 L{TimeFmt.F(w + 70)},{h} L70,{h} L0,{h / 2} Z"));
                    geo.Children.Add(new EllipseGeometry(new Point(46, h / 2), 13, 13));
                    var tag = new Path { Data = geo, Fill = B(L.C1) };
                    t.HorizontalAlignment = HorizontalAlignment.Left; t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(100, 0, 0, 0);
                    var g = new Grid { Width = w + 70, Height = h, Children = { tag, t } };
                    return new Grid { Margin = new Thickness(30), Children = { g }, RenderTransform = new RotateTransform(-6), RenderTransformOrigin = Centre, Effect = Sh(24, 8, 0.5) };
                }
            case "comment":
                {
                    var av = new Grid { Width = 74, Height = 74, VerticalAlignment = VerticalAlignment.Top };
                    av.Children.Add(new Ellipse { Fill = B(L.C1) });
                    var ini = OT(string.IsNullOrEmpty(L.Sub) ? "?" : Loc.Upper(L.Sub.Substring(0, 1)), "Segoe UI Black", 36, Brushes.White);
                    ini.HorizontalAlignment = HorizontalAlignment.Center; ini.VerticalAlignment = VerticalAlignment.Center;
                    av.Children.Add(ini);
                    var name = OT(L.Sub, "Segoe UI Black", 30, B(L.C2), al: TextAlignment.Left);
                    var msg = OT(L.Text, L.Font, 38, txt, al: TextAlignment.Left); msg.Margin = new Thickness(0, 4, 0, 0);
                    var sp = new StackPanel { Margin = new Thickness(18, 4, 0, 0), Children = { name, msg } };
                    return new Border { Background = Brushes.White, CornerRadius = new CornerRadius(26), Padding = new Thickness(22, 20, 40, 24), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { av, sp } }, Effect = Sh(26, 8, 0.4) };
                }
            case "underline":
                {
                    var t = OT(L.Text, L.Font, 100, txt);
                    var bar = new Rectangle { Height = 16, Fill = B(L.C1), RadiusX = 8, RadiusY = 8, Margin = new Thickness(0, 4, 0, 0) };
                    var sub = OT(L.Sub, "Segoe UI Semibold", 34, B(L.TextColor, 0.85)); sub.Margin = new Thickness(0, 12, 0, 0);
                    return new StackPanel { Children = { t, bar, sub }, Effect = Sh(24, 5, 0.6) };
                }
            default: // "text_box" (box)
                {
                    var t = OT(L.Text, L.Font, 64, txt);
                    var line = new Rectangle { Height = 8, Width = 90, Fill = B(L.C1), RadiusX = 4, RadiusY = 4, Margin = new Thickness(0, 14, 0, 0) };
                    return new Border { Background = B(L.C2, 0.8), CornerRadius = new CornerRadius(18), Padding = new Thickness(44, 26, 44, 28), Child = new StackPanel { Children = { t, line } }, Effect = Sh() };
                }
        }
    }

    // ---------------------------------------------------------------- placement and animation
    public static double DesignK(double w, double h) => Math.Min(w, h) / 1080.0;

    /// In / out animation at time o. total: output duration; if the layer runs past the video's end, the out animation is relative
    /// to the video's end (same as FF.BuildExport: en = min(End, total); consistency-21)
    public static (double op, double dx, double dy, double sc) Anim(OverlayLayer L, double o, double W, double H, double total = double.PositiveInfinity)
    {
        double end = Math.Min(L.End, total), len = end - L.Start;
        if (L.Anim == "none" || len <= 0) return (1, 0, 0, 1);
        double d = Math.Min(0.4, len / 2);
        double pin = L.NoAnimIn ? 1 : Math.Clamp((o - L.Start) / d, 0, 1), pout = L.NoAnimOut ? 1 : Math.Clamp((end - o) / d, 0, 1);
        double lin = Math.Min(pin, pout);
        double k = Math.Min(pin * (2 - pin), pout * (2 - pout));
        return L.Anim switch
        {
            "up" => (lin, 0, (1 - k) * 0.08 * H, 1),
            "down" => (lin, 0, -(1 - k) * 0.08 * H, 1),
            "left" => (lin, -(1 - k) * 0.12 * W, 0, 1),
            "right" => (lin, (1 - k) * 0.12 * W, 0, 1),
            "fly_left" => (lin, -(1 - k) * 0.8 * W, 0, 1),
            "fly_right" => (lin, (1 - k) * 0.8 * W, 0, 1),
            "fly_up" => (lin, 0, (1 - k) * 0.8 * H, 1),
            "fly_down" => (lin, 0, -(1 - k) * 0.8 * H, 1),
            "pop" => (lin, 0, 0, 0.6 + 0.4 * k),
            "zoom" => (lin, 0, 0, 1 + 0.6 * (1 - k)),
            "bounce" => (lin, 0, 0, 0.3 + 0.7 * k + 0.28 * Math.Sin(Math.PI * k)),
            _ => (lin, 0, 0, 1),
        };
    }

    /// Places the element on the canvas at the layer's position (center = X,Y)
    public static void Place(FrameworkElement el, OverlayLayer L, double W, double H, double dx = 0, double dy = 0, double sc = 1)
    {
        el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var ds = el.DesiredSize;
        double k = DesignK(W, H) * L.Scale * sc;
        el.RenderTransformOrigin = Centre;
        var tg = new TransformGroup();
        tg.Children.Add(new ScaleTransform(k, k));
        tg.Children.Add(new RotateTransform(L.Rotation));
        tg.Children.Add(new TranslateTransform(dx, dy));
        el.RenderTransform = tg;
        Canvas.SetLeft(el, L.X * W - ds.Width / 2);
        Canvas.SetTop(el, L.Y * H - ds.Height / 2);
    }

    /// Export description of a video layer (IP4: SHARED by the app and cutline-cli; preview = export).
    /// tot: output duration. fileHasAudio: the file really has an audio stream (probe). trackAudible: its track is not muted.
    /// audioOnly: MP3 export; no PNGs are drawn, only an audible layer is returned. On a keyframed layer position, size,
    /// rotation and opacity come from the keyframes (FF expressions), not the preview's current interpolated value.
    public static OverlayRender VideoForExport(OverlayLayer L, int W, int H, double tot, string dir, int i, bool fileHasAudio, bool trackAudible, string aiMask, bool audioOnly = false)
    {
        if (L == null || L.Kind != LayerKind.Video || string.IsNullOrEmpty(L.VideoPath)) return null;
        double end = Math.Min(Math.Min(L.End, tot), LayerLink.VideoEnd(L));
        if (end <= L.Start + 0.02) return null;
        double vol = LayerLink.AudioLevel(L);
        bool audio = fileHasAudio && trackAudible && vol > 0.001;
        if (audioOnly && !audio) return null;
        bool keyed = KeyAnim.Has(L);
        var S = keyed ? KeyAnim.Stored(L) : L;
        double ks = keyed ? Math.Max(0.02, L.Keys.Max(k => k.Scale)) : Math.Max(0.02, S.Scale);
        var (bw, bh) = BoxSize(L);
        double k = DesignK(W, H) * ks;
        static int Ev(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);
        int pw = Ev(bw * k), ph = Ev(bh * k);
        var r = new OverlayRender
        {
            Video = L.VideoPath, SrcIn = Math.Max(0, L.SrcIn), Speed = LayerLink.SpeedOf(L), Start = L.Start, End = end, W = pw, H = ph,
            Cx = S.X * W, Cy = S.Y * H, Rot = S.Rotation, Op = S.Opacity, Anim = L.Anim, AnimIn = !L.NoAnimIn, AnimOut = !L.NoAnimOut, VW = W, VH = H,
            Volume = vol, Audio = audio, Mute = L.Mute, AiMask = audioOnly ? null : aiMask,
            Reverse = L.Reverse, Bright = L.Bright, Contrast = L.Contrast, Sat = L.Sat, Gamma = L.Gamma,
            Crop = L.HasCrop ? CropOf(L) : default,
            Keys = keyed ? L.Keys.OrderBy(x => x.T).Select(x => x.Clone()).ToList() : null, KeyScale = ks,
        };
        if (!audioOnly && dir != null)
        {
            if (HasMask(L)) { r.MaskPng = System.IO.Path.Combine(dir, $"m{i:000}.png"); RenderMaskPng(L, pw, ph, r.MaskPng); }
            if (L.BorderW > 0.2) { r.BorderPng = System.IO.Path.Combine(dir, $"b{i:000}.png"); RenderBorderPng(L, pw, ph, r.BorderPng); }
        }
        return r;
    }

    /// Keyframed image / text / template layer (consistency-13): a single PNG (at the largest keyframe scale, unrotated, fully opaque,
    /// PNG center = element center) + time-based position / scale / rotation / opacity expressions in FF as for video layers (KeyExpr:
    /// same curve as KeyAnim.Apply in preview). No frame-by-frame rendering: preparation is instant, the UI doesn't freeze. Call on the STA (UI) thread.
    public static OverlayRender KeyedForExport(OverlayLayer L, int W, int H, double tot, string path)
    {
        double end = Math.Min(L.End, tot);
        if (L.Keys == null || L.Keys.Count == 0 || end <= L.Start + 0.02) return null;
        var keys = L.Keys.OrderBy(k => k.T).Select(k => k.Clone()).ToList();
        double ks = Math.Max(0.02, keys.Max(k => k.Scale));
        var c = L.Clone();
        c.Frame = null; c.Keys = null;
        c.X = 0.5; c.Y = 0.5; c.Scale = ks; c.Rotation = 0; c.Opacity = 1;
        var r = RenderPng(c, W, H, path);
        if (r.IsEmpty) return null;
        return new OverlayRender
        {
            Png = path, X = r.X, Y = r.Y, W = r.Width, H = r.Height, Start = L.Start, End = end,
            Anim = L.Anim, AnimIn = !L.NoAnimIn, AnimOut = !L.NoAnimOut, VW = W, VH = H, Keys = keys, KeyScale = ks,
        };
    }

    /// Renders the layer to a transparent PNG for export; returns its top-left position in the video (may be outside the canvas, negative).
    /// The part overflowing the canvas is NOT cropped and the PNG is symmetric around the layer's center: scale animations (pop, bounce)
    /// grow from the element's own center in ffmpeg, and parts outside the frame don't look cut when they move in; same as preview
    /// (consistency-14). ffmpeg overlay draws negative positions.
    public static Int32Rect RenderPng(OverlayLayer L, int W, int H, string path)
    {
        var canvas = new Canvas { Width = W, Height = H };
        var el = Build(L);
        el.Opacity = L.Opacity;
        canvas.Children.Add(el);
        Place(el, L, W, H);
        canvas.Measure(new Size(W, H));
        canvas.Arrange(new Rect(0, 0, W, H));
        canvas.UpdateLayout();
        var r = el.TransformToAncestor(canvas).TransformBounds(new Rect(el.RenderSize));
        double m = 90 * DesignK(W, H) * L.Scale;
        r.Inflate(m, m);
        if (r.IsEmpty || r.Width < 2 || r.Height < 2) return Int32Rect.Empty;
        // box symmetric around the center (overlay_w/2 center in ffmpeg = layer center)
        double cx = Math.Round(L.X * W), cy = Math.Round(L.Y * H);
        int hw = (int)Math.Ceiling(Math.Max(cx - r.Left, r.Right - cx)) + 1, hh = (int)Math.Ceiling(Math.Max(cy - r.Top, r.Bottom - cy)) + 1;
        int x0 = (int)cx - hw, y0 = (int)cy - hh, x1 = (int)cx + hw, y1 = (int)cy + hh;
        // nothing to draw if it doesn't intersect the canvas at all
        if (x1 <= 0 || y1 <= 0 || x0 >= W || y0 >= H) return Int32Rect.Empty;
        // memory limit: at most half a canvas around the canvas (hugely scaled layer)
        x0 = Math.Max(x0, -W / 2); y0 = Math.Max(y0, -H / 2); x1 = Math.Min(x1, W + W / 2); y1 = Math.Min(y1, H + H / 2);
        int w = Math.Max(2, x1 - x0), h = Math.Max(2, y1 - y0);
        var host = new Canvas { Width = w, Height = h };
        host.Children.Add(canvas);
        Canvas.SetLeft(canvas, -x0); Canvas.SetTop(canvas, -y0);
        host.Measure(new Size(w, h));
        host.Arrange(new Rect(0, 0, w, h));
        host.UpdateLayout();
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(host);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
        return new Int32Rect(x0, y0, w, h);
    }
}

/// Prepared layer passed to ffmpeg on export
public class OverlayRender
{
    public string Png;
    public int X, Y, W, H;
    public double Start, End;
    public string Anim;
    public bool AnimIn = true, AnimOut = true;   // on a split layer the cut side has no animation
    public double VW, VH;

    // video layer (instead of Png)
    public string Video, MaskPng, BorderPng, AiMask;
    public double SrcIn, Rot, Op = 1, Cx, Cy, Volume = 1;
    public double Speed = 1;   // video layer speed (source seconds / output seconds)
    public bool Audio, Mute;   // Audio: the file has audio and the track is audible; Mute: the layer is muted (no audio chain is built)
    public bool Reverse;                                   // UX round 2: video layer reversed
    public double Bright, Contrast = 1, Sat = 1, Gamma = 1;   // UX round 2: video layer color (eq)
    public (double l, double t, double r, double b) Crop;      // DD1: cropped edges of the source (fraction; ffmpeg crop, before scaling)
    /// Video layer keyframes (T = output seconds from Start; null = static). W/H are drawn at KeyScale size,
    /// each frame is scaled down by Scale(t) / KeyScale (same curve as KeyAnim interpolation in preview).
    public List<LayerKey> Keys;
    public double KeyScale = 1;
    public bool IsVideo => Video != null;
    public OverlayRender Clone() { var c = (OverlayRender)MemberwiseClone(); c.Keys = Keys?.Select(k => k.Clone()).ToList(); return c; }
}
