using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace VideoEditor;

/// Smart tools: audio (denoise, normalize, music ducking), LUT, stabilization, silence cutting,
/// beat markers, speed ramps, reverse playback
public partial class MainWindow
{
    bool _denoise, _normalize, _duck, _stabilize;
    string _lut;
    StackPanel _toolsHost, _toolsAudioHost;

    void InitTools()
    {
        // UI2: the inspector's Project page. Smart tools (edit + picture) at the top of the Tools tab,
        // audio enhancement at the end of the Audio tab (after the video's audio and music)
        _toolsHost = new StackPanel();
        ProjTools.Children.Insert(0, Card(_toolsHost));
        _toolsAudioHost = new StackPanel();
        ProjAudio.Children.Add(Card(_toolsAudioHost));
        BuildTools();
    }

    /// Rebuilds the card when a project is opened / changed
    void SyncTools() { BuildTools(); ApplyLut(); ApplyPreviewTools(); }

    void ToolsChanged() { UpdateExportNote(); UpdateTitle(); ApplyPreviewTools(); }

    /// Preview counterpart of the tools (consistency-17, audio-12): denoise goes on the main video's audio stream (the export filter),
    /// stabilization's 3% zoom goes on the video (layers don't grow, as on export). Deshake and loudness normalization are export-only:
    /// the "export only" badge in the preview corner says so.
    void ApplyPreviewTools()
    {
        Player.SetAudioFilter(_denoise ? FF.DenoiseFilter : null);
        double z = _stabilize && FF.CanStabilize ? FF.StabZoom : 1;
        if (VideoHost.RenderTransform is not ScaleTransform st || Math.Abs(st.ScaleX - z) > 1e-6)
        {
            VideoHost.RenderTransformOrigin = Centre;
            VideoHost.RenderTransform = Math.Abs(z - 1) < 1e-6 ? Transform.Identity : new ScaleTransform(z, z);
        }
        UpdateExportOnlyBadge();
    }

