using System.IO;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;

namespace VideoEditor;

static class MacProgram
{
    [STAThread]
    static int Main(string[] args)
    {
        // numbers always go to ffmpeg with a decimal point
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture
            = Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        if (args.Length > 0 && args[0] == "--cli")
        {
            // ffmpeg reads keys from its input ("q" ends it), and in the background of a Terminal that would stop it for ever: the command line has no input
            if (!OperatingSystem.IsWindows() && open("/dev/null", 0) is >= 0 and var none) dup2(none, 0);
            Hidden();
            return CutlineCli.Program.Start(args[1..]);
        }
#if SELF_TESTS
        if (args.Length > 0 && args[0] == "--selftest") { Loc.Init(null); Hidden(); return MacTests.Run(); }
#endif
        // language before anything else: names in the tables are filled in the chosen language on first use
        Loc.Init(AppSettings.Cur.Language);
        bool shots = App.ShotDir != null;
#if SELF_TESTS
        if (App.MacTest != null) { Hidden(false).StartWithClassicDesktopLifetime(args); return MacTests.Result; }   // the lifetime's own number is always 0
#endif
        return (shots ? Hidden(false) : Build().UsePlatformDetect()).StartWithClassicDesktopLifetime(args);
    }

    [System.Runtime.InteropServices.DllImport("libc")] static extern int open([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string path, int flags);
    [System.Runtime.InteropServices.DllImport("libc")] static extern int dup2(int from, int to);

    static AppBuilder Build() => AppBuilder.Configure<App>().With(MacFonts.Options())
        .With(new AvaloniaNativePlatformOptions { OverlayPopups = false })
        .With(new MacOSPlatformOptions { DisableDefaultApplicationMenuItems = false });

    /// <summary>Drawing without a screen: for cutline-cli and the self-tests.</summary>
    static AppBuilder Hidden(bool start = true)
    {
        var b = Build().UseSkia().UseHarfBuzz().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
        return start ? b.SetupWithoutStarting() : b;
    }
}

/// <summary>
/// The fonts of Windows projects on a Mac. Segoe UI may not be shipped with a Mac app: "Cutline Sans" (made from Inter, see tools/make-fonts.py)
/// has its line height and width, so texts keep their size and place. The others use the most similar font that comes with macOS.
/// </summary>
public static class MacFonts
{
    const string Own = "avares://Cutline/Assets#Cutline ";
    static readonly Dictionary<string, string[]> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Segoe UI"] = [Own + "Sans"], ["Segoe UI Black"] = [Own + "Sans Black"], ["Segoe UI Semibold"] = [Own + "Sans Semibold"], ["Segoe UI Light"] = [Own + "Sans Light"],
        ["Segoe UI Semilight"] = [Own + "Sans Light"], ["Segoe MDL2 Assets"] = [Own + "Icons"], ["Segoe Fluent Icons"] = [Own + "Icons"],
        ["Bahnschrift"] = ["DIN Alternate", "Avenir Next"], ["Consolas"] = ["Menlo", "Monaco"], ["Ink Free"] = ["Bradley Hand", "Noteworthy"],
        ["Segoe Print"] = ["Noteworthy", "Chalkboard SE"], ["Segoe Script"] = ["Snell Roundhand", "Savoye LET"], ["Gabriola"] = ["Apple Chancery", "Zapfino"],
        ["Calibri"] = [Own + "Sans"], ["Tahoma"] = ["Tahoma", "Verdana"], ["Segoe UI Emoji"] = ["Apple Color Emoji"],
    };

    public static FontManagerOptions Options()
    {
        bool mac = OperatingSystem.IsMacOS();
        var m = new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in Map)
            if (mac || v[0].StartsWith("avares:")) m[k] = new FontFamily(string.Join(", ", v));   // other systems: only the app's own fonts
        return new FontManagerOptions { DefaultFamilyName = Own + "Sans", FontFamilyMappings = m };
    }

    public static bool Has(string name) => Map.ContainsKey(name) || FontManager.Current.SystemFonts.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
