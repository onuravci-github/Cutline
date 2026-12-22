using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows.Media;
using VideoEditor;

namespace CutlineCli;

/// Error shown to the user. Code 2 = usage error (wrong/missing argument).
sealed class CliError : Exception
{
    public readonly int Code;
    public readonly string Hint;
    public CliError(string msg, string hint = null, int code = 1) : base(msg) { Hint = hint; Code = code; }
}

/// Command definition. Valid options are read from the usage line (--name).
sealed record Cmd(string Name, string Group, string Usage, string Desc, Func<Args, Task<int>> Run, string[] Examples = null, string[] Aliases = null, string More = null)
{
    public IEnumerable<string> Options => Regex.Matches(Usage + " " + (More ?? ""), @"--[a-z][a-z0-9-]*").Select(m => m.Value).Distinct();
}

/// Command line: options are read first (Str/Num/Flag…), finally Pos() returns the remaining arguments
/// and reports unknown options as errors.
sealed class Args
{
    public readonly Cmd Cmd;
    readonly List<string> a;
    public Args(Cmd cmd, IEnumerable<string> raw) { Cmd = cmd; a = raw.ToList(); }

    int Find(string n) { for (int i = 0; i < a.Count; i++) if (a[i] == n || a[i].StartsWith(n + "=")) return i; return -1; }

    public string Str(string name, string def = null, string alias = null)
    {
        foreach (var n in alias == null ? new[] { name } : new[] { name, alias })
        {
            int i = Find(n);
            if (i < 0) continue;
            string v;
            if (a[i] != n) { v = a[i][(n.Length + 1)..]; a.RemoveAt(i); }
            else
            {
                if (i + 1 >= a.Count) throw new CliError($"{n} expects a value.", Usage, 2);
                v = a[i + 1]; a.RemoveRange(i, 2);
            }
            return v;
        }
        return def;
    }

    public bool Flag(string name, string alias = null)
    {
        bool f = false;
        while (a.Remove(name)) f = true;
        if (alias != null) while (a.Remove(alias)) f = true;
        return f;
    }

    /// --on / --off pair: true, false, or null if neither was given
    public bool? OnOff(string on, string off)
    {
        bool t = Flag(on), f = Flag(off);
        if (t && f) throw new CliError($"{on} and {off} cannot be used together.", null, 2);
        return t ? true : f ? false : null;
    }

    public double? Num(string name, double? min = null, double? max = null, string alias = null) => Str(name, null, alias) is { } s ? P.Num(s, name, min, max) : null;
    public double? Time(string name, double? min = null, double? max = null) => Str(name) is { } s ? P.Time(s, name, min, max) : null;
    public int? Int(string name, int? min = null, int? max = null) => Str(name) is { } s ? P.Int(s, name, min, max) : null;

    public string Usage => "Usage: cutline-cli " + Cmd.Usage + $"   (details: cutline-cli help {Cmd.Name})";

    /// Remaining arguments; an unknown option or a wrong count is an error
    public List<string> Pos(int min, int max = int.MaxValue, string what = null)
    {
        var unk = a.FirstOrDefault(x => x.StartsWith("--"));
        if (unk != null)
        {
            var name = unk.Split('=')[0];
            var opts = Cmd.Options.ToList();
            var sug = P.Suggest(name, opts);
            throw new CliError($"Unknown option: {name}" + (sug != null ? $" (did you mean: {sug}?)" : ""),
                opts.Count > 0 ? $"{Cmd.Name} options: {string.Join(" ", opts)}" : $"{Cmd.Name} takes no options.", 2);
        }
        if (a.Count < min) throw new CliError($"Missing argument{(what != null ? ": " + what : "")}.", Usage, 2);
        if (a.Count > max) throw new CliError($"Too many arguments: \"{a[max]}\". Put text containing spaces in quotes.", Usage, 2);
        return a.ToList();
    }
}

/// Parsing of numbers, times, colors and choices (with user-facing error messages)
static class P
{
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static double Num(string s, string what, double? min = null, double? max = null)
    {
        // percent: "40%" means 0.4
        var t = s.Trim(); bool pct = false;
        if (t.EndsWith('%')) { pct = true; t = t[..^1]; }
        if (!double.TryParse(t.Replace(',', '.'), NumberStyles.Float, Inv, out var v) || double.IsNaN(v) || double.IsInfinity(v))
            throw new CliError($"{what}: \"{s}\" is not a number.", "Decimal point or comma can be used: 0.4, 0,4 or 40%", 2);
        if (pct) v /= 100;
        Range(v, what, min, max);
        return v;
    }

