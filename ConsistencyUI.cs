using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace VideoEditor;

/// IP8 — preview / export consistency (UI side):
/// - "Output only" badge: things not shown in the preview but applied on export (consistency-17)
/// - Output preview: a small copy of a range from the SAME pipeline as export, played inside the app (consistency-17 c)
/// - Frame capture: a single frame from the same pipeline as export (layers, subtitles, color, LUT, effects; consistency-19)
/// Shared core: WindowEdit (EditState.Window + layer / subtitle / transition preparation for that window only).
public partial class MainWindow
{
    Border _xoBadge;
    TextBlock _xoText;
    bool _outBusy;

    void InitConsistency()
    {
        BtnBusyCancel.Click += (s, e) => BusyCancel();
        // UX round 2: information, not a warning: neutral ⓘ icon, small text
        _xoText = new TextBlock { FontSize = Fs(11), Foreground = (Brush)FindResource("TextDim"), TextTrimming = TextTrimming.CharacterEllipsis };
        var icon = new TextBlock { Text = "\uE946", FontFamily = (FontFamily)FindResource("Icons"), FontSize = Fs(11), Foreground = (Brush)FindResource("TextDim"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
        var go = new TextBlock { Text = Loc.T("cons.badge_preview"), FontSize = Fs(11), FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Text"), Margin = new Thickness(8, 0, 0, 0), TextDecorations = TextDecorations.Underline };
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, _xoText, go } };
        _xoBadge = new Border
        {
            Child = sp, Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x15, 0x17, 0x1C)), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 3), Margin = new Thickness(0, 10, 12, 0), MaxWidth = 360, Opacity = 0.9,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Cursor = PressCursor, Visibility = Visibility.Collapsed,
        };
        _xoBadge.MouseLeftButtonUp += (s, e) => { e.Handled = true; _ = RenderOutputPreview(); };
        _xoBadge.MouseLeftButtonDown += (s, e) => e.Handled = true;   // don't let it reach the preview's play / selection handler
        ((Grid)PreviewBorder.Child).Children.Add(_xoBadge);
    }

    /// Things not shown in the preview but applied on export (consistency-17). Empty: preview = output (color, LUT, effects, transitions, volume,
    /// denoise, stabilization zoom, fades, layers and subtitles are the same in the preview).
    List<string> ExportOnlyItems()
    {
        var r = new List<string>();
        if (!_loaded) return r;
        int rev = _segs.Count(s => s.Reverse);
        if (rev > 0) r.Add(rev == 1 ? Loc.T("cons.item.rev_seg") : Loc.F("cons.item.rev_segs", rev));
        if (_layers.Any(l => l.Reverse && l.Kind == LayerKind.Video && LayerShown(l))) r.Add(Loc.T("cons.item.rev_layer"));   // UX round 2
        if (_layers.Any(l => l.AiCut && LayerShown(l))) r.Add(Loc.T("cons.item.person_cut"));
        if (_ai?.Any == true && (_ai.Bg != "none" || _ai.Glow || _ai.Orbit?.Count > 0)) r.Add(Loc.T("cons.item.person_fx"));
        if (_ai?.Reframe == true) r.Add(Loc.T("cons.item.reframe"));
        if (_stabilize && FF.CanStabilize) r.Add(Loc.T("cons.item.stabilize"));
        if (_normalize) r.Add(Loc.T("cons.item.normalize"));
        return r;
    }

    void UpdateExportOnlyBadge()
    {
        if (_xoBadge == null) return;
        var items = ExportOnlyItems();
        if (items.Count == 0) { _xoBadge.Visibility = Visibility.Collapsed; return; }
        _xoText.Text = Loc.F("cons.badge", string.Join(", ", items.Take(2)) + (items.Count > 2 ? $" +{items.Count - 2}" : ""));
        _xoBadge.ToolTip = Loc.F("cons.badge_tip", string.Join("\n• ", items), KeyMap.Pretty(KeyMap.Get("outprev")));
        _xoBadge.Visibility = Visibility.Visible;
    }

    /// Output preview range: the in / out range if marked, else the selected parts, else around the playhead (−1…+5 s)
    (double o0, double o1) OutputPreviewRange()
    {
        double tot = OutTotal;
        if (HasIO) return (SrcToOut(IoA), SrcToOut(IoB));
        if (_selKind == SelKind.Seg && SelectedSegs().Count > 0)
        {
            var ss = SelectedSegs();
            double a = SegOutRange(ss[0]).a, b = SegOutRange(ss[^1]).b;
            if (b - a > 0.2) return (a, Math.Min(b, a + 60));
        }
        double o = SrcToOut(_pos);
        double s0 = Math.Max(0, o - 1), s1 = Math.Min(tot, s0 + 6);
        return (Math.Max(0, s1 - 6), s1);
    }

    /// The [o0, o1) window of the edit, ready for export: layers (with person cut-out masks), only the transitions touching the window,
    /// subtitles drawn with the window's parts. dirs: temporary folders to delete when done.
    async Task<(EditState es, List<string> dirs)> WindowEdit(double o0, double o1, Action<string> log, CancellationToken ct)
    {
        var es = CurrentEdit();
        es.LayerCount = _layers.Count(LayerShown);
        if (MultiClip) es.Clips = _clips.ToList();
        var dirs = new List<string>();
        if (_layers.Any(l => l.AiCut && LayerShown(l)))
        {
            log(Loc.T("cons.log.ai_cut"));
            _aiCutMasks = await AiService.PrepareCuts(_layers, m => Dispatcher.BeginInvoke(() => log(m)), ct);
        }
        if (es.Ai?.Reframe == true)
        {
            // smart 9:16: canvas size and crop x come from the analysis (cached; the first run can take long)
            log(Loc.T("cons.log.ai"));
            var aiDir = Path.Combine(FF.TempDir, "ow_" + Guid.NewGuid().ToString("N")); dirs.Add(aiDir);
            await AiFx.Prepare(_src, _info, es, (int)Math.Round(FullW) & ~1, (int)Math.Round(FullH) & ~1, Path.Combine(aiDir, "ai"), m => Dispatcher.BeginInvoke(() => log(m)), ct);
        }
        ct.ThrowIfCancellationRequested();
        if (es.LayerCount > 0)
        {
            log(Loc.T("cons.log.layers"));
            await Dispatcher.Yield(DispatcherPriority.Background);
            es.Overlays = RenderOverlaysForExport(out var ovDir); dirs.Add(ovDir);
        }
        if (es.HasTransitions)
        {
            log(Loc.T("cons.log.trans"));
            var trDir = Path.Combine(FF.TempDir, "ow_" + Guid.NewGuid().ToString("N")); dirs.Add(trDir);
            es.Trans = await VideoEditor.Transitions.PrepareForExport(_src, _info, es, _info.Width, _info.Height, trDir, m => Dispatcher.BeginInvoke(() => log(m)), ct, o0, o1);
        }
        var w = es.Window(o0, o1);
        if (BurnSubs(new ExportOpts()))
        {
            log(Loc.T("cons.log.subs"));
            var subDir = Path.Combine(FF.TempDir, "ow_" + Guid.NewGuid().ToString("N")); dirs.Add(subDir);
            (w.SubList, w.SubY) = await RenderSubsForExport(subDir, null, w.Segs, SegOps.OutTotal(w.Segs, _g));
        }
        ct.ThrowIfCancellationRequested();
        return (w, dirs);
    }

    static void DeleteDirs(IEnumerable<string> dirs) { foreach (var d in dirs) try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { } }

    /// Renders an output preview (640p) and plays it inside the app. Returns the file (canceled / error: null). play = false: render only (tests).
    async Task<string> RenderOutputPreview(double? from = null, double? to = null, bool play = true)
    {
        if (!_loaded || _outBusy || _segs.Count == 0) return null;
        var (o0, o1) = from.HasValue && to.HasValue ? (from.Value, to.Value) : OutputPreviewRange();
        if (o1 - o0 < 0.1) { Toast(Loc.T("cons.range_short")); return null; }
        Pause();
        _outBusy = true;
        var cts = new CancellationTokenSource();
        BusyShow(Loc.F("cons.preparing", TimeFmt.Fmt(o0), TimeFmt.Fmt(o1)), false, cts);
        List<string> dirs = new();
        string outp = Path.Combine(FF.TempDir, "cutline_output_preview.mp4");
        try
        {
            var (es, d) = await WindowEdit(o0, o1, m => BusyText.Text = m, cts.Token);
            dirs = d;
            BusyText.Text = Loc.T("cons.encoding");
            var prog = new Progress<(double f, double sp)>(v => BusyBar.Value = v.f * 100);
            var eo = new ExportOpts { Height = Math.Min(640, (int)Math.Round(OH) & ~1), Cq = 26, Gpu = AppSettings.Cur.ExGpu };
            var args = FF.BuildExport(_src, _info, es, eo, outp, eo.Gpu, out var dur, out _);
            var r = await FF.Run(args, dur, prog, cts.Token);
            if (r.code > 0 && eo.Gpu && !cts.IsCancellationRequested)
            {
                eo.Gpu = false;
                args = FF.BuildExport(_src, _info, es, eo, outp, false, out dur, out _);
                r = await FF.Run(args, dur, prog, cts.Token);
            }
            if (cts.IsCancellationRequested) { Toast(Loc.T("cons.canceled")); return null; }
            if (r.code != 0 || !File.Exists(outp)) throw new Exception(r.err);
            if (play)
            {
                BusyHide();
                OpenSourcePreview(new MediaItem { Path = outp, Kind = "video", Render = true, Dur = dur });
                if (_srcTitle != null) _srcTitle.Text = Loc.F("cons.title", TimeFmt.Fmt(o0), TimeFmt.Fmt(o1));
            }
            return outp;
        }
        catch (OperationCanceledException) { Toast(Loc.T("cons.canceled")); return null; }
        catch (Exception ex) { BusyHide(); await Ask(Loc.T("cons.failed"), ex.Message, Loc.T("common.ok"), null); return null; }
        finally { BusyHide(); DeleteDirs(dirs); _outBusy = false; }
    }

    // ================================================================ frame capture
    async Task Snapshot()
    {
        if (!_loaded) return;
        Pause();
        var name = Path.GetFileNameWithoutExtension(_src) + Loc.T("cons.snapshot_suffix") + TimeFmt.Fmt(SrcToOut(_pos)).Replace(":", "-").Replace(".", "_") + ".png";
        var d = new SaveFileDialog { Filter = "PNG|*.png|JPEG|*.jpg", FileName = name, InitialDirectory = Path.GetDirectoryName(_src) };
        if (d.ShowDialog(this) != true) return;
        var cts = new CancellationTokenSource();
        BusyShow(Loc.T("cons.snapshot_busy"), true, cts);
        try
        {
            var (ok, err) = await SnapshotTo(d.FileName, SrcToOut(_pos), cts.Token);
            if (cts.IsCancellationRequested) return;
            Toast(ok ? Loc.F("cons.snapshot_saved", Path.GetFileName(d.FileName)) : Loc.T("cons.snapshot_failed") + (string.IsNullOrWhiteSpace(err) ? "" : ": " + err.Split('\n').Last(l => l.Trim().Length > 0)));
        }
        catch (OperationCanceledException) { }
        finally { BusyHide(); }
    }

    /// Writes the frame at o (output seconds) to an image at full resolution through the same pipeline as export (consistency-19)
    async Task<(bool ok, string err)> SnapshotTo(string path, double o, CancellationToken ct)
    {
        double fps = _info?.Fps > 0 ? _info.Fps : 30, tot = OutTotal;
        double o0 = Math.Clamp(o, 0, Math.Max(0, tot - 1.5 / fps)), o1 = Math.Min(tot, o0 + 2 / fps);
        var (es, dirs) = await WindowEdit(o0, o1, m => BusyText.Text = m, ct);
        try { return await FF.Snapshot(_src, _info, es, path, ct); }
        finally { DeleteDirs(dirs); }
    }
}
