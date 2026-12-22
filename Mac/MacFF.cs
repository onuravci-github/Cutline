using System.Diagnostics;
using System.IO;

namespace VideoEditor;

/// <summary>
/// What this Mac and this ffmpeg can do, found out by trying: hardware encoding with VideoToolbox (Apple's media engine) and optional filters.
/// </summary>
public static class MacFF
{
    /// <summary>Contents/Helpers in the app package (programs that come with Cutline).</summary>
    public static string Helpers => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Helpers"));

    /// <summary>The app's own copy, then the folders of Homebrew and MacPorts (an app started from Finder doesn't get the shell's PATH).</summary>
    public static IEnumerable<string> Folders(string shared)
    {
        yield return Helpers;
        yield return Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        yield return shared;
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)) if (d.Trim().Length > 0) yield return d.Trim().Trim('"');
        if (OperatingSystem.IsWindows()) yield break;
        yield return "/opt/homebrew/bin"; yield return "/usr/local/bin"; yield return "/opt/local/bin";
    }
    /// <summary>
    /// The user's own Python first. /usr/bin/python3 is never started: without Apple's developer tools it isn't a Python but a program that
    /// asks to install them (it would ask at every start of Cutline); if the tools are there, theirs is used directly.
    /// </summary>
    public static string Python()
    {
        string[] own = ["/opt/homebrew/bin", "/usr/local/bin", "/Library/Frameworks/Python.framework/Versions/Current/bin", "/opt/local/bin"];
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(d => d.Trim().Trim('"')).Where(d => d.Length > 0);
        var dirs = OperatingSystem.IsWindows() ? path : own.Concat(path.Where(d => d.TrimEnd('/') != "/usr/bin")).Append("/Library/Developer/CommandLineTools/usr/bin");
        return dirs.Select(d => Path.Combine(d, OperatingSystem.IsWindows() ? "python.exe" : "python3")).FirstOrDefault(f => File.Exists(f) && !f.Contains("WindowsApps"));
    }
    public static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    static (int code, string all) Ask(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(FF.FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("-hide_banner"); psi.ArgumentList.Add("-nostdin");
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            // the system's encoder may not answer: after 15 s it counts as not working, whether or not the program can be ended
            var err = p.StandardError.ReadToEndAsync(); var o = p.StandardOutput.ReadToEndAsync();
            if (!Task.WaitAll([o, err], 15000) || !p.WaitForExit(2000)) { try { p.Kill(); } catch { } return (-1, ""); }
            return (p.ExitCode, o.Result + err.Result);
        }
        catch { return (-1, ""); }
    }

    // ---------------------------------------------------------------- filters
    static string _filters;
    static string Filters => FF.FFmpeg == null ? "" : _filters ??= Ask("-filters").all;
    public static bool HasFilter(string name) => Filters.Contains(" " + name + " ");

    // ---------------------------------------------------------------- hardware encoding
    public enum Hw { None, Bitrate, Quality }
    static readonly Dictionary<string, Hw> Known = new();

    /// <summary>Encodes a few frames to see what works. Constant quality exists on Apple Silicon only; Intel Macs get a bitrate instead.</summary>
    public static Hw HwOf(string codec)
    {
        if (codec is not ("h264" or "hevc") || !OperatingSystem.IsMacOS() || FF.FFmpeg == null) return Hw.None;   // Apple has no AV1 encoder
        lock (Known)
        {
            if (Known.TryGetValue(codec, out var h)) return h;
            bool Try(params string[] q) => Ask(["-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=30", "-frames:v", "8", "-pix_fmt", "yuv420p", "-c:v", codec + "_videotoolbox", .. q, "-f", "null", "-"]).code == 0;
            return Known[codec] = Try("-q:v", "60") ? Hw.Quality : Try("-b:v", "2M") ? Hw.Bitrate : Hw.None;
        }
    }
    public static bool Gpu(string codec) => HwOf(codec) != Hw.None;
    /// <summary>Runs the trial encodes in the background so the export window doesn't wait for them.</summary>
    public static void Warmup() => Task.Run(() => { HwOf("h264"); HwOf("hevc"); _ = Filters; });

    /// <summary>Encoder arguments. cq is x264's scale (14–40, smaller is better); VideoToolbox's goes from 1 to 100, larger is better.</summary>
    public static string[] Encoder(string codec, int cq, double mbps, double kbpsGuess)
    {
        static string inv(double v) => TimeFmt.F(Math.Round(v, 2));
        var a = new List<string> { "-c:v", codec + "_videotoolbox" };
        if (codec == "h264") a.AddRange(["-profile:v", "high"]);
        if (mbps > 0) a.AddRange(["-b:v", inv(mbps) + "M", "-maxrate", inv(mbps * 1.5) + "M", "-bufsize", inv(mbps * 2) + "M"]);
        else if (HwOf(codec) == Hw.Bitrate) { double m = Math.Max(0.5, kbpsGuess / 1000); a.AddRange(["-b:v", inv(m) + "M", "-maxrate", inv(m * 1.6) + "M", "-bufsize", inv(m * 2) + "M"]); }
        else a.AddRange(["-q:v", Quality(cq).ToString()]);
        return [.. a];
    }
    public static int Quality(int cq) => (int)Math.Clamp(Math.Round(101 - 1.75 * cq), 20, 85);
}
