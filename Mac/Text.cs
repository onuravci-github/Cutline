using System.Globalization;
using Avalonia.Media;

namespace VideoEditor;

/// <summary>Colour emojis in subtitles and titles (Apple Color Emoji; the Windows version reads Segoe UI Emoji itself).</summary>
public static class ColorEmoji
{
    public static readonly FontFamily Family = new(OperatingSystem.IsMacOS() ? "Apple Color Emoji" : "Segoe UI Emoji");
    static readonly Typeface Face = new(Family);
    static readonly Dictionary<int, bool> Known = new();

    static bool Has(int cp)
    {
        lock (Known)
        {
            if (Known.TryGetValue(cp, out var h)) return h;
            // text symbols such as → or ✓ stay in the text's own font
            var s = char.ConvertFromUtf32(cp);
            bool emoji = cp >= 0x1F000 || cp is >= 0x2600 and < 0x27C0 or 0x2B50 or 0x2B55 or 0x231A or 0x231B or 0x23F0 or 0x23F3 or 0x2B06 or 0x2B07 or 0x2B05;
            try { emoji = emoji && Face.GlyphTypeface is { } g && g.CharacterToGlyphMap.TryGetGlyph(cp, out var id) && id != 0; } catch { emoji = false; }
            return Known[cp] = emoji;
        }
    }

    static System.Windows.Media.FormattedText Ft(int cp, double size) => new(char.ConvertFromUtf32(cp), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, Brushes.White, 1);

    /// <summary>Width if it is an emoji that can be drawn in colour, otherwise 0.</summary>
    public static double Advance(int cp, double size) => cp >= 0x2000 && Has(cp) ? Ft(cp, size).WidthIncludingTrailingWhitespace : 0;

    /// <summary>Apple's emojis are pictures without an outline: no outline or shadow around them.</summary>
    public static Geometry Silhouette(int cp, double size, Point o) => null;

    public static void Draw(System.Windows.Media.DrawingContext dc, int cp, double size, Point o, Color fg)
    {
        var t = Ft(cp, size);
        dc.DrawText(t, new Point(o.X, o.Y - t.Baseline));
    }

    /// <summary>Text drawn as an outline has no emojis in it: they are painted over their empty places.</summary>
    public static void DrawOver(System.Windows.Media.DrawingContext dc, System.Windows.Media.FormattedText ft, string text, Point at)
    {
        bool any = false;
        ft.SetForegroundBrush(Brushes.Transparent);
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
            int n = cp > 0xFFFF ? 2 : 1;
            if (cp >= 0x2000 && Has(cp)) { any = true; ft.SetFontFamily(Family, i, n); ft.SetForegroundBrush(Brushes.White, i, n); }
            i += n - 1;
        }
        if (any) dc.DrawText(ft, at);
    }
}
