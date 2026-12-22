using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using ABitmap = Avalonia.Media.Imaging.Bitmap;

namespace VideoEditor;

/// <summary>The few macOS calls Cutline needs. On another system (development preview) they answer with safe defaults.</summary>
public static class MacNative
{
    const string Objc = "/usr/lib/libobjc.A.dylib";
    [DllImport(Objc)] static extern IntPtr objc_getClass(string n);
    [DllImport(Objc)] static extern IntPtr sel_registerName(string n);
    [DllImport(Objc, EntryPoint = "objc_msgSend")] static extern IntPtr Send(IntPtr o, IntPtr s);
    [DllImport(Objc, EntryPoint = "objc_msgSend")] static extern byte SendBool(IntPtr o, IntPtr s);

    /// <summary>System Settings › Accessibility › Display › Reduce motion.</summary>
    public static bool ReduceMotion
    {
        get
        {
            if (!OperatingSystem.IsMacOS()) return false;
            try { return SendBool(Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace")), sel_registerName("accessibilityDisplayShouldReduceMotion")) != 0; } catch { return false; }
        }
    }

    /// <summary>Is a mouse button held right now? (During a drag no events tell.)</summary>
    public static bool MouseDown
    {
        get
        {
#if SELF_TESTS
            if (App.MacTest != null) return true;   // the tests have no real mouse
#endif
            if (!OperatingSystem.IsMacOS()) return true;
            return Send(objc_getClass("NSEvent"), sel_registerName("pressedMouseButtons")) != IntPtr.Zero;
        }
    }

    static readonly bool Mac = OperatingSystem.IsMacOS();
    static IntPtr Sel(string n) => sel_registerName(n);
    static IntPtr AppObj => Send(objc_getClass("NSApplication"), Sel("sharedApplication"));

    /// <summary>The time stamp of the event macOS is handing out right now; 0 if there is none.</summary>
    public static double EventTime()
    {
        if (!Mac) return 0;
        var ev = Send(AppObj, Sel("currentEvent"));
        return ev == IntPtr.Zero ? 0 : SendDouble(ev, Sel("timestamp"));
    }

    /// <summary>The system's own "About" window; it takes icon and version from Info.plist.</summary>
    public static void ShowAbout() { if (Mac) SendObj(AppObj, Sel("orderFrontStandardAboutPanel:"), IntPtr.Zero); }

    // ---------------------------------------------------------------- the window buttons (from Creaps Hub)
    [StructLayout(LayoutKind.Sequential)] struct NSRect { public double X, Y, W, H; }
    [DllImport(Objc, EntryPoint = "objc_msgSend")] static extern double SendDouble(IntPtr o, IntPtr s);
    [DllImport(Objc, EntryPoint = "objc_msgSend")] static extern IntPtr SendObj(IntPtr o, IntPtr s, IntPtr a);
    [DllImport(Objc, EntryPoint = "objc_msgSend")] static extern IntPtr SendInt(IntPtr o, IntPtr s, nint a);
    [DllImport(Objc, EntryPoint = "objc_msgSend")] static extern void SendFrame(IntPtr o, IntPtr s, NSRect r);
    [DllImport(Objc, EntryPoint = "objc_msgSend")] static extern IntPtr SendPoint(IntPtr o, IntPtr s, double x, double y);
    [DllImport(Objc, EntryPoint = "objc_msgSend")] static extern NSRect RectArm(IntPtr o, IntPtr s);
    [DllImport(Objc, EntryPoint = "objc_msgSend_stret")] static extern void RectIntel(out NSRect r, IntPtr o, IntPtr s);
    static NSRect SendRect(IntPtr o, IntPtr s) { if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64) return RectArm(o, s); RectIntel(out var r, o, s); return r; }

    /// <summary>
    /// Puts the Mac's own window buttons in the middle of a title bar that is higher than the usual one: the system's bar gets that height and the
    /// buttons their place in it. macOS moves them back when the window changes, so this is called again then.
    /// </summary>
    public static void CenterWindowButtons(IntPtr w, double height, double left)
    {
        if (!Mac || w == IntPtr.Zero) return;
        var b = new nint[] { 0, 1, 2 }.Select(i => SendInt(w, Sel("standardWindowButton:"), i)).ToArray();   // close, minimize, zoom
        if (b.Contains(IntPtr.Zero)) return;
        var bar = Send(b[0], Sel("superview")); var holder = bar == IntPtr.Zero ? IntPtr.Zero : Send(bar, Sel("superview"));
        if (holder == IntPtr.Zero) return;
        var window = SendRect(w, Sel("frame")); var f = SendRect(holder, Sel("frame")); var first = SendRect(b[0], Sel("frame"));
        double step = SendRect(b[1], Sel("frame")).X - first.X;
        if (step is < 10 or > 60 || window.H < height) return;   // not the layout this knows
        if (f.H != height || f.Y != window.H - height) SendFrame(holder, Sel("setFrame:"), new NSRect { X = f.X, Y = window.H - height, W = f.W, H = height });
        double y = Math.Round((height - first.H) / 2);
        if (first.Y == y && first.X == left) return;
        for (int i = 0; i < 3; i++) SendPoint(b[i], Sel("setFrameOrigin:"), left + i * step, y);
    }

    static void Run(string exe, params string[] args)
    {
        try { var p = new ProcessStartInfo(exe) { UseShellExecute = false }; foreach (var a in args) p.ArgumentList.Add(a); Process.Start(p)?.Dispose(); } catch (Exception e) { App.LogError(e); }
    }
    // ---------------------------------------------------------------- update helper
    [DllImport("libc")] static extern int access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);
    [DllImport("libc")] static extern unsafe IntPtr* _NSGetEnviron();
    [DllImport("libc")] static extern unsafe int posix_spawnattr_init(IntPtr* attr);
    [DllImport("libc")] static extern unsafe int posix_spawnattr_setflags(IntPtr* attr, short flags);
    [DllImport("libc")] static extern unsafe int posix_spawnattr_destroy(IntPtr* attr);
    [DllImport("libc")] static extern unsafe int posix_spawn(int* pid, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr fileActions, IntPtr* attr, IntPtr* argv, IntPtr envp);

