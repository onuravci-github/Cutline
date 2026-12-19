namespace VideoEditor;

/// Renders transition frames pixel by pixel (BGRA). A = last frames of the outgoing clip, B = first frames of the incoming clip.
/// For every kind the cut moment (p = 0.5) coincides with the effect's peak; the total duration doesn't change.
public static class TransitionFx
{
    // ================================================================ helpers
    static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
    static float Smooth(float a, float b, float x) { float t = Clamp01((x - a) / (b - a)); return t * t * (3 - 2 * t); }
    static float InOutCubic(float t) => t < 0.5f ? 4 * t * t * t : 1 - MathF.Pow(-2 * t + 2, 3) / 2;
    static float InOutQuint(float t) => t < 0.5f ? 16 * t * t * t * t * t : 1 - MathF.Pow(-2 * t + 2, 5) / 2;
    static float InCubic(float t) => t * t * t;
    static float OutCubic(float t) => 1 - MathF.Pow(1 - t, 3);

    static float Mirror(float v, int max)
    {
        float m = max;
        if (m <= 0) return 0;
        float p = 2 * m;
        v %= p; if (v < 0) v += p;
        return v > m ? p - v : v;
    }

    /// Bilinear sampling (edges are mirrored)
    static void Sample(byte[] f, int W, int H, float x, float y, ref float b, ref float g, ref float r, float w = 1)
    {
        x = Mirror(x, W - 1); y = Mirror(y, H - 1);
        int x0 = (int)x, y0 = (int)y;
        int x1 = x0 + 1 < W ? x0 + 1 : x0, y1 = y0 + 1 < H ? y0 + 1 : y0;
        float fx = x - x0, fy = y - y0;
        int i00 = (y0 * W + x0) * 4, i10 = (y0 * W + x1) * 4, i01 = (y1 * W + x0) * 4, i11 = (y1 * W + x1) * 4;
        float w00 = (1 - fx) * (1 - fy) * w, w10 = fx * (1 - fy) * w, w01 = (1 - fx) * fy * w, w11 = fx * fy * w;
        b += f[i00] * w00 + f[i10] * w10 + f[i01] * w01 + f[i11] * w11;
        g += f[i00 + 1] * w00 + f[i10 + 1] * w10 + f[i01 + 1] * w01 + f[i11 + 1] * w11;
        r += f[i00 + 2] * w00 + f[i10 + 2] * w10 + f[i01 + 2] * w01 + f[i11 + 2] * w11;
    }

