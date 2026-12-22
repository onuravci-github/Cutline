using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VideoEditor;

/// Shared ffmpeg download (Alchemy, Capture and Cutline use the same layout):
/// %LOCALAPPDATA%\Creaps\ffmpeg\ flat folder (ffmpeg.exe, ffprobe.exe, DLLs). Downloaded into a temporary sibling folder,
/// verified with -version, then moved to ffmpeg\: if ffmpeg\ffmpeg.exe exists, it is complete.
/// Cross-process locks: Global\Creaps.FfmpegDownload (Capture) and Local\Creaps.ffmpeg.download (Alchemy).
/// Tests: CREAPS_FFMPEG_DIR or CREAPS_DATA_DIR\ffmpeg replaces the shared folder.
public static class FfmpegSetup
{
    const string FallbackUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl-shared.zip";
    const string ApiUrl = "https://api.github.com/repos/BtbN/FFmpeg-Builds/releases/latest";

    public static string SharedDir
    {
        get
        {
            if (Environment.GetEnvironmentVariable("CREAPS_FFMPEG_DIR") is { Length: > 0 } f) return f;
            if (Environment.GetEnvironmentVariable("CREAPS_DATA_DIR") is { Length: > 0 } d) return Path.Combine(d, "ffmpeg");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Creaps", "ffmpeg");
        }
    }

