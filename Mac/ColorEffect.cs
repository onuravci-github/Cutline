using System.Windows.Media.Imaging;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using ABitmap = Avalonia.Media.Imaging.Bitmap;

namespace VideoEditor;

/// <summary>
/// Live colour adjustment on the GPU, the Mac counterpart of the Windows shader in ColorEffect.cs (same formula as ffmpeg's "eq" filter,
/// see there). Set on a container (VideoHost) it applies to every picture inside it.
/// </summary>
public sealed class ColorEffect
{
    const string Src = @"
uniform shader image;
uniform float brightness; uniform float contrast; uniform float saturation; uniform float gamma; uniform float kr; uniform float kb;
half4 main(float2 p) {
    float4 c = image.eval(p);
    float a = max(c.a, 0.0001);
    float3 rgb = c.rgb / a;
    float kg = 1.0 - kr - kb;
    float y = kr * rgb.r + kg * rgb.g + kb * rgb.b;
    float u = (rgb.b - y) / (2.0 * (1.0 - kb));
    float v = (rgb.r - y) / (2.0 * (1.0 - kr));
    float yt = (16.0 + 219.0 * y) / 255.0;
    yt = (yt - 0.5) * contrast + 0.5 + brightness;
    yt = pow(clamp(yt, 0.00001, 1.0), 1.0 / gamma);
    y = (yt * 255.0 - 16.0) / 219.0;
    u *= saturation;
    v *= saturation;
    float r = y + 2.0 * (1.0 - kr) * v;
    float b = y + 2.0 * (1.0 - kb) * u;
    float g = (y - kr * r - kb * b) / kg;
    return half4(half3(clamp(float3(r, g, b), 0.0, 1.0) * c.a), half(c.a));
}";
    static readonly SKRuntimeEffect Shader = SKRuntimeEffect.CreateShader(Src, out Err);
    static readonly string Err;
    public static bool Available => Shader != null;
    public static string Error => Err;

    // ---------------------------------------------------------------- where it applies
    public static readonly AttachedProperty<ColorEffect> FxProperty = AvaloniaProperty.RegisterAttached<ColorEffect, Visual, ColorEffect>("Fx", inherits: true);
    /// <summary>Applies the adjustment to all pictures inside this element.</summary>
    public static void Set(Visual v, ColorEffect fx) => v.SetValue(FxProperty, fx);
    public static ColorEffect For(Visual v)
    {
        var fx = v.GetValue(FxProperty);
        if (fx != null && !fx._users.Any(w => w.TryGetTarget(out var t) && t == v)) { fx._users.RemoveAll(w => !w.TryGetTarget(out _)); fx._users.Add(new(v)); }
        return fx;
    }
    readonly List<WeakReference<Visual>> _users = new();

    double _b, _c = 1, _s = 1, _g = 1, _kr = 0.2126, _kb = 0.0722;
    void Put(ref double f, double v) { if (f == v) return; f = v; foreach (var w in _users) if (w.TryGetTarget(out var t)) t.InvalidateVisual(); }
    public double Brightness { get => _b; set => Put(ref _b, value); }
    public double Contrast { get => _c; set => Put(ref _c, value); }
    public double Saturation { get => _s; set => Put(ref _s, value); }
    public double Gamma { get => _g; set => Put(ref _g, value); }
    public bool IsNeutral => Math.Abs(_b) < 1e-4 && Math.Abs(_c - 1) < 1e-4 && Math.Abs(_s - 1) < 1e-4 && Math.Abs(_g - 1) < 1e-4;

    public void SetMatrix(string m)
    {
        var (r, b) = m switch { "bt601" => (0.299, 0.114), "bt2020" => (0.2627, 0.0593), _ => (0.2126, 0.0722) };
        Put(ref _kr, r); Put(ref _kb, b);
    }

    // ---------------------------------------------------------------- drawing
    public void Draw(Avalonia.Media.DrawingContext c, ABitmap b, Rect from, Rect to)
    {
        if (to.Width <= 0 || to.Height <= 0) return;
        c.Custom(new Op(Snapshot.Of(b), from, to, [(float)_b, (float)_c, (float)_s, (float)_g, (float)_kr, (float)_kb]));
    }

    /// <summary>The bitmap's pixels at this moment, shared by the draw calls that use them and freed with the last one.</summary>
    sealed class Snapshot
    {
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ABitmap, Snapshot> Last = new();
        readonly SKImage _img; readonly int _ver; int _refs;
        Snapshot(ABitmap b, int ver)
        {
            _ver = ver;
            var sz = b.PixelSize;
            using var bmp = new SKBitmap(new SKImageInfo(sz.Width, sz.Height, SKColorType.Bgra8888, b.AlphaFormat == Avalonia.Platform.AlphaFormat.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul));
            b.CopyPixels(new PixelRect(sz), bmp.GetPixels(), bmp.ByteCount, bmp.RowBytes);
            bmp.SetImmutable();
            _img = SKImage.FromBitmap(bmp);
        }
        public static Snapshot Of(ABitmap b)
        {
            int ver = b is WriteableBitmap w ? w.Version : 0;
            lock (Last)
            {
                if (Last.TryGetValue(b, out var s) && s._ver == ver && s.Take()) return s;
                var n = new Snapshot(b, ver); n._refs = 2;   // one for the table, one for the caller
                if (s != null) { Last.Remove(b); s.Release(); }
                Last.Add(b, n);
                return n;
            }
        }
        bool Take() { lock (this) { if (_refs <= 0) return false; _refs++; return true; } }
        public void Release() { lock (this) if (--_refs == 0) _img.Dispose(); }
        public SKImage Image => _img;
        ~Snapshot() { if (_refs > 0) _img?.Dispose(); }
    }

    sealed class Op(Snapshot img, Rect from, Rect to, float[] u) : ICustomDrawOperation
    {
        public Rect Bounds => to;
        public bool HitTest(Point p) => to.Contains(p);
        public bool Equals(ICustomDrawOperation other) => false;
        int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) img.Release(); }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } f) return;
            using var lease = f.Lease();
            var c = lease.SkCanvas;
            float sx = (float)(to.Width / from.Width), sy = (float)(to.Height / from.Height);
            var m = SKMatrix.CreateScaleTranslation(sx, sy, (float)(to.X - from.X * sx), (float)(to.Y - from.Y * sy));
            using var pic = img.Image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), m);
            // not disposed itself: that would also dispose the shared shader
            var b = new SKRuntimeShaderBuilder(Shader);
            b.Children["image"] = pic;
            b.Uniforms["brightness"] = u[0]; b.Uniforms["contrast"] = u[1]; b.Uniforms["saturation"] = u[2]; b.Uniforms["gamma"] = u[3]; b.Uniforms["kr"] = u[4]; b.Uniforms["kb"] = u[5];
            using var sh = b.Build();
            b.Uniforms.Dispose(); b.Children.Dispose();
            using var paint = new SKPaint { Shader = sh, IsAntialias = true, Color = SKColors.White.WithAlpha((byte)Math.Clamp(lease.CurrentOpacity * 255, 0, 255)) };
            c.DrawRect((float)to.X, (float)to.Y, (float)to.Width, (float)to.Height, paint);
        }
    }
}
