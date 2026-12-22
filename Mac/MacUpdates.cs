using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Creaps.Updates;

namespace VideoEditor;

/// <summary>
/// Updates from the same GitHub releases as the Windows app (there CreapsSetup.exe installs them, see ..\Updates.cs; the card that asks is shared).
/// A release that has no Mac file yet is not offered. The new version is downloaded, checked with SHA-256, and put in place after Cutline has closed.
/// </summary>
public static class Updates
{
    const string Repo = "onuravci-github/Cutline";
    public const string Page = "https://github.com/" + Repo + "/releases/latest";
    static string Arch => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    /// <summary>"/Applications/Cutline.app", or null when it doesn't run from an app package (or from the disk image / download quarantine).</summary>
    public static string Bundle
    {
        get
        {
            var b = Package;
            return b == null || b.StartsWith("/Volumes/") || b.Contains("/AppTranslocation/") ? null : b;
        }
    }
    static string Package
    {
        get
        {
            if (!OperatingSystem.IsMacOS()) return null;
            var b = AppContext.BaseDirectory; int i = b.IndexOf(".app/", StringComparison.Ordinal);
            return i < 0 ? null : b[..(i + 4)];
        }
    }

    /// <summary>Null hides the update switches (a development build).</summary>
    public static readonly InstalledApp Installed = Bundle is { } f ? new InstalledApp { Id = AppPaths.AppId, Name = "Cutline", Version = CurrentVersion, UpdateRepo = Repo, Folder = f } : null;
    public static string CurrentVersion => typeof(Updates).Assembly.GetName().Version.ToString(3);

