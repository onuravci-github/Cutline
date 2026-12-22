using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace VideoEditor;

/// Stacked video layers: each plays with its own ffmpeg player, slaved to the main video's output clock
public partial class MainWindow
{
    readonly Dictionary<OverlayLayer, FFPlayer> _vplay = new();
    readonly Dictionary<string, MediaInfo> _vinfo = new(StringComparer.OrdinalIgnoreCase);

    void InitVideoLayers()
    {
        Closing += (s, e) => { if (e.Cancel) return; foreach (var p in _vplay.Values) p.Close(); _vplay.Clear(); };
    }

    FFPlayer EnsurePlayer(OverlayLayer L)
    {
        if (_vplay.TryGetValue(L, out var p)) return p;
        if (!_vinfo.TryGetValue(L.VideoPath ?? "", out var info)) return null;
        double sp0 = LayerLink.SpeedOf(L);
        // fades are sample-timed (GainMap, output second = Start + (t − SrcIn) / speed; AudioUI.UpdateAudioMaps), level is the live Volume
        p = new FFPlayer(new Image(), 960, true) { Volume = LayerGain(L), SpeedRatio = sp0, GainMap = _fadeMap, GainScale = 1 / sp0, GainOffset = L.Start - L.SrcIn / sp0 };
        p.Open(L.VideoPath, info);
        L.Frame = p.Source;
        _vplay[L] = p;
        // DD fix 2: right piece of a split layer: starts with the left piece's on-screen frame (no black box) and the frame to
        // decode is the current position right away (no waiting for the 0 s frame on open)
        if (_seedFrom.Remove(L, out var src) && _vplay.TryGetValue(src, out var sp)) p.SeedFrom(sp);
        double o = OutNow;
        double want = o >= L.Start && o < LayerLink.ShownEnd(L) ? L.SrcIn + (o - L.Start) * sp0 : L.SrcIn;
        p.Position = TimeSpan.FromSeconds(Math.Clamp(want, 0, Math.Max(0, p.Duration - 0.02)));
        return p;
    }

    /// DD fix 2: the new player's first frame is copied from this layer's player (filled by SplitLayer, used by EnsurePlayer)
    readonly Dictionary<OverlayLayer, OverlayLayer> _seedFrom = new();

    void CleanupPlayers()
    {
        foreach (var L in _vplay.Keys.Where(k => !_layers.Contains(k)).ToList())
        {
            _vplay[L].Close();
            _vplay.Remove(L); _layerFix.Remove(L);
        }
    }

    /// Moment the video layer's source ends (output seconds; at the layer's speed). Shared helper: LayerLink.VideoEnd.
    double ClipEnd(OverlayLayer L) => LayerLink.VideoEnd(L);

    /// The layer's volume in preview (0–3): 0 if muted or its track is muted (speaker in the track header)
    double LayerGain(OverlayLayer L) => Tracks.Audible(_tracks, L) ? LayerLink.AudioLevel(L) : 0;

    /// Updates the players' volume from layer volume, mute and track mute.
    /// Live (FFPlayer.Volume): the stream does not restart, no stutter while dragging the slider (tracks-8, audio-13).
    /// Fades (in / out) are sample-timed since IP5: FFPlayer.GainMap (AudioUI.UpdateAudioMaps).
    void ApplyLayerGains()
    {
        foreach (var (L, p) in _vplay)
        {
            double v = LayerGain(L);
            if (Math.Abs(p.Volume - v) > 1e-4) p.Volume = v;
        }
    }

    /// During playback, drifting this far from the main clock requires a reseek (was 0.35 s: a slow-opening file kept
    /// reseeking; tracks-7). Small drift is not corrected (every seek restarts the stream).
    const double LayerResync = 0.6;
    /// Number of fine corrections after playback started (per layer; reset on stop). If the start latency estimate is off,
    /// drift above 0.12 s is corrected at most twice in the first seconds, after that only large drift.
    readonly Dictionary<OverlayLayer, int> _layerFix = new();

