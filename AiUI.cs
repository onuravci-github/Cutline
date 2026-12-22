using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using System.Windows.Input;
using Path = System.IO.Path;

namespace VideoEditor;

/// AI card: person analysis, background, edge glow, orbiting images, smart crop, auto subtitles;
/// "follow the head" in the layer editor
public partial class MainWindow
{
    AiFx _ai = new();
    StackPanel _aiHost;
    AiService.Analysis _aiLast;          // last analysis (for this edit)
    CancellationTokenSource _aiCts;

    void InitAi()
    {
        AiService.Warmup();   // Python package check in the background
        // lives in the library's "AI" tab (placed by LibraryUI.InitLibrary)
        _aiHost = new StackPanel();
        BuildAi();
    }

    void SyncAi() { _aiLast = null; BuildAi(); }
    void AiChanged() { UpdateExportNote(); UpdateTitle(); }

    /// Smart 9:16 crop on/off: the preview canvas becomes the centered 9:16 (on export the crop follows the person; layers and subtitles
    /// are drawn relative to this canvas — consistency-6). Layers stay in place in the video content (like an aspect change). One undo step.
    void SetReframe(bool on)
    {
        if (_ai.Reframe == on) return;
        PushUndo(on ? Loc.T("ai.reframe_on_undo") : Loc.T("ai.reframe_off_undo"));
        var before = LayerCanvasRect();
        _ai.Reframe = on;
        ApplyLook();
        int outside = RemapForCanvas(before, LayerCanvasRect());
        RebuildVisuals();
        _subShownKey = null; UpdateSubs();
        AiChanged();
        if (on && !ReframeOn) Toast(Loc.T("ai.reframe_already_vertical"));
        else if (on) Toast(Loc.T("ai.reframe_on_toast") + OutsideNote(outside));
        else Toast(Loc.T("ai.reframe_off_undo") + OutsideNote(outside));
    }

    bool AiCurrent()
    {
        if (_aiLast == null || !_loaded) return false;
        var es = CurrentEdit(); es.Clips = MultiClip ? _clips.ToList() : null;
        return Directory.Exists(Path.GetDirectoryName(_aiLast.Mask)) && Path.GetFileName(Path.GetDirectoryName(_aiLast.Mask)).StartsWith(AiService.Signature(AiService.BaseEdit(es)));
    }

    void BuildAi()
    {
        UpdateExportOnlyBadge();
        if (_aiHost == null) return;
        _aiHost.Children.Clear();
        var head = new Grid();
        head.Children.Add(SecTitle(Loc.T("ai.title")));
        _aiHost.Children.Add(head);
        if (!AiService.Available)
        {
            _aiHost.Children.Add(new TextBlock { Text = Loc.T("ai.optional_missing"), Foreground = (Brush)FindResource("TextDim"), TextWrapping = TextWrapping.Wrap });
            return;
        }
        // DD3: colored status badge (ready: green; otherwise dim, details in the tooltip)
        bool aiReady = _aiLast != null && AiCurrent();
        _aiHost.Children.Add(aiReady
            ? StateBadge("\uE73E", Loc.F("ai.analysis_ready", _aiLast.Frames.Count), "#8BE9C0", "#123328", null)
            : StateBadge("\uE9F5", Loc.T("ai.analysis_none"), "#AEB4BF", "#262A33", Loc.T("ai.analysis_none_tip")));
        var r0 = new UniformGrid2();
        r0.Add(ToolBtn("", Loc.T("ai.analyze"), Loc.T("ai.analyze_tip"), () => _ = RunAiAnalysis()),
               ToolBtn("", Loc.T("ai.preview"), Loc.T("ai.preview_tip"), () => _ = AiPreview()));
        r0.Grid.Margin = new Thickness(0, 0, 0, 12);
        _aiHost.Children.Add(r0.Grid);

        // background
        _aiHost.Children.Add(Lbl(Loc.T("ai.bg")));
        var cb = new ComboBox { Height = 30, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var (k, n) in AiFx.Bgs) cb.Items.Add(new ComboBoxItem { Content = n, Tag = k });
        cb.SelectedItem = cb.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == _ai.Bg) ?? cb.Items[0];
        cb.SelectionChanged += (s, e) =>
        {
            if (cb.SelectedItem is not ComboBoxItem it) return;
            PushUndo(Loc.F("ai.bg_undo", it.Content));
            _ai.Bg = (string)it.Tag;
            if (_ai.Bg == "image" && (string.IsNullOrEmpty(_ai.BgImage) || !File.Exists(_ai.BgImage)))
            {
                var d = new OpenFileDialog { Filter = Loc.T("ai.image_filter"), Title = Loc.T("ai.bg_image_title") };
                if (d.ShowDialog(this) == true) _ai.BgImage = d.FileName; else _ai.Bg = "none";
            }
            AiChanged(); BuildAi();
        };
        _aiHost.Children.Add(cb);
        if (_ai.Bg == "color") _aiHost.Children.Add(ColorRow(_ai.BgColor, c => { PushUndo(Loc.T("ai.bg_color_undo")); _ai.BgColor = c; AiChanged(); }));
        if (_ai.Bg == "image") _aiHost.Children.Add(new TextBlock { Text = Path.GetFileName(_ai.BgImage ?? ""), Foreground = (Brush)FindResource("TextDim"), FontSize = Fs(11.5), Margin = new Thickness(0, 0, 0, 6) });