    /// Crop "left,top,right,bottom" (edge as a fraction of the picture's width / height, 0–0.95; 10% also works). Separator comma,
    /// semicolon or space (with decimal commas the separator must be ;). At least 5% must remain on each axis (LayerCrop.Max).
    public static (double l, double t, double r, double b) Crop(string s, string what)
    {
        var t = s.Trim();
        var parts = t.Split(new[] { ';', ' ', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1) parts = t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 1 && Num(parts[0], what, 0, 0.95) == 0) return (0, 0, 0, 0);   // "0" = no crop
        if (parts.Length != 4) throw new CliError($"{what}: \"{s}\" must be four values: left,top,right,bottom.", "Example: --crop 0.1,0,0.2,0 (10% from the left, 20% from the right). With decimal commas: --crop \"0,1;0;0,2;0\"", 2);
        double l = Num(parts[0], what + " (left)", 0, 0.95), tp = Num(parts[1], what + " (top)", 0, 0.95), r = Num(parts[2], what + " (right)", 0, 0.95), b = Num(parts[3], what + " (bottom)", 0, 0.95);
        if (l + r > LayerCrop.Max + 1e-9 || tp + b > LayerCrop.Max + 1e-9)
            throw new CliError($"{what}: at least 5% of the picture must remain (left+right {F(l + r)}, top+bottom {F(tp + b)}; at most 0.95).", null, 2);
        return (l, tp, r, b);
    }

    /// Converts times like "12.5", "1:42", "1:02:03.5", "-102" to seconds
    public static double Time(string s, string what, double? min = null, double? max = null)
    {
        var t = s.Trim(); double sign = 1;
        if (t.StartsWith('-')) { sign = -1; t = t[1..]; }
        if (t.EndsWith('s')) t = t[..^1];
        if (!TimeFmt.TryParse(t, out var v)) throw new CliError($"{what}: \"{s}\" is not a time.", "Examples: 12.5   1:42   1:02:03.5", 2);
        v *= sign;
        Range(v, what, min, max);
        return v;
    }

    public static int Int(string s, string what, int? min = null, int? max = null)
    {
        if (!int.TryParse(s.Trim(), NumberStyles.Integer, Inv, out var v)) throw new CliError($"{what}: \"{s}\" is not an integer.", null, 2);
        Range(v, what, min, max);
        return v;
    }

    static void Range(double v, string what, double? min, double? max)
    {
        if (min.HasValue && v < min || max.HasValue && v > max)
            throw new CliError($"{what} must be between {(min.HasValue ? F(min.Value) : "−∞")} and {(max.HasValue ? F(max.Value) : "∞")} (given: {F(v)}).", null, 2);
    }

    public static Color Color(string s, string what)
    {
        try { return (Color)ColorConverter.ConvertFromString(s.Trim()); }
        catch { throw new CliError($"{what}: \"{s}\" is not a color.", "Examples: #FFFFFF, #80000000 (semi-transparent black), white, red", 2); }
    }

    public static string Hex(Color c) => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    /// Picks one of the keys in the list (case-insensitive)
    public static string Choice(string v, IEnumerable<string> keys, string what)
    {
        var list = keys.ToList();
        var hit = list.FirstOrDefault(k => string.Equals(k, v?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (hit != null) return hit;
        var sug = Suggest(v, list);
        throw new CliError($"Unknown {what}: \"{v}\"" + (sug != null ? $" (did you mean: {sug}?)" : ""), "Valid values: " + string.Join(", ", list), 2);
    }

    public static string Suggest(string v, IEnumerable<string> keys)
    {
        if (string.IsNullOrEmpty(v)) return null;
        string best = null; int bd = int.MaxValue;
        foreach (var k in keys)
        {
            int d = Lev(v.ToLowerInvariant(), k.ToLowerInvariant());
            if (d < bd) { bd = d; best = k; }
        }
        return bd <= Math.Max(2, v.Length / 3) ? best : null;
    }

    static int Lev(string s, string t)
    {
        var d = new int[s.Length + 1, t.Length + 1];
        for (int i = 0; i <= s.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= t.Length; j++) d[0, j] = j;
        for (int i = 1; i <= s.Length; i++)
            for (int j = 1; j <= t.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (s[i - 1] == t[j - 1] ? 0 : 1));
        return d[s.Length, t.Length];
    }

    public static string F(double v) => Math.Round(v, 3).ToString("0.###", Inv);
    public static string T(double v) => v.ToString("0.00", Inv);
    public static double R(double v) => Math.Round(v, 3);
    /// 75.5 → "1:15.50"
    public static string Clock(double v) { var ts = TimeSpan.FromSeconds(Math.Max(0, v)); return (ts.Hours > 0 ? $"{ts.Hours}:{ts.Minutes:00}" : $"{ts.Minutes}") + $":{ts.Seconds:00}.{ts.Milliseconds / 10:00}"; }
    public static string Pct(double v) => Math.Round(v * 100).ToString(Inv) + "%";
    public static string Text(string s) => (s ?? "").Replace("\\n", "\n");
    public static string OneLine(string s) => (s ?? "").Replace("\r", "").Replace("\n", " / ");

    public static string FullPath(string f, string what, bool mustExist = true)
    {
        if (string.IsNullOrWhiteSpace(f)) throw new CliError($"{what} path is empty.", null, 2);
        string full;
        try { full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(f.Trim().Trim('"'))); }
        catch (Exception e) { throw new CliError($"{what} path is invalid: {f} ({e.Message})", null, 2); }
        if (mustExist && !File.Exists(full)) throw new CliError($"{what} not found: {full}", Directory.Exists(full) ? "This is a folder; give a file path." : null);
        return full;
    }
}

/// Output: plain text for humans, or a single JSON object with --json
static class Out
{
    public static bool Json, Quiet;
    static readonly JsonObject data = new();
    static readonly List<string> warns = new();
    public static readonly JsonSerializerOptions Opts = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true, IncludeFields = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void Say(string s = "") { if (!Json) Console.WriteLine(s); }
    public static void Put(string key, object v) => data[key] = v == null ? null : JsonSerializer.SerializeToNode(v, Opts);
    public static void Warn(string s) { if (warns.Contains(s)) return; warns.Add(s); if (!Json) Console.WriteLine("WARNING: " + s); }
    public static void Log(string s) { if (!Quiet) Console.Error.WriteLine("… " + s); }

