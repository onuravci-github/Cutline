using System.IO;

namespace VideoEditor;

/// Cutline's folders. Data: %APPDATA%\Creaps\Cutline, cache: %LOCALAPPDATA%\Creaps\Cutline.
/// If CREAPS_DATA_DIR is set, everything goes there and nothing is migrated (for tests).
/// On first start, if the new folder does not exist, the old %APPDATA%\Kesit folder is copied (the old one is kept),
/// then legacy (Turkish) file names inside it are renamed to the English ones.
public static class AppPaths
{
    public const string AppId = "Creaps.Cutline";
    public const string ProjectExt = ".cutline";
    public const string LegacyProjectExt = ".kesit";
    public const string TemplateExt = ".cutline-template";
    public const string LegacyTemplateExt = ".kesit-sablon";

    static readonly object Gate = new();
    static string _data, _cache;

    static string Override => Environment.GetEnvironmentVariable("CREAPS_DATA_DIR") is { Length: > 0 } d ? d : null;

    // file names inside Data
    public const string SettingsFile = "settings.json", RecentFile = "recent_projects.txt", StyleDefaultsFile = "style_defaults.json",
        SubStyleFile = "subtitle_style.txt", AiSpeedFile = "ai_speed.json", AutosaveFile = "autosave.cutline", TemplatesDir = "Templates";

    // legacy: names used by Kesit (renamed on first start)
    static readonly (string oldName, string newName)[] LegacyNames =
    {
        ("ayarlar.json", SettingsFile), ("son_projeler.txt", RecentFile), ("varsayilanlar.json", StyleDefaultsFile),
        ("altyazi_stil.txt", SubStyleFile), ("ai_hiz.json", AiSpeedFile), ("otomatik_kayit.kesit", AutosaveFile), ("otomatik_kayit.cutline", AutosaveFile),
    };
    const string LegacyTemplatesDir = "Sablonlar";

    /// Settings, templates, recent projects
    public static string Data
    {
        get
        {
            lock (Gate)
            {
                if (_data != null) return _data;
                if (Override is { } o) { _data = Path.Combine(o, "Cutline"); }
                else
                {
                    _data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Creaps", "Cutline");
                    if (!Directory.Exists(_data))
                    {
                        var old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kesit");
                        try { if (Directory.Exists(old)) CopyDir(old, _data); } catch { }
                    }
                }
                try { Directory.CreateDirectory(_data); MigrateNames(_data); } catch { }
                return _data;
            }
        }
    }

    /// Cache that can be rebuilt (AI results etc.)
    public static string Cache
    {
        get
        {
            lock (Gate)
            {
                _cache ??= Override is { } o ? Path.Combine(o, "Cutline-cache")
#if MAC
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches", AppId);
#else
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Creaps", "Cutline");
#endif
                return _cache;
            }
        }
    }

    public static string Temp => Path.Combine(Path.GetTempPath(), "Cutline");

    /// Default projects folder: the existing "Documents\Kesit Projeleri" (legacy) keeps being used, otherwise "Documents\Cutline Projects"
    public static string DefaultProjects
    {
        get
        {
            if (Override is { } o) return Path.Combine(o, "Projects");   // tests must not write into the user's Documents
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var old = Path.Combine(docs, "Kesit Projeleri");   // legacy folder name
            return Directory.Exists(old) ? old : Path.Combine(docs, "Cutline Projects");
        }
    }

    public static bool IsProject(string f)
    {
        var e = Path.GetExtension(f ?? "");
        return e.Equals(ProjectExt, StringComparison.OrdinalIgnoreCase) || e.Equals(LegacyProjectExt, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTemplate(string f)
    {
        var e = Path.GetExtension(f ?? "");
        return e.Equals(TemplateExt, StringComparison.OrdinalIgnoreCase) || e.Equals(LegacyTemplateExt, StringComparison.OrdinalIgnoreCase);
    }

    public static string Templates => Path.Combine(Data, TemplatesDir);

    /// Renames legacy file names to the English ones (only when the new name does not exist yet)
    static void MigrateNames(string dir)
    {
        foreach (var (o, n) in LegacyNames)
        {
            try
            {
                string a = Path.Combine(dir, o), b = Path.Combine(dir, n);
                if (File.Exists(a) && !File.Exists(b)) File.Move(a, b);
            }
            catch { }
        }
        try
        {
            string a = Path.Combine(dir, LegacyTemplatesDir), b = Path.Combine(dir, TemplatesDir);
            if (Directory.Exists(a))
            {
                Directory.CreateDirectory(b);
                foreach (var f in Directory.GetFiles(a))
                {
                    var t = Path.Combine(b, Path.GetFileName(f));
                    if (!File.Exists(t)) File.Move(f, t);
                }
                if (!Directory.EnumerateFileSystemEntries(a).Any()) Directory.Delete(a);
            }
        }
        catch { }
    }

    static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), false);
        foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }
}
