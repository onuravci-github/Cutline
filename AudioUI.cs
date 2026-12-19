using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Path = System.IO.Path;

namespace VideoEditor;

/// WP5 — audio: volume and mute per segment / clip / layer, preview = export.
/// - Preview gain is BY SAMPLE TIME (FFPlayer.GainMap, AudioMix): on the main track segment volume × mute × edge smoothing × fades
///   (source seconds); on layers and music, fades (+ "duck under speech" for music) in output seconds. Volume = live level (V1 speaker,
///   layer volume, music volume), 0–3, clip-protected. Maps are rebuilt only when a relevant setting changes (_audioSig).
/// - Music preview is an FFPlayer (audio only): above 100% is audible.
/// - The audio menu lives in one place (FillSegAudioItems): right click, toolbar "Audio ▾", keyboard M (mute / unmute).
public partial class MainWindow
{
    int _audioSig;
    GainMap _mainMap, _mainMapNoFade, _fadeMap, _musicMap;

    /// Main-track gain at a source second (segment volume, mute, edge smoothing, fades). For tests and waveform drawing.
    public double MainGainAt(double src) => (_mainMap ?? GainMap.Const(1)).At(src);

    /// Percent text in the selected language ("%40" / "40%"); percent: 0–100+ (in percent)
    static string PctText(double percent) => Loc.F("audio.pct", percent);

    /// Rebuilds the preview gain maps if needed (called every frame; if the signature is unchanged it only writes layer positions)
    void UpdateAudioMaps(bool force = false)
    {
        if (!_loaded) return;
        var h = new HashCode();
        foreach (var s in _segs) { h.Add(s.Start); h.Add(s.End); h.Add(s.Speed); h.Add(s.Volume); h.Add(s.Mute); h.Add(s.Reverse); h.Add(s.AFadeIn); h.Add(s.AFadeOut); }
        h.Add(_mp3FadeIn); h.Add(_mp3FadeOut); h.Add(PMp3Off.Value); h.Add(_mp3In); h.Add(_mp3Len); h.Add(_mp3Dur); h.Add(ChkMp3Loop.IsChecked == true);
        h.Add(_g.Speed); h.Add(_g.Volume); h.Add(PFadeIn.Value); h.Add(PFadeOut.Value);
        foreach (var c in _clips) { h.Add(c.Off); h.Add(c.TransKind); h.Add(c.TransDur); }
        h.Add(_duck); h.Add(_mp3Path); h.Add(TL.Peaks); h.Add(ChkMute.IsChecked == true);
        int sig = h.ToHashCode();
        if (force || sig != _audioSig || _mainMap == null)
        {
            _audioSig = sig;
            var split = AudioMix.SplitAtClips(_segs, _clips, out var clipOf);
            _mainMap = AudioMix.MainMap(split, clipOf, _clips, _g, PFadeIn.Value, PFadeOut.Value);
            _mainMapNoFade = AudioMix.MainMap(split, clipOf, _clips, _g, 0, 0);
            double tot = SegOps.OutTotal(_segs, _g);
            _fadeMap = AudioMix.FadeMap(tot, PFadeIn.Value, PFadeOut.Value);
            bool mainHeard = ChkMute.IsChecked != true;
            _musicMap = _duck && _mp3Path != null && mainHeard && TL.Peaks != null
                ? AudioMix.DuckMap(TL.Peaks, TL.PeaksPerSec, _segs, _g, t => _mainMapNoFade.At(t), PFadeIn.Value, PFadeOut.Value)
                : _fadeMap;
            // UX round 2: the music's own fade in / out (same bounds as the export afade: MusicClip)
            if (_mp3Path != null && (_mp3FadeIn > 0.005 || _mp3FadeOut > 0.005))
            {
                double ma = MusicClip.Start(PMp3Off.Value), mb = MusicClip.End(PMp3Off.Value, _mp3In, _mp3Len, _mp3Dur, ChkMp3Loop.IsChecked == true, tot);
                _musicMap = GainMap.Mul(_musicMap, AudioMix.MusicFadeMap(ma, mb, _mp3FadeIn, _mp3FadeOut));
            }
            Player.GainMap = _mainMap;
            _mp3.GainMap = _musicMap;
            foreach (var p in _vplay.Values) p.GainMap = _fadeMap;
        }
        Player.GainOffset = CurOff; Player.GainScale = 1;
        // video layer: file second → output second = Start + (t − SrcIn) / speed
        foreach (var (L, p) in _vplay)
        {
            double sp = LayerLink.SpeedOf(L);
            p.GainScale = 1 / sp; p.GainOffset = L.Start - L.SrcIn / sp;
            if (p.GainMap != _fadeMap) p.GainMap = _fadeMap;
        }
    }