    public static void Finish(string cmd)
    {
        if (!Json) return;
        var o = new JsonObject { ["ok"] = true, ["command"] = cmd };
        foreach (var kv in data.ToList()) { data.Remove(kv.Key); o[kv.Key] = kv.Value; }
        if (warns.Count > 0) o["warnings"] = JsonSerializer.SerializeToNode(warns, Opts);
        Console.WriteLine(o.ToJsonString(Opts));
    }

    public static void Fail(string cmd, string msg, string hint)
    {
        if (Json)
        {
            var o = new JsonObject { ["ok"] = false, ["command"] = cmd, ["error"] = msg };
            if (hint != null) o["hint"] = hint;
            if (warns.Count > 0) o["warnings"] = JsonSerializer.SerializeToNode(warns, Opts);
            Console.WriteLine(o.ToJsonString(Opts));
            return;
        }
        Console.Error.WriteLine("ERROR: " + msg);
        if (hint != null) Console.Error.WriteLine("Hint: " + hint);
    }
}

/// Project file read/write: backup before every write, check against introducing new errors
static class Proj
{
    public static bool NoBackup, Force;

    public static string PathOf(string f)
    {
        var full = P.FullPath(f, "Project", false);
        if (Directory.Exists(full)) throw new CliError($"Project path is a folder: {full}", "The project file must have the .cutline (or legacy .kesit) extension: …\\Job name\\job.cutline", 2);
        return full;
    }

    public static ProjectFile Read(string f)
    {
        var path = PathOf(f);
        if (!File.Exists(path)) throw new CliError($"Project not found: {path}", "For a new project: cutline-cli new <project.cutline> <video>...");
        try { return Headless.Read(path); }
        catch (JsonException e) { throw new CliError($"Project file is corrupt (not valid JSON): {e.Message}", "To go back to the previous state: cutline-cli undo <project>   ·   backups: cutline-cli history <project>"); }
    }

    public static async Task<Headless.Opened> Open(string f)
    {
        var p = Read(f);
        if (p.Clips == null || p.Clips.Count == 0) throw new CliError("The project has no videos.", "To add a video: cutline-cli add-clip <project> <video>");
        if (!File.Exists(p.Clips[0])) throw new CliError($"The project's first video was not found: {p.Clips[0]}", "Put the file back or: cutline-cli remove-clip <project> 1");
        var o = await Headless.Open(PathOf(f));
        foreach (var i in o.Missing) Out.Warn($"Clip {i + 1} not found, ignored in the edit: {p.Clips[i]}");
        // parts are split at clip boundaries (in a new uncut project each clip is its own part too: parts / part-set numbers match Cutline's clips;
        // timing does not change, export splits the same way: AudioMix.SplitAtClips)
        o.Segs = AudioMix.SplitAtClips(o.Segs, o.Clips, out _);
        return o;
    }

    /// True if the edit has no cuts or part-specific settings (videos start to end, as they are)
    public static bool Plain(Headless.Opened o)
    {
        double sum = o.Segs.Sum(s => s.Len);
        return Math.Abs(sum - o.Dur) < 1e-3 && o.Segs.All(s => !s.HasOverride && !s.Reverse && SegView.OrNull(s.View) == null && s.AFadeIn <= 0 && s.AFadeOut <= 0 && !s.PitchShift);
    }

    // redo stack: "redo" subfolder of the history folder
    static string RedoDir(string path) => Path.Combine(ProjectHistory.Dir(path), "redo");

