using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace VideoEditor;

/// Live color adjustment on the GPU: the SAME math as ffmpeg's "eq" filter (consistency-9). eq works on the source's YUV (TV range,
/// 16–235) values: Y' = ((Y/255 − 0.5) × contrast + 0.5 + brightness)^(1/gamma), U/V (center 0.5) × saturation. The shader recovers
/// Y/U/V from RGB with the same matrix (the one the player uses: Kr, Kb), converts to TV range and applies the same formula.
/// In the preview the color adjustment is applied AFTER the LUT and the effect (player graph LUT → effect, then this shader); export now
/// uses the same order too (FF.EqFilter). The HLSL is compiled at startup with Windows' d3dcompiler_47.dll.
public class ColorEffect : ShaderEffect
{
    const string Src = @"
sampler2D input : register(s0);
float brightness : register(c0);
float contrast : register(c1);
float saturation : register(c2);
float gamma : register(c3);
float kr : register(c4);
float kb : register(c5);
float4 main(float2 uv : TEXCOORD) : COLOR
{
    float4 c = tex2D(input, uv);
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
    float3 o;
    o.r = y + 2.0 * (1.0 - kr) * v;
    o.b = y + 2.0 * (1.0 - kb) * u;
    o.g = (y - kr * o.r - kb * o.b) / kg;
    return float4(saturate(o) * c.a, c.a);
}";

    static readonly PixelShader Shader;
    public static readonly bool Available;
    public static readonly string Error;

    static ColorEffect()
    {
        try
        {
            var bytes = Compile(Src, "main", "ps_2_0");
            Shader = new PixelShader();
            Shader.SetStreamSource(new MemoryStream(bytes));
            Available = true;
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(ColorEffect), 0);
    public static readonly DependencyProperty BrightnessProperty = DependencyProperty.Register("Brightness", typeof(double), typeof(ColorEffect), new UIPropertyMetadata(0.0, PixelShaderConstantCallback(0)));
    public static readonly DependencyProperty ContrastProperty = DependencyProperty.Register("Contrast", typeof(double), typeof(ColorEffect), new UIPropertyMetadata(1.0, PixelShaderConstantCallback(1)));
    public static readonly DependencyProperty SaturationProperty = DependencyProperty.Register("Saturation", typeof(double), typeof(ColorEffect), new UIPropertyMetadata(1.0, PixelShaderConstantCallback(2)));
    public static readonly DependencyProperty GammaProperty = DependencyProperty.Register("Gamma", typeof(double), typeof(ColorEffect), new UIPropertyMetadata(1.0, PixelShaderConstantCallback(3)));
    public static readonly DependencyProperty KrProperty = DependencyProperty.Register("Kr", typeof(double), typeof(ColorEffect), new UIPropertyMetadata(0.2126, PixelShaderConstantCallback(4)));
    public static readonly DependencyProperty KbProperty = DependencyProperty.Register("Kb", typeof(double), typeof(ColorEffect), new UIPropertyMetadata(0.0722, PixelShaderConstantCallback(5)));

    public Brush Input { get => (Brush)GetValue(InputProperty); set => SetValue(InputProperty, value); }
    public double Brightness { get => (double)GetValue(BrightnessProperty); set => SetValue(BrightnessProperty, value); }
    public double Contrast { get => (double)GetValue(ContrastProperty); set => SetValue(ContrastProperty, value); }
    public double Saturation { get => (double)GetValue(SaturationProperty); set => SetValue(SaturationProperty, value); }
    public double Gamma { get => (double)GetValue(GammaProperty); set => SetValue(GammaProperty, value); }
    public double Kr { get => (double)GetValue(KrProperty); set => SetValue(KrProperty, value); }
    public double Kb { get => (double)GetValue(KbProperty); set => SetValue(KbProperty, value); }

    /// The player's YUV → RGB matrix (FFPlayer.MatrixOf): the Y/U/V that eq sees is recovered with the same matrix
    public void SetMatrix(string m)
    {
        (Kr, Kb) = m switch { "bt601" => (0.299, 0.114), "bt2020" => (0.2627, 0.0593), _ => (0.2126, 0.0722) };
    }

    public ColorEffect()
    {
        PixelShader = Shader;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(BrightnessProperty);
        UpdateShaderValue(ContrastProperty);
        UpdateShaderValue(SaturationProperty);
        UpdateShaderValue(GammaProperty);
        UpdateShaderValue(KrProperty);
        UpdateShaderValue(KbProperty);
    }

    // ---- d3dcompiler interop
    [ComImport, Guid("8BA5FB08-5195-40e2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ID3DBlob
    {
        [PreserveSig] IntPtr GetBufferPointer();
        [PreserveSig] IntPtr GetBufferSize();
    }

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    static extern int D3DCompile(
        [MarshalAs(UnmanagedType.LPStr)] string srcData, IntPtr srcDataSize,
        [MarshalAs(UnmanagedType.LPStr)] string sourceName, IntPtr defines, IntPtr include,
        [MarshalAs(UnmanagedType.LPStr)] string entryPoint, [MarshalAs(UnmanagedType.LPStr)] string target,
        uint flags1, uint flags2, out ID3DBlob code, out ID3DBlob errors);

    static byte[] Compile(string src, string entry, string target)
    {
        int hr = D3DCompile(src, (IntPtr)Encoding.ASCII.GetByteCount(src), "cutline.hlsl", IntPtr.Zero, IntPtr.Zero,
                            entry, target, 1u << 15, 0, out var code, out var errors);
        if (hr < 0 || code == null)
        {
            string msg = "HLSL compilation failed";
            if (errors != null) msg = Marshal.PtrToStringAnsi(errors.GetBufferPointer(), (int)errors.GetBufferSize());
            throw new Exception(msg);
        }
        var bytes = new byte[(int)code.GetBufferSize()];
        Marshal.Copy(code.GetBufferPointer(), bytes, 0, bytes.Length);
        return bytes;
    }
}
