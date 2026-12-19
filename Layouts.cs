using System.Windows.Media;

namespace VideoEditor;

/// Preset layouts for image / video layers (shared by the app and cutline-cli)
public static class Layouts
{
    public static readonly string[] Keys = { "full", "pip", "circle", "split" };

    /// Preset layouts: sets box aspect, mask, size and position
    public static void Apply(OverlayLayer L, string key, double W, double H)
    {
        double K = OverlayRenderer.DesignK(W, H), m = 0.035 * Math.Min(W, H);
        double pw, ph;
        L.Rotation = 0;
        switch (key)
        {
            case "circle":
                L.Aspect = 1; L.Mask = "circle"; L.Feather = 0; L.BorderW = 8; L.BorderColor = Colors.White;
                pw = ph = 0.38 * Math.Min(W, H);
                L.X = (W - m - pw / 2) / W; L.Y = (m + ph / 2) / H;
                break;
            case "split":
                L.Mask = "none"; L.Feather = 0; L.BorderW = 0;
                if (W >= H) { pw = W / 2; ph = H; L.X = 0.75; L.Y = 0.5; }
                else { pw = W; ph = H / 2; L.X = 0.5; L.Y = 0.75; }
                L.Aspect = pw / ph;
                break;
            case "full":
                L.Mask = "none"; L.Feather = 0; L.BorderW = 0; L.Aspect = W / H;
                pw = W; ph = H; L.X = 0.5; L.Y = 0.5;
                break;
            default: // pip: small, in a corner
                L.Aspect = 0; L.Mask = "rounded"; L.Corner = 0.12; L.Feather = 0; L.BorderW = 0;
                var (bw0, bh0) = OverlayRenderer.BoxSize(L);
                pw = 0.36 * Math.Min(W, H) * Math.Max(1, bw0 / bh0); ph = pw * bh0 / bw0;
                if (ph > 0.45 * H) { ph = 0.45 * H; pw = ph * bw0 / bh0; }
                L.X = (W - m - pw / 2) / W; L.Y = (m + ph / 2) / H;
                break;
        }
        var (bw, bh) = OverlayRenderer.BoxSize(L);
        L.Scale = Math.Max(0.02, pw / (bw * K));
    }
}
