using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace VideoEditor;

/// App settings: %AppData%\Creaps\Cutline\settings.json (cutline-cli reads the same file)
public class AppSettings
{
    // ---- general
    public string Language = "";               // "" = follow the Windows language (tr if Turkish, otherwise en), "en", "tr"
    public string ExportDir = "";              // empty = the project's folder (if unsaved: <projects folder>\Exports)
    public string ProjectDir = "";             // empty = AppPaths.DefaultProjects (Documents\Cutline Projects)
    public string NamePattern = "{name}_cutline";  // {name} {date} {time} (legacy Turkish: {ad} {tarih} {saat})
    public int AutoSaveSec = 45;               // 0 = off
    public int RecentCount = 8;
    public bool OpenFolderAfterExport;
    public bool Notifications = true;          // "export finished" notification outside the window
    public bool CheckForUpdatesAutomatically = true;   // at most once a day (installed copies only)
    public DateTime LastUpdateCheckUtc = DateTime.MinValue;
    public string SkippedUpdateVersion = "";

    // ---- export defaults
    public string ExFormat = "mp4", ExCodec = "h264";
    public bool ExGpu = true;
    public int ExCq = 20, ExHeight, ExAudioKbps = 192;
    public double ExFps;
    /// Last used choices and folder in the export window (the window opens with these; the ones above are "Reset to default")
    public ExportOpts LastExport;
    public string LastExportDir = "";

    // ---- preview
    public int PreviewMaxDim = 1440;           // preview resolution (long edge)
    public bool LoopDefault;
    public bool SnapDefault = true;
    /// Show cut areas on the timeline as hatched gaps (source time). Off: output time (like CapCut)
    public bool ShowCutGaps;
    /// Layers move with the video (cuts, trims, speed, clip order). The opposite of cutline-cli --layers-stay.
    public bool LayersFollow = true;
    /// When framing / aspect / smart 9:16 crop changes, layers and subtitle size stay in place within the video content (IP7, CanvasMap).
    /// Off: layers stay relative to the canvas (old behaviour: same percentage of the canvas, size relative to the short edge).
    public bool LayersFollowCrop = true;
    /// Edges when an aspect is chosen: crop = crop from the center, black = fit with black bars, blur = fit with blurred bars (IP7; last chosen)
    public string AspectFill = "crop";
    /// Plain mouse wheel zooms the timeline (old layout). Off (default, CapCut / Premiere): plain wheel scrolls horizontally,
    /// Ctrl+wheel zooms, Shift+wheel scrolls tracks up / down
    public bool WheelZoom;
    /// Layout of a video added on top (library menu "Add as layer on upper track"): full = full screen, pip = small in a corner. A video dropped on a track is always full screen.
    public string VideoLayerLayout = "full";

    // ---- new clip / transition defaults
    public string DefaultTrans = "none";
    public double DefaultTransDur = 0.8;

    // ---- appearance
    public string Accent = "#7B6CFF";
    public string Theme = "dark";              // dark | darker | slate
    public double UiScale = 1.0;

    // ---- layout (remembered automatically)
    public double RightWidth = 340;
    public bool RightHidden;
    public double MediaWidth = Sz(320, 360);
    public double TimelineH = 360;
    public bool MediaHidden;
    public double WinLeft = double.NaN, WinTop = double.NaN, WinW, WinH;
    public bool WinMax;
    /// Layout version: 2 = UI1 skeleton (library / right panel width and timeline height are reset once to the new defaults)
    public int LayoutVer;

    // ---- shortcuts: action → key in "Ctrl+Shift+O" form
    public Dictionary<string, string> Keys = new();

