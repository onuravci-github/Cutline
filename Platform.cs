using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VideoEditor;

/// The small differences between Windows and the Mac that are not worth an #if at every use.
public static class Platform
{
#if MAC
    static double _wheel;
    /// Whole wheel steps for things that change step by step. A trackpad sends many small movements: together they make a step
    public static int WheelSteps(int delta)
    {
        if (delta * _wheel < 0) _wheel = 0;
        _wheel += delta;
        int n = (int)(_wheel / 120); _wheel -= n * 120;
        return n;
    }
    public static T Fr<T>(T f) => f;
    /// Opens a file, folder or address with the user's app
    public static void OpenFileOrUrl(string target) => MacNative.Open(target);
    public static void OpenFolder(string dir) => MacNative.Open(dir);
    /// Shows the file in Finder
    public static void ShowInFolder(string path) => MacNative.Reveal(path);
    /// RenderTransformOrigin values
    public static readonly Avalonia.RelativePoint Centre = Avalonia.RelativePoint.Center, TopLeft = Avalonia.RelativePoint.TopLeft;
    /// The live color adjustment works on everything drawn inside the element
    public static void SetColorEffect(FrameworkElement el, ColorEffect fx) => ColorEffect.Set(el, fx);
#else
    public static int WheelSteps(int delta) => delta > 0 ? 1 : -1;
    /// Freezes a brush / pen / geometry and returns it
    public static T Fr<T>(T f) where T : Freezable { f.Freeze(); return f; }
    /// Opens a file, folder or address with the user's app
    public static void OpenFileOrUrl(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    public static void OpenFolder(string dir) => Process.Start("explorer.exe", $"\"{dir}\"");
    /// Shows the file in File Explorer
    public static void ShowInFolder(string path) => Process.Start("explorer.exe", $"/select,\"{path}\"");
    /// RenderTransformOrigin values
    public static readonly Point Centre = new(0.5, 0.5), TopLeft = new(0, 0);
    /// The live color adjustment works on everything drawn inside the element
    public static void SetColorEffect(FrameworkElement el, ColorEffect fx) => el.Effect = fx;
    /// (Mac: gradient and picture brushes are wrapped there and have to be unpacked)
    public static Brush AsBrush(this Brush b) => b;
#endif

    /// Starts a background thread that may draw (WPF needs an STA thread for that)
    public static Thread DrawOnThread(Action work)
    {
        var th = new Thread(() => work()) { IsBackground = true };
#if !MAC
        th.SetApartmentState(ApartmentState.STA);
#endif
        th.Start();
        return th;
    }

    /// Loads a picture completely (the file stays free); width: decode smaller
    public static BitmapSource Picture(byte[] data, int width = 0) => Picture(new MemoryStream(data), width);
    public static BitmapSource Picture(Stream s, int width = 0)
    {
        var bi = new BitmapImage();
        bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; if (width > 0) bi.DecodePixelWidth = width;
        bi.StreamSource = s; bi.EndInit(); bi.Freeze();
        return bi;
    }

    /// Rectangle between two corners given in any order
    public static Rect RectOf(Point a, Point b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    public static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
}