    /// Every frame: play / pause / seek video layers against the main clock. Source position = SrcIn + (o − Start) × Speed;
    /// player speed = layer speed (pitch preserved, atempo). Layers wait while the main player seeks (clip change, scrubbing).
    void UpdateVideoLayers()
    {
        if (_vplay.Count == 0) return;
        double o = OutNow;
        bool mainBusy = DateTime.UtcNow < _seekUntil;   // main player has not started at the new position yet: don't let the layer run ahead
        foreach (var (L, p) in _vplay)
        {
            double dur = Math.Max(0.02, p.Duration - 0.02);
            bool inR = LayerShown(L) && o >= L.Start && o < LayerLink.ShownEnd(L);
            double sp = LayerLink.SpeedOf(L);
            if (Math.Abs(p.SpeedRatio - sp) > 1e-6) p.SpeedRatio = sp;   // only on change (the setter restarts the stream)
            double vol = LayerGain(L);
            if (Math.Abs(p.Volume - vol) > 1e-4) p.Volume = vol;   // volume slider is live; fades are in GainMap
            double want = Math.Clamp(L.SrcIn + (o - L.Start) * sp, 0, dur);
            double cur = p.Position.TotalSeconds;
            if (_playing && inR && !mainBusy)
            {
                // start ahead by the restart time (StartLatency × speed), otherwise the layer always lags
                double lead = Math.Min(dur, want + p.StartLatency * sp);
                if (!p.Playing) { if (Math.Abs(cur - want) > 0.05) p.Position = TimeSpan.FromSeconds(lead); p.Play(); _layerFix[L] = 0; }
                else if (p.ClockRunning)
                {
                    int n = _layerFix.TryGetValue(L, out var k) ? k : 0;
                    double drift = Math.Abs(cur - want);
                    if (drift > LayerResync || (n < 2 && drift > 0.12)) { p.Position = TimeSpan.FromSeconds(lead); _layerFix[L] = n + 1; }
                }
            }
            else
            {
                if (p.Playing) p.Pause();
                double w2 = inR ? want : o < L.Start ? Math.Min(Math.Max(0, L.SrcIn), dur) : Math.Clamp(L.SrcIn + (LayerLink.ShownEnd(L) - L.Start) * sp, 0, dur);
                if (Math.Abs(cur - w2) > 0.02) p.Position = TimeSpan.FromSeconds(w2);
            }
            p.Update();
        }
    }

    void PickVideoLayer()
    {
        var d = new OpenFileDialog { Filter = VideoFilter, Title = Loc.T("vlayer.pick_title"), Multiselect = true };
        if (_src != null) d.InitialDirectory = Path.GetDirectoryName(_src);
        if (d.ShowDialog(this) == true) _ = AddVideoLayers(d.FileNames);
    }

    /// Adds video layers (drag-12: every entry point uses the same default layout; full screen when dropped on a track).
    /// layout: null = setting (AppSettings.VideoLayerLayout), at: output second (null: playhead; multiple files are placed one after another),
    /// track: track (−1: first free track). Returns: the added layers.
    async Task<List<OverlayLayer>> AddVideoLayers(string[] paths, string layout = null, double? at = null, int track = -1)
    {
        var added = new List<OverlayLayer>();
        if (!_loaded) { Toast(Loc.T("layers.open_video_first")); return added; }
        layout ??= AppSettings.Cur.VideoLayerLayout is "full" or "pip" or "circle" or "split" ? AppSettings.Cur.VideoLayerLayout : "full";
        using var step = UndoStep(paths.Length == 1 ? Loc.T("vlayer.added_one") : Loc.F("vlayer.added_many", paths.Length));
        double t = at ?? OutNow;
        foreach (var path in paths)
        {
            MediaInfo info;
            try { info = await FF.Probe(path); }
            catch (Exception ex) { Toast(Loc.F("vlayer.open_failed", ex.Message)); continue; }
            if (!info.HasVideo || info.Width <= 0) { Toast(Loc.F("vlayer.no_picture", Path.GetFileName(path))); continue; }
            _vinfo[path] = info;
            var L = new OverlayLayer
            {
                Kind = LayerKind.Video, VideoPath = path, Name = Path.GetFileName(path), ClipDur = info.Duration,
                VW0 = info.Width, VH0 = info.Height, HasAudio = info.HasAudio, Shadow = false, Bg = false, Anim = "none",
            };
            ApplyLayout(L, layout);   // before adding: so it doesn't appear small and then grow
            var r = AddLayer(L, info.Duration, at.HasValue || added.Count > 0 ? t : null, track, paths.Length > 1);
            if (r == null) continue;
            added.Add(r);
            t = r.End;   // multiple files go one after another, not stacked
        }
        if (paths.Length > 1 && added.Count > 0) Toast(Loc.F("vlayer.added_sequence", added.Count));
        return added;
    }