    /// Search order: <app folder>\ffmpeg\ → shared folder → PATH
    public static string Find(string name)
    {
#if MAC
        return MacFF.Folders(SharedDir).Select(d => Path.Combine(d, MacFF.Exe(name))).FirstOrDefault(File.Exists);
#else
        var exe = name + ".exe";
        var baseDir = AppContext.BaseDirectory;
        foreach (var c in new[] { Path.Combine(baseDir, "ffmpeg", exe), Path.Combine(baseDir, "ffmpeg", "bin", exe), Path.Combine(baseDir, exe), Path.Combine(SharedDir, exe) })
            if (File.Exists(c)) return c;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            try { if (dir.Trim().Length == 0) continue; var c = Path.Combine(dir.Trim().Trim('"'), exe); if (File.Exists(c)) return c; } catch { }
        }
        return null;
#endif
    }

    static Task<bool> _running;
    static readonly object Gate = new();
    public static bool Downloading { get { lock (Gate) return _running is { IsCompleted: false }; } }
    /// Progress of the current download (0–1, -1 if unknown)
    public static double Progress { get; private set; } = -1;
    public static string LastError { get; private set; }
    public static event Action<double> ProgressChanged;

    /// Downloads ffmpeg into the shared folder if it is missing (one download at a time). true: ffmpeg is usable.
    public static Task<bool> EnsureAsync(Action<double> progress = null, CancellationToken ct = default)
    {
        if (progress != null) ProgressChanged += progress;
        lock (Gate)
        {
            if (_running == null || _running.IsCompleted) _running = Task.Run(() => DownloadCore(ct));
            var t = _running;
            if (progress != null) t.ContinueWith(_ => ProgressChanged -= progress);
            return t;
        }
    }

    static void Report(double p) { Progress = p; try { ProgressChanged?.Invoke(p); } catch { } }

    static async Task<bool> DownloadCore(CancellationToken ct)
    {
        LastError = null;
#if MAC
        // it is part of the app package: nothing to download
        FF.Refresh();
        if (!FF.Available) LastError = "ffmpeg is missing in the app package";
        return await Task.FromResult(FF.Available);
#else
        var shared = SharedDir;
        if (File.Exists(Path.Combine(shared, "ffmpeg.exe")) && File.Exists(Path.Combine(shared, "ffprobe.exe"))) { FF.Refresh(); return true; }
        Mutex mx = null, mxG = null;
        bool owned = false, ownedG = false;
        try
        {
            // take both names: Capture uses Global\Creaps.FfmpegDownload, Alchemy Local\Creaps.ffmpeg.download
            try { mxG = new Mutex(false, @"Global\Creaps.FfmpegDownload"); } catch { }
            if (mxG != null) { try { ownedG = mxG.WaitOne(TimeSpan.FromMinutes(20)); } catch (AbandonedMutexException) { ownedG = true; } }
            try { mx = new Mutex(false, @"Local\Creaps.ffmpeg.download"); } catch { }
            if (mx != null)
            {
                try { owned = mx.WaitOne(TimeSpan.FromMinutes(20)); } catch (AbandonedMutexException) { owned = true; }
            }
            // another app may have downloaded it meanwhile
            if (File.Exists(Path.Combine(shared, "ffmpeg.exe")) && File.Exists(Path.Combine(shared, "ffprobe.exe"))) { FF.Refresh(); return true; }

            var parent = Path.GetDirectoryName(shared.TrimEnd('\\', '/'));
            Directory.CreateDirectory(parent);
            var work = Path.Combine(parent, "ffmpeg.downloading-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(work);
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Creaps-Cutline/0.0.4");
                var url = await PickUrl(http, ct) ?? FallbackUrl;
                Log("downloading: " + url);
                var zip = Path.Combine(work, "ffmpeg.zip");
                Report(0);
                using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? -1, got = 0;
                    await using var src = await resp.Content.ReadAsStreamAsync(ct);
                    await using var dst = File.Create(zip);
                    var buf = new byte[1 << 16];
                    int n; var last = DateTime.MinValue;
                    while ((n = await src.ReadAsync(buf, ct)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        got += n;
                        if ((DateTime.UtcNow - last).TotalMilliseconds > 200) { last = DateTime.UtcNow; Report(total > 0 ? 0.95 * got / total : -1); }
                    }
                }
                var outDir = Path.Combine(work, "ffmpeg");
                Directory.CreateDirectory(outDir);
                using (var za = ZipFile.OpenRead(zip))
                    foreach (var e in za.Entries)
                    {
                        var parts = e.FullName.Replace('\\', '/').Split('/');
                        if (parts.Length < 2 || !parts[^2].Equals("bin", StringComparison.OrdinalIgnoreCase) || e.Name.Length == 0) continue;
                        var nm = e.Name.ToLowerInvariant();
                        if (nm is "ffmpeg.exe" or "ffprobe.exe" || nm.EndsWith(".dll")) e.ExtractToFile(Path.Combine(outDir, e.Name), true);
                    }
                File.Delete(zip);
                var test = Path.Combine(outDir, "ffmpeg.exe");
                if (!File.Exists(test) || !File.Exists(Path.Combine(outDir, "ffprobe.exe"))) throw new IOException("ffmpeg.exe / ffprobe.exe not found in the zip");
                using (var p = Process.Start(new ProcessStartInfo(test, "-hide_banner -version") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
                {
                    p.StandardOutput.ReadToEnd(); p.WaitForExit(20000);
                    if (p.ExitCode != 0) throw new IOException("the downloaded ffmpeg did not run (exit " + p.ExitCode + ")");
                }
                if (!File.Exists(Path.Combine(shared, "ffmpeg.exe")))
                {
                    if (Directory.Exists(shared)) { try { Directory.Delete(shared, true); } catch { } }
                    Directory.Move(outDir, shared);
                }
                Report(1);
                Log("done: " + shared);
            }
            finally { try { Directory.Delete(work, true); } catch { } }
            FF.Refresh();
            return FF.Available;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log("error: " + ex);
            return false;
        }
        finally
        {
            if (owned) try { mx.ReleaseMutex(); } catch { }
            mx?.Dispose();
            if (ownedG) try { mxG.ReleaseMutex(); } catch { }
            mxG?.Dispose();
            Report(-1);
        }
#endif
    }

    /// Newest stable gpl-shared release on GitHub (null → fixed 'latest' URL)
    static async Task<string> PickUrl(HttpClient http, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var doc = JsonDocument.Parse(await http.GetStringAsync(ApiUrl, cts.Token));
            var rx = new Regex(@"^ffmpeg-n([\d.]+)-latest-win64-gpl-shared-[\d.]+\.zip$");
            string best = null; Version bv = null;
            foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                var m = rx.Match(name);
                if (!m.Success || !Version.TryParse(m.Groups[1].Value.Count(c => c == '.') == 0 ? m.Groups[1].Value + ".0" : m.Groups[1].Value, out var v)) continue;
                if (bv == null || v > bv) { bv = v; best = a.GetProperty("browser_download_url").GetString(); }
            }
            return best;
        }
        catch { return null; }
    }

    static void Log(string s)
    {
        try { Directory.CreateDirectory(AppPaths.Temp); File.AppendAllText(Path.Combine(AppPaths.Temp, "ffmpeg-download.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s + Environment.NewLine); } catch { }
    }
}