        // edge glow
        var glow = new CheckBox { Content = Loc.T("ai.glow"), IsChecked = _ai.Glow, Margin = new Thickness(0, 8, 0, 6) };
        glow.Checked += (s, e) => { PushUndo(Loc.T("ai.glow_on_undo")); _ai.Glow = true; AiChanged(); BuildAi(); };
        glow.Unchecked += (s, e) => { PushUndo(Loc.T("ai.glow_off_undo")); _ai.Glow = false; AiChanged(); BuildAi(); };
        _aiHost.Children.Add(glow);
        if (_ai.Glow) _aiHost.Children.Add(ColorRow(_ai.GlowColor, c => { PushUndo(Loc.T("ai.glow_color_undo")); _ai.GlowColor = c; AiChanged(); }));

        // orbiting images
        _aiHost.Children.Add(Lbl(Loc.T("ai.orbit")));
        var og = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        og.ColumnDefinitions.Add(new ColumnDefinition()); og.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        og.Children.Add(new TextBlock { Text = _ai.Orbit?.Count > 0 ? (_ai.Orbit.Count == 1 ? Loc.T("ai.orbit_count_one") : Loc.F("ai.orbit_count", _ai.Orbit.Count)) : Loc.T("ai.orbit_none"), Foreground = (Brush)FindResource("TextDim"), VerticalAlignment = VerticalAlignment.Center });
        var ob = new StackPanel { Orientation = Orientation.Horizontal };
        var pick = new Button { Content = _ai.Orbit?.Count > 0 ? Loc.T("tools.change") : Loc.T("ai.orbit_pick"), Height = 28, Padding = new Thickness(10, 0, 10, 0), ToolTip = Loc.T("ai.orbit_pick_tip") };
        pick.Click += (s, e) =>
        {
            var d = new OpenFileDialog { Filter = Loc.T("ai.image_filter"), Multiselect = true, Title = Loc.T("ai.orbit_pick_title") };
            if (d.ShowDialog(this) != true) return;
            PushUndo(Loc.T("ai.orbit_undo"));
            _ai.Orbit = d.FileNames.Take(8).ToList(); AiChanged(); BuildAi();
        };
        ob.Children.Add(pick);
        if (_ai.Orbit?.Count > 0) ob.Children.Add(SmallIcon("", Loc.T("ai.remove"), () => { PushUndo(Loc.T("ai.orbit_removed_undo")); _ai.Orbit.Clear(); AiChanged(); BuildAi(); }, 28));
        Grid.SetColumn(ob, 1); og.Children.Add(ob);
        _aiHost.Children.Add(og);
        if (_ai.Orbit?.Count > 0)
        {
            var sp = new ComboBox { Height = 28, Margin = new Thickness(0, 0, 0, 6) };
            foreach (var (v, n) in new[] { (0.15, Loc.T("ai.speed_slow")), (0.35, Loc.T("ai.speed_medium")), (0.6, Loc.T("ai.speed_fast")), (1.0, Loc.T("ai.speed_very_fast")) }) sp.Items.Add(new ComboBoxItem { Content = Loc.F("ai.orbit_speed", n), Tag = v });
            sp.SelectedItem = sp.Items.Cast<ComboBoxItem>().OrderBy(i => Math.Abs((double)i.Tag - _ai.OrbitSpeed)).First();
            sp.SelectionChanged += (s, e) => { if (sp.SelectedItem is ComboBoxItem it) { PushUndo(Loc.T("ai.orbit_speed_undo")); _ai.OrbitSpeed = (double)it.Tag; AiChanged(); } };
            _aiHost.Children.Add(sp);
        }