    /// Writes the project. Does not write if nothing changed, or if it would add a new error (unless --force).
    public static bool Save(string f, ProjectFile p, bool clearRedo = true)
    {
        var path = PathOf(f);
        // tracks follow the app's rules (free track for layers without one, order by track = draw order, empty tracks are compacted; EditTools.cs Tracks)
        p.Layers ??= new(); p.Tracks ??= new();
        Tracks.Tidy(p.Layers, p.Tracks);
        string json = JsonSerializer.Serialize(p, ProjectFile.Json);
        bool exists = File.Exists(path);
        if (exists && File.ReadAllText(path) == json) { Out.Say("(no changes, file not written)"); Out.Put("changed", false); return false; }
        // do not introduce new errors
        var before = exists ? Check.Run(SafeRead(path), false).Where(x => x.error).Select(x => x.msg).ToHashSet() : new HashSet<string>();
        var added = Check.Run(p, false).Where(x => x.error && !before.Contains(x.msg)).Select(x => x.msg).ToList();
        if (added.Count > 0 && !Force)
            throw new CliError("Change not written, it would break the project: " + string.Join("; ", added), "Add --force to write it anyway.");
        foreach (var m in added) Out.Warn(m);
        string bak = exists && !NoBackup ? ProjectHistory.Backup(path) : null;
        if (clearRedo) foreach (var rd in new[] { RedoDir(path) }) try { if (Directory.Exists(rd)) Directory.Delete(rd, true); } catch { }
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, json);
        Out.Put("project", path); Out.Put("changed", true);
        if (bak != null) Out.Put("backup", bak);
        WarnIfOpen(path);
        return true;
    }

    /// Warns if V1 (main video) is locked in Cutline (the CLI changes it anyway)
    public static void WarnMainLocked(ProjectFile p)
    {
        if (Tracks.IsLocked(p.Tracks, Tracks.Main)) Out.Warn("V1 (main video) is locked in Cutline; the CLI changed it anyway. To unlock: cutline-cli track <project> V1 --unlock");
    }

    static ProjectFile SafeRead(string path) { try { return Headless.Read(path); } catch { return new ProjectFile(); } }

    /// Warns if the same project is open in Cutline (window title "<name> — Cutline …")
    public static void WarnIfOpen(string path)
    {
#if !MAC   // macOS doesn't tell the titles of another app's windows
        var name = Path.GetFileNameWithoutExtension(path) + " — ";
        try
        {
            foreach (var pr in Process.GetProcessesByName("Cutline").Concat(Process.GetProcessesByName("Kesit")))   // legacy: "Kesit" = old executable name
                using (pr)
                    if ((pr.MainWindowTitle ?? "").StartsWith(name))
                        Out.Warn("This project is open in Cutline. If it is saved there, this change will be overwritten: close the project in Cutline and reopen it (Project → Recent projects).");
        }
        catch { }
#endif
    }

    // ---- undo / redo (history folder: backups; "redo" subfolder: redo stack)
    public static string Undo(string f)
    {
        var path = PathOf(f);
        var list = ProjectHistory.Entries(path);
        var cur = File.Exists(path) ? File.ReadAllText(path) : null;
        var target = list.FirstOrDefault(x => File.ReadAllText(x) != cur);
        if (target == null) throw new CliError("There is no previous state to undo to.", "Backups: cutline-cli history <project>");
        foreach (var x in list.TakeWhile(x => x != target)) File.Delete(x);   // copies with identical content
        var rd = Directory.CreateDirectory(RedoDir(path));
        if (cur != null) File.Copy(path, Path.Combine(rd.FullName, DateTime.Now.ToString(ProjectHistory.StampFormat + ".fff") + AppPaths.ProjectExt), true);
        File.Copy(target, path, true);
        File.Delete(target);
        WarnIfOpen(path);
        return ProjectHistory.Label(target);
    }

    public static void Redo(string f)
    {
        var path = PathOf(f);
        var top = new[] { RedoDir(path) }.Where(d => Directory.Exists(d)).SelectMany(d => Directory.GetFiles(d)).Where(AppPaths.IsProject)
            .OrderByDescending(x => Path.GetFileNameWithoutExtension(x), StringComparer.Ordinal).FirstOrDefault();
        if (top == null) throw new CliError("Nothing to redo (the last operation was not undone).");
        if (!NoBackup) ProjectHistory.Backup(path);
        File.Copy(top, path, true);
        File.Delete(top);
        WarnIfOpen(path);
    }
}

/// Project check (validate and on every write). error = a problem that breaks the project / affects export.
static class Check
{
    /// Maximum volume (part, layer, music; same as the app's FFPlayer.MaxVolume: 300%)
    public const double MaxVol = 3;

    public static double OutTotal(ProjectFile p)
    {
        var g = p.G ?? new Look();
        double Sp(double? s) => Math.Clamp(s ?? g.Speed, 0.1, 10);
        return p.Segs?.Count > 0 ? p.Segs.Sum(s => (s.End - s.Start) / Sp(s.Speed)) : (p.ClipDurs?.Sum() ?? 0) / Sp(null);
    }

