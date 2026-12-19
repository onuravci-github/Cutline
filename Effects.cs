namespace VideoEditor;

/// Look effects: the same ffmpeg filter graph is used in both preview and export.
public static class Effects
{
    public record Def(string Key, string Name);

    public static readonly Def[] All =
    {
        new("none", Loc.T("common.none")),
        new("sharp", Loc.T("fx.name.sharp")),
        new("vivid", Loc.T("fx.name.vivid")),
        new("cinema", Loc.T("fx.name.cinema")),
        new("film", Loc.T("fx.name.film")),
        new("vintage", Loc.T("fx.name.vintage")),
        new("faded", Loc.T("fx.name.faded")),
        new("lomo", Loc.T("fx.name.lomo")),
        new("dramatic", Loc.T("fx.name.dramatic")),
        new("warm", Loc.T("fx.name.warm")),
        new("cool", Loc.T("fx.name.cool")),
        new("bloom", Loc.T("fx.name.bloom")),
        new("glow", Loc.T("fx.name.glow")),
        new("sepia", Loc.T("fx.name.sepia")),
        new("bw", Loc.T("fx.name.bw")),
        new("noir", Loc.T("fx.name.noir")),
        new("vhs", Loc.T("fx.name.vhs")),
        new("chroma", Loc.T("fx.name.chroma")),
        new("pencil", Loc.T("fx.name.pencil")),
        new("colorpencil", Loc.T("fx.name.colorpencil")),
        new("cartoon", Loc.T("fx.name.cartoon")),
        new("pop", Loc.T("fx.name.pop")),
        new("negative", Loc.T("fx.name.negative")),
        new("night", Loc.T("fx.name.night")),
        new("pixel", Loc.T("fx.name.pixel")),
    };

    public static string Name(string key) => All.FirstOrDefault(d => d.Key == key)?.Name ?? Loc.T("common.none");

    static string F(double v) => TimeFmt.F(v);

    // Pixel radii were written for a 1080-pixel short side; they are scaled so effects look the same at every resolution
    // (consistency-10: preview is computed small, export at full size; at 4K the bloom / color shift almost disappeared).
    // Per-pixel effects like noise and erosion can't be scaled (small difference accepted).
    static double Sc(int w, int h) => Math.Max(0.05, Math.Min(w, h) / 1080.0);
    static string Sg(double v, double s) => F(Math.Max(0.3, Math.Round(v * s, 2)));                  // gblur sigma
    static int Px(double v, double s) => Math.Max(1, (int)Math.Round(v * s));                          // whole pixels (chromashift)
    static int Um(double v, double s) { int m = (int)Math.Round(v * s); if (m % 2 == 0) m++; return Math.Clamp(m, 3, 23); }   // unsharp matrix (odd number)

    // pencil sketch: gray → pencil strokes via dodge, dark lines stand out
    static string Sketch(string i, string o, string u, double s) =>
        $"{i}format=gray,split[{u}sa][{u}sb];[{u}sb]negate,gblur=sigma={Sg(4, s)}[{u}sc];[{u}sa][{u}sc]blend=all_mode=dodge,curves=all='0/0 0.55/0.08 0.8/0.35 0.93/0.82 1/1'{o}";