    public static bool CanWrite(string path) => OperatingSystem.IsMacOS() && access(path, 2 /* W_OK */) == 0;

    /// <summary>Starts a program in a session of its own, so it stays when Cutline ends (from Tidy's MacNative).</summary>
    public static unsafe void SpawnDetached(string exe, params string[] args)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        const short SetSid = 0x0400;   // POSIX_SPAWN_SETSID
        var texts = args.Prepend(exe).Select(Marshal.StringToCoTaskMemUTF8).ToArray();
        try
        {
            var argv = stackalloc IntPtr[texts.Length + 1];
            for (int i = 0; i < texts.Length; i++) argv[i] = texts[i];
            argv[texts.Length] = IntPtr.Zero;
            IntPtr attr; int pid, error = posix_spawnattr_init(&attr);
            if (error == 0)
            {
                error = posix_spawnattr_setflags(&attr, SetSid);
                if (error == 0) error = posix_spawn(&pid, exe, IntPtr.Zero, &attr, argv, *_NSGetEnviron());
                posix_spawnattr_destroy(&attr);
            }
            if (error != 0) throw new IOException($"{exe} could not be started (error {error})");
        }
        finally { foreach (var t in texts) Marshal.FreeCoTaskMem(t); }
    }

    /// <summary>Opens a file, folder or address with the user's app.</summary>
    public static void Open(string target) { if (OperatingSystem.IsMacOS()) Run("/usr/bin/open", target); else try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { } }
    /// <summary>Shows the file in Finder.</summary>
    public static void Reveal(string path) { if (OperatingSystem.IsMacOS()) Run("/usr/bin/open", "-R", path); else Run("explorer.exe", "/select," + path); }
}

/// <summary>Reads pictures; formats Skia doesn't know (HEIC, TIFF, …) go through ffmpeg.</summary>
public static class MacImage
{
    public static ABitmap Load(Stream s, int w = 0, int h = 0)
    {
        var ms = new MemoryStream(); s.CopyTo(ms); ms.Position = 0;
        ABitmap b;
        try { b = w > 0 ? ABitmap.DecodeToWidth(ms, w) : h > 0 ? ABitmap.DecodeToHeight(ms, h) : new ABitmap(ms); }
        catch when (FF.FFmpeg != null) { return Load(new MemoryStream(ViaFfmpeg(ms.ToArray())), w, h); }
        // 1 unit = 1 pixel, whatever the file says about its print size
        if (Math.Abs(b.Dpi.X - 96) < 0.01 && Math.Abs(b.Dpi.Y - 96) < 0.01) return b;
        var sz = b.PixelSize; var buf = new byte[sz.Width * sz.Height * 4];
        b.CopyPixels(buf, sz.Width * 4, 0);
        return ABitmap.Create(sz.Width, sz.Height, 96, 96, PixelFormats.Pbgra32, null, buf, sz.Width * 4);
    }

    static byte[] ViaFfmpeg(byte[] data)
    {
        var f = Path.Combine(AppPaths.Temp, "pic_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(AppPaths.Temp); File.WriteAllBytes(f, data);
        try
        {
            var psi = new ProcessStartInfo(FF.FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-i", f, "-frames:v", "1", "-f", "image2pipe", "-c:v", "png", "pipe:1" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi); _ = p.StandardError.ReadToEndAsync();
            var o = new MemoryStream(); p.StandardOutput.BaseStream.CopyTo(o); p.WaitForExit();
            if (o.Length == 0) throw new InvalidDataException("Not a picture");
            return o.ToArray();
        }
        finally { try { File.Delete(f); } catch { } }
    }
}

/// <summary>Bounds of what an element itself paints, without its children (WPF: VisualTreeHelper.GetContentBounds).</summary>
public static class ContentBounds
{
    static bool Seen(Avalonia.Media.IBrush b) => b != null;
    public static Rect Of(Visual v)
    {
        var all = new Rect(v.Bounds.Size);
        switch (v)
        {
            case OutlinedText t: return t.ContentBox;
            case Border b: return Seen(b.Background) || Seen(b.BorderBrush) && b.BorderThickness != default ? all : Rect.Empty;
            case TextBlock tb: return string.IsNullOrEmpty(tb.Text) && !(tb.Inlines?.Count > 0) ? Rect.Empty : new Rect(tb.TextLayout.OverhangLeading, 0, Math.Min(all.Width, tb.TextLayout.WidthIncludingTrailingWhitespace), Math.Min(all.Height, tb.TextLayout.Height));
            case Avalonia.Controls.Shapes.Shape s:
                if (s.RenderedGeometry is not { } g) return Rect.Empty;
                return Seen(s.Stroke) ? g.GetRenderBounds(new Avalonia.Media.Pen(s.Stroke, s.StrokeThickness, null, s.StrokeLineCap, s.StrokeJoin)) : g.Bounds;
            case Avalonia.Controls.Image i: return i.Source != null ? all : Rect.Empty;
            case Panel p: return Seen(p.Background) ? all : Rect.Empty;
            default: return Rect.Empty;
        }
    }
}