    static byte B8(float v) => v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5f);

    // ---- noise (value noise + fBm)
    static float Hash(int x, int y, int s)
    {
        uint h = (uint)(x * 374761393 + y * 668265263 + s * 1442695041);
        h = (h ^ (h >> 13)) * 1274126177;
        return ((h ^ (h >> 16)) & 0xFFFFFF) / 16777215f;
    }
    static float VNoise(float x, float y, int s)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        float fx = x - xi, fy = y - yi;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        float a = Hash(xi, yi, s), b = Hash(xi + 1, yi, s), c = Hash(xi, yi + 1, s), d = Hash(xi + 1, yi + 1, s);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }
    static float Fbm(float x, float y, int oct, int s)
    {
        float v = 0, amp = 0.5f, sum = 0;
        for (int i = 0; i < oct; i++) { v += VNoise(x, y, s + i * 17) * amp; sum += amp; x = x * 2.03f + 7.1f; y = y * 2.03f + 3.3f; amp *= 0.5f; }
        return v / sum;
    }

    /// Fire color: 0 black → dark red → orange → yellow → whitish
    static void FireColor(float f, out float r, out float g, out float b)
    {
        f = Clamp01(f);
        r = 255 * Clamp01(f * 2.6f);
        g = 255 * Clamp01((f - 0.32f) * 1.9f);
        b = 255 * Clamp01((f - 0.72f) * 2.8f) * 0.85f;
    }
    static float Screen(float a, float b) => 255 - (255 - a) * (255 - b) / 255f;

    // ================================================================ entry
    /// p = (i + 0.5) / n. a, b: the A and B frames to use for that frame.
    public static void Render(string kind, byte[] a, byte[] b, byte[] dst, int W, int H, int i, int n, Ctx ctx)
    {
        float p = (i + 0.5f) / n;
        switch (kind)
        {
            case "burn_up": Burn(a, b, dst, W, H, p, i, ctx, true); break;
            case "burn": Burn(a, b, dst, W, H, p, i, ctx, false); break;
            case "zoom_in": Zoom(a, b, dst, W, H, p, true); break;
            case "zoom_out": Zoom(a, b, dst, W, H, p, false); break;
            case "whip_left": Whip(a, b, dst, W, H, p, 1, 0); break;
            case "whip_right": Whip(a, b, dst, W, H, p, -1, 0); break;
            case "whip_up": Whip(a, b, dst, W, H, p, 0, 1); break;
            case "whip_down": Whip(a, b, dst, W, H, p, 0, -1); break;
            case "spin": Spin(a, b, dst, W, H, p); break;
            case "glitch": Glitch(a, b, dst, W, H, p, i); break;
            case "flash": Flash(a, b, dst, W, H, p); break;
            case "light_leak": Leak(a, b, dst, W, H, p); break;
            case "blur": BlurMix(a, b, dst, W, H, p, ctx); break;
            case "fadeblack": Dip(a, b, dst, W, H, p, 0); break;
            default: Mix(a, b, dst, W, H, InOutCubic(p)); break;
        }
    }

    /// Data prepared once per kind (noise field, blur buffers)
    public sealed class Ctx
    {
        public float[] Noise;   // full-resolution fBm (burn edge)
        public float[] Grad;    // per-pixel gradient of the noise (x, y)
        public float[] Tmp1, Tmp2;
    }

    public static Ctx Prepare(string kind, int W, int H)
    {
        var c = new Ctx();
        if (kind is "burn" or "burn_up")
        {
            var n = new float[W * H];
            float sc = 5.5f / Math.Min(W, H);   // ~5.5 waves across the short side
            bool up = kind == "burn_up";
            Parallel.For(0, H, y =>
            {
                for (int x = 0; x < W; x++)
                {
                    float wx = Fbm(x * sc * 0.7f, y * sc * 0.7f, 3, 91) * 2.2f;   // domain warp: organic edge
                    n[y * W + x] = Fbm(x * sc + wx, y * sc + wx * 0.7f, up ? 5 : 6, 11);
                }
            });
            c.Noise = n;
            var gr = new float[W * H * 2];
            Parallel.For(0, H, y =>
            {
                int y0 = Math.Max(0, y - 4), y1 = Math.Min(H - 1, y + 4);
                for (int x = 0; x < W; x++)
                {
                    int x0 = Math.Max(0, x - 4), x1 = Math.Min(W - 1, x + 4);
                    gr[(y * W + x) * 2] = (n[y * W + x1] - n[y * W + x0]) / Math.Max(1, x1 - x0);
                    gr[(y * W + x) * 2 + 1] = (n[y1 * W + x] - n[y0 * W + x]) / Math.Max(1, y1 - y0);
                }
            });
            c.Grad = gr;
        }
        if (kind == "blur") { c.Tmp1 = new float[W * H * 3]; c.Tmp2 = new float[W * H * 3]; }
        return c;
    }

    // ================================================================ kinds
    static void Mix(byte[] a, byte[] b, byte[] d, int W, int H, float m)
    {
        float k = 1 - m;
        Parallel.For(0, H, y =>
        {
            int o = y * W * 4;
            for (int x = 0; x < W; x++, o += 4)
            {
                d[o] = B8(a[o] * k + b[o] * m); d[o + 1] = B8(a[o + 1] * k + b[o + 1] * m); d[o + 2] = B8(a[o + 2] * k + b[o + 2] * m); d[o + 3] = 255;
            }
        });
    }

    static void Dip(byte[] a, byte[] b, byte[] d, int W, int H, float p, float col)
    {
        float k = p < 0.5f ? 1 - InOutCubic(p * 2) : InOutCubic((p - 0.5f) * 2);
        var s = p < 0.5f ? a : b;
        Parallel.For(0, H, y =>
        {
            int o = y * W * 4;
            for (int x = 0; x < W; x++, o += 4)
            {
                d[o] = B8(s[o] * k + col * (1 - k)); d[o + 1] = B8(s[o + 1] * k + col * (1 - k)); d[o + 2] = B8(s[o + 2] * k + col * (1 - k)); d[o + 3] = 255;
            }
        });
    }

    /// Zoom in / out: with radial motion blur; a short A-to-B blend in the middle
    static void Zoom(byte[] a, byte[] b, byte[] d, int W, int H, float p, bool inward)
    {
        float cx = (W - 1) / 2f, cy = (H - 1) / 2f;
        float u1 = Clamp01(p * 2), u2 = Clamp01((p - 0.5f) * 2);
        // A: inward → grows, outward → shrinks. B: comes from the opposite side as a continuation of the motion.
        float sA = inward ? 1 + 1.3f * InCubic(u1) : 1 / (1 + 0.32f * InCubic(u1));
        float sB = inward ? 1 / (1 + 0.32f * MathF.Pow(1 - u2, 3)) : 1 + 1.3f * MathF.Pow(1 - u2, 3);
        float kA = 0.32f * InCubic(u1), kB = 0.32f * MathF.Pow(1 - u2, 3);
        float m = Smooth(0.44f, 0.56f, p);
        const int taps = 14;
        Parallel.For(0, H, y =>
        {
            int o = y * W * 4;
            for (int x = 0; x < W; x++, o += 4)
            {
                float rb = 0, rg = 0, rr = 0;
                if (m < 1) Radial(a, W, H, x, y, cx, cy, sA, kA, inward, taps, (1 - m), ref rb, ref rg, ref rr);
                if (m > 0) Radial(b, W, H, x, y, cx, cy, sB, kB, inward, taps, m, ref rb, ref rg, ref rr);
                d[o] = B8(rb); d[o + 1] = B8(rg); d[o + 2] = B8(rr); d[o + 3] = 255;
            }
        });
    }

    static void Radial(byte[] f, int W, int H, float x, float y, float cx, float cy, float s, float k, bool inward, int taps, float w, ref float b, ref float g, ref float r)
    {
        int n = k < 0.004f ? 1 : taps;
        float ww = w / n;
        for (int j = 0; j < n; j++)
        {
            float q = n == 1 ? 0 : (j / (float)(n - 1)) * k;
            float sc = (inward ? 1 + q : 1 - q * 0.6f) * s;
            Sample(f, W, H, cx + (x - cx) / sc, cy + (y - cy) / sc, ref b, ref g, ref r, ww);
        }
    }

    /// Whip pan: the two frames slide side by side, with speed-dependent directional motion blur
    static void Whip(byte[] a, byte[] b, byte[] d, int W, int H, float p, int dx, int dy)
    {
        float e = InOutQuint(p);
        float dt = 0.02f;
        float speed = MathF.Abs(InOutQuint(Math.Min(1, p + dt)) - InOutQuint(Math.Max(0, p - dt))) / (2 * dt); // 0..~3
        bool hor = dx != 0;
        int L = hor ? W : H;
        float off = e * L;
        float blur = Math.Min(0.3f * L, speed * 0.09f * L);
        int taps = blur < 1 ? 1 : 18;
        Parallel.For(0, H, y =>
        {
            int o = y * W * 4;
            for (int x = 0; x < W; x++, o += 4)
            {
                float rb = 0, rg = 0, rr = 0, ww = 1f / taps;
                for (int j = 0; j < taps; j++)
                {
                    float sh = taps == 1 ? 0 : (j / (float)(taps - 1) - 0.5f) * blur;
                    // strip coordinate: [0,L) A, [L,2L) B
                    float s = (hor ? (dx > 0 ? x : W - 1 - x) : (dy > 0 ? y : H - 1 - y)) + off + sh;
                    byte[] f = s < L ? a : b;
                    float sp = s < L ? s : s - L;
                    sp = Math.Clamp(sp, 0, L - 1);
                    float px = hor ? (dx > 0 ? sp : W - 1 - sp) : x;
                    float py = hor ? y : (dy > 0 ? sp : H - 1 - sp);
                    Sample(f, W, H, px, py, ref rb, ref rg, ref rr, ww);
                }
                d[o] = B8(rb); d[o + 1] = B8(rg); d[o + 2] = B8(rr); d[o + 3] = 255;
            }
        });
    }

    /// Spin: 360° rotation + slight zoom + rotational blur
    static void Spin(byte[] a, byte[] b, byte[] d, int W, int H, float p)
    {
        float cx = (W - 1) / 2f, cy = (H - 1) / 2f;
        float th = InOutCubic(p) * MathF.PI * 2;
        float dt = 0.02f;
        float vel = (InOutCubic(Math.Min(1, p + dt)) - InOutCubic(Math.Max(0, p - dt))) / (2 * dt) * MathF.PI * 2; // rad / unit
        float spread = Math.Min(0.9f, vel * 0.07f);
        float zoom = 1 + 0.45f * MathF.Sin(MathF.PI * p);
        float m = Smooth(0.45f, 0.55f, p);
        int taps = spread < 0.01f ? 1 : 16;
        Parallel.For(0, H, y =>
        {
            int o = y * W * 4;
            for (int x = 0; x < W; x++, o += 4)
            {
                float rb = 0, rg = 0, rr = 0, ww = 1f / taps;
                float vx = (x - cx) / zoom, vy = (y - cy) / zoom;
                for (int j = 0; j < taps; j++)
                {
                    float an = -(th + (taps == 1 ? 0 : (j / (float)(taps - 1) - 0.5f) * spread));
                    float c = MathF.Cos(an), s = MathF.Sin(an);
                    float sx = cx + vx * c - vy * s, sy = cy + vx * s + vy * c;
                    if (m < 1) Sample(a, W, H, sx, sy, ref rb, ref rg, ref rr, ww * (1 - m));
                    if (m > 0) Sample(b, W, H, sx, sy, ref rb, ref rg, ref rr, ww * m);
                }
                d[o] = B8(rb); d[o + 1] = B8(rg); d[o + 2] = B8(rr); d[o + 3] = 255;
            }
        });
    }

    /// Glitch: shifting slices, RGB split, scan lines; A/B slices mix in the middle
    static void Glitch(byte[] a, byte[] b, byte[] d, int W, int H, float p, int frame)
    {
        float I = MathF.Pow(Math.Max(0, 1 - MathF.Abs(2 * p - 1) * 1.6f), 1.2f);   // only around the cut
        int seed = frame * 31 + 7;
        float split = I * W * 0.022f;
        Parallel.For(0, H, y =>
        {
            // slice: random height (changes every frame)
            int band = (int)(y / (6 + 40 * Hash(y / 24, seed, 3)));
            float h1 = Hash(band, seed, 1), h2 = Hash(band, seed, 2), h3 = Hash(band, seed, 5);
            float shift = h2 < I * 0.75f ? (h1 - 0.5f) * I * W * 0.22f : 0;
            bool useB = p >= 0.5f;
            if (h3 < I * 0.45f) useB = !useB;
            var f = useB ? b : a;
            float scan = (y & 1) == 0 ? 1 - 0.12f * I : 1;
            float flick = 1 + (Hash(frame, 9, 9) - 0.5f) * 0.25f * I;
            int o = y * W * 4;
            for (int x = 0; x < W; x++, o += 4)
            {
                float sx = x + shift;
                float rb = 0, rg = 0, rr = 0, t0 = 0, t1 = 0;
                Sample(f, W, H, sx - split, y, ref rb, ref t0, ref t1);   // blue to the left
                t0 = 0; t1 = 0;
                Sample(f, W, H, sx, y, ref t0, ref rg, ref t1);           // green in place
                t0 = 0; t1 = 0;
                Sample(f, W, H, sx + split, y, ref t0, ref t1, ref rr);   // red to the right
                d[o] = B8(rb * scan * flick); d[o + 1] = B8(rg * scan * flick); d[o + 2] = B8(rr * scan * flick); d[o + 3] = 255;
            }
        });
    }

    /// Flash: bright white burst at the cut, slight zoom and glow
    static void Flash(byte[] a, byte[] b, byte[] d, int W, int H, float p)
    {
        float w = MathF.Exp(-MathF.Pow((p - 0.5f) / 0.13f, 2));
        float m = Smooth(0.47f, 0.53f, p);
        float cx = (W - 1) / 2f, cy = (H - 1) / 2f, z = 1 + 0.06f * w;
        Parallel.For(0, H, y =>
        {
            int o = y * W * 4;
            for (int x = 0; x < W; x++, o += 4)
            {
                float rb = 0, rg = 0, rr = 0;
                float sx = cx + (x - cx) / z, sy = cy + (y - cy) / z;
                if (m < 1) Sample(a, W, H, sx, sy, ref rb, ref rg, ref rr, 1 - m);
                if (m > 0) Sample(b, W, H, sx, sy, ref rb, ref rg, ref rr, m);
                // overexposure: bright areas go white first
                float lum = (rr * 0.3f + rg * 0.59f + rb * 0.11f) / 255f;
                float k = Clamp01(w * (1.1f + lum * 0.6f));
                d[o] = B8(rb + (255 - rb) * k); d[o + 1] = B8(rg + (255 - rg) * k); d[o + 2] = B8(rr + (255 - rr) * k); d[o + 3] = 255;
            }
        });
    }

    /// Light leak: warm soft light blobs sweep the screen, with a soft blend underneath
    static void Leak(byte[] a, byte[] b, byte[] d, int W, int H, float p)
    {
        float env = MathF.Pow(MathF.Sin(MathF.PI * p), 1.4f) * 1.25f;
        float m = Smooth(0.38f, 0.62f, p);
        float S = Math.Max(W, H);
        var blobs = new (float x, float y, float r, float cr, float cg, float cb)[]
        {
            (-0.3f + 1.5f * p, 0.25f + 0.2f * p, 0.55f, 255, 120, 40),
            (1.2f - 1.3f * p, 0.65f - 0.25f * p, 0.5f, 255, 60, 45),
            (0.2f + 0.7f * p, 1.1f - 0.9f * p, 0.45f, 255, 200, 110),
        };
        Parallel.For(0, H, y =>
        {
            int o = y * W * 4;
            for (int x = 0; x < W; x++, o += 4)
            {
                float lr = 0, lg = 0, lb = 0;
                foreach (var bl in blobs)
                {
                    float dx = x / (float)W - bl.x, dy = (y - bl.y * H) / S;
                    float k = MathF.Exp(-(dx * dx * ((float)W * W / (S * S)) + dy * dy) / (bl.r * bl.r * 0.35f)) * env;
                    lr += bl.cr * k; lg += bl.cg * k; lb += bl.cb * k;
                }
                float vb = a[o] * (1 - m) + b[o] * m, vg = a[o + 1] * (1 - m) + b[o + 1] * m, vr = a[o + 2] * (1 - m) + b[o + 2] * m;
                d[o] = B8(Screen(vb, Math.Min(255, lb))); d[o + 1] = B8(Screen(vg, Math.Min(255, lg))); d[o + 2] = B8(Screen(vr, Math.Min(255, lr))); d[o + 3] = 255;
            }
        });
    }

    /// Blur: blurriest in the middle, with a soft blend underneath (3-pass box blur ≈ Gaussian)
    static void BlurMix(byte[] a, byte[] b, byte[] d, int W, int H, float p, Ctx c)
    {
        float m = Smooth(0.4f, 0.6f, p);
        int r = (int)(Math.Min(W, H) * 0.035f * MathF.Pow(MathF.Sin(MathF.PI * p), 1.2f));
        var t1 = c.Tmp1; var t2 = c.Tmp2;
        Parallel.For(0, H, y =>
        {
            int o = y * W * 4, q = y * W * 3;
            for (int x = 0; x < W; x++, o += 4, q += 3)
            {
                t1[q] = a[o] * (1 - m) + b[o] * m; t1[q + 1] = a[o + 1] * (1 - m) + b[o + 1] * m; t1[q + 2] = a[o + 2] * (1 - m) + b[o + 2] * m;
            }
        });
        if (r >= 1) for (int k = 0; k < 3; k++) { BoxH(t1, t2, W, H, r); BoxV(t2, t1, W, H, r); }
        Parallel.For(0, H, y =>
        {
            int o = y * W * 4, q = y * W * 3;
            for (int x = 0; x < W; x++, o += 4, q += 3) { d[o] = B8(t1[q]); d[o + 1] = B8(t1[q + 1]); d[o + 2] = B8(t1[q + 2]); d[o + 3] = 255; }
        });
    }

    static void BoxH(float[] s, float[] d, int W, int H, int r)
    {
        Parallel.For(0, H, y =>
        {
            int row = y * W * 3;
            float inv = 1f / (2 * r + 1);
            for (int ch = 0; ch < 3; ch++)
            {
                float acc = 0;
                for (int k = -r; k <= r; k++) acc += s[row + Math.Clamp(k, 0, W - 1) * 3 + ch];
                for (int x = 0; x < W; x++)
                {
                    d[row + x * 3 + ch] = acc * inv;
                    acc += s[row + Math.Min(W - 1, x + r + 1) * 3 + ch] - s[row + Math.Max(0, x - r) * 3 + ch];
                }
            }
        });
    }

    static void BoxV(float[] s, float[] d, int W, int H, int r)
    {
        Parallel.For(0, W, x =>
        {
            float inv = 1f / (2 * r + 1);
            for (int ch = 0; ch < 3; ch++)
            {
                float acc = 0;
                for (int k = -r; k <= r; k++) acc += s[Math.Clamp(k, 0, H - 1) * W * 3 + x * 3 + ch];
                for (int y = 0; y < H; y++)
                {
                    d[y * W * 3 + x * 3 + ch] = acc * inv;
                    acc += s[Math.Min(H - 1, y + r + 1) * W * 3 + x * 3 + ch] - s[Math.Max(0, y - r) * W * 3 + x * 3 + ch];
                }
            }
        });
    }

    /// Burn: a noisy burn edge eats A, with a glowing line + charring at the edge;
    /// up = rises from the bottom, with realistic flame tongues rising above the edge.
    static void Burn(byte[] a, byte[] b, byte[] d, int W, int H, float p, int frame, Ctx c, bool up)
    {
        var N = c.Noise;
        float h = -0.12f + 1.26f * (up ? InOutCubic(p) * 0.85f + p * 0.15f : InOutCubic(p));
        float S = Math.Min(W, H) / 720f;
        float rim = 3.5f * S, charW = 34 * S, glowW = 16 * S;   // pixels
        var G = c.Grad;
        // flame field: quarter resolution, upward-flowing fBm
        int fw = Math.Max(8, W / 4), fh = Math.Max(8, H / 4);
        float[] fire = null;
        float flameH = 0.2f;
        if (up)
        {
            fire = new float[fw * fh];
            float tt = frame * 0.06f;
            float sc = 9f / fw;
            Parallel.For(0, fh, y =>
            {
                for (int x = 0; x < fw; x++)
                {
                    float nx = x * sc, ny = y * sc * 0.55f + tt * 2.2f;
                    float warp = Fbm(nx * 0.8f, ny * 0.8f - tt, 2, 41) * 1.6f;
                    fire[y * fw + x] = Fbm(nx + warp, ny + warp * 0.5f, 4, 23);
                }
            });
        }
        Parallel.For(0, H, y =>
        {
            int o = y * W * 4;
            float yy = 1 - y / (float)(H - 1);   // 0 at the bottom
            for (int x = 0; x < W; x++, o += 4)
            {
                float n = N[y * W + x];
                float v = up ? yy * 0.78f + n * 0.22f : n * 1.15f - 0.075f;
                float e = h - v;   // > 0 burned (v units)
                float gx = G[(y * W + x) * 2], gy = G[(y * W + x) * 2 + 1];
                if (up) { gx *= 0.22f; gy = gy * 0.22f - 0.78f / (H - 1); } else { gx *= 1.15f; gy *= 1.15f; }
                float ep = e / Math.Max(1e-5f, MathF.Sqrt(gx * gx + gy * gy));   // distance to the edge (pixels)
                float cb, cg, cr;
                if (e > 0)
                {
                    cb = b[o]; cg = b[o + 1]; cr = b[o + 2];
                    // embers dying out near the edge in the new scene
                    float gl = MathF.Exp(-ep / glowW) * 0.8f * (1 - Smooth(0.02f, 0.07f, e));
                    FireColor(0.55f + 0.35f * gl, out var fr, out var fg, out var fb);
                    cr = Screen(cr, fr * gl); cg = Screen(cg, fg * gl); cb = Screen(cb, fb * gl);
                }
                else
                {
                    cb = a[o]; cg = a[o + 1]; cr = a[o + 2];
                    float near = 1 - Smooth(0.03f, 0.09f, -e);
                    float ch = MathF.Exp(ep / charW) * near;         // charring (1 at the edge)
                    float dk = 1 - 0.88f * ch;
                    cb = cb * dk * 0.85f; cg = cg * dk * 0.92f; cr = cr * dk;
                    cr += 38 * ch * (1 - ch) * 2; cg += 12 * ch * (1 - ch) * 2;   // brown tint
                    float rm = MathF.Exp(ep / rim) * near;           // glowing line
                    FireColor(0.75f + 0.25f * rm, out var fr, out var fg, out var fb);
                    cr = Screen(cr, fr * rm); cg = Screen(cg, fg * rm); cb = Screen(cb, fb * rm);
                }
                if (fire != null)
                {
                    // flame: above the edge, thinning as it rises
                    float above = -e;   // upward from the edge (v units)
                    if (above > -0.03f && above < flameH)
                    {
                        float fx = x * (fw - 1f) / (W - 1), fy = y * (fh - 1f) / (H - 1);
                        int ix = (int)fx, iy = (int)fy;
                        int ix1 = Math.Min(fw - 1, ix + 1), iy1 = Math.Min(fh - 1, iy + 1);
                        float ax = fx - ix, ay = fy - iy;
                        float F = (fire[iy * fw + ix] * (1 - ax) + fire[iy * fw + ix1] * ax) * (1 - ay) + (fire[iy1 * fw + ix] * (1 - ax) + fire[iy1 * fw + ix1] * ax) * ay;
                        float k = Clamp01((F * 1.75f - 0.35f) - Math.Max(0, above) / flameH * 1.15f);
                        k = MathF.Pow(k, 1.35f);
                        if (k > 0.002f)
                        {
                            FireColor(k, out var fr, out var fg, out var fb);
                            cr = Screen(cr, fr); cg = Screen(cg, fg); cb = Screen(cb, fb);
                        }
                    }
                }
                d[o] = B8(cb); d[o + 1] = B8(cg); d[o + 2] = B8(cr); d[o + 3] = 255;
            }
        });
        if (up) Sparks(d, W, H, p, frame, h);
    }

    /// Sparks rising from the edge
    static void Sparks(byte[] d, int W, int H, float p, int frame, float h)
    {
        int n = 70;
        float S = Math.Min(W, H);
        for (int i = 0; i < n; i++)
        {
            float life = (Hash(i, 3, 5) + frame * 0.035f * (0.6f + Hash(i, 4, 5))) % 1f;
            float x0 = Hash(i, 1, 5) * W + MathF.Sin(frame * 0.2f + i) * S * 0.015f;
            float yEdge = (1 - Math.Clamp(h / 0.78f, 0, 1.1f)) * H;
            float y0 = yEdge - life * S * 0.5f;
            if (y0 < -10 || y0 > H + 10) continue;
            float rad = S * (0.0035f + 0.004f * Hash(i, 2, 5)) * (1 - life * 0.7f);
            float br = (1 - life);
            int r0 = (int)MathF.Ceiling(rad * 2.5f);
            for (int yy = (int)y0 - r0; yy <= (int)y0 + r0; yy++)
            {
                if (yy < 0 || yy >= H) continue;
                for (int xx = (int)x0 - r0; xx <= (int)x0 + r0; xx++)
                {
                    if (xx < 0 || xx >= W) continue;
                    float dd = MathF.Sqrt((xx - x0) * (xx - x0) + (yy - y0) * (yy - y0));
                    float k = Clamp01(1 - dd / (rad * 2.5f));
                    k = k * k * br;
                    if (k <= 0) continue;
                    int o = (yy * W + xx) * 4;
                    FireColor(0.7f + 0.3f * k, out var fr, out var fg, out var fb);
                    d[o + 2] = B8(Screen(d[o + 2], fr * k)); d[o + 1] = B8(Screen(d[o + 1], fg * k)); d[o] = B8(Screen(d[o], fb * k));
                }
            }
        }
    }
}
