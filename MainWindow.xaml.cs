using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace VideoEditor;

public partial class MainWindow : Window
{
    static readonly string[] AudioExt = { ".mp3", ".wav", ".m4a", ".aac", ".ogg", ".flac", ".opus", ".wma" };
    static readonly string VideoFilter = Loc.T("main.filter.video");

    string _src, _play;
    FFPlayer Player;
    MediaInfo _info;
    List<Seg> _segs = new();
    int _sel = -1;
    double? _in, _out;

    bool _loaded, _playing, _fitMode = true, _sync;
    double _pos, _seekT;
    DateTime _seekUntil;
    int _phase;
    LoopMode Loop => TglTrans.IsChecked == true ? LoopMode.Transition : TglLoop.IsChecked == true ? LoopMode.Range : LoopMode.Off;

    /// Music preview: ffmpeg + waveOut (audio only). Used to be WPF MediaPlayer (couldn't play above 100%; IP5, audio-5).
    readonly FFPlayer _mp3 = new(null, 0, true, false);
    string _mp3Path;
    double _mp3Dur;
    double _mp3In, _mp3Len;   // music trimming (IP8, nle-21; ProjectFile.Mp3In / Mp3Len, MusicClip)
    double _mp3FadeIn, _mp3FadeOut;   // UX round 2: music fade in / out (ProjectFile.Mp3FadeIn / Mp3FadeOut)
    string _clipFill = ClipFrame.DefaultFill;   // UX round 2: edge mode of clips with a different aspect (ProjectFile.Fill)
    bool _mp3On;