    /// Opens the music preview player (via ffmpeg; duration in MediaOpened)
    async Task OpenMusicPlayer(string p)
    {
        try
        {
            var info = await FF.Probe(p);
            if (!string.Equals(_mp3Path, p, StringComparison.OrdinalIgnoreCase)) return;
            _mp3.Open(p, info);
            _mp3Dur = info.Duration;
            _audioSig = 0;
            UpdateMusicBar();
        }
        catch (Exception ex) { Toast(Loc.F("audio.music_open_failed", ex.Message)); }
    }

    // ================================================================ menu: segment audio (right click, Audio ▾)
    /// Audio items for segments: mute / unmute, volume, all segments of this clip, the Audio tab on the right
    void FillSegAudioItems(ItemsControl m, List<int> segs, bool header)
    {
        segs = segs.Where(i => i >= 0 && i < _segs.Count).ToList();
        if (segs.Count == 0) return;
        bool muted = segs.All(i => _segs[i].Mute), locked = MainLocked;
        if (header)
        {
            double v0 = _segs[segs[0]].Volume ?? _g.Volume;
            m.Items.Add(new MenuItem { Header = segs.Count > 1 ? Loc.F("audio.segs_count", segs.Count) : Loc.F("audio.seg_now", segs[0] + 1, _segs[segs[0]].Mute ? Loc.T("audio.muted_word") : PctText(v0 * 100)), IsEnabled = false });
        }
        MI(m, muted ? Loc.T("audio.unmute") : Loc.T("audio.mute"), KeyOf("mute"), () => SetSegsMute(segs, !muted), !locked);
        var vol = header ? m : new MenuItem { Header = Loc.T("audio.volume") };
        if (header) m.Items.Add(new Separator());
        foreach (var v in new[] { 0.0, 0.25, 0.5, 0.75, 1, 1.5, 2, 3 })
        {
            double vv = v;
            MI(vol, (v <= 0 ? Loc.T("audio.pct_zero_muted") : PctText(v * 100)) + (v == 1 ? "  " + Loc.T("audio.normal_paren") : ""), null,
               () => { if (vv <= 0) SetSegsMute(segs, true); else SetSegsVolume(segs, Math.Abs(vv - _g.Volume) < 1e-9 ? null : vv); },
               !locked, !muted && vv > 0 && segs.All(i => Math.Abs((_segs[i].Volume ?? _g.Volume) - vv) < 0.005) || vv <= 0 && muted);
        }
        if (!header) m.Items.Add(vol);
        // split / ramped clip: all segments of the same video (audio-9)
        var same = ClipSegs(segs);
        if (same.Count > segs.Count)
        {
            var all = new MenuItem { Header = Loc.F("audio.clip_all_segs", same.Count) };
            bool allMuted = same.All(i => _segs[i].Mute);
            MI(all, allMuted ? Loc.T("audio.unmute_all") : Loc.T("audio.mute_all"), null, () => SetSegsMute(same, !allMuted), !locked);
            MI(all, Loc.T("audio.apply_to_all"), null, () => { SelectSegs(segs, segs[0]); ApplyAudioToWholeClip(); }, !locked);
            MI(all, Loc.T("audio.select_all"), null, () => { SelectSegs(same, segs[0]); ShowInspectorTab(InspKind.Clip, "audio"); });
            if (header) m.Items.Add(new Separator());
            m.Items.Add(all);
        }
        if (header) { m.Items.Add(new Separator()); MI(m, Loc.T("audio.more"), null, () => OpenSegPanel(segs[0], "audio")); }
    }

    /// All segments of the same clips (files) as the selected segments
    List<int> ClipSegs(List<int> segs)
    {
        var clips = segs.Select(ClipOfSeg).Where(c => c != null).Distinct().ToList();
        return Enumerable.Range(0, _segs.Count).Where(i => segs.Contains(i) || clips.Contains(ClipOfSeg(i))).ToList();
    }

