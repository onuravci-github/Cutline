using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace VideoEditor;

/// Templates: an edit's structure (order, cuts, speeds, transitions, texts, subtitles, music, effect, audio tools)
/// is saved; new videos fill the slots in order and cuts are scaled to the new videos' durations.
public partial class MainWindow
{
    static string TemplateDir => ProjectTemplate.Dir;

    static IEnumerable<string> Templates_List()
    {
        return ProjectTemplate.List();
    }

    void SaveAsTemplate()
    {
        if (!_loaded) return;
        Directory.CreateDirectory(TemplateDir);
        var d = new SaveFileDialog { Filter = Loc.T("tpl.file_type") + "|*" + AppPaths.TemplateExt, DefaultExt = AppPaths.TemplateExt, AddExtension = true, InitialDirectory = TemplateDir, FileName = (_projPath != null ? Path.GetFileNameWithoutExtension(_projPath) : Loc.T("tpl.default_name")), Title = Loc.T("tpl.save_title") };
        if (d.ShowDialog(this) != true) return;
        var p = Capture(false);
        ProjectTemplate.Save(p, d.FileName);   // the media list is not part of the template
        Toast(Loc.F(p.Clips.Count == 1 ? "tpl.saved.one" : "tpl.saved.many", Path.GetFileNameWithoutExtension(d.FileName), p.Clips.Count));
    }

    async Task NewFromTemplate(string path)
    {
        ProjectFile p;
        try { p = JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(path), ProjectFile.Json); }
        catch (Exception ex) { await Ask(Loc.T("tpl.open_failed"), ex.Message, Loc.T("common.ok"), null); return; }
        if (p == null || p.Clips.Count == 0) return;
        int slots = p.Clips.Count;
        var d = new OpenFileDialog { Filter = VideoFilter, Multiselect = true, Title = Loc.F(slots == 1 ? "tpl.pick_videos.one" : "tpl.pick_videos.many", slots) };
        if (d.ShowDialog(this) != true || d.FileNames.Length == 0) return;
        // file dialog order is unreliable: sort by name (1-…, 2-… etc.)
        var files = d.FileNames.OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).Take(slots).ToList();

        // new durations
        var newDur = new List<double>();
        foreach (var f in files)
        {
            try { newDur.Add((await FF.Probe(f)).Duration); }
            catch (Exception ex) { await Ask(Loc.T("tpl.video_open_failed"), Path.GetFileName(f) + "\n" + ex.Message, Loc.T("common.ok"), null); return; }
        }
        p = ProjectTemplate.Fill(p, files, newDur);

        var tmp = Path.Combine(FF.TempDir, "template_" + Guid.NewGuid().ToString("N") + AppPaths.ProjectExt);
        Directory.CreateDirectory(FF.TempDir);
        File.WriteAllText(tmp, JsonSerializer.Serialize(p, ProjectFile.Json));
        await OpenProject(tmp);
        try { File.Delete(tmp); } catch { }
        // new, unsaved project
        _projPath = null; _savedJson = null; UpdateTitle();
        Toast(Loc.F(files.Count == 1 ? "tpl.new_from.one" : "tpl.new_from.many", files.Count) + (files.Count < slots ? " " + Loc.F("tpl.slots_empty", slots - files.Count) : ""));
    }
}