    /// Whether the font exists on this computer (also recognizes weight names like "Segoe UI Black")
    public static bool FontOk(string name)
    {
#if MAC
        return MacFonts.Has(name);
#else
        if (Fonts.SystemFontFamilies.Any(f => f.Source.Equals(name, StringComparison.OrdinalIgnoreCase))) return true;
        try { return new Typeface(name).TryGetGlyphTypeface(out _); } catch { return false; }
#endif
    }

    public static List<(bool error, string msg)> Run(ProjectFile p, bool deep)
    {
        var r = new List<(bool, string)>();
        void E(string m) => r.Add((true, m));
        void W(string m) => r.Add((false, m));
        // crop (DD1): each edge 0–0.95, at least 5% remains on each axis
        void CropCheck(string n, double l, double t, double rr, double b)
        {
            if (new[] { l, t, rr, b }.Any(x => double.IsNaN(x) || x < -1e-9 || x > LayerCrop.Max + 1e-9)) E($"{n}: crop (CropL/T/R/B) must be 0–0.95 ({P.F(l)}, {P.F(t)}, {P.F(rr)}, {P.F(b)}).");
            else if (l + rr > LayerCrop.Max + 1e-9 || t + b > LayerCrop.Max + 1e-9) E($"{n}: too much crop: at least 5% of the picture must remain (CropL+CropR {P.F(l + rr)}, CropT+CropB {P.F(t + b)}; at most 0.95).");
        }
        if (p.Clips == null || p.Clips.Count == 0) { E("The project has no videos."); return r; }
        if (p.ClipDurs == null || p.ClipDurs.Count != p.Clips.Count) W($"ClipDurs ({p.ClipDurs?.Count ?? 0}) and Clips ({p.Clips.Count}) counts differ.");
        for (int i = 0; i < p.Clips.Count; i++) if (!File.Exists(p.Clips[i])) E($"Clip {i + 1} not found: {p.Clips[i]}");
        double srcTot = p.ClipDurs?.Sum() ?? 0, outTot = OutTotal(p);
        // parts
        var segs = p.Segs ?? new();
        for (int i = 0; i < segs.Count; i++)
        {
            var s = segs[i];
            if (s.End - s.Start <= 1e-4) E($"Segs[{i + 1}]: end ({P.F(s.End)}) must be greater than start ({P.F(s.Start)}).");
            if (s.Start < -1e-3 || s.End > srcTot + 0.05) E($"Segs[{i + 1}] ({P.F(s.Start)}–{P.F(s.End)}) is outside the total video duration (0–{P.F(srcTot)}).");
            if (s.Speed is { } sp && (sp < SegOps.MinSpeed || sp > SegOps.MaxSpeed)) E($"Segs[{i + 1}]: Speed must be 0.1–10 ({P.F(sp)}).");
            if (s.Volume is { } v && v < 0) E($"Segs[{i + 1}]: Volume cannot be negative ({P.F(v)}).");
            else if (s.Volume is { } v2 && v2 > MaxVol + 1e-9) W($"Segs[{i + 1}]: Volume {P.F(v2)}: at most 3 (300%) is used, clamped to 3.");
            if (s.AFadeIn < 0 || s.AFadeOut < 0) E($"Segs[{i + 1}]: AFadeIn/AFadeOut cannot be negative.");
            if (s.View is { } vw)
            {
                if (vw.Fill != null && ClipFrame.NormFill(vw.Fill) == null) E($"Segs[{i + 1}].View.Fill is invalid: {vw.Fill} (crop, black, blur or null).");
                if (vw.Zoom < 0.1 - 1e-9 || vw.Zoom > 5 + 1e-9) E($"Segs[{i + 1}].View.Zoom must be 0.1–5 ({P.F(vw.Zoom)}).");
                if (Math.Abs(vw.X) > 1 + 1e-9 || Math.Abs(vw.Y) > 1 + 1e-9) W($"Segs[{i + 1}].View: position ({P.F(vw.X)}, {P.F(vw.Y)}) is outside −1…1; Cutline clamps it to −1…1.");
                if (vw.Rot % 90 != 0) E($"Segs[{i + 1}].View.Rot must be a multiple of 90 ({vw.Rot}).");
                if (double.IsNaN(vw.Angle) || Math.Abs(vw.Angle) > 180 + 1e-9) E($"Segs[{i + 1}].View.Angle must be −180…180 ({P.F(vw.Angle)}).");
                CropCheck($"Segs[{i + 1}].View", vw.CropL, vw.CropT, vw.CropR, vw.CropB);
            }
            if (i > 0 && s.Start < segs[i - 1].End - 1e-3) W($"Segs[{i}] and Segs[{i + 1}] overlap or are out of order; the same footage plays twice.");
        }
        if (p.Fill != null && ClipFrame.NormFill(p.Fill) == null) E($"Fill is invalid: {p.Fill} (crop, black, blur or null = blur).");
        // transitions
        foreach (var t in p.Trans ?? new())
        {
            if (t.At < 1 || t.At >= p.Clips.Count) E($"Transition index {t.At} is invalid (1–{p.Clips.Count - 1}).");
            if (!Transitions.All.Any(k => k.Key == Transitions.Norm(t.Kind ?? ""))) E($"Unknown transition: {t.Kind}");
            if (t.Dur < 0.1 || t.Dur > 5) W($"Transition duration {P.F(t.Dur)} s is unusual (0.3–1.5 recommended).");
        }
        // look
        if (!Effects.All.Any(d => d.Key == (p.FxKey ?? "none"))) E($"Unknown effect (FxKey): {p.FxKey}");
        if (p.FxK < 0 || p.FxK > 1) E($"FxK must be 0–1 ({P.F(p.FxK)}).");
        var g = p.G ?? new Look();
        if (g.Speed < 0.1 || g.Speed > 10) E($"G.Speed must be 0.1–10 ({P.F(g.Speed)}).");
        if (p.Rot % 90 != 0) E($"Rot must be a multiple of 90 ({p.Rot}).");
        if (p.CanvasA < 0 || p.CanvasA > 0 && (p.CanvasA < 0.1 || p.CanvasA > 10)) E($"CanvasA must be 0 (none) or 0.1–10 ({P.F(p.CanvasA)}; 9:16 = 0.5625).");
        if (p.CanvasBg != null && p.CanvasBg is not ("black" or "blur")) E($"CanvasBg is invalid: {p.CanvasBg} (black or blur).");
        if (p.CanvasA > 0 && p.Ai?.Reframe == true) W("Smart 9:16 crop (Ai.Reframe) is on: canvas ratio (CanvasA) is ignored.");
        if (p.CanvasA > 0 && p.CropW > 0) W("Crop (Crop…) and padded canvas (CanvasA) together: crop is applied first, then the canvas.");
        if (p.FadeIn < 0 || p.FadeOut < 0) E("FadeIn/FadeOut cannot be negative.");
        if (p.FadeIn + p.FadeOut > outTot + 0.01 && outTot > 0) W($"Fade durations ({P.F(p.FadeIn)}+{P.F(p.FadeOut)}) are longer than the video ({P.F(outTot)} s).");
        if (!string.IsNullOrEmpty(p.Lut) && !File.Exists(p.Lut)) E($"LUT not found: {p.Lut}");
        // music
        if (!string.IsNullOrEmpty(p.Mp3) && !File.Exists(p.Mp3)) E($"Music not found: {p.Mp3}");
        if (p.Mp3Vol < 0 || p.Mp3Vol > 4) E($"Mp3Vol must be 0–3 ({P.F(p.Mp3Vol)}; 0.4 = 40%).");
        else if (p.Mp3Vol > MaxVol + 1e-9) W($"Mp3Vol {P.F(p.Mp3Vol)}: at most 3 (300%) is used, clamped to 3.");
        if (p.Mp3In < 0 || p.Mp3Len < 0) E("Mp3In/Mp3Len cannot be negative.");
        if (p.Mp3FadeIn < 0 || p.Mp3FadeOut < 0) E("Mp3FadeIn/Mp3FadeOut cannot be negative.");
        if (p.Mp3Offset > 0 && p.Mp3Offset >= outTot && outTot > 0) W($"Music starts at {P.F(p.Mp3Offset)} s but the video is {P.F(outTot)} s: the music is not heard.");
        // AI
        if (p.Ai != null)
        {
            if (!AiFx.Bgs.Any(b => b.key == p.Ai.Bg)) E($"Unknown Ai.Bg: {p.Ai.Bg} (valid: {string.Join(", ", AiFx.Bgs.Select(b => b.key))})");
            if (p.Ai.Bg == "image" && (string.IsNullOrEmpty(p.Ai.BgImage) || !File.Exists(p.Ai.BgImage))) E("Ai.Bg = image but Ai.BgImage was not found.");
            foreach (var o in p.Ai.Orbit ?? new()) if (!File.Exists(o)) E($"Ai.Orbit image not found: {o}");
        }
        // layers
        var L = p.Layers ?? new();
        for (int i = 0; i < L.Count; i++)
        {
            var l = L[i]; string n = $"Layer {i + 1}";
            if (l.End - l.Start < 0.05) E($"{n}: end ({P.F(l.End)}) must be greater than start ({P.F(l.Start)}).");
            if (l.Start >= outTot - 0.01 && outTot > 0) W($"{n} starts at {P.F(l.Start)} s but the video is {P.F(outTot)} s: not visible.");
            else if (l.End > outTot + 0.05 && outTot > 0) W($"{n} ends after the end of the video ({P.F(outTot)} s); it is cut at the end.");
            if (!OverlayRenderer.Anims.Any(x => x.Key == l.Anim)) E($"{n}: unknown animation {l.Anim}");
            if (!OverlayRenderer.Masks.Any(x => x.Key == (l.Mask ?? "none"))) E($"{n}: unknown mask {l.Mask}");
            if (l.Kind == LayerKind.Template && Templates.Get(l.Key) == null) E($"{n}: unknown template {l.Key}");
            if (l.Kind == LayerKind.Image && !File.Exists(l.ImagePath ?? "")) E($"{n}: image not found: {l.ImagePath}");
            if (l.Kind == LayerKind.Video && !File.Exists(l.VideoPath ?? "")) E($"{n}: video not found: {l.VideoPath}");
            if (l.Scale <= 0) E($"{n}: Scale must be greater than 0.");
            if (l.Opacity < 0 || l.Opacity > 1) E($"{n}: Opacity must be 0–1.");
            if (l.X < -0.5 || l.X > 1.5 || l.Y < -0.5 || l.Y > 1.5) W($"{n}: position ({P.F(l.X)}, {P.F(l.Y)}) is outside the frame (0–1 is visible).");
            if (Math.Abs(l.CropL) + Math.Abs(l.CropT) + Math.Abs(l.CropR) + Math.Abs(l.CropB) > 1e-9)
            {
                CropCheck(n, l.CropL, l.CropT, l.CropR, l.CropB);
                if (l.Kind is not (LayerKind.Image or LayerKind.Video)) W($"{n}: text cannot be cropped; CropL/T/R/B is ignored.");
            }
            if (l.Kind == LayerKind.Video)
            {
                if (l.Speed < SegOps.MinSpeed - 1e-9 || l.Speed > SegOps.MaxSpeed + 1e-9) E($"{n}: Speed must be 0.1–10 ({P.F(l.Speed)}).");
                if (l.Volume < 0) E($"{n}: Volume cannot be negative ({P.F(l.Volume)}).");
                else if (l.Volume > MaxVol + 1e-9) W($"{n}: Volume {P.F(l.Volume)}: at most 3 (300%) is used, clamped to 3.");
                if (l.SrcIn < 0 || l.ClipDur > 0 && l.SrcIn > l.ClipDur - 0.05) E($"{n}: SrcIn ({P.F(l.SrcIn)}) must be inside the video (0–{P.F(Math.Max(0, l.ClipDur - 0.1))}).");
                else if (l.ClipDur > 0 && l.End > LayerLink.VideoEnd(l) + 0.05)
                    W($"{n}: its video ends at {P.F(LayerLink.VideoEnd(l))} s but the layer lasts until {P.F(l.End)} (end of source; shown shorter in Cutline). To fix: layer-set {i + 1} --end {P.F(LayerLink.VideoEnd(l))}");
                if (l.Bright < -1 || l.Bright > 1 || l.Contrast < 0 || l.Contrast > 3 || l.Sat < 0 || l.Sat > 3 || l.Gamma < 0.1 || l.Gamma > 3)
                    W($"{n}: unusual color settings (Bright −1…1, Contrast 0…3, Sat 0…3, Gamma 0.1…3).");
            }
            if (deep && l.UsesText && !string.IsNullOrEmpty(l.Font) && !FontOk(l.Font))
                W($"{n}: font \"{l.Font}\" is not installed on this computer; another font is used instead.");
        }
        // tracks
        foreach (var tg in L.Where(l => l.Track >= 0).GroupBy(l => l.Track))
        {
            var a = tg.OrderBy(l => l.Start).ToList();
            for (int k = 1; k < a.Count; k++)
                if (a[k].Start < a[k - 1].End - 1e-3)
                    W($"{Tracks.Name(tg.Key)}: layers {L.IndexOf(a[k - 1]) + 1} and {L.IndexOf(a[k]) + 1} overlap on the same track (in Cutline one covers the other). Move one to another track: layer-set <no> --track N");
        }
        if (L.Any(l => l.Track > Tracks.Max)) W($"A layer has a track number above V{Tracks.Max + 2}; it is clamped to V{Tracks.Max + 2}.");
        foreach (var t in p.Tracks ?? new())
        {
            if (t == null) continue;
            if (t.Track < Tracks.Music || t.Track > Tracks.Max) E($"Tracks: invalid track {t.Track} (0 = V2 … {Tracks.Max} = V{Tracks.Max + 2}, −1 = V1, −2 = music).");
            else if (t.Track == Tracks.Main && t.Hidden) E("Tracks: V1 (main video) cannot be hidden.");
            else if (t.Track == Tracks.Music && (t.Hidden || t.Locked)) W("Tracks: only Muted is used for music.");
            else if (t.Track >= 0 && !L.Any(l => l.Track == t.Track)) W($"Tracks: {Tracks.Name(t.Track)} is empty (no layers); its state is removed on save.");
        }
        // subtitles
        var S = p.Subs ?? new();
        for (int i = 0; i < S.Count; i++) if (S[i].End - S[i].Start < 0.05) E($"Subtitle {i + 1}: end must be greater than start.");
        if (p.SubStyle != null && p.SubStyle.Pos is not ("bottom" or "middle" or "top")) E($"SubStyle.Pos must be bottom/middle/top ({p.SubStyle.Pos}).");
        return r;
    }
}