    /// Toolbar "Audio ▾": selected segments (without a selection, the segment at the playhead), video layer or music. Also opens the Audio tab on the right.
    void ShowAudioMenu()
    {
        if (!_loaded) return;
        var m = new ContextMenu { PlacementTarget = TlInlineHost, Placement = PlacementMode.Bottom };
        if (_selKind == SelKind.Music && _mp3Path != null)
        {
            m.Items.Add(new MenuItem { Header = Loc.F("audio.music_now", PctText(PMp3Vol.Value * 100)) + (MusicMuted ? " · " + Loc.T("audio.muted_word") : ""), IsEnabled = false });
            MI(m, MusicMuted ? Loc.T("audio.music_unmute") : Loc.T("audio.music_mute"), KeyOf("mute"), () => { ToggleTrack(Tracks.Music, "mute"); SyncInspector(); });
            m.Items.Add(new Separator());
            foreach (var v in new[] { 0.1, 0.25, 0.5, 0.75, 1, 1.5, 2 })
            {
                double vv = v;
                MI(m, PctText(v * 100) + (v == 1 ? "  " + Loc.T("audio.normal_paren") : ""), null, () => SetMusicVolume(vv), true, Math.Abs(PMp3Vol.Value - vv) < 0.005);
            }
            OpenMenu(m);
            return;
        }
        if (_selKind == SelKind.Layer)
        {
            var vids = SelectedLayers().Where(l => l.Kind == LayerKind.Video).ToList();
            if (vids.Count == 0) { Toast(Loc.T("audio.only_where")); return; }
            ShowInspectorTab(InspKind.Layer, "audio");
            var L = vids[0];
            if (!vids.Any(x => x.HasAudio)) { Toast(Loc.T("audio.video_no_audio")); return; }
            m.Items.Add(new MenuItem { Header = vids.Count > 1 ? Loc.F("audio.video_layers_count", vids.Count) : Loc.F("audio.video_layer_now", L.Mute ? Loc.T("audio.muted_word") : PctText(L.Volume * 100)), IsEnabled = false });
            bool muted = vids.All(x => x.Mute);
            MI(m, muted ? Loc.T("audio.unmute") : Loc.T("audio.mute"), KeyOf("mute"), () => SetLayersMute(vids, !muted));
            m.Items.Add(new Separator());
            foreach (var v in new[] { 0.25, 0.5, 0.75, 1, 1.5, 2, 3 })
            {
                double vv = v;
                MI(m, PctText(v * 100) + (v == 1 ? "  " + Loc.T("audio.normal_paren") : ""), null, () => SetLayerVolume(vids, vv), true, !muted && vids.All(x => Math.Abs(x.Volume - vv) < 0.005));
            }
            OpenMenu(m);
            return;
        }
        var segs = EditTargets(Loc.T("audio.what_audio"));
        if (segs == null) return;
        ShowInspectorTab(InspKind.Clip, "audio");
        FillSegAudioItems(m, segs, true);
        OpenMenu(m);
    }

    /// Music volume (same field as the slider, one undo step)
    void SetMusicVolume(double v)
    {
        if (_mp3Path == null) return;
        PushUndo(Loc.F("audio.music_volume", PctText(v * 100)));
        PMp3Vol.Value = Math.Clamp(v, 0, FFPlayer.MaxVolume);
        if (MusicMuted) ToggleTrack(Tracks.Music, "mute");
        UpdateInspHeader(); SyncInspector();
        Toast(Loc.F("audio.music_volume", PctText(v * 100)));
    }

    /// Keyboard M: mute / unmute the selection (segment, video layer, music). Without a selection, the segment at the playhead.
    void ToggleMuteSelection()
    {
        if (!_loaded) return;
        if (_selKind == SelKind.Music && _mp3Path != null) { ToggleTrack(Tracks.Music, "mute"); Toast(MusicMuted ? Loc.T("audio.music_muted") : Loc.T("audio.music_unmuted")); SyncInspector(); return; }
        if (_selKind == SelKind.Layer)
        {
            var vids = SelectedLayers().Where(l => l.Kind == LayerKind.Video && l.HasAudio).ToList();
            if (vids.Count == 0) { Toast(Loc.T("audio.layer_no_audio")); return; }
            SetLayersMute(vids, !vids.All(x => x.Mute));
            return;
        }
        var segs = _selKind == SelKind.Seg && SelectedSegs().Count > 0 ? SelectedSegs() : EditTargets(Loc.T("audio.what_mute"));
        if (segs == null || segs.Count == 0) return;
        SetSegsMute(segs, !segs.All(i => _segs[i].Mute));
    }

    // ================================================================ inspector: volume preset buttons (big, one click, like the Speed tab)
    /// UX round 1: the "Silent" preset was removed (level 0 was confused with Mute); muting is the big button at the top (MuteToggle)
    public static readonly double[] VolPresets = { 0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 3 };
    readonly Dictionary<double, Button> _cpVolBtns = new(), _lpVolBtns = new(), _mpVolBtns = new();