    /// Effect body from input [x] to output [y] (u = unique label prefix). w×h: size the effect is computed at (radii are scaled to it).
    static string Body(string key, string u, int w, int h)
    {
        string x = $"[{u}x]", y = $"[{u}y]";
        double s = Sc(w, h);
        return key switch
        {
            // sharpening (CAS) + wide-radius local contrast (clarity) + slight vibrance
            "sharp" => $"{x}cas=strength=0.75,unsharp={Um(13, s)}:{Um(13, s)}:0.4:{Um(5, s)}:{Um(5, s)}:0,eq=contrast=1.04:saturation=1.08{y}",
            "vivid" => $"{x}eq=saturation=1.45:contrast=1.08:gamma=1.02,cas=strength=0.35{y}",
            // orange-teal: cyan shadows, orange highlights
            "cinema" => $"{x}colorbalance=rs=-0.14:gs=0.02:bs=0.16:rm=0.04:bm=-0.03:rh=0.16:gh=0.05:bh=-0.14,eq=contrast=1.1:saturation=1.12,vignette=angle=PI/5{y}",
            // film: lifted blacks, fine grain, slight vignette
            "film" => $"{x}curves=all='0/0.05 0.5/0.5 1/0.95',eq=saturation=0.92:contrast=1.04,vignette=angle=PI/5,noise=alls=5:allf=t+u{y}",
            "vintage" => $"{x}curves=r='0/0.12 0.5/0.56 1/0.94':g='0/0.08 0.5/0.5 1/0.9':b='0/0.16 0.5/0.42 1/0.76',eq=saturation=0.85,vignette=angle=PI/5,noise=alls=3:allf=t{y}",
            "faded" => $"{x}curves=all='0/0.10 0.5/0.52 1/0.92',eq=saturation=0.72{y}",
            "lomo" => $"{x}eq=saturation=1.35:contrast=1.22,colorbalance=rs=0.05:bs=-0.06:rh=0.06:bh=-0.06,vignette=angle=PI/3.2{y}",
            "dramatic" => $"{x}curves=preset=increase_contrast,eq=saturation=0.8:contrast=1.1,vignette=angle=PI/4{y}",
            "warm" => $"{x}colortemperature=temperature=4300{y}",
            "cool" => $"{x}colortemperature=temperature=9500{y}",
            // bloom: only bright areas spread (color is kept)
            "bloom" => $"{x}split[{u}a][{u}b];[{u}b]curves=all='0/0 0.62/0 1/1',gblur=sigma={Sg(22, s)}[{u}g];[{u}a][{u}g]blend=c0_mode=screen:c0_opacity=0.9:c1_expr=A:c2_expr=A,eq=saturation=1.08{y}",
            // dreamy: soft, slightly bright, low contrast
            "glow" => $"{x}split[{u}a][{u}b];[{u}b]gblur=sigma={Sg(14, s)}[{u}g];[{u}a][{u}g]blend=c0_mode=softlight:c0_opacity=0.75:c1_expr=A:c2_expr=A,eq=saturation=1.12:brightness=0.02{y}",
            "sepia" => $"{x}colorchannelmixer=.393:.769:.189:0:.349:.686:.168:0:.272:.534:.131,vignette=angle=PI/5{y}",
            "bw" => $"{x}hue=s=0,curves=all='0/0 0.25/0.2 0.75/0.8 1/1',eq=contrast=1.08{y}",
            "noir" => $"{x}hue=s=0,curves=all='0/0 0.25/0.1 0.5/0.44 0.75/0.83 1/1',vignette=angle=PI/3.8,noise=alls=4:allf=t{y}",
            "vhs" => $"{x}chromashift=cbh={Px(4, s)}:crh=-{Px(4, s)},gblur=sigma={Sg(0.7, s)},eq=saturation=1.28:contrast=1.06:gamma=1.04,noise=alls=5:allf=t,vignette=angle=PI/5{y}",
            "chroma" => $"{x}chromashift=cbh={Px(9, s)}:crh=-{Px(9, s)}:cbv={Px(2, s)}:crv=-{Px(2, s)},eq=saturation=1.2:contrast=1.05{y}",
            "pencil" => Sketch(x, y, u, s),
            // color pencil: pencil strokes multiplied over the color image
            "colorpencil" => $"{x}split[{u}p][{u}k];" + Sketch($"[{u}p]", $",format=gbrp[{u}s]", u, s) + $";[{u}k]eq=saturation=0.95:brightness=0.1:contrast=0.9,format=gbrp[{u}q];[{u}q][{u}s]blend=all_mode=multiply{y}",
            // cartoon: edge-preserving smoothing + color steps + dark outline
            "cartoon" => $"{x}split[{u}a][{u}b];[{u}a]bilateral=sigmaS={Sg(8, s)}:sigmaR=0.12,bilateral=sigmaS={Sg(8, s)}:sigmaR=0.12,eq=saturation=1.35:contrast=1.05,format=yuv420p,lutyuv=y='floor(val/26)*26+13',format=gbrp[{u}q];[{u}b]format=gray,gblur=sigma={Sg(1.4, s)},edgedetect=low=0.06:high=0.16,negate,erosion,format=gbrp[{u}e];[{u}q][{u}e]blend=all_mode=multiply{y}",
            // pop art: vivid color blocks + thick outline
            "pop" => $"{x}split[{u}a][{u}b];[{u}a]bilateral=sigmaS={Sg(6, s)}:sigmaR=0.15,eq=saturation=2.2:contrast=1.3,format=yuv420p,lutyuv=y='floor(val/48)*48+24':u='floor(val/32)*32+16':v='floor(val/32)*32+16',format=gbrp[{u}q];[{u}b]format=gray,gblur=sigma={Sg(1.5, s)},edgedetect=low=0.08:high=0.2,negate,erosion,erosion,format=gbrp[{u}e];[{u}q][{u}e]blend=all_mode=multiply{y}",
            "negative" => $"{x}negate{y}",
            "night" => $"{x}hue=s=0,eq=contrast=1.25:brightness=0.03,lutyuv=u=100:v=100,noise=alls=10:allf=t,vignette=angle=PI/3.5{y}",
            "pixel" => $"{x}scale='max(2,trunc(iw/20)*2)':'max(2,trunc(ih/20)*2)':flags=area,scale={w}:{h}:flags=neighbor{y}",
            _ => $"{x}null{y}",
        };
    }
    /// [inL] → [outL]. Input must be yuv; output is yuv420p and w×h. k (0–1) is the effect strength.
    public static string Graph(string key, double k, string inL, string outL, int w, int h, string u = "fx")
    {
        if (string.IsNullOrEmpty(key) || key == "none" || k <= 0.001) return $"[{inL}]null[{outL}]";
        string body = Body(key, u, w, h);
        if (k >= 0.999)
            return $"[{inL}]format=yuv420p[{u}x];{body};[{u}y]format=yuv420p,scale={w}:{h}[{outL}]";
        return $"[{inL}]format=yuv420p,split[{u}o][{u}x];{body};[{u}y]format=yuv420p,scale={w}:{h}[{u}z];[{u}z][{u}o]blend=all_mode=normal:all_opacity={F(k)}[{outL}]";
    }
}