/// Field path for `set` / `get`: "Mp3Vol", "Ai.Bg", "Layers.2.Text" (list indexes start at 1)
static class FieldPath
{
    static IEnumerable<(string name, Type type)> Members(Type t)
    {
        foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
            if (f.GetCustomAttribute<JsonIgnoreAttribute>() == null && !f.IsInitOnly) yield return (f.Name, f.FieldType);
        foreach (var pr in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (pr.CanWrite && pr.CanRead && pr.GetCustomAttribute<JsonIgnoreAttribute>() == null && pr.GetIndexParameters().Length == 0) yield return (pr.Name, pr.PropertyType);
    }

    static Type Elem(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>) ? t.GetGenericArguments()[0] : null;
    static Type Core(Type t) => Nullable.GetUnderlyingType(t) ?? t;

    /// Resolves the path: (parent node, key or index, target type, normalized path). create = create missing objects.
    public static (JsonNode parent, string key, int index, Type type, string norm) Resolve(JsonObject root, string path, bool create)
    {
        var parts = path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new CliError("Field name is empty.", null, 2);
        JsonNode cur = root; Type t = typeof(ProjectFile);
        var norm = new List<string>();
        for (int i = 0; i < parts.Length; i++)
        {
            bool last = i == parts.Length - 1;
            var el = Elem(t);
            if (el != null)
            {
                if (!int.TryParse(parts[i], out int no)) throw new CliError($"\"{string.Join(".", norm)}\" is a list: it must be followed by an index (starting at 1), e.g. {string.Join(".", norm)}.1", null, 2);
                var arr = cur as JsonArray ?? throw new CliError($"{string.Join(".", norm)} is empty.", null);
                if (no < 1 || no > arr.Count) throw new CliError($"{string.Join(".", norm)} has no item {no} (1–{arr.Count}).", null, 2);
                norm.Add(no.ToString());
                if (last) return (arr, null, no - 1, el, string.Join(".", norm));
                cur = arr[no - 1]; t = el;
                continue;
            }
            var mem = Members(t).ToList();
            var m = mem.FirstOrDefault(x => x.name.Equals(parts[i], StringComparison.OrdinalIgnoreCase));
            if (m.name == null)
            {
                var sug = P.Suggest(parts[i], mem.Select(x => x.name));
                throw new CliError($"Unknown field: {string.Join(".", norm.Append(parts[i]))}" + (sug != null ? $" (did you mean: {sug}?)" : ""),
                    $"{(norm.Count == 0 ? "Project" : string.Join(".", norm))} fields: {string.Join(", ", mem.Select(x => x.name))}", 2);
            }
            norm.Add(m.name);
            var obj = cur as JsonObject ?? throw new CliError($"{string.Join(".", norm.SkipLast(1))} is not an object.", null, 2);
            if (last) return (obj, m.name, -1, m.type, string.Join(".", norm));
            if (obj[m.name] == null)
            {
                if (!create) throw new CliError($"{string.Join(".", norm)} is empty (not set).", null);
                obj[m.name] = Elem(m.type) != null ? new JsonArray() : new JsonObject();
            }
            cur = obj[m.name]; t = m.type;
        }
        throw new CliError("Could not resolve field: " + path, null, 2);
    }

    /// Converts command-line text to a JSON value of the target type
    public static JsonNode Value(string raw, Type type, string what = "value")
    {
        var t = Core(type);
        if (raw == "null") return null;
        if (t == typeof(string) || t == typeof(Color) || t.IsEnum)
        {
            // "text" or text
            try { if (JsonNode.Parse(raw) is JsonValue v && v.TryGetValue<string>(out var s)) raw = s; } catch { }
            if (t == typeof(Color)) raw = P.Hex(P.Color(raw, what));
            if (t.IsEnum) raw = P.Choice(raw, Enum.GetNames(t), what);
            if (t == typeof(string) && (raw.Contains('\\') || raw.Contains('/')) && File.Exists(raw)) raw = Path.GetFullPath(raw);
            return JsonValue.Create(raw);
        }
        if (t == typeof(double) || t == typeof(float)) return JsonValue.Create(P.Num(raw, what));
        if (t == typeof(int)) return JsonValue.Create(P.Int(raw, what));
        if (t == typeof(bool))
        {
            var s = raw.Trim().ToLowerInvariant();
            if (s is "true" or "1" or "on" or "yes") return JsonValue.Create(true);
            if (s is "false" or "0" or "off" or "no") return JsonValue.Create(false);
            throw new CliError($"{what}: \"{raw}\" must be true or false.", null, 2);
        }
        try { return JsonNode.Parse(raw); }
        catch (JsonException e) { throw new CliError($"Value is not valid JSON: {e.Message}", "Give JSON for objects/arrays, e.g. '{\"Bg\":\"blur\"}' or '[\"C:\\\\a.png\"]'", 2); }
    }
}