    void BuildTools()
    {
        if (_toolsHost == null) return;
        _toolsHost.Children.Clear();
        _toolsAudioHost.Children.Clear();
        _toolsHost.Children.Add(SecTitle(Loc.T("tools.title")));
        _toolsAudioHost.Children.Add(SecTitle(Loc.T("tools.audio_title")));
        // noun: undo label ("Noise reduction turned on")
        CheckBox Ck(string text, string noun, string tip, bool v, Action<bool> set)
        {
            var c = new CheckBox { Content = text, IsChecked = v, ToolTip = tip, Margin = new Thickness(0, 0, 0, 8) };
            c.Checked += (s, e) => { PushUndo(Loc.F("tools.undo_on", noun)); set(true); ToolsChanged(); };
            c.Unchecked += (s, e) => { PushUndo(Loc.F("tools.undo_off", noun)); set(false); ToolsChanged(); };
            return c;
        }
        _toolsAudioHost.Children.Add(Ck(Loc.T("tools.denoise"), Loc.T("tools.denoise_noun"), Loc.T("tools.denoise_tip"), _denoise, v => _denoise = v));
        _toolsAudioHost.Children.Add(Ck(Loc.T("tools.duck"), Loc.T("tools.duck_noun"), Loc.T("tools.duck_tip"), _duck, v => _duck = v));
        var norm = Ck(Loc.T("tools.normalize"), Loc.T("tools.normalize_noun"), Loc.T("tools.normalize_tip"), _normalize, v => _normalize = v);
        norm.Margin = new Thickness(0, 0, 0, 2);
        _toolsAudioHost.Children.Add(norm);
        // audio-12: what is and isn't heard in the preview (stated explicitly)
        _toolsAudioHost.Children.Add(Hint(Loc.T("tools.audio_hint"), 6));

        _toolsHost.Children.Add(Lbl(Loc.T("tools.edit")));
        var row = new UniformGrid2();
        row.Add(ToolBtn("", Loc.T("tools.cut_silence"), Loc.T("tools.cut_silence_tip"), () => _ = CutSilences()),
                ToolBtn("", Loc.T("tools.find_beats"), Loc.T("tools.find_beats_tip"), () => _ = FindBeats()));
        _toolsHost.Children.Add(row.Grid);
        var row2 = new UniformGrid2();
        row2.Add(ToolBtn("", Loc.T("tools.split_beats"), Loc.T("tools.split_beats_tip"), SplitAtBeats),
                 ToolBtn("", Loc.T("tools.clear_beats"), Loc.T("tools.clear_beats_tip"), () => { ClearBeats(); TL.Refresh(); }));
        row2.Grid.Margin = new Thickness(0, 6, 0, 12);
        _toolsHost.Children.Add(row2.Grid);

        // ---- picture
        _toolsHost.Children.Add(Lbl(Loc.T("tools.picture")));
        if (FF.CanStabilize) _toolsHost.Children.Add(Ck(Loc.T("tools.stabilize"), Loc.T("tools.stabilize_noun"), Loc.T("tools.stabilize_tip"), _stabilize, v => _stabilize = v));
        var lg = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        lg.ColumnDefinitions.Add(new ColumnDefinition());
        lg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lg.Children.Add(new TextBlock { Text = _lut == null ? Loc.T("tools.lut_none") : Loc.F("tools.lut_name", Path.GetFileName(_lut)), Foreground = (Brush)FindResource(_lut == null ? "TextDim" : "Text"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var lb = new StackPanel { Orientation = Orientation.Horizontal };
        var pick = new Button { Content = _lut == null ? Loc.T("tools.lut_load") : Loc.T("tools.change"), Height = 28, Padding = new Thickness(10, 0, 10, 0), ToolTip = Loc.T("tools.lut_tip") };
        pick.Click += (s, e) =>
        {
            var d = new OpenFileDialog { Filter = Loc.T("tools.lut_filter"), Title = Loc.T("tools.lut_pick_title") };
            if (d.ShowDialog(this) != true) return;
            PushUndo(_lut == null ? Loc.T("tools.lut_loaded_undo") : Loc.T("tools.lut_changed_undo"));
            _lut = d.FileName; ApplyLut(); BuildTools(); ToolsChanged();
        };
        lb.Children.Add(pick);
        if (_lut != null) lb.Children.Add(SmallIcon("", Loc.T("tools.lut_remove"), () => { PushUndo(Loc.T("tools.lut_removed_undo")); _lut = null; ApplyLut(); BuildTools(); ToolsChanged(); }, 28));
        Grid.SetColumn(lb, 1); lg.Children.Add(lb);
        _toolsHost.Children.Add(lg);
        _toolsHost.Children.Add(InfoLine(Loc.T("tools.speed_note"), 11, new Thickness(0, 8, 0, 0), Loc.T("tools.speed_note_tip")));
    }

    Button ToolBtn(string icon, string text, string tip, Action click)
    {
        var b = IconTextBtn(icon, text, click, new Thickness(0, 0, 3, 0));
        b.ToolTip = tip; b.Height = 32;
        return b;
    }

    /// Apply the LUT to the preview too
    void ApplyLut() => Player.SetExtra(_lut != null && File.Exists(_lut) ? FF.LutFilter(_lut) : null);

    // ================================================================ silence cutting
    async Task CutSilences()
    {
        if (!_loaded) return;
        BusyShow(Loc.T("tools.silence_busy"), true);
        List<(double a, double b)> cut;
        try { var clips = _clips.ToList(); cut = await Task.Run(() => SmartTools.SilenceCuts(clips)); }
        finally { BusyHide(); }
        if (cut.Count == 0) { Toast(_clips.Any(c => c.Info?.HasAudio == true) ? Loc.T("tools.no_silence") : Loc.T("tools.no_audio")); return; }
        double before = OutTotal;
        string cutTxt = cut.Count == 1 ? Loc.T("tools.silences_cut_one") : Loc.F("tools.silences_cut", cut.Count);
        PushUndo(cutTxt);
        foreach (var (a, b) in cut) _segs = SegOps.Remove(_segs, a, b);
        _sel = -1;
        RefreshAll();
        Toast(Loc.F("tools.silences_cut_toast", cutTxt, TimeFmt.Fmt(before - OutTotal)));
    }

    // ================================================================ beats
    // Beats are stored in their own clock; markers are converted to output time on every refresh (stay correct after cuts, speed, music moves):
    // with music, seconds of the music file (music plays in the output); without music, the video's audio: clip + second within clip (moves with content).
    List<double> _beatMusic;
    string _beatMusicPath;
    List<(ClipRef c, double t)> _beatClip;

    void ClearBeats() { _beatMusic = null; _beatMusicPath = null; _beatClip = null; TL.Beats = null; }

    /// Recomputes the beat markers (TL.Beats, output time) for the current edit and music
    void UpdateBeatMarks()
    {
        if (_beatMusic == null && _beatClip == null) { TL.Beats = null; return; }
        double tot = OutTotal;
        var list = new List<double>();
        if (_beatMusic != null)
        {
            if (_mp3Path == null || !string.Equals(_mp3Path, _beatMusicPath, StringComparison.OrdinalIgnoreCase)) { _beatMusic = null; TL.Beats = null; return; }
            double off = PMp3Off.Value - _mp3In;   // output position of the song's second 0 (trim included)
            bool loop = ChkMp3Loop.IsChecked == true && _mp3Dur > 0.5;
            double mA = MusicClip.Start(PMp3Off.Value), mB = MusicClip.End(PMp3Off.Value, _mp3In, _mp3Len, _mp3Dur, ChkMp3Loop.IsChecked == true, tot);
            // music starts at output second "off" (if negative, from inside the song); when looping it repeats every song length
            int reps = loop ? Math.Min(1000, (int)Math.Ceiling((tot - off) / _mp3Dur) + 1) : 1;
            for (int k = 0; k < reps; k++)
                foreach (var b in _beatMusic)
                {
                    double o = b + off + k * (loop ? _mp3Dur : 0);
                    if (o > 0.05 && o < tot - 0.05 && o >= mA - 1e-6 && o <= mB + 1e-6) list.Add(o);   // no beats in the trimmed part
                }
        }
        else
            foreach (var (c, t) in _beatClip)
            {
                if (!_clips.Contains(c)) continue;
                double s = c.Off + t;
                if (SegOps.IndexAt(_segs, s) < 0) continue;   // beats in cut regions are hidden
                double o = SrcToOut(s);
                if (o > 0.05 && o < tot - 0.05) list.Add(o);
            }
        list.Sort();
        TL.Beats = list;
    }

    async Task FindBeats()
    {
        if (!_loaded) return;
        string mp3 = _mp3Path;
        var clips = _clips.Where(c => c.Info?.HasAudio == true).ToList();
        if (mp3 == null && clips.Count == 0) { Toast(Loc.T("tools.beats_need_music")); return; }
        BusyShow(Loc.T("tools.beats_busy"), true);
        try
        {
            if (mp3 != null) { _beatMusic = await Task.Run(() => SmartTools.DetectBeats(mp3)); _beatMusicPath = mp3; _beatClip = null; }
            else
            {
                var res = new List<(ClipRef, double)>();
                foreach (var c in clips) { var p = c.Path; foreach (var b in await Task.Run(() => SmartTools.DetectBeats(p))) res.Add((c, b)); }
                _beatClip = res; _beatMusic = null;
            }
        }
        finally { BusyHide(); }
        UpdateBeatMarks(); TL.Refresh();
        int n = TL.Beats?.Count ?? 0;
        Toast(n == 0 ? Loc.T("tools.no_beats") : Loc.F(n == 1 ? "tools.beats_marked_one" : "tools.beats_marked", n, mp3 != null ? Loc.T("tools.beats_src_music") : Loc.T("tools.beats_src_video")));
    }

    void SplitAtBeats()
    {
        UpdateBeatMarks();
        if (TL.Beats == null || TL.Beats.Count == 0) { Toast(Loc.T("tools.find_beats_first")); return; }
        // current markers (output time) → source time; splitting doesn't change output time
        var at = TL.Beats.Select(o => SegOps.SrcTime(_segs, o, _g, true)).ToList();
        if (!at.Any(t => SegOps.Split(SegOps.Clone(_segs), t, 0.08, out _))) { Toast(Loc.T("tools.nothing_to_split")); return; }
        PushUndo(Loc.T("tools.split_beats_undo"));
        int n = 0;
        foreach (var t in at) if (SegOps.Split(_segs, t, 0.08, out _)) n++;
        RefreshAll();
        Toast(Loc.F(n == 1 ? "tools.split_beats_done_one" : "tools.split_beats_done", n));
    }

    // ================================================================ speed ramp / reverse playback
    void ApplyRamp(int idx, string key) => ApplyRampSegs(new List<int> { idx }, key);

    /// Speed curve: each segment is split into sub-segments that get speeds from the curve. One undo step; the new segments stay selected
    /// (the inspector shows "12 segments selected"; revert with 1× in the Speed tab or Ctrl+Z).
    void ApplyRampSegs(List<int> segs, string key)
    {
        if (MainLocked) { Toast(Loc.T("tools.v1_locked")); return; }
        segs = segs.Where(i => i >= 0 && i < _segs.Count).Distinct().OrderByDescending(i => i).ToList();
        if (segs.Count == 0) return;
        var r = SmartTools.Ramps.First(x => x.key == key);
        var made = segs.Select(i => (i, parts: SmartTools.Ramp(_segs[i], key))).Where(x => x.parts != null).ToList();
        if (made.Count == 0) { Toast(Loc.T("tools.ramp_too_short")); return; }
        string rn = r.name.Split('(')[0].Trim();
        PushUndo(made.Count == 1 ? Loc.F("tools.ramp_undo_one", made[0].i + 1, rn) : Loc.F("tools.ramp_undo_many", made.Count, rn));
        foreach (var (i, parts) in made) { _segs.RemoveAt(i); _segs.InsertRange(i, parts); }
        // new indices of the created segments (recomputed in ascending order)
        var sel = new List<int>();
        int shift = 0;
        foreach (var (i, parts) in made.OrderBy(x => x.i)) { int a = i + shift; for (int k = 0; k < parts.Count; k++) sel.Add(a + k); shift += parts.Count - 1; }
        SelectionBecame(SelKind.Seg); _sel = sel[0]; _selSegs.Clear(); _selSegs.UnionWith(sel);
        RefreshAll(); ApplyLook();
        Toast(Loc.F("tools.ramp_done", rn, TimeFmt.Fmt(OutTotal)));
    }

    void ToggleReverse(int idx)
    {
        if (idx < 0 || idx >= _segs.Count) return;
        PushUndo(_segs[idx].Reverse ? Loc.F("tools.reverse_off_undo_one", idx + 1) : Loc.F("tools.reverse_on_undo_one", idx + 1));
        _segs[idx].Reverse = !_segs[idx].Reverse;
        RefreshAll();
        Toast(_segs[idx].Reverse ? Loc.T("tools.reverse_on") : Loc.T("tools.reverse_off"));
    }

    /// Segment tools for the timeline context menu
    void AddSegmentTools(ContextMenu m, int idx)
    {
        if (idx < 0 || idx >= _segs.Count) return;
        m.Items.Add(new Separator());
        var ramp = new MenuItem { Header = Loc.T("tools.speed_ramp") };
        foreach (var (k, n, _) in SmartTools.Ramps) { string key = k; var mi = new MenuItem { Header = n }; mi.Click += (s, e) => ApplyRamp(idx, key); ramp.Items.Add(mi); }
        m.Items.Add(ramp);
        var rev = new MenuItem { Header = _segs[idx].Reverse ? Loc.T("tools.reverse_menu_off") : Loc.T("tools.reverse_menu_on"), IsCheckable = false };
        rev.Click += (s, e) => ToggleReverse(idx);
        m.Items.Add(rev);
    }
}