    ColorEffect _fx;
    readonly Look _g = new();
    Look _lastEff;
    CancellationTokenSource _bgCts, _exCts;
    string _exOut;
    int _rot;
    readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };
    TaskCompletionSource<int> _dlg;     // 1 = ok, 2 = second option, 0 = cancel (Esc)

    double Dur => _clips.Count > 0 ? _clips[^1].End : _info?.Duration ?? 0;
    double _stallPos = -1, _resumeAt = -1;
    DateTime _stallSince;
    bool _resumePlay;
    double FrameT => 1.0 / (_info?.Fps > 0 ? _info.Fps : 30);
    double IoA => _in ?? 0;
    double IoB => _out ?? Dur;
    bool HasIO => (_in.HasValue || _out.HasValue) && IoB > IoA + 1e-3;

    public MainWindow()
    {
        InitializeComponent();
        MigrateLayout();   // new layout: panel widths and timeline height reset once to the new defaults
        Player = new FFPlayer(VideoImage, Math.Clamp(AppSettings.Cur.PreviewMaxDim, 480, 4096));
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(Width, wa.Width - 40);
        Height = Math.Min(Height, wa.Height - 40);
        if (wa.Width < MinWidth + 40 || wa.Height < MinHeight + 40) { MinWidth = 900; MinHeight = 600; WindowState = WindowState.Maximized; }
        TL.Overlay = TLO; TLO.TL = TL;
        Wire();
        InitUndo();
        InitLayers();
        InitSelection();
        InitSubs();
        InitTransitions();
        InitConsistency();
        InitVideoLayers();
        InitCrop();
        InitPreview();      // preview stage: zoom, pasteboard, handles, guides (IP7, PreviewUI.cs)
        InitProject();
        InitEffects();
        InitSettingsUI();
        InitMedia();
        InitTools();
        InitAi();
        InitLibrary();      // left library: media, audio, text, titles, effects, transitions, subtitles, AI
        InitShell();        // right panel page, aspect, Speed ▾ / Reverse / Freeze, panel arrows
        InitExportDialog(); // export in a single dialog
        InitTimelineSplitter();
        PreviewBorder.PreviewMouseLeftButtonDown += EyedropperClick;
        // color adjustment on the video's container (VideoHost): transition frames (TransitionsUI) are drawn with the same adjustment, as in export (consistency-8/9)
        if (ColorEffect.Available) { _fx = new ColorEffect(); SetColorEffect(VideoHost, _fx); }
        GpuInfo.Text = Loc.T("main.gpu_info");
        if (!FF.Available) _ = EnsureFfmpeg(false);
        Loaded += (s, e) => { if (_shotDir == null) _ = Updates.AutoCheck(this); };   // installed copies only, at most once a day   // if ffmpeg is missing it is downloaded to the shared folder without asking
#if MAC
        InitMac();
#endif
        RefreshAll();
        UpdateExportNote();

        var args = Environment.GetCommandLineArgs();
        // for tests: --fx=key[:strength]
        var fxArg = args.FirstOrDefault(x => x.StartsWith("--fx="));
        if (fxArg != null)
        {
            var parts = fxArg[5..].Split(':');
            _fxKey = parts[0];
            if (parts.Length > 1 && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fk)) { _fxK = fk; _pFxK.Value = fk; }
            MarkEffect();
        }
        var subArg = args.FirstOrDefault(x => x.StartsWith("--sub="));
        if (subArg != null && File.Exists(subArg[6..])) _pendingSub = subArg[6..];
        if (args.Length > 1 && File.Exists(args[1]))
            Loaded += (s, e) => { if (AppPaths.IsProject(args[1])) _ = OpenProject(args[1]); else OpenFile(args[1]); };
    }

    // ================================================================ wiring
    void Wire()
    {
        BtnMin.Click += (s, e) => WindowState = WindowState.Minimized;
        BtnMax.Click += (s, e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        BtnClose.Click += (s, e) => Close();
        StateChanged += (s, e) =>
        {
#if !MAC
            Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
#endif
            BtnMax.Content = WindowState == WindowState.Maximized ? "" : "";
        };
        Closing += (s, e) => { if (HoldClose(e)) return; _exCts?.Cancel(); _bgCts?.Cancel(); Player.Close(); _mp3.Close(); };

        // drag-and-drop routing (DropUI.cs): the timeline and library handle their own; preview and window here
        PreviewDragOver += (s, e) => WindowDragOver(e);
        PreviewDrop += (s, e) => WindowDrop(e);

        BtnPick.Click += (s, e) => PickVideo();
        BtnHelp.Click += (s, e) => HelpOverlay.Visibility = Visibility.Visible;
        BtnHelpClose.Click += (s, e) => HelpOverlay.Visibility = Visibility.Collapsed;
        HelpOverlay.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource == HelpOverlay) HelpOverlay.Visibility = Visibility.Collapsed; };

        Player.MediaOpened += Player_MediaOpened;
        Player.SourceSwapped += ApplyPendingStretch;
        Player.MediaFailed += msg => _ = PlayerFailed(msg);
        Player.MediaEnded += () =>
        {
            if (!_playing) return;
            if (MultiClip && _curClip < _clips.Count - 1) { Seek(_clips[_curClip].End); return; }
            if (Loop != LoopMode.Off) { var r = LoopRange(); Seek(r?.a ?? (_segs.Count > 0 ? _segs[0].Start : 0)); Player.Play(); }
            else Pause();
        };
        PreviewBorder.MouseLeftButtonDown += (s, e) =>
        {
            if (!_loaded || DropZone.Visibility == Visibility.Visible || _cropEdit) return;
            // double-click on empty space: fit when zoomed in (the first click's play / pause is reverted)
            if (e.ClickCount == 2) { if (!PvFit) { TogglePlay(); PreviewDoubleClickFit(); } return; }
            if (e.ClickCount != 1) return;
            if (AnySelection) { ClearSelection(); return; }   // DD1: clicking empty preview (outside the video) clears the selection (layer, clip, …)
            TogglePlay();
        };
        CompositionTarget.Rendering += Tick;

        // playback
        BtnPlay.Click += (s, e) => TogglePlay();
        BtnStart.Click += (s, e) => Seek(_segs.Count > 0 ? _segs[0].Start : 0);
        BtnEnd.Click += (s, e) => Seek(_segs.Count > 0 ? _segs[^1].End - FrameT : Dur);
        BtnPrevFrame.Click += (s, e) => Step(-FrameT);
        BtnNextFrame.Click += (s, e) => Step(FrameT);
        BtnInNow.Click += (s, e) => SetIn(_pos);
        BtnOutNow.Click += (s, e) => SetOut(_pos);
        BtnClearIO.Click += (s, e) => { _in = _out = null; RefreshAll(); };
        BtnTlClearIO.Click += (s, e) => { _in = _out = null; RefreshAll(); Toast(Loc.T("main.toast.range_cleared")); };
        TglLoop.Checked += (s, e) => { TglTrans.IsChecked = false; if (_playing) Play(); };
        TglTrans.Checked += (s, e) =>
        {
            TglLoop.IsChecked = false;
            if (!HasIO) Toast(Loc.T("main.toast.trans_need_range"));
            if (_playing) Play();
        };


        // cutting
        BtnKeep.Click += (s, e) => KeepRange();
        BtnTlKeep.Click += (s, e) => KeepRange();
        BtnRemove.Click += (s, e) => RemoveRange();
        BtnTlRemove.Click += (s, e) => RemoveRange();
        BtnSplit.Click += (s, e) => SplitSelection();
        BtnTlSplit.Click += (s, e) => SplitSelection();   // the layer if one is selected, otherwise the main track
        BtnDelSeg.Click += (s, e) => DeleteSelected();
        BtnTlDel.Click += (s, e) => DeleteSelection();   // the visible selection (part / layer / subtitle / music)
        BtnReset.Click += (s, e) => { if (!_loaded) return; PushUndo(Loc.T("main.undo.restore_all")); _segs = new() { new Seg(0, Dur) }; _sel = -1; RefreshAll(); Toast(Loc.T("main.undo.restore_all")); };
        BtnUndo.Click += (s, e) => Undo();
        BtnRedo.Click += (s, e) => Redo();
        TbIn.KeyDown += (s, e) => { if (e.Key == Key.Enter) { CommitIO(); Keyboard.ClearFocus(); } };
        TbOut.KeyDown += (s, e) => { if (e.Key == Key.Enter) { CommitIO(); Keyboard.ClearFocus(); } };
        TbIn.LostKeyboardFocus += (s, e) => CommitIO();
        TbOut.LostKeyboardFocus += (s, e) => CommitIO();

        // timeline
        TL.Seek += t => { if (_playing) Pause(); Seek(t); };
        TL.Jump += t => Seek(t);   // click on empty space: playback continues
        TL.EditBegin += () => PushUndo(_sel >= 0 ? Loc.F("main.undo.seg_trimmed_n", _sel + 1) : Loc.T("main.undo.seg_trimmed"));
        // while dragging only the timeline and layer bars; the whole UI when done (nle-20)
        TL.Edited += () => { _in = TL.In; _out = TL.Out; RefreshAll(lightTimeline: true); };
        TL.EditEnd += () => { _in = TL.In; _out = TL.Out; RefreshAll(); UpdateUndoButtons(); };
        TL.ClipMoved += MoveClipTo;
        TglLink.Checked += (s, e) => SetLayersFollow(true);
        TglLink.Unchecked += (s, e) => SetLayersFollow(false);
        TL.ViewChanged += SyncScroll;
        TL.UserZoomed += () => _fitMode = false;
        TL.RulerContext += ShowTimelineMenu;
        TL.SizeChanged += (s, e) => { if (_fitMode) TL.Fit(); };
        TLScroll.ValueChanged += (s, e) => { if (_sync) return; TL.Scroll = e.NewValue; TL.ClampView(); TL.Refresh(); };
        ZoomSlider.ValueChanged += (s, e) =>
        {
            if (_sync || Dur <= 0) return;
            double min = TL.MinPps, max = TL.MaxPps;
            double pps = min * Math.Pow(max / min, e.NewValue / 100);
            TL.SetPps(pps);
            _fitMode = Math.Abs(pps / TL.FitPps - 1) < 0.03;
        };
        BtnZoomIn.Click += (s, e) => { TL.SetPps(TL.Pps * 1.6); _fitMode = false; };
        BtnZoomOut.Click += (s, e) => { TL.SetPps(TL.Pps / 1.6); };
        BtnFit.Click += (s, e) => { TL.Fit(); _fitMode = true; };
        TglSnap.Checked += (s, e) => TL.Snap = true;
        TglSnap.Unchecked += (s, e) => TL.Snap = false;

        // picture
        foreach (var p in new[] { PFadeIn, PFadeOut, PMp3Vol, PMp3Off })
            p.ValueChanged += _ => ApplyLook();
        UndoParam(PFadeIn, () => Loc.T("main.undo.fade_in"));
        UndoParam(PFadeOut, () => Loc.T("main.undo.fade_out"));
        UndoParam(PMp3Vol, () => Loc.T("main.undo.music_volume"));
        PMp3Vol.ValueChanged += v => { TL.MusicVol = v; TL.Refresh(); if (_insp == InspKind.Music) UpdateMusicValues(); UpdateTlInline(); };
        UndoParam(PMp3Off, () => Loc.T("main.undo.music_start"));
        // Project (whole video) settings: _g only. Clip-specific settings are on the inspector's Clip page (InspectorUI.cs)
        BindLook(PBright, Loc.T("main.undo.video_brightness"), (l, v) => l.Bright = v);
        BindLook(PContrast, Loc.T("main.undo.video_contrast"), (l, v) => l.Contrast = v);
        BindLook(PSat, Loc.T("main.undo.video_saturation"), (l, v) => l.Sat = v);
        BindLook(PGamma, Loc.T("main.undo.video_gamma"), (l, v) => l.Gamma = v);
        BindLook(PSpeed, Loc.T("main.undo.video_speed"), (l, v) => l.Speed = v);
        BindLook(PVol, Loc.T("main.undo.video_volume"), (l, v) => l.Volume = v);
        ChkFlipH.Checked += (s, e) => ApplyLook(); ChkFlipH.Unchecked += (s, e) => ApplyLook();
        ChkFlipV.Checked += (s, e) => ApplyLook(); ChkFlipV.Unchecked += (s, e) => ApplyLook();
        ChkMute.Checked += (s, e) => ApplyLook(); ChkMute.Unchecked += (s, e) => ApplyLook();
        ChkMp3Loop.Checked += (s, e) => ApplyLook(); ChkMp3Loop.Unchecked += (s, e) => ApplyLook();
        // these boxes' values are project state directly: record before the click
        UndoBeforeToggle(ChkFlipH, on => Loc.T(on ? "main.undo.flip_h_on" : "main.undo.flip_h_off"));
        UndoBeforeToggle(ChkFlipV, on => Loc.T(on ? "main.undo.flip_v_on" : "main.undo.flip_v_off"));
        UndoBeforeToggle(ChkMute, on => Loc.T(on ? "main.undo.mute_on" : "main.undo.mute_off"));
        UndoBeforeToggle(ChkMp3Loop, on => Loc.T(on ? "main.undo.music_loop_on" : "main.undo.music_loop_off"));
        BtnRotL.Click += (s, e) => { PushUndo(Loc.T("main.undo.rot_left")); _rot = (_rot + 270) % 360; ApplyLook(); };
        BtnRotR.Click += (s, e) => { PushUndo(Loc.T("main.undo.rot_right")); _rot = (_rot + 90) % 360; ApplyLook(); };
        BtnLookReset.Click += (s, e) =>
        {
            if (!_loaded || (!_g.HasEq)) return;
            PushUndo(Loc.T("main.undo.color_reset"));
            _g.Bright = 0; _g.Contrast = 1; _g.Sat = 1; _g.Gamma = 1;
            LoadProjectLook();
            Toast(Loc.T("main.toast.color_reset"));
        };

        // audio
        BtnMp3.Click += (s, e) =>
        {
            var d = new OpenFileDialog { Filter = Loc.T("main.filter.audio"), Title = Loc.T("main.music.pick_title") };
            if (d.ShowDialog(this) == true) SetMp3(d.FileName);
        };
        BtnMp3Remove.Click += (s, e) => RemoveMp3();
        _mp3.MediaOpened += () => { _mp3Dur = _mp3.Duration; UpdateMusicBar(); };

        // export
        BtnExportTop.Click += (s, e) => ShowExportDialog();   // export dialog (ExportUI.cs)
        foreach (var cb in new[] { CbFormat, CbCodec, CbEncoder, CbRes, CbFps, CbAudioBr, CbRate, CbUpscale, CbInterp }) cb.SelectionChanged += (s, e) => UpdateExportNote();
        PCq.ValueChanged += _ => UpdateExportNote();
        PMbps.ValueChanged += _ => UpdateExportNote();
        BtnExportDefaults.Click += (s, e) =>
        {
            ApplyExportDefaults();
            Toast(Loc.T("main.toast.export_defaults"));
        };
        ChkCopy.Checked += (s, e) => UpdateExportNote(); ChkCopy.Unchecked += (s, e) => UpdateExportNote();
        BtnExCancel.Click += (s, e) => _exCts?.Cancel();
        BtnExClose.Click += (s, e) => ExportOverlay.Visibility = Visibility.Collapsed;
        BtnExOpen.Click += (s, e) => { if (_exOut != null) ShowInFolder(_exOut); };
        BtnExPlay.Click += (s, e) => { if (_exOut != null) OpenFileOrUrl(_exOut); };

        DlgOk.Click += (s, e) => CloseDialog(1);
        DlgAlt.Click += (s, e) => CloseDialog(2);
        DlgCancel.Click += (s, e) => CloseDialog(0);

        _toastTimer.Tick += (s, e) => { _toastTimer.Stop(); Toast_Hide(); };
        PreviewKeyDown += OnKey;
    }

    // ================================================================ opening files
    static bool IsAudio(string p) => AudioExt.Contains(Path.GetExtension(p).ToLowerInvariant());

    List<string> _pendingAppend;

    /// Files were dropped on the window (preview) from Explorer. at: drop point in the preview (OverlayCanvas coordinates; an image is placed there).
    /// Separate from the mouse event so tests can call it too.
    void DropFilesOnWindow(string[] files, Point? at = null) => _ = DropFilesOnWindowAsync(files, at);

    async Task DropFilesOnWindowAsync(string[] files0, Point? at)
    {
        if (files0 == null || files0.Length == 0) return;
        var files = ExpandFolders(files0).ToArray();
        _dropExpand.Clear();
        var proj = files.FirstOrDefault(IsProjectFile);
        if (proj != null) { _ = OpenProject(proj); return; }   // OpenProject asks about unsaved changes
        if (files.Any(NeedsProbe)) await ResolveKinds(files);   // unknown extension: does it have video / audio?
        _ = ImportMedia(files, false);
        var imgs = files.Where(f => KindOf(f) == "image").ToList();
        var subf = files.FirstOrDefault(SubIO.IsSub);
        var vids = files.Where(f => KindOf(f) == "video").ToList();
        var aud = files.FirstOrDefault(f => KindOf(f) == "audio");
        var bad = files.Where(f => KindOf(f) == null && !SubIO.IsSub(f)).ToList();
        if (bad.Count > 0 && vids.Count + imgs.Count + (aud != null ? 1 : 0) == 0 && subf == null) { Toast(UnsupportedText(bad)); return; }
        if (subf != null)
        {
            if (vids.Count > 0) _pendingSub = subf;
            else if (_loaded) ImportSubs(subf);
            else Toast(Loc.T("main.toast.open_video_first_sub"));
        }
        if (vids.Count > 0) { _ = VideosChosen(vids, aud); return; }
        if (aud != null) { if (_loaded) SetMusicAt(aud, OutNow); else OpenFile(aud); }
        if (imgs.Count > 0)
        {
            if (_loaded)
            {
                using (UndoStep(imgs.Count == 1 ? Loc.T("main.undo.image_added") : Loc.F("main.undo.images_added", imgs.Count)))
                {
                    int i = 0;
                    foreach (var im in imgs)
                    {
                        var L = AddImageLayer(im);
                        if (L != null && at is { } p && OW > 0) PlaceLayerAt(L, Math.Clamp(p.X / OW + 0.04 * i, 0.03, 0.97), Math.Clamp(p.Y / OH + 0.04 * i, 0.03, 0.97));
                        i++;
                    }
                }
            }
            else Toast(Loc.T("main.toast.open_video_first_img"));
        }
    }

    /// Video picked or dropped. If a project is open, asks: add to the edit / new project / cancel (Esc = cancel).
    async Task VideosChosen(List<string> vids, string aud = null)
    {
        if (vids.Count == 0) return;
        if (!_loaded) { if (vids.Count > 1) _pendingAppend = vids.Skip(1).ToList(); OpenFile(vids[0], aud); return; }
        string what = vids.Count == 1 ? Path.GetFileName(vids[0]) : Loc.F("main.videos_n", vids.Count);
        int r = await AskChoice(Loc.T("main.ask.video_title"),
            Loc.F("main.ask.video_text", what),
            Loc.T("main.ask.video_append"), Loc.T("project.new"), Loc.T("common.cancel"));
        if (r == 0) { _pendingSub = null; return; }
        if (r == 1)
        {
            using (UndoStep(vids.Count == 1 ? Loc.T("main.undo.video_added") : Loc.F("main.undo.videos_added", vids.Count)))
            {
                await AppendClips(vids);
                if (_pendingSub != null) { var ps = _pendingSub; _pendingSub = null; ImportSubs(ps); }
            }
            return;
        }
        await OpenAsNewProject(vids, aud);
    }

    /// Opens the video as a new project; asks first if the open project has unsaved changes
    async Task OpenAsNewProject(List<string> vids, string aud = null)
    {
        if (vids.Count == 0) return;
        if (_loaded && !await ConfirmDiscard()) { _pendingSub = null; return; }
        _pendingAppend = vids.Count > 1 ? vids.Skip(1).ToList() : null;
        OpenFile(vids[0], aud);
    }

    void PickVideo()
    {
        var d = new OpenFileDialog { Filter = VideoFilter, Title = Loc.T("main.pick_video_title"), Multiselect = true };
        if (d.ShowDialog(this) == true) _ = VideosChosen(d.FileNames.ToList());
    }

    /// Opens the video (new project). Asking about unsaved changes is the caller's job: VideosChosen / OpenAsNewProject.
    async void OpenFile(string path, string musicToo = null)
    {
        await OpenFileAsync(path, musicToo);
        if (string.Equals(_src, path, StringComparison.OrdinalIgnoreCase) && !IsAudio(path)) { _projPath = null; _savedJson = null; _baselinePending = true; UpdateTitle(); }
    }

    async Task OpenFileAsync(string path, string musicToo = null)
    {
        if (!await EnsureFfmpeg(true)) return;
        if (IsAudio(path))
        {
            if (_loaded) SetMp3(path);
            else Toast(Loc.T("main.toast.open_video_first_music"));
            return;
        }
        Pause();
        BusyShow(Loc.T("main.busy.reading_video"), indeterminate: true);
        MediaInfo info;
        try { info = await FF.Probe(path); }
        catch (Exception ex) { BusyHide(); await Ask(Loc.T("main.err.video_open"), ex.Message, Loc.T("common.ok"), null); return; }

        _bgCts?.Cancel();
        _bgCts = new CancellationTokenSource();
        _undoMute++;
        try
        {
            _loaded = false;
            _src = path; _info = info;
            ResetClips(path, info);
            if (_fc != FcKind.None) EndFrameCrop(false);
            if (_cropEdit) EndCropEdit();
            // new project: drop the previous project's layers, music, look, effect, tools and subtitles
            // (when opening a project, OpenProject rewrites them from the file afterwards)
            ResetProjectState();
            if (_pendingSub != null) { var ps = _pendingSub; _pendingSub = null; ImportSubs(ps); }
            _segs = new() { new Seg(0, info.Duration) };
            _sel = -1; _in = _out = null;
            _pos = 0;
        }
        finally { _undoMute--; }
        ClearUndo();

        TL.Duration = info.Duration; TL.Fps = info.Fps;
        TL.Thumbs = null; TL.Peaks = null; TL.Loading = true; TL.Playhead = 0;
        _fitMode = true; TL.Fit();
        UpdateTitle();
        // the first clip's file info is not shown above the preview (UX round 1: misleading and took space); it is in the project button's tooltip
        InfoChip.Text = (info.HasVideo ? $"{info.Width}×{info.Height}  ·  {info.Fps:0.##} fps  ·  {info.VCodec.ToUpperInvariant()}" : Loc.T("main.info.audio_only"))
                        + (info.HasAudio ? $"  ·  {info.ACodec.ToUpperInvariant()}" : "  ·  " + Loc.T("main.info.silent")) + $"  ·  {TimeFmt.Size(info.Size)}";
        InfoChip.Visibility = Visibility.Collapsed;
        PMp3Off.SetRange(-30, Math.Max(10, Math.Ceiling(info.Duration)));

        // what Windows can decode without extra codecs; the rest (HEVC, AV1, ProRes…) plays from a GPU preview copy
        string[] direct = { "h264", "mpeg4", "msmpeg4v2", "msmpeg4v3", "wmv1", "wmv2", "wmv3", "vc1", "mjpeg", "vp9", "h263" };
        OpenPlayer(path);

        var ct = _bgCts.Token;
        _ = LoadThumbs(path, info, ct);
        _ = LoadPeaks(path, info, ct);
        if (musicToo != null) SetMp3(musicToo);
        RefreshAll();
    }


    void OpenPlayer(string p)
    {
        _play = p;
        Player.GainOffset = CurOff;
        Player.Open(p, _info);
    }

    void Player_MediaOpened()
    {
        if (_switchPending > 0) { _switchPending--; return; }   // clip switch while joining
        BusyHide();
        DropZone.Visibility = Visibility.Collapsed;
        int w = Player.NaturalVideoWidth, h = Player.NaturalVideoHeight;
        if (w <= 0 || h <= 0) { w = 1280; h = 720; }
        if (_info.Width > 0 && _info.Height > 0) { w = _info.Width; h = _info.Height; }
        VideoHost.Width = w; VideoHost.Height = h;
        _framePending = false; ApplyClipFrame(true);
        _loaded = true;
        Player.SetEffect(_fxKey, _fxK);
        Seek(_resumeAt > 0 ? _resumeAt : 0);
        _resumeAt = -1;
        ApplyLook();
        RefreshAll();
        if (_resumePlay) { _resumePlay = false; Play(); }
        if (_baselinePending) { _baselinePending = false; _savedJson = StateJson(); }   // the opened state counts as "saved"
        if (_pendingAppend != null) { var pa = _pendingAppend; _pendingAppend = null; _ = AppendOnOpen(pa); }
        _ = RefreshFxThumbsLater();
    }

    /// When several videos are opened together, adds the rest: part of opening, not an undo step
    async Task AppendOnOpen(List<string> paths)
    {
        _undoMute++;
        try { await AppendClips(paths); }
        finally { _undoMute--; }
        ClearUndo();
    }

    async Task RefreshFxThumbsLater()
    {
        await Task.Delay(1500);   // let the first frame and preview settle
        await RefreshFxThumbs();
    }

    async Task PlayerFailed(string msg)
    {
        BusyHide();
        await Ask(Loc.T("main.err.preview_open"), msg ?? Loc.T("main.err.unknown"), Loc.T("common.ok"), null);
    }

    async Task MakeProxyAndPlay(string msg = null)
    {
        var ct = _bgCts?.Token ?? CancellationToken.None;
        BusyShow(msg ?? Loc.T("main.busy.proxy"), indeterminate: false);
        try
        {
            var prog = new Progress<(double f, double sp)>(v => BusyBar.Value = v.f * 100);
            var proxy = await FF.MakeProxy(_src, Dur, prog, ct, _info);
            if (ct.IsCancellationRequested) return;
            OpenPlayer(proxy);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { BusyHide(); await Ask(Loc.T("main.err.preview_prepare"), ex.Message, Loc.T("common.ok"), null); }
    }

    async Task LoadThumbs(string path, MediaInfo info, CancellationToken ct)
    {
        if (!info.HasVideo) { TL.Loading = false; return; }
        try
        {
            var (imgs, interval) = await Task.Run(() => FF.Thumbs(path, info.Duration, ct), ct);
            if (ct.IsCancellationRequested || imgs.Count == 0) return;
            TL.Thumbs = imgs; TL.ThumbInterval = interval;
            var c0 = _clips.FirstOrDefault(c => c.Path == path);
            if (c0 != null) { c0.Thumbs = imgs; c0.ThumbInterval = interval; }
            if (MultiClip) ComposeClipStrip();
            TL.ThumbAspect = imgs[0].PixelHeight > 0 ? (double)imgs[0].PixelWidth / imgs[0].PixelHeight : 16.0 / 9;
            TL.Refresh();
        }
        catch { }
    }

    async Task LoadPeaks(string path, MediaInfo info, CancellationToken ct)
    {
        if (!info.HasAudio) { TL.Loading = false; TL.Refresh(); return; }
        try
        {
            var peaks = await Task.Run(() => FF.Peaks(path, 100, ct), ct);
            if (ct.IsCancellationRequested) return;
            TL.Peaks = peaks; TL.PeaksPerSec = 100; TL.PeakNorm = 0.9 / Math.Max(0.05, peaks.Length > 0 ? peaks.Max() : 1); TL.Loading = false;
            var c0 = _clips.FirstOrDefault(c => c.Path == path);
            if (c0 != null) c0.Peaks = peaks;
            if (MultiClip) ComposeClipStrip();
            TL.Refresh();
        }
        catch { }
    }

    // ================================================================ music
    /// quiet: undo / project open (no toast)
    void SetMp3(string p, bool quiet = false)
    {
        PushUndo(Loc.T(_mp3Path == null ? "main.undo.music_added" : "main.undo.music_changed"));
        if (!string.Equals(_mp3Path, p, StringComparison.OrdinalIgnoreCase)) _mp3In = _mp3Len = 0;   // a new song doesn't inherit the old one's trim
        _mp3Path = p; _mp3On = false; _mp3Dur = 0;
        _ = OpenMusicPlayer(p);
        Mp3Name.Text = Path.GetFileName(p);
        Mp3Name.Foreground = (Brush)FindResource("Text");
        BtnMp3.Content = Loc.T("main.music.change");
        BtnMp3Remove.Visibility = Visibility.Visible;
        Mp3Panel.Visibility = Visibility.Visible;
        UpdateMusicBar();
        UpdateExportNote();
        SyncMediaUsage();
        if (_libTab == "audio") RebuildAudioList();
        if (!quiet) Toast(Loc.F("main.toast.music_added", Path.GetFileName(p)));
    }

    void RemoveMp3()
    {
        PushUndo(Loc.T("main.undo.music_removed"));
        _mp3.Close();
        _mp3Path = null; _mp3On = false; _mp3In = _mp3Len = 0; _mp3FadeIn = _mp3FadeOut = 0;
        Mp3Name.Text = Loc.T("main.music.none");
        Mp3Name.Foreground = (Brush)FindResource("TextDim");
        BtnMp3.Content = Loc.T("main.music.add");
        BtnMp3Remove.Visibility = Visibility.Collapsed;
        Mp3Panel.Visibility = Visibility.Collapsed;
        UpdateMusicBar();
        UpdateExportNote();
        if (_libTab == "audio") RebuildAudioList();
    }

    /// Music strip and beat marks (both in output time: up to date after cuts / speed / music offset)
    void UpdateMusicBar()
    {
        UpdateBeatMarks();
        if (_mp3Path == null || _segs.Count == 0) { TL.MusicName = null; TL.Refresh(); return; }
        double total = SegOps.OutTotal(_segs, _g);
        PMp3Off.SetRange(-30, Math.Max(10, Math.Ceiling(total)));   // start slider spans the whole edit (not just the first clip)
        double off = PMp3Off.Value;
        bool loop = ChkMp3Loop.IsChecked == true;
        double oa = MusicClip.Start(off);
        double ob = MusicClip.End(off, _mp3In, _mp3Len, _mp3Dur, loop, total);
        TL.MusicName = Path.GetFileName(_mp3Path) + (_mp3In > 0.005 || _mp3Len > 0.005 ? "  · " + Loc.T("main.music.trimmed") : "");
        TL.MusicOffset = off;
        TL.MusicIn = _mp3In; TL.MusicSongDur = _mp3Dur; TL.MusicVol = PMp3Vol.Value;
        TL.MusicPeaks = MusicPeaksFor(_mp3Path); TL.MusicPeakNorm = _musicPeakNorm;
        TL.MusicA = oa;
        TL.MusicB = ob > oa ? ob : -1;
        // edge trim limits (nle-21): the head extends back to the song's start; the tail to the song's end (to the video's end when looping)
        TL.MusicMinA = Math.Max(0, off - _mp3In);
        TL.MusicMaxB = loop || _mp3Dur <= 0 ? total : Math.Min(total, off - _mp3In + _mp3Dur);
        TL.Refresh();
    }

    // ================================================================ playback
    void Tick(object s, EventArgs e)
    {
        if (!_loaded) return;
        Player.Update();
        double t = DateTime.UtcNow < _seekUntil ? _seekT : Player.Position.TotalSeconds + CurOff;
        if (_playing) t = ClipBoundary(t);
        if (_playing) t = HandlePlayback(t);
        if (Math.Abs(t - _pos) > 1e-4 || _playing)
        {
            _pos = t;
            TL.Playhead = t;
            TLO.InvalidateVisual();
            TimeCur.Text = TimeFmt.Fmt(SrcToOut(t));
            if (_playing) FollowPlayhead();
        }
        UpdateFadeAndAudio(t);
        UpdateTransitionPreview(t);
        UpdateOverlays();   // DD1: even without layers (the selected clip's preview frame)
        UpdateTlInlineIfMoved();   // DD2: with no selection Speed / Volume apply to the part under the playhead; on a layer Split / Freeze follow the playhead
        UpdateVideoLayers();
        if (_subs.Count > 0 || !string.IsNullOrEmpty(_subShownKey)) UpdateSubs();
    }

    /// The Windows player hangs on the first frame for some files: detect it and switch to the preview copy
    void CheckStall()
    {
        if (!_playing || DateTime.UtcNow < _seekUntil || _play != _src) { _stallPos = -1; return; }
        double raw = Player.Position.TotalSeconds;
        if (_stallPos < 0 || Math.Abs(raw - _stallPos) > 0.005) { _stallPos = raw; _stallSince = DateTime.UtcNow; return; }
        if ((DateTime.UtcNow - _stallSince).TotalSeconds > 1.5 && raw < Dur - 0.5)
        {
            _stallPos = -1;
            _resumeAt = _pos; _resumePlay = true;
            Pause();
            _ = MakeProxyAndPlay(Loc.T("main.busy.stall"));
        }
    }

    double HandlePlayback(double t)
    {
        if (DateTime.UtcNow < _seekUntil) return t;
        var mode = Loop;
        if (mode == LoopMode.Transition && HasIO)
        {
            double a = Math.Max(0, IoA - 2), b = Math.Min(Dur, IoB + 2);
            if (_phase == 0 && t >= IoA) { _phase = 1; return SeekR(IoB); }
            if (_phase == 1 && (t >= b - 0.03 || t < IoB - 0.5)) { _phase = 0; return SeekR(a); }
            return t;
        }
        if (mode == LoopMode.Range)
        {
            var r = LoopRange();
            if (r != null)
            {
                if (t >= r.Value.b - 0.03 || t < r.Value.a - 0.3) return SeekR(r.Value.a);
                return t;
            }
        }
        if (_segs.Count == 0) { Pause(); return t; }
        if (SegOps.IndexAt(_segs, t) < 0)
        {
            var nx = _segs.FirstOrDefault(sg => sg.Start >= t - 0.001);
            if (nx != null) return SeekR(nx.Start);
            if (mode == LoopMode.Range) return SeekR(_segs[0].Start);
            Pause();
            return SeekR(_segs[^1].End - FrameT);
        }
        return t;
    }

    double SeekR(double t) { Seek(t); return _seekT; }

    (double a, double b)? LoopRange()
    {
        if (HasIO) return (IoA, IoB);
        if (_sel >= 0 && _sel < _segs.Count) return (_segs[_sel].Start, _segs[_sel].End);
        return null;
    }

    void Seek(double t)
    {
        if (!_loaded) return;
        t = Math.Clamp(t, 0, Math.Max(0, Dur - 0.001));
        if (MultiClip)
        {
            int ci = ClipAt(t);
            if (ci != _curClip) { SwitchClip(ci); Player.Position = TimeSpan.FromSeconds(t - CurOff); if (_playing) Player.Play(); }
            else Player.Position = TimeSpan.FromSeconds(t - CurOff);
        }
        else Player.Position = TimeSpan.FromSeconds(t);
        _seekT = t;
        _seekUntil = DateTime.UtcNow.AddMilliseconds(120);
        _pos = t;
        TL.Playhead = t;
        TLO.InvalidateVisual();
        TimeCur.Text = TimeFmt.Fmt(SrcToOut(t));   // the counter shows the finished video's second (same clock as layers and ruler)
    }

    void Step(double d) { if (_playing) Pause(); Seek(_pos + d); }

    void TogglePlay() { if (_playing) Pause(); else Play(); }

    void Play()
    {
        if (!_loaded) return;
        var mode = Loop;
        if (mode == LoopMode.Transition && HasIO) { _phase = 0; Seek(Math.Max(0, IoA - 2)); }
        else if (mode == LoopMode.Range && LoopRange() is { } r && (_pos < r.a - 0.01 || _pos >= r.b - 0.05)) Seek(r.a);
        else if (_segs.Count > 0 && _pos >= _segs[^1].End - 0.06) Seek(_segs[0].Start);
        Player.Play();
        _playing = true;
        _stallPos = -1;
        PlayIcon.Text = "";
    }

    void Pause()
    {
        if (_loaded) Player.Pause();
        if (_mp3On) { _mp3.Pause(); _mp3On = false; }
        _playing = false;
        if (_shuttle != 1) { _shuttle = 1; ApplyCurLook(true); }
        PlayIcon.Text = "";
    }

    void FollowPlayhead()
    {
        double vs = TL.ViewSec, v = TL.ViewOf(_pos);
        if (v > TL.Scroll + vs * 0.97 || v < TL.Scroll)
        {
            TL.Scroll = v - vs * 0.05;
            TL.ClampView(); TL.Refresh(); SyncScroll();
        }
    }

    double _lastVol = -1, _fadeMul = 1;
    void UpdateFadeAndAudio(double t)
    {
        ApplyCurLook();
        double o = SegOps.OutTime(_segs, t, _g), tot = SegOps.OutTotal(_segs, _g);
        double op = 0, fi = PFadeIn.Value, fo = PFadeOut.Value;
        if (fi > 0) op = Math.Max(op, 1 - Math.Clamp(o / fi, 0, 1));
        if (fo > 0) op = Math.Max(op, 1 - Math.Clamp((tot - o) / fo, 0, 1));
        if (Math.Abs(FadeOverlay.Opacity - op) > 0.002) FadeOverlay.Opacity = op;
        _fadeMul = 1 - op;   // video layer audio is faded too (tracks-8; like afade in export)

        // live up to 300% (FFPlayer.Volume sample scaling + clipping): the stream doesn't restart
        // IP5: part volume, mute, edge smoothing and fades by each sample's own time (GainMap, AudioUI.cs); Volume is only the V1 speaker
        UpdateAudioMaps();
        double vol = ChkMute.IsChecked == true ? 0 : 1;
        if (Math.Abs(vol - _lastVol) > 0.002) { Player.Volume = vol; _lastVol = vol; }

        if (_mp3Path == null) return;
        double off = PMp3Off.Value;
        double m = MusicClip.SongAt(o, off, _mp3In);
        bool loop = ChkMp3Loop.IsChecked == true && _mp3Dur > 0;
        bool inClip = o >= MusicClip.Start(off) - 1e-6 && (_mp3Len <= 0 || o < off + _mp3Len);   // trimmed music (nle-21)
        bool should = _playing && inClip && m >= 0 && (loop || _mp3Dur <= 0 || m < _mp3Dur);
        if (loop) m %= _mp3Dur;
        _mp3.GainOffset = o - m;   // music file second → output second (fade / duck map)
        double mv = MusicMuted ? 0 : Math.Clamp(PMp3Vol.Value, 0, FFPlayer.MaxVolume);   // audible up to 300%; music track muted (track header)
        if (Math.Abs(_mp3.Volume - mv) > 1e-4) _mp3.Volume = mv;
        if (should)
        {
            if (!_mp3On || !_mp3.Playing) { _mp3.Position = TimeSpan.FromSeconds(m); _mp3.Play(); _mp3On = true; _mp3SeekAt = DateTime.UtcNow; }
            // drift check only while the clock runs (don't keep re-seeking during start-up latency)
            else if (_mp3.ClockRunning && (DateTime.UtcNow - _mp3SeekAt).TotalSeconds > 0.8 && Math.Abs(_mp3.Position.TotalSeconds - m) > 0.3)
            { _mp3.Position = TimeSpan.FromSeconds(m); _mp3SeekAt = DateTime.UtcNow; }
        }
        else if (_mp3On) { _mp3.Pause(); _mp3On = false; }
        _mp3.Update();
    }
    DateTime _mp3SeekAt;

    /// Project (whole video) slider: writes to _g. what: the full undo label (e.g. "Video volume", main.undo.video_*).
    /// The scope radio is gone (UI2): clip-specific values use their own sliders on the inspector's Clip page (InspectorUI.cs).
    void BindLook(ParamRow p, string what, Action<Look, double> setG)
    {
        UndoParam(p, () => what, () => (p, -1));
        p.ValueChanged += v => { setG(_g, v); ApplyLook(); };
    }

    /// Loads the whole video's (_g) values into the project sliders (open, undo, reset)
    void LoadProjectLook()
    {
        PBright.Value = _g.Bright; PContrast.Value = _g.Contrast; PSat.Value = _g.Sat; PGamma.Value = _g.Gamma;
        PSpeed.Value = _g.Speed; PVol.Value = _g.Volume;
        ApplyLook();
    }

    /// The part at the playhead (else the selected part; else null)
    Seg CurSeg()
    {
        int i = SegOps.IndexAt(_segs, _pos);
        if (i < 0 && _selKind == SelKind.Seg && _sel >= 0 && _sel < _segs.Count) i = _sel;
        return i >= 0 ? _segs[i] : null;
    }

    /// Effective look of the part at the playhead (the selected part's if the playhead is outside any part)
    Look CurLook()
    {
        int i = SegOps.IndexAt(_segs, _pos);
        if (i < 0 && _selKind == SelKind.Seg && _sel >= 0 && _sel < _segs.Count) i = _sel;
        return i >= 0 ? _segs[i].Eff(_g) : _g;
    }

    void ApplyCurLook(bool force = false)
    {
        ApplyClipFrame();   // UX round 2: placement of the clip / part on the canvas (no-op if the signature didn't change)
        if (_loaded) Player.PitchShift = CurSeg()?.PitchShift == true;
        var l = CurLook();
        if (!force && l.Same(_lastEff)) return;
        _lastEff = l;
        // volume above 100% is audible in preview too (nle-9): since IP4 FFPlayer.Volume 0–3 is live (UpdateFadeAndAudio), Gain is always 1
        _lastVol = -1;
        if (_fx != null)
        {
            _fx.Brightness = l.Bright; _fx.Contrast = l.Contrast;
            _fx.Saturation = l.Sat; _fx.Gamma = l.Gamma;
            // the shader recovers eq's YUV with the player's matrix (of the clip playing now)
            var ci = MultiClip && _curClip >= 0 && _curClip < _clips.Count ? _clips[_curClip].Info : _info;
            _fx.SetMatrix(FFPlayer.MatrixOf(ci));
        }
        if (_loaded) Player.SpeedRatio = l.Speed * _shuttle;   // fast playback with J / K / L (0.1–10)
        _mp3.SpeedRatio = _shuttle;
    }

    void ApplyLook()
    {
        ApplyCurLook(true);
        var tg = new TransformGroup();
        tg.Children.Add(new ScaleTransform(ChkFlipH.IsChecked == true ? -1 : 1, ChkFlipV.IsChecked == true ? -1 : 1));
        tg.Children.Add(new RotateTransform(_rot));
        VideoHost.LayoutTransform = tg;
        ApplyCropLayout();
        RotText.Text = _rot + "°";
        TL.WaveMuted = TL.MainMuted = ChkMute.IsChecked == true;   // V1 speaker
        // if speed changed, linked layers move with the content
        if (SyncLayerLinks()) { UpdateLayerBarTimes(); RefreshLayerRows(); UpdateEditorFields(); UpdateOverlays(); }
        UpdateMusicBar();
        UpdateOutDur();
        TimeTot.Text = " / " + TimeFmt.Fmt(OutTotal);
        FitOrClampView();
        TL.Refresh();
        UpdateExportNote();
    }

    /// When the output duration changes: refit in fit mode, otherwise clamp the scroll
    void FitOrClampView()
    {
        if (_fitMode) { if (Math.Abs(TL.Pps - TL.FitPps) > 1e-9 || TL.Scroll != 0) TL.Fit(); }
        else { TL.ClampView(); SyncScroll(); }
    }

    // ================================================================ cut operations (undo: Undo.cs)

    void SetIn(double t)
    {
        if (!_loaded) return;
        _in = t;
        if (_out.HasValue && _out <= _in) _out = null;
        RefreshAll();
    }

    void SetOut(double t)
    {
        if (!_loaded) return;
        _out = t;
        if (_in.HasValue && _in >= _out) _in = null;
        RefreshAll();
    }

    void CommitIO()
    {
        if (!_loaded) return;
        // boxes use the timeline's clock (in output view, the finished video's second)
        bool Diff(double v, double? cur) => !cur.HasValue || Math.Abs(v - TL.ViewOf(cur.Value)) > 0.005;   // a rounded display doesn't count as a change
        double? ni = _in, no = _out;
        if (string.IsNullOrWhiteSpace(TbIn.Text)) ni = null;
        else if (TimeFmt.TryParse(TbIn.Text, out var a) && Diff(a, _in)) ni = Math.Clamp(TL.SrcOfView(a), 0, Dur);
        if (string.IsNullOrWhiteSpace(TbOut.Text)) no = null;
        else if (TimeFmt.TryParse(TbOut.Text, out var b) && Diff(b, _out)) no = Math.Clamp(TL.SrcOfView(b), 0, Dur);
        if (ni.HasValue && no.HasValue && no < ni) (ni, no) = (no, ni);
        if (ni != _in || no != _out)
        {
            _in = ni; _out = no;
            if (_in.HasValue && !_playing) Seek(_in.Value);
        }
        RefreshAll();
    }

    void KeepRange()
    {
        if (!_loaded) return;
        if (!HasIO) { Toast(Loc.T("main.toast.need_io")); return; }
        if (MainLocked) { Toast(Loc.T("main.toast.v1_locked")); return; }
        PushUndo(Loc.T("main.undo.cut_outside"));
        _segs = SegOps.Keep(_segs, IoA, IoB);
        _sel = -1;
        double a = IoA;
        _in = _out = null;
        RefreshAll();
        Seek(a);
        Toast(Loc.T("main.toast.kept_range"));
    }

    void RemoveRange()
    {
        if (!_loaded) return;
        if (!HasIO) { Toast(Loc.T("main.toast.need_io")); return; }
        if (MainLocked) { Toast(Loc.T("main.toast.v1_locked")); return; }
        PushUndo(Loc.T("main.undo.range_cut"));
        _segs = SegOps.Remove(_segs, IoA, IoB);
        _sel = -1;
        double a = IoA;
        _in = _out = null;
        RefreshAll();
        Seek(Math.Max(0, a - 1.5));
        Toast(Loc.T("main.toast.range_cut"));
    }

    void Split(double t)
    {
        if (!_loaded) return;
        if (MainLocked) { Toast(Loc.T("main.toast.v1_locked_split")); return; }
        // try on a copy first: if it can't be split, record no undo step
        if (!SegOps.Split(SegOps.Clone(_segs), t, FrameT, out _)) { Toast(Loc.T("main.toast.cannot_split")); return; }
        PushUndo(Loc.T("main.undo.seg_split"));
        SegOps.Split(_segs, t, FrameT, out int right);
        _sel = right;
        RefreshAll();
        Toast(Loc.T("main.toast.split_done"));
    }

    /// Deletes the selected main-track parts. Deletes nothing without a selection (nle-4: used to delete the part at the playhead).
    void DeleteSelected()
    {
        if (!_loaded) return;
        if (_sel < 0 || _sel >= _segs.Count) { Toast(Loc.T("main.toast.select_seg_delete")); return; }
        DeleteSegs(_selSegs.Count > 0 ? _selSegs.ToList() : new List<int> { _sel });
    }

    void ShowTimelineMenu(double t) => ShowTimelineMenu(t, -1);

    /// Timeline menu (nle-12). idx >= 0: menu of a main-track part (the right-clicked part is selected; with a multi-selection
    /// speed / volume / delete apply to all). idx < 0: ruler or empty space (split, range, paste, clip).
    void ShowTimelineMenu(double t, int idx)
    {
        var m = new ContextMenu { PlacementTarget = TL, Placement = PlacementMode.MousePoint };
        MenuItem It(string h, string g, Action a, bool en = true) => MI(m, h, g, a, en);
        bool locked = MainLocked;
        if (idx >= 0 && idx < _segs.Count)
        {
            var segs = _selKind == SelKind.Seg && _selSegs.Contains(idx) ? SelectedSegs() : new List<int> { idx };
            bool multi = segs.Count > 1;
            m.Items.Add(new MenuItem { Header = multi ? Loc.F("main.menu.segs_selected", segs.Count) : Loc.F("main.menu.seg_n", idx + 1) + (locked ? " · " + Loc.T("main.menu.v1_locked") : ""), IsEnabled = false });
            It(Loc.T("main.split_here"), KeyOf("split"), () => { Seek(t); Split(t); }, !locked);
            It(multi ? Loc.F("main.menu.delete_n", segs.Count) : Loc.T("main.menu.delete_ripple"), KeyOf("delete"), () => DeleteSegs(segs), !locked);
            var lift = It(Loc.T("main.menu.lift"), KeyOf("lift"), () => Toast(LiftNote), false);
            lift.ToolTip = LiftNote; ToolTipService.SetShowOnDisabled(lift, true);
            m.Items.Add(new Separator());
            AddSegSpeedItems(m, segs, idx);
            AddSegAudioItems(m, segs);
            AddSegmentTools(m, idx);   // speed ramp, reverse
            m.Items.Add(new Separator());
            It(Loc.T("main.menu.copy"), KeyOf("copy"), CopySelection);
            It(Loc.T("main.menu.lift_to_layer"), "", () => LiftSegToLayer(idx), !locked && !multi && _segs.Count > 1);
            if (_clipboard != null) It(Loc.T(_clipboard.Layers != null ? "main.menu.paste_layer" : "main.menu.paste_upper"), KeyOf("paste"), () => PasteClipboard(null, -1));
            if (_clipboard?.SegLook != null) It(Loc.T(multi ? "main.menu.paste_look_sel" : "main.menu.paste_look"), "", () => PasteSegLook(segs), !locked);
            It(Loc.T("main.menu.loop_seg"), "", () => { _in = _out = null; SelectSegs(new[] { idx }, idx); TglLoop.IsChecked = true; RefreshAll(); Seek(_segs[idx].Start); Play(); });
            It(Loc.T("main.menu.open_seg_panel"), "", () => OpenSegPanel(idx));
        }
        else
        {
            It(Loc.T("main.menu.split_main"), KeyOf("split"), () => { Seek(t); Split(t); }, !locked);
            if (_clipboard != null) It(Loc.T("main.menu.paste_here"), KeyOf("paste"), () => PasteClipboard(SrcToOut(t), -1));
        }
        m.Items.Add(new Separator());
        It(Loc.T("main.menu.set_in"), KeyOf("in"), () => SetIn(t));
        It(Loc.T("main.menu.set_out"), KeyOf("out"), () => SetOut(t));
        It(Loc.T("main.menu.clear_range"), "Esc", () => { _in = _out = null; RefreshAll(); }, _in.HasValue || _out.HasValue);
        It(Loc.T("main.range.keep_only"), KeyOf("keep"), KeepRange, HasIO && !locked);
        It(Loc.T("main.menu.delete_range_ripple"), KeyOf("remove"), RemoveRange, HasIO && !locked);
        if (MultiClip)
        {
            // joining: move this clip, pick its transitions
            int ci = ClipAt(t);
            m.Items.Add(new Separator());
            It(Loc.F("main.menu.clip_earlier", ci + 1), "", () => MoveClip(ci, -1), ci > 0 && !locked);
            It(Loc.F("main.menu.clip_later", ci + 1), "", () => MoveClip(ci, 1), ci < _clips.Count - 1 && !locked);
            // UX round 2: a single transition gallery (the library's Transitions tab)
            It(Loc.T("main.menu.trans_in"), "", () => ShowTransitionsFor(ci), ci > 0);
            It(Loc.T("main.menu.trans_out"), "", () => ShowTransitionsFor(ci + 1), ci < _clips.Count - 1);
            It(Loc.F("main.menu.clip_remove", ci + 1), "", () => RemoveClip(ci), !locked);
        }
        m.Items.Add(new Separator());
        AddUndoMenuItems(m, false);
        OpenMenu(m);
    }

    // ================================================================ UI refresh
    /// lightTimeline: while dragging (part edge, range) only the timeline, layer bars and durations;
    /// heavy refreshes like the part list, layer list and export note happen when the drag ends (TL.EditEnd)
    void RefreshAll(bool lightTimeline = false)
    {
        CheckTimelineFloor();   // DD fix 1: when the subtitle row appears, the timeline makes room for it in a small window
        if (_sel >= _segs.Count) _sel = -1;
        SyncSegSelection();   // single selection model: if _sel changed directly, the part selection becomes active
        TL.Segs = _segs; TL.Selected = _sel; TL.In = _in; TL.Out = _out;
        // if the edit's timing changed, linked layers shift with the content (cut, trim, speed, clip order)
        bool moved = SyncLayerLinks();
        TL.Refresh();
        TimeTot.Text = " / " + TimeFmt.Fmt(OutTotal);
        TimeCur.Text = TimeFmt.Fmt(SrcToOut(_pos));
        if (!TbIn.IsKeyboardFocused) TbIn.Text = _in.HasValue ? TimeFmt.Fmt(TL.ViewOf(_in.Value)) : "";
        if (!TbOut.IsKeyboardFocused) TbOut.Text = _out.HasValue ? TimeFmt.Fmt(TL.ViewOf(_out.Value)) : "";
        RangeLen.Text = HasIO ? Loc.F("main.range.length", TimeFmt.Fmt(SrcToOut(IoB) - SrcToOut(IoA))) : Loc.T("main.range.none");
        RangeLen.ToolTip = HasIO ? null : Loc.T("main.range.hint");
        RangeLen.Foreground = (Brush)FindResource(HasIO ? "Io" : "TextDim");
        RangeTools.Visibility = _in.HasValue || _out.HasValue ? Visibility.Visible : Visibility.Collapsed;   // range tools only while there is a range
        if (lightTimeline)
        {
            if (moved) { UpdateLayerBarTimes(); UpdateOverlays(); }
            UpdateOutDur();
            UpdateMusicBar();
            return;
        }
        foreach (var b in new Button[] { BtnKeep, BtnRemove, BtnTlKeep, BtnTlRemove }) b.IsEnabled = _loaded && HasIO;
        foreach (var b in new Button[] { BtnSplit, BtnTlSplit, BtnDelSeg, BtnTlDel, BtnReset, BtnAspect }) b.IsEnabled = _loaded;
        UpdateTlInline();   // DD2: inline Speed / Volume and Reverse / Freeze / Crop / Split buttons follow the selection
        BtnExportTop.IsEnabled = _loaded && _segs.Count > 0;
        UpdateUndoButtons();
        UpdateOutDur();
        UpdateMusicBar();
        RebuildSegList();
        RefreshLayerBars();
        if (moved || Math.Abs(_rowsTot - OutTotal) > 1e-9) RefreshLayerRows();   // times / "outside the video" marks
        if (moved) { UpdateEditorFields(); UpdateOverlays(); }
        UpdateExportNote();
        SyncInspector();   // right panel follows the selection (UI2)
        FitOrClampView();
        NoteLinkedLayers();
    }

    void UpdateOutDur()
    {
        if (!_loaded && _info == null) { OutDurText.Text = ""; return; }
        double tot = SegOps.OutTotal(_segs, _g);
        OutDurText.Text = _tlLevel >= 1 ? TimeFmt.Fmt(tot) : Loc.F("main.outdur", _segs.Count, TimeFmt.Fmt(tot));   // DD2: only the duration on a narrow toolbar
        OutDurText.ToolTip = Loc.F("main.outdur_tip", _segs.Count, TimeFmt.Fmt(tot));
    }

    void RebuildSegList()
    {
        SegList.Children.Clear();
        SegHeader.Text = Loc.F("main.seg.header_count", _segs.Count);
        var bg2 = (Brush)FindResource("Bg2"); var acc = (Brush)FindResource("Accent"); var soft = (Brush)FindResource("AccentSoft");
        var dim = (Brush)FindResource("TextDim"); var faint = (Brush)FindResource("TextFaint");
        int max = Math.Min(_segs.Count, 150);
        for (int i = 0; i < max; i++)
        {
            int idx = i;
            var sg = _segs[i];
            bool sel = i == _sel || _selSegs.Contains(i);
            var row = new Border
            {
                CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 5, 4, 5), Margin = new Thickness(0, 0, 0, 4),
                Background = sel ? soft : bg2, BorderBrush = sel ? acc : Brushes.Transparent, BorderThickness = new Thickness(1), Cursor = PressCursor,
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            var num = new TextBlock { Text = "#" + (i + 1), Foreground = sel ? Brushes.White : dim, FontWeight = FontWeights.SemiBold, FontSize = Fs(11.5), VerticalAlignment = VerticalAlignment.Center };
            var tbS = MiniBox(TimeFmt.Fmt(sg.Start), v => EditSeg(idx, v, true));
            var arrow = new TextBlock { Text = "→", Foreground = faint, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var tbE = MiniBox(TimeFmt.Fmt(sg.End), v => EditSeg(idx, v, false));
            var len = new TextBlock { Text = Loc.F("main.seg.len", sg.Len) + (sg.HasOverride ? "  ✦" : ""), ToolTip = sg.HasOverride ? Loc.T("main.seg.override_tip") : null, Foreground = faint, FontSize = Fs(11), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var del = new Button { Style = (Style)FindResource("IconButton"), Content = "", FontSize = Fs(10), Width = Hit(24), Height = Hit(24), ToolTip = Loc.T("main.seg.delete") };
            del.Click += (s, e) => DeleteSegs(new List<int> { idx });
            Grid.SetColumn(tbS, 1); Grid.SetColumn(arrow, 2); Grid.SetColumn(tbE, 3); Grid.SetColumn(len, 4); Grid.SetColumn(del, 5);
            g.Children.Add(num); g.Children.Add(tbS); g.Children.Add(arrow); g.Children.Add(tbE); g.Children.Add(len); g.Children.Add(del);
            row.Child = g;
            row.MouseLeftButtonDown += (s, e) =>
            {
                if (e.OriginalSource is DependencyObject d && FindParent<TextBox>(d) != null) return;
                if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) { SegClicked(idx, Keyboard.Modifiers); return; }   // multi-selection
                SelectSegs(new[] { idx }, idx); if (_playing) Pause(); Seek(_segs[idx].Start);
            };
            SegList.Children.Add(row);
        }
        if (_segs.Count > max)
            SegList.Children.Add(new TextBlock { Text = Loc.F("main.seg.more", _segs.Count - max), Foreground = faint, FontSize = Fs(11.5), Margin = new Thickness(4, 2, 0, 0) });
        if (_segs.Count == 0 && _loaded)
            SegList.Children.Add(new TextBlock { Text = Loc.T("main.seg.none_left"), Foreground = faint, FontSize = Fs(11.5), TextWrapping = TextWrapping.Wrap });
    }

    static T FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        while (d != null) { if (d is T t) return t; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d); }
        return null;
    }

    TextBox MiniBox(string text, Action<double> commit)
    {
        var tb = new TextBox { Text = text, Height = Hit(24), FontSize = Fs(11.5), Padding = new Thickness(4, 0, 4, 0) };
        void Do()
        {
            if (TimeFmt.TryParse(tb.Text, out var v)) commit(v);
            else tb.Text = text;
        }
        tb.KeyDown += (s, e) => { if (e.Key == Key.Enter) { Do(); Keyboard.ClearFocus(); } else if (e.Key == Key.Escape) { tb.Text = text; Keyboard.ClearFocus(); } };
        tb.LostKeyboardFocus += (s, e) => Do();
        return tb;
    }

    void EditSeg(int i, double v, bool start)
    {
        if (i >= _segs.Count) return;
        var s = _segs[i];
        double lo = i > 0 ? _segs[i - 1].End : 0, hi = i < _segs.Count - 1 ? _segs[i + 1].Start : Dur;
        double nv = start ? Math.Clamp(v, lo, s.End - FrameT) : Math.Clamp(v, s.Start + FrameT, hi);
        double old = start ? s.Start : s.End;
        if (Math.Abs(nv - old) < 1e-6) { Dispatcher.BeginInvoke(() => RefreshAll()); return; }
        PushUndo(Loc.F(start ? "main.undo.seg_start" : "main.undo.seg_end", i + 1));
        if (start) s.Start = nv; else s.End = nv;
        _sel = i;
        Dispatcher.BeginInvoke(() => { RefreshAll(); Seek(start ? nv : Math.Max(s.Start, nv - FrameT)); });
    }

    void SyncScroll()
    {
        _sync = true;
        double vs = TL.ViewSec;
        TLScroll.Maximum = Math.Max(0, TL.ViewDuration - vs);
        TLScroll.ViewportSize = vs;
        TLScroll.LargeChange = vs * 0.9;
        TLScroll.SmallChange = vs * 0.1;
        TLScroll.Value = TL.Scroll;
        ((FrameworkElement)TLScroll).Visibility = TLScroll.Maximum > 1e-6 ? Visibility.Visible : Visibility.Hidden;
        double min = TL.MinPps, max = TL.MaxPps;
        ZoomSlider.Value = max > min * 1.001 ? Math.Clamp(100 * Math.Log(TL.Pps / min) / Math.Log(max / min), 0, 100) : 0;
        _sync = false;
    }

    // ================================================================ toasts and dialogs
    /// Toast. A pending layer note (layer left in a cut section…) is appended; msg null: the note only.
    /// UX round 2: toasts are short: the first section stays; later " · " sections that are hints (Ctrl+Z, right-click, drag…) are dropped, and if it is
    /// still long only the first section (+ layer note) stays. The full text is in the tooltip and _toastFull.
    static readonly string[] ToastHintBits = Loc.T("main.toast_hint_bits").Split('|', StringSplitOptions.RemoveEmptyEntries);
    string _toastFull;
    static string ShortToast(string msg)
    {
        var parts = msg.Split(" · ");
        if (parts.Length == 1) return msg;
        var keep = new List<string> { parts[0] };
        foreach (var p in parts.Skip(1)) if (!ToastHintBits.Any(h => p.Contains(h, StringComparison.OrdinalIgnoreCase))) keep.Add(p);
        string s = string.Join(" · ", keep);
        return s.Length <= 72 ? s : parts[0];
    }

    void Toast(string msg)
    {
        string note = _linkNote; _linkNote = null;
        if (string.IsNullOrEmpty(msg) && string.IsNullOrEmpty(note)) return;
        _toastFull = string.IsNullOrEmpty(msg) ? note : note == null ? msg : msg + " · " + note;
        msg = string.IsNullOrEmpty(msg) ? ShortToast(note) : ShortToast(msg) + (note != null ? " · " + ShortToast(note) : "");
        ToastText.Text = msg;
        ToastText.ToolTip = _toastFull != msg ? _toastFull : null;
        Toast_Show();
        _toastTimer.Interval = TimeSpan.FromSeconds(msg.Length > 70 ? 3.5 : 2.5);
        _toastTimer.Stop(); _toastTimer.Start();
    }
    void Toast_Show()
    {
        bool was = ToastBox.Visibility == Visibility.Visible;
        ToastBox.Visibility = Visibility.Visible;
        if (was || !SystemParameters.ClientAreaAnimation) return;   // reduce motion: no animation
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        ToastBox.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        ToastSlide.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(-8, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }
    void Toast_Hide() { ToastBox.Visibility = Visibility.Collapsed; }

    void BusyShow(string text, bool indeterminate, CancellationTokenSource cancel = null)
    {
        BusyText.Text = text;
        BusyBar.IsIndeterminate = indeterminate;
        BusyBar.Value = 0;
        _busyCts = cancel;
        BtnBusyCancel.Visibility = cancel != null ? Visibility.Visible : Visibility.Collapsed;
        BtnBusyCancel.IsEnabled = true;
        BusyOverlay.Visibility = Visibility.Visible;
    }
    void BusyHide() { BusyOverlay.Visibility = Visibility.Collapsed; _busyCts = null; BtnBusyCancel.Visibility = Visibility.Collapsed; }
    /// "Cancel" on the busy overlay (cancellable jobs: output preview, AI preview, frame capture)
    CancellationTokenSource _busyCts;
    void BusyCancel() { if (_busyCts == null) return; BtnBusyCancel.IsEnabled = false; BusyText.Text = Loc.T("main.busy.cancelling"); try { _busyCts.Cancel(); } catch { } }

    /// Downloads ffmpeg to the shared folder if missing (FfmpegSetup). block: wait with the busy overlay, show a clear message on failure.
    async Task<bool> EnsureFfmpeg(bool block)
    {
        if (FF.Available) return true;
        void Prog(double p) => Dispatcher.BeginInvoke(() =>
        {
            var t = p >= 0 ? Loc.F("ffmpeg.downloading_pct", Math.Round(p * 100)) : Loc.T("ffmpeg.downloading");
            GpuInfo.Text = t;
            if (block && BusyOverlay.Visibility == Visibility.Visible) { BusyText.Text = t; if (p >= 0) { BusyBar.IsIndeterminate = false; BusyBar.Value = p * 100; } }
        });
        if (block) BusyShow(Loc.T("ffmpeg.downloading"), true);
        else GpuInfo.Text = Loc.T("ffmpeg.downloading");
        bool ok;
        try { ok = await FfmpegSetup.EnsureAsync(Prog); } catch { ok = false; }
        await Dispatcher.InvokeAsync(() => { });
        GpuInfo.Text = ok ? Loc.T("main.gpu_info") : Loc.T("ffmpeg.missing_short");
        if (block) BusyHide();
        if (!ok && block) await Ask(Loc.T("ffmpeg.failed_title"), Loc.T("ffmpeg.failed_text"), Loc.T("common.ok"), null);
        else if (ok && !block) Toast(Loc.T("ffmpeg.ready"));
        return ok;
    }

    /// Yes / no. Esc and "cancel" return false: the "cancel" button must always be the harmless option.
    async Task<bool> Ask(string title, string text, string ok, string cancel, bool noUndo = false) => await AskChoice(title, text, ok, null, cancel, noUndo) == 1;

    /// Three-option question: 1 = ok (Enter), 2 = alt, 0 = cancel (Esc). Button order: cancel · alt · ok.
    /// noUndo: what the ok button does can't be undone (Mac: red button, Return does nothing)
    Task<int> AskChoice(string title, string text, string ok, string alt, string cancel, bool noUndo = false)
    {
#if MAC
        DialogKind(noUndo);
#endif
        _dlg?.TrySetResult(0);   // a previous question still open counts as cancelled
        DlgTitle.Text = title; DlgText.Text = text;
        DlgOk.Content = ok;
        DlgAlt.Visibility = alt == null ? Visibility.Collapsed : Visibility.Visible;
        if (alt != null) DlgAlt.Content = alt;
        DlgCancel.Visibility = cancel == null ? Visibility.Collapsed : Visibility.Visible;
        if (cancel != null) DlgCancel.Content = cancel;
        DialogOverlay.Visibility = Visibility.Visible;
        var tcs = new TaskCompletionSource<int>();
        _dlg = tcs;
        return tcs.Task;
    }
    void CloseDialog(int r) { DialogOverlay.Visibility = Visibility.Collapsed; var d = _dlg; _dlg = null; d?.TrySetResult(r); }

    // ================================================================ keyboard
    /// Modifier keys: normally the keyboard state; in the off-screen test (--ui-test) the value the test supplies (IP9: Ctrl / Shift the user
    /// happens to press must not interfere with the test — e.g. Ctrl held while the test pressed S used to save with Ctrl+S)
    ModifierKeys? _testMods;
    ModifierKeys KeyMods => _testMods ?? Keyboard.Modifiers;
    /// An off-screen interaction test is running: the real mouse button state doesn't affect undo merging
    bool _uiTesting;
    bool MouseHeld => !_uiTesting && Mouse.LeftButton == MouseButtonState.Pressed;

    void OnKey(object sender, KeyEventArgs e)
    {
        if (DialogOverlay.Visibility == Visibility.Visible)
        {
#if MAC
            if (e.Key == Key.Enter && _dlgNoReturn) { e.Handled = true; return; }
#endif
            if (e.Key == Key.Enter) { CloseDialog(1); e.Handled = true; }
            else if (e.Key == Key.Escape) { CloseDialog(0); e.Handled = true; }
            return;
        }
        if (OverlayKey(e)) return;
        if (HelpOverlay.Visibility == Visibility.Visible) { if (e.Key is Key.Escape or Key.Enter) { HelpOverlay.Visibility = Visibility.Collapsed; e.Handled = true; } return; }
        if (ExportDlg.Visibility == Visibility.Visible) { ExportDlgKey(e); return; }
        if (ExportOverlay.Visibility == Visibility.Visible) return;
        if (_pickCb != null && e.Key == Key.Escape) { CancelEyedropper(); e.Handled = true; return; }
        if (BusyOverlay.Visibility == Visibility.Visible && _busyCts != null && e.Key == Key.Escape) { BusyCancel(); e.Handled = true; return; }
        if (Keyboard.FocusedElement is TextBox) return;
        if (SourcePreviewKey(e)) return;   // preview in the library: Esc, Space, Enter
        if (MediaKey(e)) return;           // selected media in the library: Delete, Enter, Ctrl+A, Esc

        var mods = KeyMods;
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        // preview (IP7): Space held + drag = pan (when zoomed in); with the preview focused, arrows nudge the selected layer 1 px (Shift: 10 px)
        if (PreviewSpaceDown(e)) return;
        if (PreviewArrowKey(key, mods)) { e.Handled = true; return; }
        // DD1: in crop mode Enter = Done
        if (key == Key.Enter && mods == ModifierKeys.None && (_fc != FcKind.None || _cropEdit))
        {
            if (_fc != FcKind.None) EndFrameCrop(true); else EndCropEdit();
            e.Handled = true; return;
        }
#if MAC
        var act = _menuAct ?? KeyMap.Match(key, mods);   // from the menu bar
#else
        var act = KeyMap.Match(key, mods);
#endif
        if (act == null) return;
        // these work without an open video too
        switch (act)
        {
            case "openproj": PickProject(); e.Handled = true; return;
            case "open": PickVideo(); e.Handled = true; return;
            case "new": _ = NewProject(); e.Handled = true; return;
            case "settings": ShowSettings(); e.Handled = true; return;
            case "panel": ToggleRightPanel(); e.Handled = true; return;
            case "media": ToggleMediaPanel(); e.Handled = true; return;
            case "import": PickMediaFiles(); e.Handled = true; return;
        }
        if (!_loaded) return;
        double stepT = ctrl ? 5 : shift ? 1 : FrameT;
        switch (act)
        {
            case "play": TogglePlay(); break;
            case "back": Step(-stepT); break;
            case "fwd": Step(stepT); break;
            case "home": Seek(_segs.Count > 0 ? _segs[0].Start : 0); break;
            case "end": Seek(_segs.Count > 0 ? _segs[^1].End - FrameT : Dur); break;
            case "in": SetIn(_pos); break;
            case "out": SetOut(_pos); break;
            case "save": _ = SaveProject(false); break;
            case "saveas": _ = SaveProject(true); break;
            case "split": case "split2": SplitSelection(); break;   // the selected layer if any, otherwise the main track
            case "keep": KeepRange(); break;
            case "remove": RemoveRange(); break;
            case "delete": DeleteSelection(); break;          // only the visible selection; nothing without a selection
            case "lift": DeleteSelection(true); break;
            case "copy": CopySelection(); break;
            case "paste": PasteClipboard(null, -1); break;
            case "duplicate": DuplicateSelection(); break;
            case "selectAll": SelectAll(); break;
            case "mute": ToggleMuteSelection(); break;
            case "prevEdit": case "nextEdit":
                if (Keyboard.FocusedElement is DependencyObject fe && (FindParent<ListBox>(fe) != null || FindParent<ComboBox>(fe) != null || FindParent<Slider>(fe) != null)) return;
                GoEdit(act == "prevEdit" ? -1 : 1); break;
            case "nudgeL": NudgeLayers(shift ? -10 : -1); break;
            case "nudgeR": NudgeLayers(shift ? 10 : 1); break;
            case "trackUp": case "trackDown":
                if (_selKind == SelKind.Layer && _selLayers.Count > 0) MoveLayers(SelectedLayers(), act == "trackUp" ? 1 : -1); else Toast(Loc.T("main.toast.select_layer_track"));
                break;
            case "shuttleBack": Shuttle(-1); break;
            case "pause": Shuttle(0); break;
            case "shuttleFwd": Shuttle(1); break;
            case "loop": TglLoop.IsChecked = TglLoop.IsChecked != true; Toast(Loc.T(TglLoop.IsChecked == true ? "main.toast.loop_on" : "main.toast.loop_off")); break;
            case "trans": TglTrans.IsChecked = TglTrans.IsChecked != true; break;
            case "undo": Undo(); break;
            case "redo": case "redo2": Redo(); break;
            case "export": ShowExportDialog(); break;
            case "outprev": _ = RenderOutputPreview(); break;
            case "snapshot": _ = Snapshot(); break;
            case "zoomin": TL.SetPps(TL.Pps * 1.6); _fitMode = false; break;
            case "zoomout": TL.SetPps(TL.Pps / 1.6); break;
            case "fit": TL.Fit(); _fitMode = true; break;
            case "pvfit": SetPreviewZoom(0); break;
            case "pv100": SetPreviewZoom(1); break;
            case "pvin": ZoomPreviewStep(1); break;
            case "pvout": ZoomPreviewStep(-1); break;
            case "crop": TglCrop.IsChecked = TglCrop.IsChecked != true; break;
            case "escape" when _fc != FcKind.None: EndFrameCrop(false); break;   // DD1: crop mode: Esc cancels
            case "escape" when _cropEdit: CancelCropEdit(); break;
            case "escape": if (AnySelection) { ClearSelection(); break; } _in = _out = null; _sel = -1; RefreshAll(); break;
            default: return;
        }
        e.Handled = true;
    }

    // ================================================================ export
    EditState CurrentEdit() => WithCanvas(new()
    {
        Segs = SegOps.Clone(_segs),
        Bright = _g.Bright, Contrast = _g.Contrast, Sat = _g.Sat, Gamma = _g.Gamma,
        Rotate = _rot, FlipH = ChkFlipH.IsChecked == true, FlipV = ChkFlipV.IsChecked == true,
        FadeIn = PFadeIn.Value, FadeOut = PFadeOut.Value, Speed = _g.Speed,
        Volume = _g.Volume, Mute = ChkMute.IsChecked == true,
        FxKey = _fxKey, FxK = _fxK,
        CropX = CropApplied ? (int)_crop.Value.X : 0, CropY = CropApplied ? (int)_crop.Value.Y : 0,
        CropW = CropApplied ? (int)_crop.Value.Width : 0, CropH = CropApplied ? (int)_crop.Value.Height : 0,
        Mp3 = MusicMuted ? null : _mp3Path,   // no music in export if the music track is muted
        Mp3Vol = PMp3Vol.Value, Mp3Offset = PMp3Off.Value, Mp3Loop = ChkMp3Loop.IsChecked == true, Mp3In = _mp3In, Mp3Len = _mp3Len, Mp3FadeIn = _mp3FadeIn, Mp3FadeOut = _mp3FadeOut, Mp3Dur = _mp3Dur,
        Fill = _clipFill,
        Denoise = _denoise, Normalize = _normalize, Duck = _duck, Stabilize = _stabilize, Lut = _lut,
        Ai = _ai?.Any == true ? _ai.Clone() : null,
    });

    /// Canvas with edges (IP7, preview-15): FF places the video area on this canvas with pad / blurred background (same CanvasMap.CanvasSize as the preview)
    EditState WithCanvas(EditState e)
    {
        if (!CanvasOn) return e;
        var v = VideoRect();
        var c = CanvasMap.CanvasSize((int)Math.Round(v.Width), (int)Math.Round(v.Height), _canvasA);
        if (c.w == (int)Math.Round(v.Width) && c.h == (int)Math.Round(v.Height)) return e;
        e.CanvasW = c.w; e.CanvasH = c.h; e.CanvasX = c.x; e.CanvasY = c.y; e.CanvasBg = _canvasBg;
        return e;
    }

    static string TagOf(ComboBox cb) => (cb.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    ExportOpts CurrentOpts() => new()
    {
        Format = TagOf(CbFormat), Codec = TagOf(CbCodec),
#if MAC
        Gpu = TagOf(CbEncoder) == "gpu" && MacFF.Gpu(TagOf(CbCodec)),
#else
        Gpu = TagOf(CbEncoder) == "gpu",
#endif
        Cq = (int)Math.Round(PCq.Value),
        Height = int.TryParse(TagOf(CbRes), out var h) ? h : 0,
        Fps = double.TryParse(TagOf(CbFps), out var f) ? f : 0,
        AudioKbps = int.TryParse(TagOf(CbAudioBr), out var k) ? k : 192,
        Copy = ChkCopy.IsChecked == true,
        Mbps = TagOf(CbRate) == "custom" ? PMbps.Value : 0,
        Upscale = double.TryParse(TagOf(CbUpscale), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var u) ? u : 1,
        InterpFps = double.TryParse(TagOf(CbInterp), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ip) ? ip : 0,
        UpModel = "anim",   // DD3: a single (fast) upscaling model
    };

    /// Estimated time for AI steps, s (based on the speed measured on this computer; guess: not measured yet). DD3: a single (fast) upscaling model
    double AiEtaSec(ExportOpts o, out bool guess)
    {
        guess = false;
        if (_info == null || !_info.HasVideo) return 0;
        double dur = SegOps.OutTotal(_segs, _g);
        double frames = dur * (o.Fps > 0 && o.InterpFps <= 0 ? o.Fps : _info.Fps);
        double mp = (double)_info.Width * _info.Height / 1e6;
        double sec = 0;
        if (o.Upscale > 1.001 && FF.HasEsrgan)
        {
            sec += frames * mp * FF.AiSpeed.Get("anim");
            guess |= !FF.AiSpeed.Measured("anim");
        }
        if (o.InterpFps > _info.Fps * 1.01 && FF.HasRife)
        {
            double tmp = mp * Math.Pow(Math.Max(1, o.Upscale), 2);
            sec += frames * (o.InterpFps / _info.Fps) * tmp * FF.AiSpeed.Get("rife");
            guess |= !FF.AiSpeed.Measured("rife");
        }
        return sec;
    }

    /// DD3: short, large duration ("≈ 15 s", "< 10 s", "≈ 3 min"; localized main.eta.*)
    static string EtaShort(double sec) => sec < 10 ? Loc.T("main.eta.lt10") : sec < 90 ? Loc.F("main.eta.sec", Math.Ceiling(sec / 5) * 5) : sec < 5400 ? Loc.F("main.eta.min", Math.Round(sec / 60)) : Loc.F("main.eta.hour", sec / 3600);

    /// UX round 2: size of a fast copy: each clip's file size × time kept from that clip / clip duration (source bitrate)
    long CopySizeEstimate()
    {
        if (_clips.Count == 0) return (long)(_info?.Size ?? 0);
        double sum = 0;
        foreach (var c in _clips)
        {
            double size = c.Info?.Size ?? 0, d = Math.Max(0.001, c.Dur);
            if (size <= 0 && c.Path != null) try { size = new FileInfo(c.Path).Length; } catch { }
            double kept = _segs.Sum(s => Math.Max(0, Math.Min(s.End, c.End) - Math.Max(s.Start, c.Off)));
            sum += size * Math.Min(1, kept / d);
        }
        return (long)sum;
    }

    void UpdateExportNote()
    {
        UpdateExportOnlyBadge();   // things not visible in preview, applied only in the output (consistency-17)
        if (ExportNote == null || PMbps == null) return;
        var o = CurrentOpts();
        bool audioOnly = o.Format == "mp3";
        bool enc = !audioOnly && !o.Copy;
        CbCodec.IsEnabled = CbEncoder.IsEnabled = CbRate.IsEnabled = enc;
        CbRes.IsEnabled = enc && o.Upscale <= 1.001;
        CbFps.IsEnabled = enc && o.InterpFps <= 0;
        PCq.IsEnabled = PMbps.IsEnabled = enc;
        CbUpscale.IsEnabled = CbInterp.IsEnabled = enc;
        ChkCopy.IsEnabled = !audioOnly;
        // UX round 2: inapplicable fields dimmed (picture settings for MP3; resolution / frame rate / quality for fast copy); fast copy hidden for MP3
        foreach (var fe in new FrameworkElement[] { (FrameworkElement)CbRes.Parent, (FrameworkElement)CbFps.Parent, ExQuality })
        {
            fe.IsEnabled = enc; fe.Opacity = enc ? 1 : 0.35;
            fe.ToolTip = enc ? null : Loc.T(audioOnly ? "main.ex.mp3_no_video" : "main.ex.copy_no_reencode");
        }
        if (ExQuality.Parent is Panel qp && qp.Children.IndexOf(ExQuality) is int qi and > 0 && qp.Children[qi - 1] is TextBlock ql) ql.Opacity = enc ? 1 : 0.35;
        if (ChkCopy.Parent is Border cpb) cpb.Visibility = audioOnly ? Visibility.Collapsed : Visibility.Visible;
        bool custom = TagOf(CbRate) == "custom";
        PCq.Visibility = custom ? Visibility.Collapsed : Visibility.Visible;
        PMbps.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;

        // AI: one-line note (details in the tooltip) + the orange badge below
        double aiSec = 0; bool aiGuess = false;
        bool aiOn = o.Ai && enc;
        if (aiOn)
        {
            var miss = new List<string>();
            if (o.Upscale > 1.001 && !FF.HasEsrgan) miss.Add("Real-ESRGAN");
            if (o.InterpFps > 0 && !FF.HasRife) miss.Add("RIFE");
            bool lowFps = o.InterpFps > 0 && _info != null && o.InterpFps <= _info.Fps * 1.01;
            aiSec = AiEtaSec(o, out aiGuess);
            string missTxt = miss.Count > 1 ? Loc.F("main.ex.two_items", miss[0], miss[1]) : miss.Count == 1 ? miss[0] : "";
            AiNote.Text = miss.Count > 0 ? Loc.F("main.ex.ai_missing", missTxt)
                : lowFps ? Loc.F("main.ex.ai_low_fps", _info.Fps)
                : (o.InterpFps > 0 && _info != null ? $"{_info.Fps:0.##} → {o.InterpFps:0} fps · " : "") + (aiSec > 0 ? Loc.F("main.ex.ai_extra_time", EtaShort(aiSec).TrimStart('≈', ' ')) : Loc.T("main.ex.ai_extra")) + " · " + Loc.T("main.ex.ai_disk");
            AiNote.ToolTip = miss.Count > 0 ? Loc.F("main.ex.ai_missing_tip", missTxt)
                : Loc.T("main.ex.ai_tip")
                  + (aiGuess ? " " + Loc.T("main.ex.ai_guess") : "");
            AiNote.Foreground = (Brush)FindResource(miss.Count > 0 || lowFps ? "Danger" : "Io");
        }
        else
        {
            AiNote.Text = Loc.T("main.ex.ai_note_off");
            AiNote.ToolTip = Loc.T("main.ex.ai_note_off_tip");
            AiNote.Foreground = (Brush)FindResource("TextFaint");
        }

        ExExt.Text = "." + (o.Format is { Length: > 0 } f0 ? f0 : "mp4");
        if (_info == null) { ExportNote.Text = ""; ExportEta.Text = ""; ShowExportSummary(null, 0, false, null, null, null, 0, 0, 0, 0); return; }
        double dur = SegOps.OutTotal(_segs, _g);
        // output size (always, for the chips and the small frame)
        double w = _info.Width, h = _info.Height;
        if (_rot % 180 != 0) (w, h) = (h, w);
        if (!_cropEdit) { var cr = LayerCanvasRect(); w = cr.Width; h = cr.Height; }   // crop or smart 9:16
        else if (_crop.HasValue) { w = _crop.Value.Width; h = _crop.Value.Height; }
        double fps = _info.Fps;
        long size; double etaSec; string encn, sizeTip, etaTip;
        if (audioOnly)
        {
            size = (long)(o.AudioKbps * dur * 125); etaSec = 2 + dur / 60;
            encn = $"MP3 · {o.AudioKbps} kbps"; sizeTip = Loc.F("main.ex.size_mp3", o.AudioKbps);
        }
        else if (o.Copy)
        {
            size = CopySizeEstimate(); etaSec = 2 + dur / 120;
            encn = Loc.T("main.ex.enc_copy"); sizeTip = Loc.T("main.ex.size_copy");
            w = _info.Width; h = _info.Height;   // a copy keeps the source size
        }
        else
        {
            if (o.Upscale > 1.001) { w *= o.Upscale; h *= o.Upscale; }
            else if (o.Height > 0) { w = w * o.Height / h; h = o.Height; }
            fps = o.InterpFps > _info.Fps * 1.01 ? o.InterpFps : o.Fps > 0 && o.InterpFps <= 0 ? o.Fps : _info.Fps;
            var eo = o.Clone();
            if (eo.Gpu && eo.Codec == "h264" && (w > 4096 || h > 4096)) eo.Codec = "hevc";
            double kbps = FF.VideoKbps(eo, (int)w, (int)h, fps, FF.Complexity(_info)) + (_info.HasAudio || _mp3Path != null ? o.AudioKbps : 0);
            encn = (eo.Codec switch { "hevc" => "H.265", "av1" => "AV1", _ => "H.264" }) + " · " + Loc.T(o.Gpu ? "main.ex.enc_gpu" : "main.ex.enc_cpu");   // UX round 2: no technical name
            size = (long)(kbps * dur * 125);
            sizeTip = Loc.F("main.ex.size_tip", (int)w, (int)h, fps, kbps / 1000);
            // rough time estimate: megapixel-frames processed per second (GPU NVENC ~250, CPU x264 ~45, x265 ~15, SVT-AV1 ~20); layers, transitions and subtitles slow it down
            double thr = o.Gpu ? 250 : eo.Codec switch { "hevc" => 15, "av1" => 20, _ => 45 };
            double load = 1 + (_layers.Count(LayerShown) > 0 ? 0.35 : 0) + (MultiClip && _clips.Skip(1).Any(c => !VideoEditor.Transitions.IsNone(c.TransKind)) ? 0.25 : 0) + (_subs.Count > 0 && _subBurn ? 0.15 : 0) + (_fxKey != "none" ? 0.2 : 0);
            etaSec = 3 + dur * fps * (w * h / 1e6) / thr * load;
        }
        etaTip = Loc.T(aiOn ? "main.ex.eta_tip_ai" : "main.ex.eta_tip");
        ExportNote.Text = "≈ " + TimeFmt.Size(size);
        ExportEta.Text = EtaShort(etaSec);
        ShowExportSummary(encn, aiOn ? aiSec : 0, aiOn, sizeTip, etaTip, o, w, h, fps, dur);
    }

    /// Starts the export (outPath and options from the export dialog; checks were done in ExportUI.cs)
    async Task RunExport(string outPath, ExportOpts eo)
    {
        if (!_loaded || _segs.Count == 0 || ExportOverlay.Visibility == Visibility.Visible) return;
        Pause();
        if (_cropEdit) EndCropEdit();
        var es = CurrentEdit();
        es.LayerCount = _layers.Count(LayerShown);   // hidden layers and hidden tracks are not counted
        if (MultiClip) es.Clips = _clips.ToList();
        bool burnSubs = BurnSubs(eo);

        _exOut = outPath;
        ExProgressState(0);
        ExTitle.Text = Loc.T("main.ex.exporting");
        ExFile.Text = Path.GetFileName(outPath);
        ExBar.Value = 0; ExText.Text = Loc.F("main.ex.pct", 0); ExDetail.Text = "";
        if (_exThumbImg == null) UpdateExportThumb();
        SetThumb(ExProgThumbBox, ExProgThumb, 84, 150);
        ExError.Visibility = Visibility.Collapsed;
        BtnExCancel.Visibility = Visibility.Visible;
        BtnExOpen.Visibility = BtnExPlay.Visibility = BtnExClose.Visibility = Visibility.Collapsed;
        ExportOverlay.Visibility = Visibility.Visible;

        _exCts = new CancellationTokenSource();
        var ct = _exCts.Token;
        var sw = Stopwatch.StartNew();
        string encLabel = "";
        var prog = new Progress<(double f, double sp)>(v =>
        {
            ShowExProgress(v.f, v.sp, sw.Elapsed.TotalSeconds, encLabel);
        });

        (int code, string err) r;
        string ovDir = null, subDir = null, trDir = null;
        try
        {
            if (!eo.Copy && burnSubs)
            {
                ExDetail.Text = Loc.T("main.ex.subs");
                subDir = Path.Combine(FF.TempDir, "sub_" + Guid.NewGuid().ToString("N"));
                (es.SubList, es.SubY) = await RenderSubsForExport(subDir, f => Dispatcher.BeginInvoke(() => ExDetail.Text = Loc.F("main.ex.subs_pct", f * 100)));
                if (ct.IsCancellationRequested) throw new OperationCanceledException();
            }
            if (!eo.Copy && eo.Format != "mp3" && _layers.Any(l => l.AiCut))
            {
                ExDetail.Text = Loc.T("main.ex.ai_cut");
                _aiCutMasks = await AiService.PrepareCuts(_layers, m => Dispatcher.BeginInvoke(() => ExDetail.Text = m), ct);
            }
            if (!eo.Copy && eo.Format != "mp3" && es.Stabilize && FF.CanStabilize)
            {
                ExDetail.Text = Loc.T("main.ex.stab");
                trDir ??= Path.Combine(FF.TempDir, "tr_" + Guid.NewGuid().ToString("N"));
                es.StabTrf = await ExportPrep.Stabilize(_src, _info, es, Path.Combine(trDir, "stab"), ct);
            }
            if (!eo.Copy && eo.Format != "mp3" && es.Ai?.Any == true)
            {
                ExDetail.Text = Loc.T("main.ex.ai_analysis");
                trDir ??= Path.Combine(FF.TempDir, "tr_" + Guid.NewGuid().ToString("N"));
                await AiFx.Prepare(_src, _info, es, (int)Math.Round(FullW) & ~1, (int)Math.Round(FullH) & ~1, Path.Combine(trDir, "ai"), m => Dispatcher.BeginInvoke(() => ExDetail.Text = m), ct);
            }
            if (!eo.Copy && eo.Format != "mp3" && es.HasTransitions)
            {
                ExDetail.Text = Loc.T("main.ex.trans");
                trDir = Path.Combine(FF.TempDir, "tr_" + Guid.NewGuid().ToString("N"));
                // transitions from raw frames at the main video's own (unrotated) size: FF overlays them BEFORE transform, LUT, effect, color, AI and
                // crop (consistency-8; same with smart 9:16 and the canvas with edges)
                es.Trans = await VideoEditor.Transitions.PrepareForExport(_src, _info, es, _info.Width, _info.Height, trDir, m => Dispatcher.BeginInvoke(() => ExDetail.Text = m), ct);
            }
            if (eo.Copy)
            {
                encLabel = Loc.T("main.ex.enc_label_copy");
                r = await FF.ExportCopy(_src, es.Segs, es.Mute, outPath, prog, ct);
            }
            else if (eo.Ai && eo.Format != "mp3" && (FF.HasEsrgan || FF.HasRife))
            {
                if (es.LayerCount > 0) { ExDetail.Text = Loc.T("main.ex.layers"); await Dispatcher.Yield(DispatcherPriority.Background); ct.ThrowIfCancellationRequested(); es.Overlays = RenderOverlaysForExport(out ovDir); }
                encLabel = Loc.T("main.ex.enc_label_ai");
                ExTitle.Text = Loc.T("main.ex.exporting_exp");
                r = await FF.ExportAi(_src, _info, es, eo, outPath, eo.Gpu, prog, st => Dispatcher.BeginInvoke(() => { encLabel = st; ExDetail.Text = st; }), ct);
            }
            else
            {
                // for MP3 too: audio of videos on upper tracks (tracks-19 / audio-11); nothing is drawn
                // keyframed layers are now a single PNG + ffmpeg expression (consistency-13): prep is instant; draw text first, check for cancel
                if (es.LayerCount > 0) { ExDetail.Text = Loc.T("main.ex.layers"); await Dispatcher.Yield(DispatcherPriority.Background); ct.ThrowIfCancellationRequested(); es.Overlays = RenderOverlaysForExport(out ovDir, eo.Format == "mp3"); }
                var args = FF.BuildExport(_src, _info, es, eo, outPath, eo.Gpu, out var outDur, out encLabel);
                r = await FF.Run(args, outDur, prog, ct);
                if (r.code > 0 && eo.Gpu && !ct.IsCancellationRequested && FF.LooksLikeGpuFail(r.err))
                {
                    ExDetail.Text = Loc.T("main.ex.gpu_fallback");
                    args = FF.BuildExport(_src, _info, es, eo, outPath, false, out outDur, out encLabel);
                    r = await FF.Run(args, outDur, prog, ct);
                }
            }
        }
        catch (Exception ex) { r = (1, ex.Message); }

        if (ovDir != null) try { Directory.Delete(ovDir, true); } catch { }
        if (subDir != null) try { Directory.Delete(subDir, true); } catch { }
        if (trDir != null) try { Directory.Delete(trDir, true); } catch { }
        if (r.code == 0 && _subSaveSrt && _subs.Count > 0 && !ct.IsCancellationRequested)
            try { WriteOutSrt(Path.ChangeExtension(outPath, ".srt")); } catch { }
        BtnExCancel.Visibility = Visibility.Collapsed;
        BtnExClose.Visibility = Visibility.Visible;
        if (ct.IsCancellationRequested)
        {
            try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
            ExportOverlay.Visibility = Visibility.Collapsed;
            Toast(Loc.T("main.ex.cancelled"));
            return;
        }
        if (r.code == 0 && File.Exists(outPath))
        {
            ShowExDone(new FileInfo(outPath).Length, sw.Elapsed.TotalSeconds, encLabel);
            BtnExOpen.Visibility = BtnExPlay.Visibility = Visibility.Visible;
            if (AppSettings.Cur.OpenFolderAfterExport) try { ShowInFolder(outPath); } catch { }
            // the user is in another window (long exports): notification outside Cutline; inside, the export panel shows it
            else if (_shotDir == null && (!IsActive || WindowState == WindowState.Minimized)) _ = ExportToast.ShowFor(outPath);
        }
        else
        {
            ExTitle.Text = Loc.T("main.ex.failed");
            ExProgressState(2);
            ExDetail.Text = "";
            ExError.Text = string.IsNullOrWhiteSpace(r.err) ? Loc.F("main.ex.ffmpeg_code", r.code) : r.err;
            ExError.Visibility = Visibility.Visible;
        }
    }
}