    /// Preset layouts: sets box aspect, mask, size and position
    void ApplyLayout(OverlayLayer L, string key)
    {
        // a preset rebuilds the transform: keyframes would overwrite it right away (preview-8) → cleared (undo restores them)
        if (KeyAnim.Has(L)) { L.Keys = new(); Toast(Loc.T("vlayer.layout_keys_cleared")); RefreshLayerBars(); KeyListIfSelected(); }
        Layouts.Apply(L, key, OW > 0 ? OW : 1920, OH > 0 ? OH : 1080);
    }

    Dictionary<string, string> _aiCutMasks;

    /// Video layer description for export (including mask and border PNGs; shared code OverlayRenderer.VideoForExport).
    /// audioOnly: audio only for MP3 export (tracks-19).
    OverlayRender VideoLayerForExport(OverlayLayer L, int W, int H, double tot, string dir, int i, bool audioOnly = false)
    {
        bool fileAudio = _vinfo.TryGetValue(L.VideoPath ?? "", out var vi) ? vi.HasAudio : L.HasAudio;   // the file's actual audio stream
        string am = L.AiCut && _aiCutMasks != null && _aiCutMasks.TryGetValue(L.VideoPath ?? "", out var m) ? m : null;
        return OverlayRenderer.VideoForExport(L, W, H, tot, dir, i, fileAudio, Tracks.Audible(_tracks, L), am, audioOnly);   // a muted track is not heard
    }

    // ================================================================ editor sections
    void AddMaskEditor(OverlayLayer L)
    {
        _editorHost.Children.Add(SecTitle(Loc.T("vlayer.shape"), 6));
        _editorHost.Children.Add(Lbl(Loc.T("vlayer.box_aspect")));
        var ar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var (n, a) in new[] { (Loc.T("vlayer.original"), 0.0), ("1:1", 1.0), ("16:9", 16 / 9.0), ("9:16", 9 / 16.0), ("4:5", 0.8) })
        {
            double av = a;
            var b = new Button { Content = n, Height = Hit(26), FontSize = Fs(11.5), Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(0, 0, 5, 5) };
            if (Math.Abs(L.Aspect - av) < 0.01) b.BorderBrush = (Brush)FindResource("Accent");
            string an = n;
            b.Click += (s, e) => { PushUndo(Loc.F("vlayer.undo.box_aspect", an)); KeepWidth(L, () => L.Aspect = av); LayerVisualChanged(); BuildEditor(); };
            ar.Children.Add(b);
        }
        _editorHost.Children.Add(ar);

