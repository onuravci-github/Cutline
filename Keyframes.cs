using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VideoEditor;

/// Layer keyframe: T = seconds from the layer's start (output time)
public class LayerKey
{
    public double T, X = 0.5, Y = 0.5, Scale = 1, Rotation, Opacity = 1;
    public LayerKey Clone() => (LayerKey)MemberwiseClone();
}

/// Keyframe animation: values move smoothly (ease in-out) between two keyframes.
/// In preview it is applied to the layer's fields (project save and undo do not see these interpolated values: Stored);
/// in export a single PNG + ffmpeg expressions with the same curve (OverlayRenderer.KeyedForExport, FF.KeyExpr).
public static class KeyAnim
{
    public static bool Has(OverlayLayer L) => L.Keys != null && L.Keys.Count > 0;

    static double Ease(double u) => u * u * (3 - 2 * u);

    /// Writes the values at time rel into the layer
    public static void Apply(OverlayLayer L, double rel)
    {
        if (!Has(L)) return;
        var k = L.Keys;
        LayerKey a = k[0], b = k[^1];
        if (rel <= a.T) { Set(L, a); return; }
        if (rel >= b.T) { Set(L, b); return; }
        for (int i = 0; i < k.Count - 1; i++)
            if (rel >= k[i].T && rel <= k[i + 1].T) { a = k[i]; b = k[i + 1]; break; }
        double u = Ease(Math.Clamp((rel - a.T) / Math.Max(1e-6, b.T - a.T), 0, 1));
        double M(double x, double y) => x + (y - x) * u;
        L.X = M(a.X, b.X); L.Y = M(a.Y, b.Y); L.Scale = M(a.Scale, b.Scale); L.Rotation = M(a.Rotation, b.Rotation); L.Opacity = M(a.Opacity, b.Opacity);
    }

    static void Set(OverlayLayer L, LayerKey k) { L.X = k.X; L.Y = k.Y; L.Scale = k.Scale; L.Rotation = k.Rotation; L.Opacity = k.Opacity; }

    /// The preview writes the current interpolated value into a keyframed layer's position fields. So that the saved /
    /// compared state does not depend on it: a copy of the keyframed layer with position fields from the first keyframe.
    /// A layer without keyframes is returned as is.
    public static OverlayLayer Stored(OverlayLayer L)
    {
        if (!Has(L)) return L;
        var c = L.Clone();
        c.Frame = null;
        Set(c, L.Keys[0]);
        return c;
    }

    /// The layer's start moved delta seconds forward (+) or back (−) (trim): keyframes stay at their moments in the video.
    /// Keyframes before the new start are dropped; a keyframe with the interpolated value is put at the new start instead
    /// (so the animation's starting state is not lost).
    public static List<LayerKey> ShiftStart(List<LayerKey> keys0, double delta)
    {
        var k = keys0.Select(x => { var c = x.Clone(); c.T -= delta; return c; }).OrderBy(x => x.T).ToList();
        if (k.Count == 0 || k[0].T >= -1e-6) return k;
        var tmp = new OverlayLayer { Keys = k };
        Apply(tmp, 0);
        var res = k.Where(x => x.T > 1e-6).ToList();
        res.Insert(0, new LayerKey { T = 0, X = tmp.X, Y = tmp.Y, Scale = tmp.Scale, Rotation = tmp.Rotation, Opacity = tmp.Opacity });
        return res;
    }

    /// Splitting a layer at rel: both pieces get a keyframe with the interpolated value there (left piece at its end, right piece
    /// at its start, same pose). Returns: left piece keys (before rel + rel), right piece keys (0 + after rel; T relative to its new start).
    public static (List<LayerKey> left, List<LayerKey> right) SplitAt(List<LayerKey> keys, double rel)
    {
        var tmp = new OverlayLayer { Keys = keys.OrderBy(k => k.T).ToList() };
        Apply(tmp, rel);
        LayerKey Mid(double t) => new() { T = t, X = tmp.X, Y = tmp.Y, Scale = tmp.Scale, Rotation = tmp.Rotation, Opacity = tmp.Opacity };
        var left = tmp.Keys.Where(k => k.T < rel - 1e-6).Select(k => k.Clone()).ToList();
        left.Add(Mid(rel));
        var right = tmp.Keys.Where(k => k.T > rel + 1e-6).Select(k => { var c = k.Clone(); c.T -= rel; return c; }).ToList();
        right.Insert(0, Mid(0));
        return (left, right);
    }

    /// Resets the layer to the first keyframe's values (when removing the animation)
    public static void ToFirst(OverlayLayer L) { if (Has(L)) Set(L, L.Keys[0]); }

    /// Writes the layer's current values as a keyframe at rel (updates a nearby keyframe if there is one)
    public static LayerKey Upsert(OverlayLayer L, double rel, double tol)
    {
        L.Keys ??= new();
        var k = L.Keys.FirstOrDefault(x => Math.Abs(x.T - rel) <= tol);
        if (k == null) { k = new LayerKey { T = Math.Max(0, rel) }; L.Keys.Add(k); }
        k.X = L.X; k.Y = L.Y; k.Scale = L.Scale; k.Rotation = L.Rotation; k.Opacity = L.Opacity;
        L.Keys.Sort((p, q) => p.T.CompareTo(q.T));
        return k;
    }
}
