using System.IO;

namespace VideoEditor;

/// Projects store full paths. When a project comes from another computer (Windows ↔ Mac), its files are looked for around the project:
/// next to it, in the same subfolders, and one or two folders up (so copying the whole folder is enough). Nothing changes for files that exist.
public static class ProjectPaths
{
    static bool FromWindows(string f) => f.Contains('\\') || f.Length > 2 && f[1] == ':';
    static string[] Parts(string f) => f.Split(FromWindows(f) ? new[] { '\\', '/' } : new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);

    /// File name of a path of either system
    public static string FileName(string f) => string.IsNullOrEmpty(f) ? f : Parts(f).LastOrDefault() ?? f;

    /// The file's place on this computer, or the path unchanged if nothing was found
    public static string Find(string f, string projectPath)
    {
        if (string.IsNullOrEmpty(f) || File.Exists(f)) return f;
#if !MAC
        // a Windows path that is missing on Windows: the app asks for the file, as always
        if (FromWindows(f)) return f;
#endif
        var parts = Parts(f);
        var dir = Path.GetDirectoryName(Path.GetFullPath(projectPath));
        for (int up = 0; up < 3 && dir != null; up++, dir = Path.GetDirectoryName(dir))
            for (int k = Math.Min(5, parts.Length); k >= 1; k--)
            {
                // far from the project only with at least one matching folder: a name alone could be another file
                if (up > 0 && k == 1) continue;
                try { var c = Path.Combine(parts[^k..].Prepend(dir).ToArray()); if (File.Exists(c)) return c; } catch { }
            }
        return f;
    }

    /// Finds all files of a project that was just read
    public static void Relocate(ProjectFile p, string projectPath)
    {
        if (p == null || string.IsNullOrEmpty(projectPath)) return;
        string F(string f) => Find(f, projectPath);
        for (int i = 0; i < (p.Clips?.Count ?? 0); i++) p.Clips[i] = F(p.Clips[i]);
        for (int i = 0; i < (p.Media?.Count ?? 0); i++) p.Media[i] = F(p.Media[i]);
        p.Mp3 = F(p.Mp3); p.Lut = F(p.Lut); p.SubFile = F(p.SubFile);
        foreach (var L in p.Layers ?? new()) { L.VideoPath = F(L.VideoPath); L.ImagePath = F(L.ImagePath); }
        if (p.Ai != null) { p.Ai.BgImage = F(p.Ai.BgImage); for (int i = 0; i < (p.Ai.Orbit?.Count ?? 0); i++) p.Ai.Orbit[i] = F(p.Ai.Orbit[i]); }
    }
}