        // smart crop
        var rf = new CheckBox { Content = Loc.T("ai.reframe"), IsChecked = _ai.Reframe, Margin = new Thickness(0, 8, 0, 6), ToolTip = Loc.T("ai.reframe_tip") };
        rf.Checked += (s, e) => SetReframe(true);
        rf.Unchecked += (s, e) => SetReframe(false);
        _aiHost.Children.Add(rf);

        // auto subtitles
        // UX round 2: auto subtitles live in one place (Subtitles tab); only a link here
        var subsLink = IconTextBtn("\uED1E", Loc.T("ai.autosubs_link"), () => ShowLibrary("subs"), new Thickness(0, 8, 0, 0));
        subsLink.ToolTip = Loc.T("ai.autosubs_link_tip");
        _aiHost.Children.Add(subsLink);
        _aiHost.Children.Add(InfoLine(Loc.T("ai.export_note"), 11, new Thickness(0, 10, 0, 0), Loc.T("ai.export_note_tip")));
    }

    UIElement ColorRow(string cur, Action<string> set)
    {
        var wp = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var c in new[] { "#00B140", "#0D0E11", "#FFFFFF", "#FFD23F", "#FF4D8D", "#3D8BFF", "#7B6CFF", "#FF6B4A" })
        {
            var col = c;
            var b = new Border { Width = Hit(22), Height = Hit(22), CornerRadius = new CornerRadius(Hit(22) / 2), Margin = new Thickness(0, 0, 6, 0), Cursor = PressCursor,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)), BorderBrush = Brushes.White, BorderThickness = new Thickness(string.Equals(c, cur, StringComparison.OrdinalIgnoreCase) ? 2 : 0.5) };
            b.MouseLeftButtonUp += (s, e) => { set(col); BuildAi(); };
            wp.Children.Add(b);
        }
        return wp;
    }

    EditState AiEdit() { var es = CurrentEdit(); es.Clips = MultiClip ? _clips.ToList() : null; return es; }

    async Task RunAiAnalysis()
    {
        if (!_loaded) return;
        if (!AiService.Available) { Toast(Loc.T("ai.optional_missing")); return; }
        _aiCts = new CancellationTokenSource();
        BusyShow(Loc.T("ai.busy_preparing"), true);
        try
        {
            var es = AiEdit(); if (es.Stabilize) es.Stabilize = false;
            _aiLast = await AiService.Analyze(_src, _info, es, _ai.Prompt, m => Dispatcher.BeginInvoke(() => BusyText.Text = m), _aiCts.Token);
            Toast(Loc.F("ai.analysis_done", _aiLast.Frames.Count(f => f != null && f.area > 0.002)));
        }
        catch (Exception ex) { await Ask(Loc.T("ai.analysis_failed"), ex.Message, Loc.T("common.ok"), null); }
        finally { BusyHide(); BuildAi(); BuildEditor(); }
    }

    /// Renders a small preview video of the whole edit with AI effects and plays it inside the app (Cancel / Esc aborts)
    async Task AiPreview()
    {
        if (!_loaded) return;
        if (!AiService.Available) { Toast(Loc.T("ai.optional_missing")); return; }
        var cts = new CancellationTokenSource();
        var ct = cts.Token;
        BusyShow(Loc.T("ai.preview_busy"), true, cts);
        string dir = Path.Combine(FF.TempDir, "aiprev_" + Guid.NewGuid().ToString("N"));
        string ovDir = null;
        try
        {
            var es = AiEdit();
            if (es.Ai?.Any == true) await AiFx.Prepare(_src, _info, es, (int)Math.Round(FullW) & ~1, (int)Math.Round(FullH) & ~1, Path.Combine(dir, "ai"), m => Dispatcher.BeginInvoke(() => BusyText.Text = m), ct);
            if (_layers.Any(l => l.AiCut)) _aiCutMasks = await AiService.PrepareCuts(_layers, m => Dispatcher.BeginInvoke(() => BusyText.Text = m), ct);
            if (_layers.Count > 0) es.Overlays = RenderOverlaysForExport(out ovDir);
            if (es.HasTransitions) es.Trans = await VideoEditor.Transitions.PrepareForExport(_src, _info, es, _info.Width, _info.Height, Path.Combine(dir, "tr"), m => Dispatcher.BeginInvoke(() => BusyText.Text = m), ct);
            if (BurnSubs(new ExportOpts())) (es.SubList, es.SubY) = await RenderSubsForExport(Path.Combine(dir, "sub"), null);
            var outp = Path.Combine(FF.TempDir, "cutline_preview.mp4");
            BusyText.Text = Loc.T("ai.encoding");
            BusyBar.IsIndeterminate = false;
            var prog = new Progress<(double f, double sp)>(v => BusyBar.Value = v.f * 100);
            var args = FF.BuildExport(_src, _info, es, new ExportOpts { Height = 640, Cq = 26 }, outp, true, out var dur, out _);
            var r = await FF.Run(args, dur, prog, ct);
            if (r.code > 0 && !ct.IsCancellationRequested) { args = FF.BuildExport(_src, _info, es, new ExportOpts { Height = 640, Cq = 26, Gpu = false }, outp, false, out dur, out _); r = await FF.Run(args, dur, prog, ct); }
            if (ct.IsCancellationRequested) { Toast(Loc.T("ai.preview_cancelled")); return; }
            if (r.code != 0) throw new Exception(r.err);
            BusyHide();
            OpenSourcePreview(new MediaItem { Path = outp, Kind = "video", Render = true, Dur = dur });
            if (_srcTitle != null) _srcTitle.Text = Loc.T("ai.preview_title");
        }
        catch (OperationCanceledException) { Toast(Loc.T("ai.preview_cancelled")); }
        catch (Exception ex) { BusyHide(); await Ask(Loc.T("ai.preview_failed"), ex.Message, Loc.T("common.ok"), null); }
        finally { BusyHide(); try { Directory.Delete(dir, true); } catch { } if (ovDir != null) try { Directory.Delete(ovDir, true); } catch { } }
    }

    // ================================================================ auto subtitles
    async Task AutoSubs(bool shortCues)
    {
        if (!_loaded) return;
        if (!AiService.Available) { Toast(Loc.T("ai.optional_missing")); return; }
        if (_subs.Count > 0 && !await Ask(Loc.T("ai.autosubs_replace_title"), Loc.F("ai.autosubs_replace_text", _subs.Count), Loc.T("ai.autosubs_generate"), Loc.T("common.cancel"))) return;
        BusyShow(Loc.T("ai.transcribing"), true);
        try
        {
            // Turkish UI: Turkish speech; otherwise let the model detect the language
            var words = await AiService.Transcribe(_src, _info, AiEdit(), Loc.IsTr ? "tr" : null, m => Dispatcher.BeginInvoke(() => BusyText.Text = m), CancellationToken.None);
            if (words.Count == 0) { Toast(Loc.T("ai.no_speech")); return; }
            var cues = SmartTools.GroupWords(words, shortCues, OutToSrc, _subOffset);
            PushUndo(Loc.T("ai.autosubs_undo"));
            _subs.Clear(); foreach (var c in cues) _subs.Add(c);
            _subBurn = true;
            BuildSubTab(); SyncSubTimeline(); UpdateExportNote(); UpdateTitle();
            ShowLibrary("subs");
            Toast(Loc.F("ai.autosubs_done", cues.Count));
        }
        catch (Exception ex) { await Ask(Loc.T("ai.autosubs_failed"), ex.Message, Loc.T("common.ok"), null); }
        finally { BusyHide(); }
    }

    // ================================================================ layer: follow head / body
    void AddFollowEditor(OverlayLayer L)
    {
        if (!AiService.Available) return;
        var row = new UniformGrid2();
        row.Add(IconTextBtn("", Loc.T("ai.follow_face"), () => _ = FollowLayer(L, true), new Thickness(0, 0, 3, 0)),
                IconTextBtn("", Loc.T("ai.follow_body"), () => _ = FollowLayer(L, false), new Thickness(3, 0, 0, 0)));
        row.Grid.Margin = new Thickness(0, 6, 0, 0);
        _editorHost.Children.Add(row.Grid);
    }

    /// Attaches the layer to the person's head / body: generates keyframes from the tracking data (also visible in the preview)
    async Task FollowLayer(OverlayLayer L, bool head)
    {
        if (_aiLast == null || !AiCurrent()) await RunAiAnalysis();
        var an = _aiLast;
        if (an == null || an.Frames.Count == 0) return;
        double fps = an.Fps > 0 ? an.Fps : 30;
        // analysis is on the uncropped frame; layer coordinates are relative to the cropped frame
        var cr = LayerCanvasRect();   // canvas of the crop or of the (centered) smart 9:16 crop
        double fw = FullW, fh = FullH, cx0 = cr.X, cy0 = cr.Y, cw = OW, ch = OH;
        (double x, double y)? P(double o)
        {
            var f = an.Frames[Math.Clamp((int)(o * fps), 0, an.Frames.Count - 1)];
            if (f == null) return null;
            double px = (head ? f.hx : f.cx) * fw, py = (head ? f.hy : f.cy) * fh;
            return ((px - cx0) / cw, (py - cy0) / ch);
        }
        var now = P(Math.Clamp(OutNow, L.Start, L.End));
        if (now == null) { Toast(Loc.T("ai.no_person_here")); return; }
        double dx = L.X - now.Value.x, dy = L.Y - now.Value.y;
        PushUndo(head ? Loc.T("ai.follow_face") : Loc.T("ai.follow_body"));
        L.Keys = new();
        int step = Math.Max(1, (int)Math.Round(fps / 10));   // ~10 keyframes per second
        for (int i = (int)(L.Start * fps); i <= (int)(L.End * fps); i += step)
        {
            double o = i / fps;
            var p = P(o); if (p == null) continue;
            L.Keys.Add(new LayerKey { T = Math.Max(0, o - L.Start), X = p.Value.x + dx, Y = p.Value.y + dy, Scale = L.Scale, Rotation = L.Rotation, Opacity = L.Opacity });
        }
        RefreshLayerBars(); RefreshKeyList(); UpdateOverlays();
        Toast(Loc.F(head ? "ai.follow_face_done" : "ai.follow_body_done", L.Keys.Count));
    }
}
