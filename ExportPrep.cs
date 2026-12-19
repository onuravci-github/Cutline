using System.IO;

namespace VideoEditor;

/// Extra passes before export (stabilization analysis)
public static class ExportPrep
{
    /// vidstab analysis: the edit's picture (without audio, text, layers) is processed once and the motion data is written to a file
    public static async Task<string> Stabilize(string input, MediaInfo info, EditState edit, string dir, CancellationToken ct)
    {
        Directory.CreateDirectory(dir);
        var trf = Path.Combine(dir, "stab.trf");
        var e = edit.Clone();
        e.Overlays = new(); e.SubList = null; e.Trans = new(); e.Mp3 = null; e.Mute = true; e.FadeIn = e.FadeOut = 0;
        e.StabDetect = true; e.StabTrf = trf; e.Lut = null;
        var eo = new ExportOpts { Format = "mp4", Codec = "h264", Gpu = false, Cq = 40 };
        var tmp = Path.Combine(dir, "stab_analysis.mp4");
        var args = FF.BuildExport(input, info, e, eo, tmp, false, out var dur, out _);
        var r = await FF.Run(args, dur, null, ct, true);
        try { File.Delete(tmp); } catch { }
        if (r.code != 0 || !File.Exists(trf)) throw new Exception(Loc.F("export.stab_failed", r.err));
        return trf;
    }
}