    // ================================================================ file
    static readonly string Dir = AppPaths.Data;
    public static readonly string FilePath = Path.Combine(Dir, AppPaths.SettingsFile);
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    static AppSettings _cur;
    public static AppSettings Cur => _cur ??= Load();

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new();
                if (s.LastExport != null) s.LastExport.UpModel = "anim";   // DD3: the large "real" upscaling model was removed
                return s;
            }
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try { Directory.CreateDirectory(Dir); File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json)); } catch { }
    }

    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, Json), Json);
    public static void Replace(AppSettings s) { _cur = s; s.Save(); }

    public string ProjectFolder => string.IsNullOrWhiteSpace(ProjectDir) ? AppPaths.DefaultProjects : ProjectDir;

    /// Export file name (without extension)
    public string OutName(string src)
    {
        var name = Path.GetFileNameWithoutExtension(src ?? "video");
        var p = string.IsNullOrWhiteSpace(NamePattern) ? "{name}_cutline" : NamePattern;
        var now = DateTime.Now;
        // legacy: Turkish placeholders {ad}/{tarih}/{saat} are still accepted next to {name}/{date}/{time}
        var s = System.Text.RegularExpressions.Regex.Replace(p, @"\{(name|ad|date|tarih|time|saat)\}", m => m.Groups[1].Value switch
        {
            "name" or "ad" => name,
            "date" or "tarih" => now.ToString("yyyy-MM-dd"),
            _ => now.ToString("HH-mm"),
        });
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s;
    }

    public string OutDir(string src) => !string.IsNullOrWhiteSpace(ExportDir) && Directory.Exists(ExportDir) ? ExportDir : Path.GetDirectoryName(src);

    // ================================================================ theme
    /// Settings load before the language is chosen, so names are read from the current language on every call
    public static (string key, string name)[] Themes => new[] { ("dark", Loc.T("settings.theme.dark")), ("darker", Loc.T("settings.theme.darker")), ("slate", Loc.T("settings.theme.slate")) };
    public static readonly string[] AccentPresets = { "#7B6CFF", "#3D8BFF", "#16B8A6", "#3DDC97", "#FFB547", "#FF6B4A", "#FF4D8D", "#B66DFF" };

    /// Adjusts the app resources to the settings before the window is created (StaticResources pick up the new values)
    public void ApplyTheme(ResourceDictionary r)
    {
        void Set(string k, string hex) { try { r[k] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); } catch { } }
        switch (Theme)
        {
            case "darker":
                Set("Bg0", "#050506"); Set("Bg1", "#0C0D10"); Set("Bg2", "#14161A"); Set("Bg3", "#1F2229"); Set("Bg4", "#2A2E37"); Set("Line", "#1A1D23");
                break;
            case "slate":
                Set("Bg0", "#171A20"); Set("Bg1", "#1F232B"); Set("Bg2", "#282D37"); Set("Bg3", "#343A46"); Set("Bg4", "#414856"); Set("Line", "#2F3440");
                break;
        }
        try
        {
            var a = (Color)ColorConverter.ConvertFromString(Accent);
            Color Mix(Color c, Color t, double k) => Color.FromRgb((byte)(c.R + (t.R - c.R) * k), (byte)(c.G + (t.G - c.G) * k), (byte)(c.B + (t.B - c.B) * k));
            r["Accent"] = new SolidColorBrush(a);
            r["AccentHover"] = new SolidColorBrush(Mix(a, Colors.White, 0.15));
            r["AccentSoft"] = new SolidColorBrush(Mix(a, Color.FromRgb(0x0D, 0x0E, 0x11), 0.72));
        }
        catch { }
    }
}

// ================================================================ shortcuts
public record KeyAction(string Id, string NameKey, string Default, bool AnyMods = false)
{
    /// Display name (in the current language)
    public string Name => Loc.T(NameKey);
}

public static class KeyMap
{
    /// AnyMods: Shift/Ctrl modify the action itself (e.g. ← with Shift = 1 s)
    public static readonly KeyAction[] Actions =
    {
        new("play", "settings.key.play", "Space"),
        new("back", "settings.key.back", "Left", true),
        new("fwd", "settings.key.fwd", "Right", true),
        new("home", "settings.key.home", "Home"),
        new("end", "settings.key.end", "End"),
        new("in", "settings.key.in", "I"),
        new("out", "settings.key.out", "O"),
        new("split", "settings.key.split", "S"),
        new("split2", "settings.key.split2", "Ctrl+B"),
        new("keep", "settings.key.keep", "K"),
        new("remove", "settings.key.remove", "X"),
        new("delete", "settings.key.delete", "Delete"),
        new("lift", "settings.key.lift", "Shift+Delete"),
        new("copy", "settings.key.copy", "Ctrl+C"),
        new("paste", "settings.key.paste", "Ctrl+V"),
        new("duplicate", "settings.key.duplicate", "Ctrl+D"),
        new("selectAll", "settings.key.select_all", "Ctrl+A"),
        new("mute", "settings.key.mute", "M"),
        new("prevEdit", "settings.key.prev_edit", "Up"),
        new("nextEdit", "settings.key.next_edit", "Down"),
        new("nudgeL", "settings.key.nudge_l", "Alt+Left", true),
        new("nudgeR", "settings.key.nudge_r", "Alt+Right", true),
        new("trackUp", "settings.key.track_up", "Alt+Up"),
        new("trackDown", "settings.key.track_down", "Alt+Down"),
        new("shuttleBack", "settings.key.shuttle_back", "J"),
        new("pause", "settings.key.pause", ""),
        new("shuttleFwd", "settings.key.shuttle_fwd", ""),
        new("loop", "settings.key.loop", "L"),
        new("trans", "settings.key.trans", "T"),
        new("crop", "settings.key.crop", "C"),
        new("undo", "settings.key.undo", "Ctrl+Z"),
        new("redo", "settings.key.redo", "Ctrl+Y"),
        new("redo2", "settings.key.redo2", "Ctrl+Shift+Z"),
        new("zoomin", "settings.key.zoomin", "OemPlus"),
        new("zoomout", "settings.key.zoomout", "OemMinus"),
        new("fit", "settings.key.fit", "D0"),
        new("pvfit", "settings.key.pvfit", "Shift+Z"),
        new("pv100", "settings.key.pv100", "Ctrl+D1"),
        new("pvin", "settings.key.pvin", "Ctrl+OemPlus"),
        new("pvout", "settings.key.pvout", "Ctrl+OemMinus"),
        new("escape", "settings.key.escape", "Escape"),
        new("open", "settings.key.open", "Ctrl+O"),
        new("openproj", "settings.key.openproj", "Ctrl+Shift+O"),
        new("new", "settings.key.new", "Ctrl+N"),
        new("save", "settings.key.save", "Ctrl+S"),
        new("saveas", "settings.key.saveas", "Ctrl+Shift+S"),
        new("export", "settings.key.export", "Ctrl+E"),
        new("snapshot", "settings.key.snapshot", "Ctrl+Shift+P"),
        new("outprev", "settings.key.outprev", "Ctrl+Shift+E"),
#if MAC
        // ⌘H and ⌘M belong to macOS (hide, minimise)
        new("panel", "settings.key.panel", "Ctrl+Alt+I"),
        new("media", "settings.key.media", "Ctrl+Alt+L"),
#else
        new("panel", "settings.key.panel", "Ctrl+H"),
        new("media", "settings.key.media", "Ctrl+M"),
#endif
        new("import", "settings.key.import", "Ctrl+I"),
        new("settings", "settings.key.settings", "Ctrl+OemComma"),
    };

