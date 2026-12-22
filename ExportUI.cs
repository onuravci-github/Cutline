using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace VideoEditor;

/// Export window (UI1): opened by "Export" in the title bar and Ctrl+E. File name, folder, format, resolution, frame rate,
/// quality, codec, encoder, audio quality, AI, fast copy, estimated size / time in one place.
/// Values come from the last used ones (AppSettings.LastExport / LastExportDir); Settings > Export holds only the defaults ("Reset to default").
public partial class MainWindow
{
    string _exDir;   // folder selected in the window

    void InitExportDialog()
    {
        BtnExDlgClose.Click += (s, e) => CloseExportDialog();   // close / Cancel / Esc / click outside: changes made in the window are reverted
        BtnExDlgCancel.Click += (s, e) => CloseExportDialog();
        BtnExport.Click += async (s, e) => await ExportFromDialog();
        BtnExDir.Click += (s, e) => PickExportDir();
        ExportDlg.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource == ExportDlg) CloseExportDialog(); };
        TbExName.TextChanged += (s, e) => ValidateExportPath();
        CbFormat.SelectionChanged += (s, e) => ValidateExportPath();
        BtnExportDefaults.Click += (s, e) => { ApplyExportDefaults(); Toast(Loc.T("export.defaults_restored")); };
        BtnExAdvanced.Click += (s, e) => SetExportAdvanced(ExAdvanced.Visibility != Visibility.Visible);
        // UX round 1: quality as three presets (Low / Recommended / High); the number (CQ) is under Advanced
        ExQuality.Children.Clear(); _exQualityBtns.Clear();
        foreach (var (name, cq, sub, tip) in ExQualities)
        {
            int q = cq;
            var b = QualityCard(name, sub, tip);
            b.Click += (s, e) => { SelectTag(CbRate, "auto"); PCq.Value = q; MarkExportQuality(); UpdateExportNote(); };
            _exQualityBtns[q] = b;
            ExQuality.Children.Add(b);
        }
        PCq.ValueChanged += _ => MarkExportQuality();
        CbRate.SelectionChanged += (s, e) => MarkExportQuality();
        ApplyLastExport();
        MarkExportQuality();
    }

    static readonly (string name, int cq, string sub, string tip)[] ExQualities =
    {
        (Loc.T("export.q.low"), 28, Loc.T("export.q.low_sub"), Loc.T("export.q.low_tip")), (Loc.T("export.q.rec"), 20, Loc.T("export.q.rec_sub"), Loc.T("export.q.rec_tip")), (Loc.T("export.q.high"), 16, Loc.T("export.q.high_sub"), Loc.T("export.q.high_tip")),
    };

    /// DD3: quality card: bold name + one short line below; purple fill when selected (MarkCard). Also used by Settings > Export.
    Button QualityCard(string name, string sub, string tip, double h = 50)
    {
        var t2 = new TextBlock { Text = sub, FontSize = Fs(11), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = name, FontSize = 13.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
        sp.Children.Add(t2);
        var b = new Button { Style = (Style)FindResource("ChoiceCard"), Height = h, Margin = new Thickness(0, 0, 8, 0), ToolTip = tip, Content = sp, Tag = t2 };
        MarkCard(b, false);
        return b;
    }

    void MarkCard(Button b, bool on)
    {
        b.Background = (Brush)FindResource(on ? "Accent" : "Bg2");
        b.BorderBrush = (Brush)FindResource(on ? "Accent" : "Line");
        b.Foreground = on ? Brushes.White : (Brush)FindResource("Text");
        if (b.Tag is TextBlock t) t.Foreground = on ? new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF)) : (Brush)FindResource("TextDim");
    }

    // ---------------------------------------------------------------- DD3: colored chips, large estimate tiles, small thumbnail
    static readonly (string fg, string bg) ChipPurple = ("#C4BCFF", "#2A2552"), ChipBlue = ("#8CC4FF", "#16293F"), ChipGreen = ("#8BE9C0", "#123328"), ChipAmber = ("#FFC772", "#3A2A10");

    static Border ExChip(string text, (string fg, string bg) c, string tip = null) => new()
    {
        Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c.bg)), CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 3, 9, 3),
        Margin = new Thickness(0, 0, 6, 4), ToolTip = tip,
        Child = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c.fg)) },
    };

    /// Nearest known aspect name (476×848 → "9:16"); otherwise e.g. "1.85:1"
    static string AspectName(double w, double h)
    {
        if (w <= 0 || h <= 0) return "";
        double r = w / h;
        foreach (var (a, b) in new[] { (16, 9), (9, 16), (1, 1), (4, 5), (5, 4), (4, 3), (3, 4), (3, 2), (2, 3), (21, 9), (9, 21) })
            if (Math.Abs(r / ((double)a / b) - 1) < 0.015) return $"{a}:{b}";
        foreach (var (a, b) in new[] { (16, 9), (9, 16), (1, 1), (4, 5), (4, 3), (3, 4) })
            if (Math.Abs(r / ((double)a / b) - 1) < 0.04) return $"≈ {a}:{b}";   // near sizes such as 464×848
        return r >= 1 ? $"{r:0.##}:1" : $"1:{1 / r:0.##}";
    }

    /// Estimate tiles, badges, chips (called by UpdateExportNote). o == null: no project
    void ShowExportSummary(string enc, double aiSec, bool aiOn, string sizeTip, string etaTip, ExportOpts o, double w, double h, double fps, double dur)
    {
        if (ExChips == null) return;
        ExSizeTile.ToolTip = sizeTip; ExEtaTile.ToolTip = etaTip;
        ExEncText.Text = enc ?? ""; ExEncBadge.Visibility = string.IsNullOrEmpty(enc) ? Visibility.Collapsed : Visibility.Visible;
        ExAiBadge.Visibility = aiOn ? Visibility.Visible : Visibility.Collapsed;
        ExAiText.Text = "+ " + Loc.T("export.ai") + (aiSec > 0 ? " " + EtaShort(aiSec) : "");
        ExAiBadge.ToolTip = Loc.T("export.ai_badge_tip");
        ExChips.Children.Clear();
        bool upOn = o != null && o.Format != "mp3" && !o.Copy && o.Upscale > 1.001;
        if (ExResNote != null)
        {
            ExResNote.Visibility = upOn ? Visibility.Visible : Visibility.Collapsed;
            ExResNote.Text = upOn ? Loc.F("export.upscale_note", o.Upscale, (int)Math.Round(w), (int)Math.Round(h)) : "";
        }
        if (o == null) return;
        string durTxt = TimeFmt.Fmt(dur).Split('.')[0];
        if (o.Format == "mp3")
        {
            ExChips.Children.Add(ExChip("MP3", ChipPurple, Loc.T("export.audio_only")));
            ExChips.Children.Add(ExChip($"{o.AudioKbps} kbps", ChipGreen, Loc.T("export.audio_quality")));
        }
        else
        {
            ExChips.Children.Add(ExChip($"{(int)Math.Round(w)}×{(int)Math.Round(h)}", ChipPurple, Loc.T("export.chip_size_tip")));
            // DD fix 1: with upscaling on, the size comes from the upscale, not the resolution box: shown in the chip and below the box
            if (upOn) ExChips.Children.Add(ExChip(Loc.F("export.chip_upscale", o.Upscale), ChipAmber, Loc.F("export.chip_upscale_tip", o.Upscale)));
            ExChips.Children.Add(ExChip(AspectName(w, h), ChipBlue, Loc.T("export.chip_aspect_tip")));
            ExChips.Children.Add(ExChip($"{fps:0.##} fps", ChipGreen, Loc.T("export.fps")));
        }
        ExChips.Children.Add(ExChip(durTxt, ChipAmber, Loc.F("export.chip_dur_tip", TimeFmt.Fmt(dur))));
        // short summary in the Advanced header: shows what is selected even when collapsed
        ExAdvSummary.Text = o.Format == "mp3" ? $"{o.AudioKbps} kbps"
            : $"{(o.Codec switch { "hevc" => "H.265", "av1" => "AV1", _ => "H.264" })} · {Loc.T(o.Gpu ? "export.gpu" : "export.cpu")} · {o.AudioKbps} kbps" + (o.Mbps > 0 ? $" · {o.Mbps:0.#} Mbps" : "") + (o.Ai ? " · " + Loc.T("export.ai") : "");
        bool mp3 = o.Format == "mp3";   // audio only: thumbnail faded, with a note icon on top
        ExThumb.Opacity = mp3 ? 0.25 : 1;
        ExThumbNote.Visibility = mp3 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// Progress overlay color: 0 running (purple, "left"), 1 done (green, "file"), 2 error (red)
    void ExProgressState(int st)
    {
        var fg = (Brush)FindResource(st == 1 ? "Music" : st == 2 ? "Danger" : "AccentHover");
        ExText.Foreground = fg; ExTitleIcon.Foreground = fg;
        ExTitleIcon.Text = st == 1 ? "\uE73E" : st == 2 ? "\uE783" : "\uE898";
        ExEtaLabel.Text = Loc.T(st == 1 ? "export.eta_file" : "export.eta_left");
        ExEtaBig.Text = st == 0 ? "…" : st == 2 ? "" : ExEtaBig.Text;
        ExEtaLabel.Visibility = st == 2 ? Visibility.Collapsed : Visibility.Visible;
        if (st == 2) ExText.Text = Loc.T("common.error");
        ExBar.Foreground = (Brush)FindResource(st == 1 ? "Music" : st == 2 ? "Danger" : "AccentGrad");
        ExBar.Opacity = st == 2 ? 0.5 : 1;
    }

    /// Progress: large percentage (purple), large remaining time (right), one line below with encoder · speed
    void ShowExProgress(double f, double sp, double elapsedSec, string encLabel)
    {
        ExBar.Value = f * 100;
        ExText.Text = Loc.F("export.pct", f * 100);
        ExEtaBig.Text = f > 0.02 ? TimeFmt.Fmt(elapsedSec * (1 - f) / f).Split('.')[0] : "…";
        ExDetail.Text = $"{encLabel}{(sp > 0 ? $"  ·  {sp:0.0}×" : "")}";
    }

    /// Done: green, large file size on the right
    void ShowExDone(long size, double sec, string encLabel)
    {
        ExBar.Value = 100; ExText.Text = Loc.F("export.pct", 100);
        ExTitle.Text = Loc.T("export.done_title");
        ExProgressState(1);
        ExEtaBig.Text = TimeFmt.Size(size);
        ExDetail.Text = Loc.F("export.done_detail", sec, encLabel);
    }

    BitmapSource _exThumbImg;   // output frame at the playhead (window and progress overlay)

    /// Frame at the playhead, at canvas size (video + layers + subtitles; no selection handles) → thumbnail
    void UpdateExportThumb()
    {
        try
        {
            double cw = OuterHost.Width, ch = OuterHost.Height;
            if (!(cw > 1 && ch > 1)) { _exThumbImg = null; SetThumb(ExThumbBox, ExThumb, 128, 200); return; }
            double k = Math.Min(1, 720 / Math.Max(cw, ch));   // 720 px at most is enough (thumbnail)
            int w = Math.Max(1, (int)Math.Round(cw * k)), h = Math.Max(1, (int)Math.Round(ch * k));
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
                dc.PushTransform(new ScaleTransform(k, k));
                foreach (var v in new FrameworkElement[] { VideoCanvas, OverlayCanvas, SubCanvas })
                {
                    if (v.Visibility != Visibility.Visible) continue;
                    var vb = new VisualBrush(v) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, cw, ch), ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, cw, ch) };
                    dc.DrawRectangle(vb.AsBrush(), null, new Rect(0, 0, cw, ch));
                }
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            _exThumbImg = BitmapFrame.Create(rtb);
        }
        catch { _exThumbImg = null; }
        SetThumb(ExThumbBox, ExThumb, 128, 200);
    }

    /// Fits the frame into the box keeping its aspect (the box takes the frame's aspect); hides the box if there is no frame
    void SetThumb(Border box, Rectangle r, double maxH, double maxW)
    {
        if (_exThumbImg == null) { box.Visibility = Visibility.Collapsed; return; }
        double iw = _exThumbImg.Width, ih = _exThumbImg.Height;
        double k = Math.Min(maxH / ih, maxW / iw);
        box.Width = Math.Round(iw * k) + box.BorderThickness.Left + box.BorderThickness.Right;
        box.Height = Math.Round(ih * k) + box.BorderThickness.Top + box.BorderThickness.Bottom;
        r.Fill = new ImageBrush(_exThumbImg) { Stretch = Stretch.Uniform }.AsBrush();
        box.Visibility = Visibility.Visible;
    }
    readonly Dictionary<int, Button> _exQualityBtns = new();

    /// Marks the selected quality preset (none if CQ matches no preset or the bitrate is manual)
    void MarkExportQuality()
    {
        bool custom = TagOf(CbRate) == "custom";
        foreach (var (q, b) in _exQualityBtns) MarkCard(b, !custom && Math.Abs(PCq.Value - q) < 0.5);
    }

    void SetExportAdvanced(bool open)
    {
        ExAdvanced.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ExAdvArrow.Text = open ? "\uE70D" : "\uE76C";
    }

    /// Loads the last used choices into the window (otherwise the defaults stay)
    void ApplyLastExport()
    {
        var o = AppSettings.Cur.LastExport;
        if (o == null) return;
        ApplyExportOpts(o);
    }

    /// Writes the choices into the window's controls (the inverse of CurrentOpts)
    void ApplyExportOpts(ExportOpts o)
    {
        SelectTag(CbFormat, o.Format); SelectTag(CbCodec, o.Codec); SelectTag(CbEncoder, o.Gpu ? "gpu" : "cpu");
        SelectTag(CbRes, o.Height.ToString()); SelectTag(CbFps, o.Fps > 0 ? ((int)o.Fps).ToString() : "0");
        SelectTag(CbAudioBr, o.AudioKbps.ToString());
        SelectTag(CbRate, o.Mbps > 0 ? "custom" : "auto");
        if (o.Mbps > 0) PMbps.Value = o.Mbps;
        PCq.Value = Math.Clamp(o.Cq, 14, 40);
        SelectTag(CbUpscale, o.Upscale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        SelectTag(CbInterp, ((int)o.InterpFps).ToString());
        ChkCopy.IsChecked = o.Copy;
        UpdateExportNote();
    }

    void SaveLastExport(ExportOpts o, string dir)
    {
        var s = AppSettings.Cur;
        s.LastExport = o.Clone();
        s.LastExportDir = dir ?? "";
        s.Save();
    }

    bool ExportDlgOpen => ExportDlg.Visibility == Visibility.Visible;

    /// Suggested file name: the pattern from settings ({name}_cutline), {name} = saved project's name, or the first video's name if unsaved (UX round 2: same as the example in Settings)
    string DefaultExportName() => AppSettings.Cur.OutName(_projPath ?? _src);

    /// Suggested folder: the last export folder; else the folder from settings; else the project's folder; for an unsaved project
    /// <projects folder>\Exports (UX round 2: output must not land next to the source videos; the folder opens after export)
    string DefaultExportDir()
    {
        var last = AppSettings.Cur.LastExportDir;
        if (!string.IsNullOrWhiteSpace(last) && Directory.Exists(last)) return last;
        var set = AppSettings.Cur.ExportDir;
        if (!string.IsNullOrWhiteSpace(set) && Directory.Exists(set)) return set;
        if (_projPath != null && Path.GetDirectoryName(_projPath) is { Length: > 0 } pd) return pd;
        return Path.Combine(ProjDir, Loc.T("export.default_folder"));
    }

    void ShowExportDialog()
    {
        if (!_loaded || _segs.Count == 0) { Toast(Loc.T("export.no_video")); return; }
        if (ExportOverlay.Visibility == Visibility.Visible || ExportDlgOpen) return;
        Pause();
        if (_cropEdit) EndCropEdit();
        TbExName.Text = DefaultExportName();
        // "Original" in the resolution list shows the pixel size; Advanced opens expanded if an advanced option is on
        if (CbRes.Items.Count > 0 && CbRes.Items[0] is ComboBoxItem oi) oi.Content = Loc.F("export.res_original", (int)OW, (int)OH);
        SetExportAdvanced(TagOf(CbRate) == "custom" || TagOf(CbUpscale) is { } up && up != "1" || TagOf(CbInterp) is { } ip && ip != "0");
        MarkExportQuality();
        _exDir = DefaultExportDir();
        SetExDirText();
        UpdateExportThumb();
        UpdateExportNote();
        ValidateExportPath();
        _exOpen0 = CurrentOpts();
        ExportDlg.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => { TbExName.Focus(); TbExName.SelectAll(); }, DispatcherPriority.Input);
    }

    ExportOpts _exOpen0;   // choices when the window opened (Cancel reverts to these)

    /// Closes the window. keep = false (Cancel, ✕, Esc, click outside): choices changed in the window revert to their state on opening
    /// (IP9: previously, reopening after Cancel kept the changed resolution / quality). keep = true on export.
    void CloseExportDialog(bool keep = false)
    {
        if (!keep && _exOpen0 != null && ExportDlgOpen) ApplyExportOpts(_exOpen0);
        _exOpen0 = null;
        ExportDlg.Visibility = Visibility.Collapsed;
        Keyboard.ClearFocus();
    }

    /// Keyboard while the window is open: Esc closes, Enter exports (drop-down lists handle their own keys)
    void ExportDlgKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { CloseExportDialog(); e.Handled = true; return; }
        if (e.Key == Key.Enter && !(Keyboard.FocusedElement is DependencyObject d && FindParent<ComboBox>(d) != null)) { e.Handled = true; _ = ExportFromDialog(); }
    }

    void PickExportDir()
    {
        var d = new OpenFolderDialog { Title = Loc.T("export.pick_dir_title"), InitialDirectory = Directory.Exists(_exDir) ? _exDir : "" };
        if (d.ShowDialog(this) != true) return;
        _exDir = d.FolderName;
        SetExDirText();
        ValidateExportPath();
    }

    /// DD3: folder name first and bright, parent folders faded (so the end of a long path isn't clipped away); full path in the tooltip
    void SetExDirText()
    {
        ExDirText.Inlines.Clear();
        var d = (_exDir ?? "").TrimEnd('\\', '/');
        string name = Path.GetFileName(d), parent = Path.GetDirectoryName(d);
        if (string.IsNullOrEmpty(name)) { name = d; parent = null; }
        ExDirText.Inlines.Add(new System.Windows.Documents.Run(name) { Foreground = (Brush)FindResource("Text"), FontWeight = FontWeights.SemiBold });
        // DD fix 2: no long grey full path: only the parent folder's name (full path in the tooltip)
        string up = string.IsNullOrEmpty(parent) ? null : Path.GetFileName(parent.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(up)) up = parent;
        if (!string.IsNullOrEmpty(up)) ExDirText.Inlines.Add(new System.Windows.Documents.Run("  ·  " + up) { Foreground = (Brush)FindResource("TextFaint"), FontSize = Fs(11.5) });
        ExDirText.ToolTip = _exDir;
    }

    /// Full path from the window's name + folder + format. null: invalid (err gives the reason)
    string ExportPathFromDialog(out string err)
    {
        err = null;
        string name = (TbExName.Text ?? "").Trim();
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        string ext = "." + (TagOf(CbFormat) is { Length: > 0 } f ? f : "mp4");
        if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) name = name[..^ext.Length];
        if (name.Length == 0) { err = Loc.T("export.err.empty_name"); return null; }
        if (string.IsNullOrWhiteSpace(_exDir)) { err = Loc.T("export.err.no_dir"); return null; }
        string path;
        try { path = Path.GetFullPath(Path.Combine(_exDir, name + ext)); }
        catch { err = Loc.T("export.err.invalid"); return null; }
        // never overwrite source files (clips, video layers, music)
        var used = UsedMedia();
        if (used.Any(u => { try { return string.Equals(Path.GetFullPath(u), path, StringComparison.OrdinalIgnoreCase); } catch { return false; } }))
        { err = Loc.T("export.err.source_file"); return null; }
        return path;
    }

    void ValidateExportPath()
    {
        if (ExPathWarn == null || !_loaded) return;
        var p = ExportPathFromDialog(out var err);
        string warn = err ?? (p != null && File.Exists(p) ? Loc.T("export.warn.exists") : null);
        ExPathWarn.Text = warn ?? "";
        ExPathWarn.Foreground = (Brush)FindResource(err != null ? "Danger" : "Io");
        ExPathWarn.Visibility = warn == null ? Visibility.Collapsed : Visibility.Visible;
        BtnExport.IsEnabled = err == null;
    }

    /// "Export" in the window: path and warnings (the window stays open; nothing is lost on cancel), then export
    async Task ExportFromDialog()
    {
        if (!ExportDlgOpen || !_loaded || _segs.Count == 0) return;
        if (!await EnsureFfmpeg(true)) return;
        var outPath = ExportPathFromDialog(out var err);
        if (outPath == null) { ValidateExportPath(); Toast(err); return; }
        var eo = CurrentOpts();
        if (eo.Format == "mp3") eo.Copy = false;
        if (eo.Copy && MultiClip)
        {
            if (!await Ask(Loc.T("export.ask.copy_merge_title"), Loc.T("export.ask.copy_merge_text"), Loc.T("common.continue"), Loc.T("common.cancel"))) return;
            eo.Copy = false;
        }
        // layers after the end of the video are not visible in the export: don't drop them silently (cut-4)
        int outside = eo.Format == "mp3" ? 0 : _layers.Count(l => LayerShown(l) && l.Start >= OutTotal - 1e-3);
        if (outside > 0 && !await Ask(Loc.T("export.ask.outside_title"),
                Loc.F(outside == 1 ? "export.ask.outside_text.one" : "export.ask.outside_text.many", outside),
                Loc.T("common.continue"), Loc.T("common.cancel"))) return;
        var es = CurrentEdit();
        es.LayerCount = _layers.Count(LayerShown);
        if (eo.Copy && (es.HasVisualChanges || es.HasAudioChanges || BurnSubs(eo)))
        {
            if (!await Ask(Loc.T("export.ask.copy_settings_title"),
                    Loc.T("export.ask.copy_settings_text"),
                    Loc.T("common.continue"), Loc.T("common.cancel"))) return;
        }
        if (File.Exists(outPath) && !await Ask(Loc.T("export.ask.exists_title"), Loc.F("export.ask.exists_text", Path.GetFileName(outPath)), Loc.T("export.ask.overwrite"), Loc.T("common.cancel"), true)) return;
        try { Directory.CreateDirectory(Path.GetDirectoryName(outPath)); }
        catch (Exception ex) { await Ask(Loc.T("export.dir_create_failed"), ex.Message, Loc.T("common.ok"), null); return; }
        SaveLastExport(CurrentOpts(), _exDir);
        CloseExportDialog(true);
        await RunExport(outPath, eo);
    }
}