        _editorHost.Children.Add(Lbl(Loc.T("layers.mask")));
        var mp = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var (k, n) in OverlayRenderer.Masks)
        {
            string key = k;
            var b = new Button { Content = n, Height = Hit(26), FontSize = Fs(11.5), Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(0, 0, 5, 5) };
            if ((L.Mask ?? "none") == key) b.BorderBrush = (Brush)FindResource("Accent");
            string mn = n;
            b.Click += (s, e) =>
            {
                PushUndo(Loc.F("layers.undo.mask", mn));
                L.Mask = key;
                if (key == "circle" && Math.Abs(L.Aspect - 1) > 0.01) KeepWidth(L, () => L.Aspect = 1);
                LayerVisualChanged(); BuildEditor();
            };
            mp.Children.Add(b);
        }
        _editorHost.Children.Add(mp);
        if ((L.Mask ?? "none") != "none")
        {
            _pMaskX = MkParam(Loc.T("vlayer.mask_x"), -1, 1, 0, 0.005, 100, "0", L.MaskX, v => { L.MaskX = v; MaskChanged(L, false); });
            _pMaskY = MkParam(Loc.T("vlayer.mask_y"), -1, 1, 0, 0.005, 100, "0", L.MaskY, v => { L.MaskY = v; MaskChanged(L, false); });
            _pMaskS = MkParam(Loc.T("vlayer.mask_size"), 0.1, 3, 1, 0.01, 100, "0", L.MaskScale, v => { L.MaskScale = v; MaskChanged(L, false); });
            _editorHost.Children.Add(_pMaskX); _editorHost.Children.Add(_pMaskY); _editorHost.Children.Add(_pMaskS);
            var center = new Button { Content = Loc.T("vlayer.mask_center"), Height = 28, FontSize = 12, Margin = new Thickness(0, 0, 0, 6) };
            center.Click += (s, e) => { PushUndo(Loc.T("vlayer.undo.mask_centered")); L.MaskX = L.MaskY = 0; L.MaskScale = 1; MaskChanged(L); };
            _editorHost.Children.Add(center);
            _editorHost.Children.Add(new TextBlock { Text = Loc.T("vlayer.mask_hint"), Foreground = (Brush)FindResource("TextFaint"), FontSize = Fs(11), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        }
        if (L.Mask == "rounded")
            _editorHost.Children.Add(MkParam(Loc.T("vlayer.corner"), 0, 1, 0.25, 0.01, 100, "0", L.Corner, v => { L.Corner = v; LayerVisualChanged(); }));
        _editorHost.Children.Add(MkParam(Loc.T("vlayer.feather"), 0, 150, 0, 1, 1, "0", L.Feather, v => { L.Feather = v; LayerVisualChanged(); }));
        _editorHost.Children.Add(MkParam(Loc.T("vlayer.border_width"), 0, 40, 0, 0.5, 1, "0.#", L.BorderW, v => { L.BorderW = v; LayerVisualChanged(); }));
        _editorHost.Children.Add(Swatches(Loc.T("vlayer.border_color"), () => L.BorderColor, c => L.BorderColor = c));
    }

    ParamRow _pMaskX, _pMaskY, _pMaskS;

    /// Mask changed: update the element without rebuilding it, sync the sliders
    void MaskChanged(OverlayLayer L, bool syncSliders = true)
    {
        if (!_vis.TryGetValue(L, out var el) || !OverlayRenderer.RefreshMask(el, L)) { LayerVisualChanged(); }
        if (_selLayer == L)
        {
            if (_pMaskX != null && Math.Abs(_pMaskX.Value - L.MaskX) > 1e-6) _pMaskX.Value = L.MaskX;
            if (_pMaskY != null && Math.Abs(_pMaskY.Value - L.MaskY) > 1e-6) _pMaskY.Value = L.MaskY;
            if (_pMaskS != null && Math.Abs(_pMaskS.Value - L.MaskScale) > 1e-6) _pMaskS.Value = L.MaskScale;
        }
        UpdateOverlays();
    }

    /// Keep the on-screen width while the box aspect changes
    void KeepWidth(OverlayLayer L, Action change)
    {
        var (bw0, _) = OverlayRenderer.BoxSize(L);
        double w = bw0 * L.Scale;
        change();
        var (bw1, _) = OverlayRenderer.BoxSize(L);
        L.Scale = Math.Max(0.02, w / bw1);
        if (_pScale != null) _pScale.Value = L.Scale;
    }

    /// Video layer: preset layout and clip start (Basic tab). Audio: BuildLayerAudio, speed: BuildLayerSpeed.
    void AddVideoEditor(OverlayLayer L)
    {
        _editorHost.Children.Add(Lbl(Loc.T("vlayer.preset_layout")));
        var ug = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 10) };
        foreach (var (k, n) in new[] { ("pip", Loc.T("layers.layout.pip")), ("circle", Loc.T("layers.layout.circle")), ("split", Loc.T("layers.layout.split")), ("full", Loc.T("layers.layout.full")) })
        {
            string key = k;
            var b = new Button { Content = n, Height = 30, FontSize = 12, Margin = new Thickness(0, 0, 5, 5) };
            string ln = n;
            b.Click += (s, e) => { PushUndo(Loc.F("layers.undo.layout", ln)); ApplyLayout(L, key); LayerVisualChanged(); BuildEditor(); UpdateOverlays(); };
            ug.Children.Add(b);
        }
        _editorHost.Children.Add(ug);
        ug.ToolTip = Loc.T("vlayer.split_tip");   // UX round 2: explanation in the tooltip

        // source (IP4): which part of the video is used; in point, duration, whole source.
        // DD2: like the clip's "Trim (inside the clip)", folded under Details (cutting is on the timeline: drag the edge, Split)
        var card = _editorHost;
        var fold = MakeFold("layersrc");
        card.Children.Add(fold.Root);
        _editorHost = fold.Body;
        _editorHost.Children.Add(Lbl(Loc.T("vlayer.trim_section")));
        _lpSrcInfo = new TextBlock { FontSize = 12, Foreground = (Brush)FindResource("TextDim"), TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0, 0, 0, 10) };
        _editorHost.Children.Add(_lpSrcInfo);
        _lpSrcIn = MkParam(Loc.T("vlayer.src_in"), 0, Math.Max(0.1, L.ClipDur - 0.1), 0, 0.05, 1, "0.00", L.SrcIn, v =>
        {
            ApplyLayerSource(L, v, L.End - L.Start);
            LayerTimesChanged(L);
        }, Loc.T("vlayer.undo.src_in"));
        _lpSrcIn.ToolTip = Loc.T("vlayer.src_in_tip");
        _editorHost.Children.Add(_lpSrcIn);
        var dg = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        dg.ColumnDefinitions.Add(new ColumnDefinition());
        dg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dg.Children.Add(new TextBlock { Text = Loc.T("vlayer.duration"), Style = (Style)FindResource("Label"), VerticalAlignment = VerticalAlignment.Center });
        _lpLen = MiniBox(TimeFmt.Fmt(L.End - L.Start), v => SetLayerSource(L, L.SrcIn, v, Loc.T("vlayer.undo.duration")));
        _lpLen.Width = 92; _lpLen.Height = 26;
        _lpLen.ToolTip = Loc.T("vlayer.duration_tip");
        Grid.SetColumn(_lpLen, 1);
        dg.Children.Add(_lpLen);
        _editorHost.Children.Add(dg);
        var row = new UniformGrid2();
        var all = IconTextBtn("\uE740", Loc.T("vlayer.whole_source"), () => SetLayerSource(L, 0, double.MaxValue, Loc.T("vlayer.whole_source")), new Thickness(0, 0, 3, 0));
        all.ToolTip = Loc.T("vlayer.whole_source_tip");
        var toEnd = IconTextBtn("\uE72A", Loc.T("vlayer.to_end"), () => SetLayerSource(L, L.SrcIn, double.MaxValue, Loc.T("vlayer.undo.to_end")), new Thickness(3, 0, 0, 0));
        toEnd.ToolTip = Loc.T("vlayer.to_end_tip");
        row.Add(all, toEnd);
        _editorHost.Children.Add(row.Grid);
        _editorHost = card;
        UpdateLayerSourceValues(L);
    }

    ParamRow _lpSrcIn;
    TextBox _lpLen;
    TextBlock _lpSrcInfo;

    /// Values of the Basic > Source card (without rebuilding; also during drag and trim)
    void UpdateLayerSourceValues(OverlayLayer L)
    {
        if (L == null || _selLayer != L || L.Kind != LayerKind.Video || _lpSrcInfo == null) return;
        double sp = LayerLink.SpeedOf(L), len = LayerLink.ShownEnd(L) - L.Start, used = len * sp;
        // UX round 2: single line; details in the tooltip
        _lpSrcInfo.Text = $"{TimeFmt.Fmt(L.SrcIn)} – {TimeFmt.Fmt(Math.Min(L.ClipDur, L.SrcIn + used))} / {TimeFmt.Fmt(L.ClipDur)}" + (Math.Abs(sp - 1) > 1e-3 ? $" · {Sx(sp)}" : "");
        _lpSrcInfo.ToolTip = Loc.F("vlayer.src_info_tip", TimeFmt.Fmt(L.SrcIn), TimeFmt.Fmt(Math.Min(L.ClipDur, L.SrcIn + used)), TimeFmt.Fmt(L.ClipDur)) + (L.Mute ? " · " + Loc.T("vlayer.muted") : "");
        if (_lpSrcIn != null && !_lpSrcIn.IsKeyboardFocusWithin && Math.Abs(_lpSrcIn.Value - L.SrcIn) > 1e-9) _lpSrcIn.Value = L.SrcIn;
        if (_lpLen != null && !_lpLen.IsKeyboardFocused) _lpLen.Text = TimeFmt.Fmt(L.End - L.Start);
    }

    /// Start of the next layer on the same track or the end of the video: the layer does not extend past it (no overlap)
    double LayerRoomEnd(OverlayLayer L)
    {
        double next = _layers.Where(o => o != L && o.Track == L.Track && o.Start >= L.Start + 1e-6).Select(o => o.Start).DefaultIfEmpty(double.MaxValue).Min();
        return Math.Min(OutTotal, next);
    }

    /// Source in point and duration of a video layer (output s). The start stays; duration is limited by the source end, free room
    /// and the video end; keyframes don't shift in time. Does not push undo. true: changed.
    bool ApplyLayerSource(OverlayLayer L, double srcIn, double len)
    {
        if (L == null || L.Kind != LayerKind.Video) return false;
        double sp = LayerLink.SpeedOf(L);
        srcIn = Math.Clamp(srcIn, 0, Math.Max(0, L.ClipDur - 0.1));
        double end = Math.Min(L.Start + Math.Max(0.1, len), L.Start + Math.Max(0.1, (L.ClipDur - srcIn) / sp));
        end = Math.Max(L.Start + 0.1, Math.Min(end, Math.Max(L.End, LayerRoomEnd(L))));
        if (Math.Abs(srcIn - L.SrcIn) < 1e-9 && Math.Abs(end - L.End) < 1e-9) return false;
        L.SrcIn = srcIn; L.End = end;
        return true;
    }

    /// Source in point / duration / whole source (single undo step)
    void SetLayerSource(OverlayLayer L, double srcIn, double len, string label)
    {
        if (L == null || L.Kind != LayerKind.Video) return;
        if (LayerLocked(L)) { Toast(Loc.F("layers.track_locked", Tracks.Name(L.Track))); UpdateLayerSourceValues(L); return; }
        var c = L.Clone();
        if (!ApplyLayerSource(c, srcIn, len)) { UpdateLayerSourceValues(L); return; }
        PushUndo(label);
        ApplyLayerSource(L, srcIn, len);
        LayerTimesChanged(L);
        double want = Math.Min(len, (L.ClipDur - L.SrcIn) / LayerLink.SpeedOf(L));
        if (want < 1e5 && L.End - L.Start < want - 0.05) Toast(Loc.F("vlayer.len_limited", TimeFmt.Fmt(L.End - L.Start)));
    }

    /// The layer's time / source changed: list, bar, preview, inspector
    void LayerTimesChanged(OverlayLayer L)
    {
        UpdateEditorFields(); RefreshLayerRows(); RefreshLayerBars(); UpdateOverlays(); UpdateInspHeader();
        UpdateLayerSourceValues(L); UpdateLayerSpeedValues(L);
    }
}