    /// Big "Mute" button (speaker icon; when on, "Muted · unmute"). At the top of the clip, video layer and music Audio pages.
    ToggleButton MuteToggle(string tip)
    {
        var icon = new TextBlock { Text = "\uE767", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock { Text = Loc.T("audio.mute"), Margin = new Thickness(8, 0, 0, 0), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        var t = new ToggleButton
        {
            Style = (Style)FindResource("Chip"), Height = 40, Margin = new Thickness(0, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Stretch, ToolTip = tip,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, text } },
        };
        void Upd() { bool on = t.IsChecked == true; icon.Text = on ? "\uE74F" : "\uE767"; text.Text = t.IsChecked == null ? Loc.T("audio.partly_muted") : on ? Loc.T("audio.muted_unmute") : Loc.T("audio.mute"); icon.Foreground = on ? (Brush)FindResource("Danger") : (Brush)FindResource("Text"); }
        t.Checked += (s, e) => Upd(); t.Unchecked += (s, e) => Upd(); t.Indeterminate += (s, e) => Upd();
        Upd();
        return t;
    }

    /// Volume preset buttons: 25% … 300% (also unmutes)
    UniformGrid VolPresetGrid(Action<double> click, Dictionary<double, Button> store)
    {
        var ug = new UniformGrid { Columns = 4, Margin = new Thickness(-3, 0, -3, 8) };
        store.Clear();
        foreach (var v in VolPresets)
        {
            double vv = v;
            var b = new Button
            {
                Height = 36, Margin = new Thickness(3), Padding = new Thickness(0),
                Content = new TextBlock { Text = PctText(v * 100), FontSize = 13, FontWeight = FontWeights.SemiBold },
                ToolTip = v == 1 ? Loc.T("audio.preset_normal_tip") : v < 1 ? Loc.F("audio.preset_lower_tip", PctText(v * 100)) : Loc.F("audio.preset_boost_tip", PctText(v * 100)),
            };
            b.Click += (s, e) => click(vv);
            store[v] = b;
            ug.Children.Add(b);
        }
        return ug;
    }

    void MarkVolPresets(Dictionary<double, Button> store, bool? muted, double? vol)
    {
        foreach (var (v, b) in store)
            MarkChoice(b, muted == false && vol.HasValue && Math.Abs(vol.Value - v) < 0.005);
    }

    // ================================================================ timeline: volume line (audio-16)
    /// The main-track volume line is dragged: the segment gets selected if it isn't, all selected segments get the same level (one undo step)
    void OnSegVolumeDrag(int idx, double v)
    {
        if (idx < 0 || idx >= _segs.Count || MainLocked) return;
        if (!(_selKind == SelKind.Seg && _selSegs.Contains(idx))) SelectSegs(new[] { idx }, idx);
        var segs = SelectedSegs();
        v = Math.Clamp(v, 0, AudioMix.MaxGain);
        SetSegsVolume(segs, Math.Abs(v - _g.Volume) < 1e-9 ? null : v, true);
    }

    // ================================================================ music strip waveform (UX round 1)
    string _musicPeaksPath;
    float[] _musicPeaks;
    double _musicPeakNorm = 1;

    /// Music peak values (100 per second). If missing they are computed in the background and the strip is refreshed when done.
    float[] MusicPeaksFor(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (string.Equals(_musicPeaksPath, path, StringComparison.OrdinalIgnoreCase)) return _musicPeaks;
        _musicPeaksPath = path; _musicPeaks = null; _musicPeakNorm = 1;
        if (!File.Exists(path)) return null;
        _ = Task.Run(async () =>
        {
            float[] r = null;
            try { r = await FF.Peaks(path, 100, CancellationToken.None); } catch { }
            await Dispatcher.InvokeAsync(() =>
            {
                if (!string.Equals(_musicPeaksPath, path, StringComparison.OrdinalIgnoreCase)) return;
                _musicPeaks = r ?? Array.Empty<float>();
                _musicPeakNorm = 0.9 / Math.Max(0.05, r is { Length: > 0 } ? r.Max() : 1);
                UpdateMusicBar();
            });
        });
        return null;
    }

    // ================================================================ video layer waveform (audio-15)
    readonly Dictionary<string, float[]> _layerPeaks = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _layerPeaksLoading = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, double> _layerPeakNorm = new(StringComparer.OrdinalIgnoreCase);
    double LayerPeakNorm(OverlayLayer L) => L.VideoPath != null && _layerPeakNorm.TryGetValue(L.VideoPath, out var n) ? n : 1;

    /// Audio peak values of the video layer's file (100 per second). If missing they are computed in the background and the bars are refreshed when done.
    float[] LayerPeaks(OverlayLayer L)
    {
        if (L.Kind != LayerKind.Video || !L.HasAudio || string.IsNullOrEmpty(L.VideoPath)) return null;
        if (_layerPeaks.TryGetValue(L.VideoPath, out var pk)) return pk;
        if (_layerPeaksLoading.Add(L.VideoPath) && File.Exists(L.VideoPath))
        {
            string path = L.VideoPath;
            _ = Task.Run(async () =>
            {
                float[] r = null;
                try { r = await FF.Peaks(path, 100, CancellationToken.None); } catch { }
                await Dispatcher.InvokeAsync(() =>
                {
                    _layerPeaks[path] = r ?? Array.Empty<float>();
                    _layerPeakNorm[path] = 0.9 / Math.Max(0.05, r is { Length: > 0 } ? r.Max() : 1);
                    _layerPeaksLoading.Remove(path);
                    RefreshLayerBars();
                });
            });
        }
        return null;
    }
}