    internal static void Log(string s)
    {
        try { Directory.CreateDirectory(AppPaths.Temp); File.AppendAllText(Path.Combine(AppPaths.Temp, "updates.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s + Environment.NewLine); } catch { }
    }

    static string _zip, _sha, _name;
    static bool _busy;

    /// <summary>The latest release, if it is newer and has a file for this Mac.</summary>
    public static async Task<UpdateInfo> CheckAsync()
    {
        using var http = Web();
        using var doc = JsonDocument.Parse(await http.GetStringAsync($"{UpdateCheck.ApiBase}/repos/{Repo}/releases/latest"));
        var r = doc.RootElement;
        var v = r.GetProperty("tag_name").GetString().TrimStart('v');
        _name = $"Cutline-{v}-Mac-{Arch}.zip";
        string Url(string n) => r.GetProperty("assets").EnumerateArray().Where(a => a.GetProperty("name").GetString() == n).Select(a => a.GetProperty("browser_download_url").GetString()).FirstOrDefault();
        (_zip, _sha) = (Url(_name), Url(_name + ".sha256"));
        bool newer = _zip != null && _sha != null && UpdateCheck.BelongsToRepo(_zip, Repo) && UpdateCheck.BelongsToRepo(_sha, Repo) && UpdateCheck.CompareVersions(v, CurrentVersion) > 0;
        var body = (r.GetProperty("body").GetString() ?? "").Replace("\r\n", "\n"); int t = body.IndexOf("## Türkçe", StringComparison.Ordinal);
        Log($"check: {CurrentVersion} → {v}, file for this Mac: {_zip != null}");
        return new UpdateInfo { Status = newer ? UpdateStatus.Available : UpdateStatus.UpToDate, Version = v, NotesEnglish = t < 0 ? body.Trim() : body[..t].Trim(), NotesTurkish = t < 0 ? null : body[(t + 9)..].Trim() };
    }

    static HttpClient Web()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Creaps-Cutline/" + CurrentVersion);
        return http;
    }

    /// <summary>A few seconds after the start: at most once a day, quiet when offline, not again for a skipped version.</summary>
    public static async Task AutoCheck(System.Windows.Window owner)
    {
        AfterUpdate();
        var s = AppSettings.Cur;
        if (Installed == null || !UpdateCheck.ShouldCheckAutomatically(s.LastUpdateCheckUtc, s.CheckForUpdatesAutomatically)) return;
        await Task.Delay(TimeSpan.FromSeconds(6));
        UpdateInfo info;
        try { info = await CheckAsync(); } catch (Exception e) { Log("check failed: " + e.Message); return; }
        AppSettings.Cur.LastUpdateCheckUtc = DateTime.UtcNow; AppSettings.Cur.Save();
        if (info.Status == UpdateStatus.Available && info.Version != AppSettings.Cur.SkippedUpdateVersion) UpdateToast.Show(info);
    }

    public static async Task ManualCheck(Action<string> toast)
    {
        if (Installed == null) { toast(Loc.T("mac.update.move")); return; }
        UpdateInfo info;
        try { info = await CheckAsync(); } catch (Exception e) { Log("check failed: " + e.Message); toast(Loc.T("update.failed")); return; }
        AppSettings.Cur.LastUpdateCheckUtc = DateTime.UtcNow; AppSettings.Cur.Save();
        if (info.Status == UpdateStatus.Available) UpdateToast.Show(info); else toast(Loc.F("update.up_to_date", CurrentVersion));
    }

    /// <summary>"Update" on the card. The download runs in the background; the editor stays usable.</summary>
    public static bool Launch(string version)
    {
        if (_busy || Bundle == null || System.Windows.Window.Main is not MainWindow w) return false;
        // a standard user can't replace an app an administrator installed: open the download page instead
        if (!MacNative.CanWrite(Bundle) || !MacNative.CanWrite(Path.GetDirectoryName(Bundle))) { MacNative.Open(Page); return true; }
        _busy = true;
        _ = Install(version, w);
        return true;
    }

    static string _ready, _dir, _version;   // unpacked new version, waiting for the app to close

    static async Task Install(string version, MainWindow w)
    {
        try
        {
            w.Say(Loc.F("mac.update.downloading", version));
            _dir = Directory.CreateTempSubdirectory("cutline-update-").FullName;
            var (zip, sha, name, dir) = (_zip, _sha, _name, _dir);
            _ready = await Task.Run(() => Download(zip, sha, name, dir));
            _version = version;
            Log("downloaded " + version);
            // closing asks about unsaved changes as always; if the user cancels it, the new version is put in place at the next quit
            await w.CloseForUpdate(version);
        }
        catch (Exception e)
        {
            Log("update failed: " + e); App.LogError(e);
            try { if (_dir != null) Directory.Delete(_dir, true); } catch { }
            _ready = null;
            w.ShowProblem(Loc.T("mac.update.failed"), e.Message);
        }
        finally { _busy = false; }
    }

    static async Task<string> Download(string url, string shaUrl, string name, string dir)
    {
        using var http = Web();
        var zip = Path.Combine(dir, name);
        var quiet = TimeSpan.FromSeconds(60);   // starts again with every piece: slow is fine, silent is not
        using var stalled = new CancellationTokenSource(quiet);
        await using (var from = await http.GetStreamAsync(url, stalled.Token))
        await using (var to = File.Create(zip))
        {
            var buffer = new byte[1 << 16]; int n;
            while ((n = await from.ReadAsync(buffer, stalled.Token)) > 0) { await to.WriteAsync(buffer.AsMemory(0, n)); stalled.CancelAfter(quiet); }
        }
        var want = UpdateCheck.ExpectedHash(await http.GetStringAsync(shaUrl), name);
        if (want == null || want != UpdateCheck.HexSha256(zip)) throw new InvalidDataException("SHA-256 mismatch");
        var psi = new ProcessStartInfo("/usr/bin/ditto") { UseShellExecute = false, RedirectStandardError = true };
        foreach (var a in new[] { "-x", "-k", zip, dir }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        var err = await p.StandardError.ReadToEndAsync(); await p.WaitForExitAsync();
        var fresh = Path.Combine(dir, "Cutline.app");
        if (p.ExitCode != 0 || !File.Exists(Path.Combine(fresh, "Contents/MacOS/Cutline"))) throw new InvalidDataException("Bad update package: " + err);
        File.Delete(zip);
        return fresh;
    }

    // ---------------------------------------------------------------- did the last update arrive?
    static string Mark => Path.Combine(AppPaths.Data, "update-waiting.txt");
    static void AfterUpdate()
    {
        try
        {
            if (!File.Exists(Mark)) return;
            var v = File.ReadAllText(Mark).Trim(); File.Delete(Mark);
            if (UpdateCheck.CompareVersions(v, CurrentVersion) <= 0) return;
            Log($"{v} did not arrive, still {CurrentVersion}");
            AppSettings.Cur.SkippedUpdateVersion = v; AppSettings.Cur.Save();   // not offered by itself again: it would only fail the same way
            if (System.Windows.Window.Main is MainWindow w) _ = w.UpdateFailed(v);
        }
        catch (Exception e) { Log("update check at the start: " + e.Message); }
    }

    // opens Cutline ($2) again, with the project ($7) if there is one
    const string Again = """
        again() { if [ -n "$7" ]; then /usr/bin/open -a "$2" "$7"; else /usr/bin/open "$2"; fi; }
        wait_end() { n=0; while kill -0 "$1" 2>/dev/null; do n=$((n+1)); [ $n -gt 300 ] && return 1; sleep 0.2; done; }

        """;
    const string Restart = "wait_end \"$1\" && { again \"$@\" || { sleep 2; again \"$@\"; }; }";
    // $1 Cutline's process, $2 the installed app, $3 the new app, $4 the download folder, $5 the log, $6 "open" to start it again, $7 the project.
    // Paths are arguments, never part of this text. The copy is made next to the old version first, so the change itself is two renames;
    // if anything fails, the old version stays or comes back.
    const string Swap = """
        if (: >>"$5") 2>/dev/null; then exec >>"$5" 2>&1; fi
        wait_end "$1" || { echo "Cutline did not close"; rm -rf "$4"; exit 1; }
        rm -rf "$2.new" "$2.old"
        if [ -e "$2.new" ] || [ -e "$2.old" ]; then echo "files of an earlier update are in the way"
        elif /usr/bin/ditto "$3" "$2.new" && mv "$2" "$2.old"; then
          if mv "$2.new" "$2"; then rm -rf "$2.old"; echo "updated"; else mv "$2.old" "$2"; fi
        fi
        rm -rf "$2.new" "$4"
        if [ "$6" = open ]; then again "$@" || { sleep 2; again "$@"; }; fi
        """;
    /// <summary>Cutline is started again after it has closed (update, new settings).</summary>
    public static bool Reopen;

    /// <summary>Called when the app ends: hands a downloaded version to a small helper that waits for the end and swaps the app.</summary>
    public static void AtExit()
    {
        var (ready, again) = (_ready, Reopen); _ready = null; Reopen = false;   // once, even if the end is reported twice
        string pid = Environment.ProcessId.ToString(), proj = (System.Windows.Window.Main as MainWindow)?.ProjectPath ?? "", log = Path.Combine(AppPaths.Temp, "updates.log");
        if (ready != null && Bundle != null)
        {
            try { Directory.CreateDirectory(AppPaths.Data); File.WriteAllText(Mark, _version); } catch { }
            MacNative.SpawnDetached("/bin/sh", "-c", (Again + Swap).Replace("\r", ""), "cutline-update", pid, Bundle, ready, _dir, log, again ? "open" : "", proj);
        }
        else if (again && Package != null) MacNative.SpawnDetached("/bin/sh", "-c", (Again + Restart).Replace("\r", ""), "cutline-restart", pid, Package, "", "", "", "open", proj);
    }
}
