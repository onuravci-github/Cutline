using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using System.Windows.Controls.Primitives;
using Path = System.IO.Path;

namespace VideoEditor;

public partial class MainWindow
{
    static JsonSerializerOptions ProjJson => ProjectFile.Json;
    static readonly string AppData = AppPaths.Data;
    static readonly string RecentFile = Path.Combine(AppData, AppPaths.RecentFile);
    static readonly string AutoFile = Path.Combine(AppData, AppPaths.AutosaveFile);
    static string ProjDir => AppSettings.Cur.ProjectFolder;

    string _projPath;          // open project file (null = unsaved)
    string _savedJson;         // state at the last save (any changes?)
    bool _closeOk, _baselinePending;
    readonly DispatcherTimer _autoTimer = new() { Interval = TimeSpan.FromSeconds(Math.Max(10, AppSettings.Cur.AutoSaveSec)) };
    string _autoJson;

    void InitProject()
    {
        BtnProject.Click += (s, e) => ShowProjectMenu();
        _autoTimer.Tick += (s, e) => AutoSave();
        if (AppSettings.Cur.AutoSaveSec > 0) _autoTimer.Start();
        BuildRecentPanel();
    }

    /// On close: if there are unsaved changes, stops the close and asks
    bool HoldClose(System.ComponentModel.CancelEventArgs e)
    {
        if (_closeOk || !_loaded || !IsDirty()) { TryDelete(AutoFile); return false; }
        e.Cancel = true;
        _ = CloseAskSave();
        return true;
    }

    async Task CloseAskSave()
    {
        // Esc / Cancel: close is cancelled, nothing is lost
        int r = await AskChoice(Loc.T("project.ask_save_title"), Loc.T("project.ask_save_text"), Loc.T("common.save"), Loc.T("project.quit_without_saving"), Loc.T("common.cancel"));
#if MAC
        if (r == 0 || (r == 1 && !await SaveProject(false))) { Updates.Reopen = false; return; }
#else
        if (r == 0) return;
        if (r == 1 && !await SaveProject(false)) return;
#endif
        _closeOk = true;
        TryDelete(AutoFile);
        Close();
    }