    /// Premiere / CapCut habit: J / K / L playback (K pause, L forward). Keep range moves to Shift+K, loop to Ctrl+L.
    /// The button in Settings > Shortcuts writes this into the editing copy; the defaults never change silently (nle-15).
    public static readonly (string id, string key)[] PremierePreset = { ("pause", "K"), ("shuttleFwd", "L"), ("shuttleBack", "J"), ("keep", "Shift+K"), ("loop", "Ctrl+L") };

    public static string Get(string id)
    {
        var s = AppSettings.Cur.Keys;
        if (s != null && s.TryGetValue(id, out var k)) return k;
        return Actions.FirstOrDefault(a => a.Id == id)?.Default ?? "";
    }

    public static bool TryParse(string g, out Key key, out ModifierKeys mods)
    {
        key = Key.None; mods = ModifierKeys.None;
        if (string.IsNullOrWhiteSpace(g)) return false;
        foreach (var part in g.Split('+'))
        {
            var p = part.Trim();
            if (p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) mods |= ModifierKeys.Control;
            else if (p.Equals("Shift", StringComparison.OrdinalIgnoreCase)) mods |= ModifierKeys.Shift;
            else if (p.Equals("Alt", StringComparison.OrdinalIgnoreCase)) mods |= ModifierKeys.Alt;
            else if (!Enum.TryParse(p, true, out key)) return false;
        }
        return key != Key.None;
    }

    public static string Format(Key key, ModifierKeys mods)
    {
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    /// Display form (OemPlus → +, D0 → 0 …)
    public static string Pretty(string g)
    {
        if (string.IsNullOrEmpty(g)) return "—";
#if MAC
        string plus = "";
#else
        string plus = " + ";
#endif
        return string.Join(plus, g.Split('+').Select(p => p switch
        {
#if MAC
            "Ctrl" => "⌘", "Shift" => "⇧", "Alt" => "⌥", "Delete" or "Back" => "⌫", "Return" or "Enter" => "↩", "Escape" => "esc",
#else
            "Escape" => "Esc", "Delete" => "Delete", "Back" => "Backspace", "Return" => "Enter",
#endif
            "OemPlus" or "Add" => "+", "OemMinus" or "Subtract" => "−", "OemComma" => ",", "OemPeriod" => ".",
            "Left" => "←", "Right" => "→", "Up" => "↑", "Down" => "↓", "Space" => Loc.T("settings.key.space_name"),
            "Next" => "PgDn", "Prior" => "PgUp",
            _ when p.Length == 2 && p[0] == 'D' && char.IsDigit(p[1]) => p[1..],
            _ when p.StartsWith("NumPad") => "Num " + p[6..],
            _ => p,
        }));
    }

    /// Action bound to the pressed key (null if none)
    public static string Match(Key key, ModifierKeys mods)
    {
        if (key == Key.System) return null;
        // numpad and +/- equivalents
        Key alt = key switch { Key.Add => Key.OemPlus, Key.Subtract => Key.OemMinus, Key.NumPad0 => Key.D0, Key.Back => Key.Delete, _ => key };
        foreach (var a in Actions)
        {
            if (!TryParse(Get(a.Id), out var k, out var m)) continue;
            if (k != key && k != alt) continue;
            if (a.AnyMods ? (m & ~(ModifierKeys.Shift | ModifierKeys.Control)) == (mods & ~(ModifierKeys.Shift | ModifierKeys.Control)) : m == mods) return a.Id;
        }
        return null;
    }

    /// Another action bound to the same key
    public static string Conflict(string id, string g, Dictionary<string, string> keys)
    {
        if (!TryParse(g, out var k, out var m)) return null;
        foreach (var a in Actions)
        {
            if (a.Id == id) continue;
            var other = keys.TryGetValue(a.Id, out var v) ? v : a.Default;
            if (TryParse(other, out var k2, out var m2) && k2 == k && m2 == m) return a.Name;
        }
        return null;
    }
}