    static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch { } }

    // ================================================================ state ↔ file
    ProjectFile Capture(bool withPos = true)
    {
        var p = new ProjectFile
        {
            Clips = _clips.Select(c => c.Path).ToList(),
            ClipDurs = _clips.Select(c => c.Dur).ToList(),
            Segs = _segs.Select(s => new SegDto { Start = s.Start, End = s.End, Speed = s.Speed, Bright = s.Bright, Contrast = s.Contrast, Sat = s.Sat, Gamma = s.Gamma, Volume = s.Volume, Mute = s.Mute, Reverse = s.Reverse, View = SegView.OrNull(s.View), AFadeIn = s.AFadeIn, AFadeOut = s.AFadeOut, PitchShift = s.PitchShift }).ToList(),
            Denoise = _denoise, Normalize = _normalize, Duck = _duck, Stabilize = _stabilize, Lut = _lut,
            Ai = _ai?.Any == true || _ai?.Orbit?.Count > 0 ? _ai : null,
            Media = _media.Select(m => m.Path).ToList(),
            Trans = _clips.Select((c, i) => (c, i)).Where(x => x.i > 0 && !VideoEditor.Transitions.IsNone(x.c.TransKind)).Select(x => new TransDto { At = x.i, Kind = x.c.TransKind, Dur = x.c.TransDur }).ToList(),
            G = new Look { Bright = _g.Bright, Contrast = _g.Contrast, Sat = _g.Sat, Gamma = _g.Gamma, Speed = _g.Speed, Volume = _g.Volume },
            Rot = _rot, FlipH = ChkFlipH.IsChecked == true, FlipV = ChkFlipV.IsChecked == true, Mute = ChkMute.IsChecked == true,
            FadeIn = PFadeIn.Value, FadeOut = PFadeOut.Value,
            Mp3 = _mp3Path, Mp3Vol = PMp3Vol.Value, Mp3Offset = PMp3Off.Value, Mp3Loop = ChkMp3Loop.IsChecked == true, Mp3In = _mp3In, Mp3Len = _mp3Len, Mp3FadeIn = _mp3FadeIn, Mp3FadeOut = _mp3FadeOut,
            Fill = _clipFill,
            FxKey = _fxKey, FxK = _fxK,
            Layers = _layers.Select(KeyAnim.Stored).ToList(),   // on a keyframed layer, not the preview's interpolated value
            Tracks = _tracks.Where(t => !t.IsDefault).Select(t => t.Clone()).ToList(),
            Subs = _subs.ToList(), SubStyle = _subStyle, SubFile = _subFile, SubOffset = _subOffset, SubBurn = _subBurn, SubSaveSrt = _subSaveSrt,
            Pos = withPos ? _pos : 0,
        };
        if (_crop.HasValue) { p.CropX = _crop.Value.X; p.CropY = _crop.Value.Y; p.CropW = _crop.Value.Width; p.CropH = _crop.Value.Height; }
        if (_canvasA > 0) { p.CanvasA = _canvasA; p.CanvasBg = _canvasBg; }   // canvas with edges (IP7)
        return p;
    }

    string StateJson() => JsonSerializer.Serialize(Capture(false), ProjJson);
    bool IsDirty() { try { return _loaded && StateJson() != _savedJson; } catch { return false; } }

    async Task<bool> SaveProject(bool saveAs)
    {
        if (!_loaded) { Toast(Loc.T("project.nothing_to_save")); return false; }
        string path = _projPath;
        if (saveAs || path == null)
        {
            Directory.CreateDirectory(ProjDir);
            var d = new SaveFileDialog
            {
                Filter = Loc.T("project.filter_save"), Title = Loc.T("project.save_title"),
                FileName = path != null ? Path.GetFileNameWithoutExtension(path) : Path.GetFileNameWithoutExtension(_clips.Count > 0 ? _clips[0].Path : Loc.T("project.default_name")),
                InitialDirectory = path != null ? Path.GetDirectoryName(path) : ProjDir,
            };
            if (d.ShowDialog(this) != true) return false;
            path = d.FileName;
        }
        try
        {
            var json = JsonSerializer.Serialize(Capture(), ProjJson);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // move the previous save into history
            if (File.Exists(path) && File.ReadAllText(path) != json) ProjectHistory.Backup(path);
            await File.WriteAllTextAsync(path, json);
            _projPath = path;
            _savedJson = StateJson();
            AddRecent(path);
            UpdateTitle();
            Toast(Loc.F("project.saved", Path.GetFileName(path)));
            return true;
        }
        catch (Exception ex) { await Ask(Loc.T("project.save_failed"), ex.Message, Loc.T("common.ok"), null); return false; }
    }

    /// Before leaving the open project: true = may continue. Esc / Cancel: false (nothing is done).
    async Task<bool> ConfirmDiscard()
    {
        if (!IsDirty()) return true;
        int r = await AskChoice(Loc.T("project.ask_discard_title"), Loc.T("project.ask_discard_text"), Loc.T("common.save"), Loc.T("project.dont_save"), Loc.T("common.cancel"));
        if (r == 0) return false;
        return r == 2 || await SaveProject(false);
    }

    void PickProject()
    {
        Directory.CreateDirectory(ProjDir);
        var d = new OpenFileDialog { Filter = Loc.T("project.filter"), Title = Loc.T("project.open_title"), InitialDirectory = _projPath != null ? Path.GetDirectoryName(_projPath) : ProjDir };
        if (d.ShowDialog(this) == true) _ = OpenProject(d.FileName);
    }

    async Task OpenProject(string path, bool asVersionOf = false, string realPath = null)
    {
        if (!await ConfirmDiscard()) return;
        ProjectFile p;
        try { p = JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(path), ProjJson); }
        catch (Exception ex) { await Ask(Loc.T("project.open_failed"), ex.Message, Loc.T("common.ok"), null); return; }
        if (p == null || p.Clips.Count == 0) { await Ask(Loc.T("project.open_failed"), Loc.T("project.no_video_in_file"), Loc.T("common.ok"), null); return; }
        ProjectPaths.Relocate(p, path);

        // ask for missing files
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string Fix(string f, string what)
        {
            if (string.IsNullOrEmpty(f) || File.Exists(f)) return f;
            if (map.TryGetValue(f, out var m)) return m;
            var d = new OpenFileDialog { Title = Loc.F("project.missing_title", what, ProjectPaths.FileName(f)), FileName = ProjectPaths.FileName(f) };
            string r = d.ShowDialog(this) == true ? d.FileName : null;
            map[f] = r;
            return r;
        }
        for (int i = 0; i < p.Clips.Count; i++) p.Clips[i] = Fix(p.Clips[i], Loc.T("project.kind_video"));
        if (p.Clips[0] == null) { Toast(Loc.T("project.no_main_video")); return; }
        if (p.Clips.Any(c => c == null)) { Toast(Loc.T("project.missing_videos_removed")); }

        await OpenFileAsync(p.Clips[0]);
        if (!string.Equals(_src, p.Clips[0], StringComparison.OrdinalIgnoreCase)) return;
        _undoMute++;   // opening is not an undo step
        try { await ApplyOpenedProject(p, Fix); }
        finally { _undoMute--; }
        ClearUndo();

        _projPath = asVersionOf ? realPath : path;
        _savedJson = asVersionOf ? null : StateJson();
        if (!asVersionOf) AddRecent(path);
        UpdateTitle();
        Toast(asVersionOf ? Loc.T("project.opened_version") : Loc.F("project.opened", Path.GetFileNameWithoutExtension(path)));
    }

    /// Loads the opened project's clips, cuts, settings, layers and subtitles (after the main video is open)
    async Task ApplyOpenedProject(ProjectFile p, Func<string, string, string> Fix)
    {
        // joined videos (missing clips are dropped together with their parts)
        var infos = new List<MediaInfo> { _info };
        for (int i = 1; i < p.Clips.Count; i++)
        {
            if (p.Clips[i] == null) { infos.Add(null); continue; }
            try { infos.Add(await FF.Probe(p.Clips[i])); } catch { infos.Add(null); }
        }
        // saved times are based on the clip durations in the file (ClipDurs). If a clip is missing or a file with a different duration
        // was picked instead, everything after it shifts: parts, subtitles and layers are mapped to their own clips (project-1)
        double o2 = 0;
        var segOff = new List<(double a, double b, double shift, double len)>();
        var fileClips = new List<(object, double, double)>();   // layout in the file (identity = index in the file)
        var nowClips = new List<(object, double, double)>();    // opened layout
        bool remap = false;
        for (int i = 0; i < p.Clips.Count; i++)
        {
            var inf = infos[i];
            double dur = p.ClipDurs != null && i < p.ClipDurs.Count && p.ClipDurs[i] > 0 ? p.ClipDurs[i] : inf?.Duration ?? 0;
            fileClips.Add((i, o2, dur));
            if (i > 0 && inf != null)
            {
                var c = new ClipRef { Path = p.Clips[i], Info = inf, Off = _clips[^1].End };
                var tr = p.Trans?.FirstOrDefault(x => x.At == i);
                if (tr != null) { c.TransKind = VideoEditor.Transitions.Norm(tr.Kind); c.TransDur = tr.Dur > 0 ? tr.Dur : 0.8; }
                segOff.Add((o2, o2 + dur, c.Off - o2, c.Dur));
                nowClips.Add((i, c.Off, c.Dur));
                _clips.Add(c);
                _ = LoadClipVisuals(c, _bgCts?.Token ?? CancellationToken.None);
            }
            else if (i == 0) { segOff.Add((0, dur, 0, Dur)); nowClips.Add((0, 0.0, Dur)); }
            if (inf == null || Math.Abs((i == 0 ? Dur : inf.Duration) - dur) > 1e-3 || Math.Abs(nowClips[^1].Item2 - o2) > 1e-3) remap = true;
            o2 += dur;
        }
        var fileSegs = (p.Segs ?? new()).Select(s => new Seg(s.Start, s.End) { Speed = s.Speed }).ToList();
        if (fileSegs.Count == 0) fileSegs.Add(new Seg(0, o2));
        _segs = new();
        foreach (var s in p.Segs ?? new())
            foreach (var (a, b, sh, len) in segOff)
            {
                // if the new file is shorter, keep the part inside the clip
                double x0 = Math.Max(s.Start, a), x1 = Math.Min(Math.Min(s.End, b), a + len);
                if (x1 - x0 > 1e-3) _segs.Add(new Seg(x0 + sh, x1 + sh) { Speed = s.Speed, Bright = s.Bright, Contrast = s.Contrast, Sat = s.Sat, Gamma = s.Gamma, Volume = s.Volume, Mute = s.Mute, Reverse = s.Reverse, View = SegView.OrNull(s.View), AFadeIn = s.AFadeIn, AFadeOut = s.AFadeOut, PitchShift = s.PitchShift });
            }
        if (_segs.Count == 0) _segs.Add(new Seg(0, Dur));
        _segs = _segs.OrderBy(s => s.Start).ToList();
        TL.Duration = Dur; TL.ClampView();
        if (MultiClip) ComposeClipStrip();
        ClipsListChanged();

        // picture and audio settings
        _g.Bright = p.G.Bright; _g.Contrast = p.G.Contrast; _g.Sat = p.G.Sat; _g.Gamma = p.G.Gamma; _g.Speed = p.G.Speed; _g.Volume = p.G.Volume;
        _rot = p.Rot;
        ChkFlipH.IsChecked = p.FlipH; ChkFlipV.IsChecked = p.FlipV; ChkMute.IsChecked = p.Mute;
        PFadeIn.Value = p.FadeIn; PFadeOut.Value = p.FadeOut;
        var mp3 = Fix(p.Mp3, Loc.T("project.kind_music"));
        if (mp3 != null) { SetMp3(mp3); PMp3Vol.Value = p.Mp3Vol; PMp3Off.Value = p.Mp3Offset; ChkMp3Loop.IsChecked = p.Mp3Loop; _mp3In = Math.Max(0, p.Mp3In); _mp3Len = Math.Max(0, p.Mp3Len); _mp3FadeIn = Math.Max(0, p.Mp3FadeIn); _mp3FadeOut = Math.Max(0, p.Mp3FadeOut); UpdateMusicBar(); }
        else if (_mp3Path != null) RemoveMp3();
        _fxKey = p.FxKey ?? "none"; _fxK = p.FxK; _pFxK.Value = _fxK; MarkEffect(); ApplyEffect();
        LoadProjectLook();
        _crop = p.CropW > 0 ? new Rect(p.CropX, p.CropY, p.CropW, p.CropH) : null;
        _cropRot = _rot;
        _canvasA = p.CanvasA > 0 ? p.CanvasA : 0; _canvasBg = p.CanvasBg == "blur" ? "blur" : "black";
        _clipFill = ClipFrame.NormFill(p.Fill) ?? ClipFrame.DefaultFill;   // UX round 2

        // layers
        _layers.Clear(); _selLayer = null; _selLayers.Clear();
        var lostVid = new List<string>();
        foreach (var L in p.Layers ?? new())
        {
            if (L.Kind == LayerKind.Image) L.ImagePath = Fix(L.ImagePath, Loc.T("project.kind_image")) ?? L.ImagePath;
            if (L.Kind == LayerKind.Video)
            {
                string was = L.VideoPath;
                L.VideoPath = Fix(L.VideoPath, Loc.T("project.kind_video"));
                if (L.VideoPath == null) { lostVid.Add(Path.GetFileName(was ?? "?")); continue; }
                try { _vinfo[L.VideoPath] = await FF.Probe(L.VideoPath); } catch { lostVid.Add(Path.GetFileName(L.VideoPath)); continue; }
                // HasAudio is only the file's real audio stream (audio-8). The old kesit-cli "--mute" wrote no-audio + 0%: treat it as muted.
                bool fa = _vinfo[L.VideoPath].HasAudio;
                if (fa && !L.HasAudio && L.Volume <= 0.001 && !L.Mute) { L.Mute = true; L.Volume = 1; }
                L.HasAudio = fa;
                if (!(L.ClipDur > 0)) L.ClipDur = _vinfo[L.VideoPath].Duration;
                LayerLink.ClampVideoEnd(L);   // a layer past the end of its source (old projects) ends at the source end: preview = export
            }
            _layers.Add(L);
        }
        // track states; tracks are tidied with the app's rules (free track for layers without one, order, empty tracks compacted: same numbers as the CLI)
        _tracks.Clear();
        _tracks.AddRange((p.Tracks ?? new()).Where(t => t != null).Select(t => t.Clone()));
        Tracks.Tidy(_layers, _tracks);
        var notes = new List<string>();
        if (lostVid.Count > 0) notes.Add(lostVid.Count == 1 ? Loc.F("project.lost_video_layer", lostVid[0]) : Loc.F("project.lost_video_layers", lostVid.Count));
        // if clips differ from the file, layers go with their own clips (so output time doesn't shift)
        if (remap && _layers.Count > 0 && AppSettings.Cur.LayersFollow)
        {
            var b0 = new LayerLink.Base(fileClips, fileSegs, p.G);
            var b1 = new LayerLink.Base(nowClips, _segs, _g);
            LayerLink.Ensure(_layers, b0);
            LayerLink.Apply(_layers, b0, b1);   // note for layers of a missing clip: RefreshAll → NoteLinkedLayers
        }
        RebuildVisuals(); CleanupPlayers(); RefreshLayerRows(); BuildEditor(); RefreshLayerBars();

        // subtitles (source time): if clips differ each line shifts with its own clip; lines of a missing clip are dropped
        _subs.Clear();
        int lostSubs = 0;
        foreach (var c in p.Subs ?? new())
        {
            if (remap)
            {
                double t = c.Start + p.SubOffset;
                int k = 0;
                for (int i = fileClips.Count - 1; i > 0; i--) if (t >= fileClips[i].Item2 - 1e-6) { k = i; break; }
                int ni = nowClips.FindIndex(x => (int)x.Item1 == k);
                if (ni < 0) { lostSubs++; continue; }
                double d = nowClips[ni].Item2 - fileClips[k].Item2;
                c.Start += d; c.End += d;
            }
            _subs.Add(c);
        }
        if (lostSubs > 0) notes.Add(Loc.F("project.lost_subs", lostSubs));
#if MAC
        if (p.Stabilize && !FF.CanStabilize) notes.Add(Loc.T("mac.no_stabilize"));
#endif
        if (notes.Count > 0) _linkNote = string.Join(" · ", notes);
        // project without a style (created with the CLI): the CLI's default style (Headless: new SubStyle()); previously the last choice on this
        // computer was kept and the app's output differed from the CLI's (IP8)
        _subStyle = p.SubStyle ?? new SubStyle(); _subVis.St = _subStyle;
        _subFile = p.SubFile; _subOffset = p.SubOffset; _subBurn = p.SubBurn; _subSaveSrt = p.SubSaveSrt;
        BuildSubTab(); SyncSubTimeline();

        // smart tools
        _denoise = p.Denoise; _normalize = p.Normalize; _duck = p.Duck; _stabilize = p.Stabilize; _lut = p.Lut != null && File.Exists(p.Lut) ? p.Lut : null;
        SyncTools();
        _ai = p.Ai ?? new AiFx(); SyncAi();

        // media panel: files saved with the project (those still present)
        _media.Clear();
        await ImportMedia((p.Media ?? new()).Where(File.Exists), false);
        RebuildMediaTiles();

        _resumeAt = Math.Clamp(p.Pos, 0, Dur);
        ApplyLook();
        RefreshAll();
        if (_loaded) Seek(_resumeAt);
    }

    async Task NewProject()
    {
        if (!await ConfirmDiscard()) return;
        Pause();
        if (_fc != FcKind.None) EndFrameCrop(false);
        if (_cropEdit) EndCropEdit();
        Player.Close();
        _loaded = false;
        _src = null; _info = null; _clips.Clear(); _curClip = 0;
        _media.Clear(); RebuildMediaTiles();
        _segs = new(); _sel = -1; _in = _out = null;
        _undoMute++;
        try { ResetProjectState(); }
        finally { _undoMute--; }
        ClearUndo();
        TL.Duration = 0; TL.Thumbs = null; TL.Peaks = null; TL.ThumbSets = null; TL.ClipBounds = null; TL.Playhead = 0;
        _pos = 0;
        VideoImage.Source = null;
        DropZone.Visibility = Visibility.Visible;
        InfoChip.Visibility = Visibility.Collapsed;
        _projPath = null; _savedJson = null;
        ClipsListChanged();
        RefreshAll();
        UpdateTitle();
        BuildRecentPanel();
    }

    /// Resets the project's settings: layers, subtitles, music, look, fades, rotation, crop, effect,
    /// audio tools, LUT, AI. Clips, parts and the media panel are the caller's job. Records no undo step (the caller mutes it).
    void ResetProjectState()
    {
        _layers.Clear(); _selLayer = null; _dragL = null; _layerDragging = false;
        _tracks.Clear(); ClearSelectionState();
        RebuildVisuals(); CleanupPlayers(); RefreshLayerRows(); BuildEditor(); RefreshLayerBars();
        _subs.Clear(); _subFile = null; _subOffset = 0; _subBurn = true; _subSaveSrt = false;
        BuildSubTab(); SyncSubTimeline();
        if (_mp3Path != null) RemoveMp3();
        PMp3Vol.Value = 1; PMp3Off.Value = 0; ChkMp3Loop.IsChecked = false; _mp3In = _mp3Len = 0; _mp3FadeIn = _mp3FadeOut = 0;
        _crop = null; _cropAspect = 0; _cropRot = 0; _canvasA = 0; _canvasBg = "black"; _clipFill = ClipFrame.DefaultFill;
        _g.Bright = 0; _g.Contrast = 1; _g.Sat = 1; _g.Gamma = 1; _g.Speed = 1; _g.Volume = 1;
        _rot = 0; ChkFlipH.IsChecked = false; ChkFlipV.IsChecked = false; ChkMute.IsChecked = false;
        PFadeIn.Value = 0; PFadeOut.Value = 0;
        _fxKey = "none"; _fxK = 1; _pFxK.Value = 1; MarkEffect(); ApplyEffect();
        _denoise = _normalize = _duck = _stabilize = false; _lut = null; SyncTools();
        _ai = new AiFx(); SyncAi();
        ClearBeats();
        _linkWarned.Clear(); _linkNote = null;
        LoadProjectLook();
    }

    void UpdateTitle()
    {
        // only the project name in the title bar (UX round 1); clips in the tooltip
        string vid = _clips.Count > 0 ? Path.GetFileName(_clips[0].Path) + (MultiClip ? $" +{_clips.Count - 1}" : "") : Loc.T("project.no_video");
        FileTitle.Text = _projPath != null ? Path.GetFileNameWithoutExtension(_projPath) : Loc.T("project.untitled");
        BtnProject.ToolTip = (_projPath != null ? _projPath : Loc.T("project.unsaved")) + $"\n{vid}\n" + Loc.T("project.menu_tip");
        Title = (_projPath != null ? Path.GetFileNameWithoutExtension(_projPath) + " — " : "") + Loc.T("main.window_title");
    }

    // ================================================================ recent projects / autosave
    static List<string> Recent()
    {
        try { return File.Exists(RecentFile) ? File.ReadAllLines(RecentFile).Where(l => l.Length > 0).ToList() : new(); } catch { return new(); }
    }

    void AddRecent(string p)
    {
        try
        {
            var l = Recent();
            l.RemoveAll(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase));
            l.Insert(0, p);
            Directory.CreateDirectory(AppData);
            File.WriteAllLines(RecentFile, l.Take(15));
        }
        catch { }
        BuildRecentPanel();
    }

    void AutoSave()
    {
        if (!_loaded) return;
        try
        {
            var json = JsonSerializer.Serialize(Capture(), ProjJson);
            if (json == _autoJson) return;
            Directory.CreateDirectory(AppData);
            File.WriteAllText(AutoFile, json);
            _autoJson = json;
        }
        catch { }
    }

    /// Start screen: recent projects and the session before closing
    void BuildRecentPanel()
    {
        RecentPanel.Children.Clear();
        if (File.Exists(AutoFile))
        {
            var b = new Button { Content = Loc.F("project.restore_session", File.GetLastWriteTime(AutoFile).ToString("dd.MM HH:mm")), Height = 32, Margin = new Thickness(0, 0, 0, 12), ToolTip = Loc.T("project.restore_session_tip") };
            b.Click += (s, e) => _ = OpenProject(AutoFile, true, null);
            RecentPanel.Children.Add(b);
        }
        var rec = Recent().Where(File.Exists).Take(Math.Clamp(AppSettings.Cur.RecentCount, 1, 15)).ToList();
        if (rec.Count == 0) return;
        RecentPanel.Children.Add(new TextBlock { Text = Loc.T("project.recent"), Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(0, 0, 0, 6) });
        foreach (var r in rec)
        {
            string path = r;
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = Path.GetFileNameWithoutExtension(r), Foreground = Brushes.White, FontSize = Fs(12.5) });
            sp.Children.Add(new TextBlock { Text = $"{File.GetLastWriteTime(r):dd.MM.yyyy HH:mm}  ·  {Path.GetDirectoryName(r)}", Foreground = (Brush)FindResource("TextFaint"), FontSize = Fs(10.5), TextTrimming = TextTrimming.CharacterEllipsis });
            var row = new Border { Child = sp, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 4), CornerRadius = new CornerRadius(7), Background = (Brush)FindResource("Bg2"), Cursor = Cursors.Hand };
            row.MouseEnter += (s, e) => row.Background = (Brush)FindResource("Bg3");
            row.MouseLeave += (s, e) => row.Background = (Brush)FindResource("Bg2");
            row.MouseLeftButtonUp += (s, e) => _ = OpenProject(path);
            RecentPanel.Children.Add(row);
        }
    }

    // ================================================================ menu
    void ShowProjectMenu()
    {
        var m = new ContextMenu { PlacementTarget = BtnProject, Placement = PlacementMode.Bottom };
        MenuItem It(string h, string g, Action a, bool en = true) { var i = new MenuItem { Header = h, InputGestureText = g, IsEnabled = en }; i.Click += (s, e) => a(); return i; }
        m.Items.Add(It(Loc.T("project.new"), "Ctrl+N", () => _ = NewProject()));
        m.Items.Add(It(Loc.T("project.open_menu"), "Ctrl+Shift+O", PickProject));
        m.Items.Add(It(Loc.T("common.save"), "Ctrl+S", () => _ = SaveProject(false), _loaded));
        m.Items.Add(It(Loc.T("project.save_as"), "Ctrl+Shift+S", () => _ = SaveProject(true), _loaded));
        m.Items.Add(new Separator());
        // edit: undo / redo and this session's steps
        AddUndoMenuItems(m, true);
        m.Items.Add(new Separator());
        // templates: fill the edit (transitions, text, music, effects, speeds) with new videos
        m.Items.Add(It(Loc.T("project.save_template"), "", SaveAsTemplate, _loaded));
        var tpl = new MenuItem { Header = Loc.T("project.from_template") };
        foreach (var t in Templates_List()) { string p = t; tpl.Items.Add(It(Path.GetFileNameWithoutExtension(t), "", () => _ = NewFromTemplate(p))); }
        if (tpl.Items.Count > 0) tpl.Items.Add(new Separator());
        tpl.Items.Add(It(Loc.T("project.pick_template"), "", () => { var d = new OpenFileDialog { Filter = Loc.T("project.template_filter"), InitialDirectory = TemplateDir }; if (d.ShowDialog(this) == true) _ = NewFromTemplate(d.FileName); }));
        m.Items.Add(tpl);
        m.Items.Add(new Separator());
        var rec = new MenuItem { Header = Loc.T("project.recent") };
        foreach (var r in Recent().Where(File.Exists).Take(12)) { string p = r; rec.Items.Add(It(Path.GetFileNameWithoutExtension(r), File.GetLastWriteTime(r).ToString("dd.MM HH:mm"), () => _ = OpenProject(p))); }
        rec.IsEnabled = rec.Items.Count > 0;
        m.Items.Add(rec);
        var hist = new MenuItem { Header = Loc.T("project.history") };
        if (_projPath != null)
            foreach (var f in ProjectHistory.Entries(_projPath).Take(30))
            {
                string fp = f, real = _projPath;
                string label = ProjectHistory.Label(f);
                hist.Items.Add(It(label, "", () => _ = OpenProject(fp, true, real)));
            }
        hist.IsEnabled = hist.Items.Count > 0;
        hist.ToolTip = Loc.T("project.history_tip");
        m.Items.Add(hist);
        m.Items.Add(new Separator());
        m.Items.Add(It(Loc.T("project.open_folder"), "", () =>
        {
            var dir = _projPath != null ? Path.GetDirectoryName(_projPath) : ProjDir;
            Directory.CreateDirectory(dir);
            OpenFolder(dir);
        }));
        m.IsOpen = true;
    }
}
