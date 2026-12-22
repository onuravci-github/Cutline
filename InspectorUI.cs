using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace VideoEditor;

/// UI2: right panel = INSPECTOR driven by the selection (like CapCut / Premiere: select → that thing's settings on the right).
///
/// Rules:
/// - With nothing selected, "Project" (whole video): General │ Color │ Audio │ Tools. With a main-track part selected, "Clip": Basic │ Speed │ Audio │ Color
///   (with multi-selection a setting applies to all; differing values show "—" in the box). With a layer selected, by its kind (LayersUI.BuildEditor),
///   with a subtitle line selected Line │ Style, with music selected the music settings. There is NO scope radio ("Where should settings apply?").
/// - The panel changes immediately with the selection (SyncInspector: RefreshAll, SelectLayer/BuildEditor, SelectSub, SelectMusic, ClearSelection).
///   The header (RightTitle / RightSub) always says what is being looked at. Clearing the selection returns to Project.
/// - Each kind remembers its last tab (_inspTabOf): clicking another clip while on the Speed tab keeps Speed open.
/// - Every change is a single labeled step via PushUndo (slider drags are merged).
/// - Programmatically: ShowInspectorTab(InspKind.Clip, "speed"), OpenSegPanel(idx, "speed"), SetSegsSpeed / SetSegsVolume / SetSegsMute /
///   SetSegsReverse / SetSegsColor / ApplyRampSegs, SetLayersSpeed. Buttons for tests: _cpSpeedBtns[0.5], _inspTabBtns["speed"].
public partial class MainWindow
{
    enum InspKind { Project, Clip, Layer, Sub, Music }
    InspKind _insp = InspKind.Project;
    string _inspGroup;
    readonly Dictionary<string, string> _inspTabOf = new();
    readonly Dictionary<string, RadioButton> _inspTabBtns = new();
    bool _inspSync, _inspTabSync, _cpSync;
    string _clipSig, _subSig;

    static readonly double[] SpeedPresets = { 0.25, 0.5, 0.75, 1, 1.5, 2, 3, 4 };
    static readonly (string key, string name)[] RampShort =
    {
        ("hero", Loc.T("insp.ramp.hero")), ("montage", Loc.T("insp.ramp.montage")), ("speedup", Loc.T("insp.ramp.speedup")), ("slowdown", Loc.T("insp.ramp.slowdown")), ("bullet", Loc.T("insp.ramp.bullet")),
    };

    static string Sx(double v) => v.ToString("0.##", CultureInfo.InvariantCulture) + "×";
    /// Time: the same mm:ss.ss format everywhere (UX round 1; except the ruler)
    static string T1(double t) => TimeFmt.Fmt(Math.Max(0, t));

    // ================================================================ setup
    void InitInspector()
    {
        BtnInspClear.Click += (s, e) => ClearSelection();
        _subEditor = new StackPanel();

        // Project > General: aspect chips (ShellUI.SetOutputAspect)
        ProjAspect.Children.Clear();
        _aspectChips.Clear();
        void Chip(string key, string name, string tip, double a)
        {
            var b = new Button { Content = name, Height = 30, MinWidth = 52, FontSize = 12, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 6), ToolTip = tip };
            b.Click += (s, e) => SetOutputAspect(a);
            _aspectChips[key] = b;
            ProjAspect.Children.Add(b);
        }
        Chip("orig", Loc.T("insp.aspect.original"), Loc.T("insp.aspect.original_tip"), 0);
        foreach (var (n, hint, a) in AspectPresets) Chip(n, n, n + " · " + hint, a);
        var crop = new Button { Height = 30, FontSize = 12, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 6), ToolTip = Loc.T("insp.aspect.edit_crop_tip") };
        crop.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = "\uE7A8", FontFamily = (FontFamily)FindResource("Icons"), FontSize = Fs(11), VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = Loc.T("insp.aspect.edit_crop"), Margin = new Thickness(6, 0, 0, 0) } } };
        crop.Click += (s, e) => { if (_loaded) TglCrop.IsChecked = true; };
        ProjAspect.Children.Add(crop);
        // edges: crop / black edges / blurred edges (IP7, preview-15)
        ProjFill.Children.Clear(); _fillChips.Clear();
        foreach (var (k, n, tip) in AspectFills)
        {
            string kk = k;
            var b = new Button { Content = n, Height = 30, FontSize = 12, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 6), ToolTip = tip };
            b.Click += (s, e) => SetAspectFill(kk);
            _fillChips[k] = b;
            ProjFill.Children.Add(b);
        }

        // Project > Color: look effect summary
        ProjFxCard.Child = FxSummary(out _projFxName, out _projFxK);

        // Project > Tools: AI person effects (in the library)
        var ai = new StackPanel();
        ai.Children.Add(SecTitle(Loc.T("insp.ai.title")));
        ai.Children.Add(InfoLine(Loc.T("insp.ai.info"), 11.5, new Thickness(0, 0, 0, 10), Loc.T("insp.ai.info_tip")));
        var aib = IconTextBtn("\uE99A", Loc.T("insp.ai.open"), () => ShowLibrary("ai"), new Thickness(0));
        aib.ToolTip = Loc.T("insp.ai.open_tip");
        ai.Children.Add(aib);
        ProjAiCard.Child = ai;

        SyncInspector();
    }

    // ================================================================ kind and tabs
    InspKind ComputeInspKind()
    {
        if (!_loaded) return InspKind.Project;
        return _selKind switch
        {
            SelKind.Seg when _sel >= 0 && _sel < _segs.Count => InspKind.Clip,
            SelKind.Layer when _selLayer != null && _layers.Contains(_selLayer) => InspKind.Layer,
            SelKind.Sub when (_subList?.SelectedIndex ?? -1) >= 0 && _subList.SelectedIndex < _subs.Count => InspKind.Sub,
            SelKind.Music when _musicSel && _mp3Path != null => InspKind.Music,
            _ => InspKind.Project,
        };
    }

    static (string key, string name)[] InspTabs(InspKind k, OverlayLayer L) => k switch
    {
        InspKind.Project => new[] { ("general", Loc.T("insp.tab.general")), ("color", Loc.T("insp.tab.color")), ("audio", Loc.T("insp.tab.audio")), ("tools", Loc.T("insp.tab.tools")) },
        InspKind.Clip => new[] { ("basic", Loc.T("insp.tab.basic")), ("speed", Loc.T("insp.tab.speed")), ("audio", Loc.T("insp.tab.audio")), ("color", Loc.T("insp.tab.color")) },
        InspKind.Sub => new[] { ("line", Loc.T("insp.tab.line")), ("style", Loc.T("insp.tab.style")) },
        InspKind.Music => new[] { ("music", Loc.T("insp.tab.music")) },
        _ => L?.Kind switch
        {
            LayerKind.Text or LayerKind.Template => new[] { ("text", Loc.T("insp.tab.text")), ("style", Loc.T("insp.tab.style")), ("anim", Loc.T("insp.tab.anim")) },
            // UX round 2: same set as a clip (Basic, Speed, Audio, Color) + Animation; mask is in Basic
            LayerKind.Video => new[] { ("basic", Loc.T("insp.tab.basic")), ("speed", Loc.T("insp.tab.speed")), ("audio", Loc.T("insp.tab.audio")), ("color", Loc.T("insp.tab.color")), ("anim", Loc.T("insp.tab.anim")) },
            LayerKind.Image => new[] { ("basic", Loc.T("insp.tab.basic")), ("mask", Loc.T("insp.tab.mask")), ("anim", Loc.T("insp.tab.anim")) },
            _ => new[] { ("basic", Loc.T("insp.tab.basic")), ("anim", Loc.T("insp.tab.anim")) },
        },
    };

    /// DD1: inspector tab icons (Segoe MDL2)
    static readonly Dictionary<string, string> InspTabIcons = new()
    {
        ["basic"] = "\uE91B", ["speed"] = "\uEC4A", ["audio"] = "\uE767", ["color"] = "\uE790", ["anim"] = "\uE916", ["mask"] = "\uE7C9",
        ["text"] = "\uE8D2", ["style"] = "\uE790", ["general"] = "\uE713", ["tools"] = "\uE90F", ["line"] = "\uE8BD",
    };

    static string InspGroup(InspKind k, OverlayLayer L) => k == InspKind.Layer ? "layer:" + (L?.Kind switch { LayerKind.Template => LayerKind.Text, var x => x }) : k.ToString();

    /// The open tab of the current kind
    string CurInspTab
    {
        get
        {
            var tabs = InspTabs(_insp, _selLayer);
            return _inspGroup != null && _inspTabOf.TryGetValue(_inspGroup, out var t) && tabs.Any(x => x.key == t) ? t : tabs[0].key;
        }
    }

    /// Builds / updates the right panel for the selection. Cheap: if kind and tab are unchanged it only refreshes values.
    void SyncInspector()
    {
        if (RightTabs == null || ProjectPage == null || _inspSync) return;
        _inspSync = true;
        try
        {
            var k = ComputeInspKind();
            var L = k == InspKind.Layer ? _selLayer : null;
            string group = InspGroup(k, L);
            bool kindChanged = k != _insp || group != _inspGroup;
            var prev = _insp;
            _insp = k; _inspGroup = group;
            var tabs = InspTabs(k, L);
            string tab = CurInspTab;
            if (kindChanged || _inspTabBtns.Count != tabs.Length)
            {
                BuildInspTabs(tabs, tab);
                RightScroll.ScrollToTop();
            }
            _inspTabSync = true;
            foreach (var (key, rb) in _inspTabBtns) { bool on = key == tab; if (rb.IsChecked != on) rb.IsChecked = on; }
            _inspTabSync = false;

            ProjectPage.Visibility = k == InspKind.Project ? Visibility.Visible : Visibility.Collapsed;
            ClipPage.Visibility = k == InspKind.Clip ? Visibility.Visible : Visibility.Collapsed;
            LayerTab.Visibility = k == InspKind.Layer ? Visibility.Visible : Visibility.Collapsed;
            SubPage.Visibility = k == InspKind.Sub ? Visibility.Visible : Visibility.Collapsed;
            MusicPage.Visibility = k == InspKind.Music ? Visibility.Visible : Visibility.Collapsed;
            if (prev == InspKind.Music && k != InspKind.Music) PlaceMusicBox(MusicHost);
            if (k != InspKind.Clip) _clipSig = null;
            if (k != InspKind.Sub) _subSig = null;

            switch (k)
            {
                case InspKind.Project: ShowProjectTab(tab); break;
                case InspKind.Clip: SyncClipPage(tab); break;
                case InspKind.Layer:
                    // content is in BuildEditor; build it if the tab or layer changed (and we were not called from inside BuildEditor)
                    if (!_inBuildEditor && (_layerSigL != _selLayer || _layerSigTab != tab)) Dispatcher.BeginInvoke(() => { if (_insp == InspKind.Layer && (_layerSigL != _selLayer || _layerSigTab != CurInspTab)) BuildEditor(); });
                    break;
                case InspKind.Sub: SyncSubPage(tab); break;
                case InspKind.Music: if (kindChanged || MusicPage.Children.Count == 0) BuildMusicPage(); else UpdateMusicValues(); break;
            }
            UpdateInspHeader();
        }
        finally { _inspSync = false; }
    }

    void BuildInspTabs((string key, string name)[] tabs, string cur)
    {
        _inspTabSync = true;
        RightTabs.Children.Clear();
        _inspTabBtns.Clear();
        RightTabs.Columns = tabs.Length;
        foreach (var (k, n) in tabs)
        {
            string key = k;
            // UX round 2: same font size for all kinds (fits with 5 tabs too). DD1: larger tabs with icons (Speed / Audio / Color at a glance)
            object content = n;
            if (InspTabIcons.TryGetValue(k, out var ig))
                content = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = ig, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center },
                        new TextBlock { Text = n, FontSize = Fs(11.5), Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                    },
                };
            var rb = new RadioButton { Style = (Style)FindResource("TabChip"), Content = content, GroupName = "insp", Height = content is string ? 30 : 46, IsChecked = k == cur, FontSize = 12, Padding = new Thickness(2, 0, 2, 0), ToolTip = n };
            rb.Checked += (s, e) => { if (!_inspTabSync) InspTabClicked(key); };
            _inspTabBtns[k] = rb;
            RightTabs.Children.Add(rb);
        }
        RightTabsHost.Visibility = tabs.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        _inspTabSync = false;
    }

    /// A sub-tab was clicked (mouse path; tests call ShowInspectorTab)
    void InspTabClicked(string key)
    {
        if (_inspGroup == null) return;
        _inspTabOf[_inspGroup] = key;
        RightScroll.ScrollToTop();
        SyncInspector();
        if (_insp == InspKind.Layer && !_inBuildEditor) BuildEditor();
    }

    /// Opens a tab in the inspector (remembered for kind k; shown immediately if that kind is currently open)
    void ShowInspectorTab(InspKind k, string tab)
    {
        string g = InspGroup(k, k == InspKind.Layer ? _selLayer : null);
        _inspTabOf[g] = tab;
        if (_insp == k && _inspGroup == g) { RightScroll.ScrollToTop(); SyncInspector(); if (k == InspKind.Layer) BuildEditor(); }
        else SyncInspector();
        if (RightPanel.Visibility != Visibility.Visible && AppSettings.Cur.RightHidden) { SetRightHidden(false); AppSettings.Cur.RightHidden = false; }
    }

    // ================================================================ header
    void UpdateInspHeader()
    {
        if (RightTitle == null) return;
        BtnInspClear.Visibility = _insp == InspKind.Project ? Visibility.Collapsed : Visibility.Visible;
        switch (_insp)
        {
            case InspKind.Clip:
            {
                var segs = SelectedSegs();
                RightIcon.Text = "\uE714";
                RightTitle.Text = Loc.T("insp.head.clip");
                if (segs.Count > 1) RightSub.Text = Loc.F("insp.head.segs_selected", segs.Count, T1(segs.Sum(i => _segs[i].Len / SegOps.SpeedOf(_segs[i], _g))));
                else if (segs.Count == 1)
                {
                    int i = segs[0];
                    var (oa, ob) = SegOutRange(i);
                    RightSub.Text = Loc.F("insp.head.seg_info", Path.GetFileName(ClipOfSeg(i)?.Path ?? ""), i + 1, T1(oa), T1(ob));
                }
                else RightSub.Text = "";
                break;
            }
            case InspKind.Layer:
            {
                var L = _selLayer;
                RightIcon.Text = L.Kind switch { LayerKind.Video => "\uE714", LayerKind.Image => "\uE8B9", LayerKind.Shape => "\uE790", _ => "\uE8D2" };
                RightTitle.Text = L.Kind switch { LayerKind.Video => Loc.T("insp.head.video_layer"), LayerKind.Image => Loc.T("insp.head.image"), LayerKind.Shape => Loc.T("insp.head.drawing"), LayerKind.Template => Loc.T("insp.head.title"), _ => Loc.T("insp.head.text") };
                RightSub.Text = _selLayers.Count > 1 ? Loc.F("insp.head.layers_selected", _selLayers.Count) : $"{Tracks.Name(Math.Max(0, L.Track))} · {LayerTitle(L)} · {T1(L.Start)}–{T1(L.End)}"
                    + (L.Kind == LayerKind.Video && Math.Abs(LayerLink.SpeedOf(L) - 1) > 1e-3 ? " · " + Sx(LayerLink.SpeedOf(L)) : "")
                    + (L.Kind == LayerKind.Video && L.HasAudio && L.Mute ? " · " + Loc.T("insp.head.muted") : "");
                break;
            }
            case InspKind.Sub:
            {
                int i = _subList?.SelectedIndex ?? -1;
                RightIcon.Text = "\uED1E";
                RightTitle.Text = Loc.T("insp.head.subtitle");
                RightSub.Text = i >= 0 && i < _subs.Count ? Loc.F("insp.head.sub_line", i + 1, _subs.Count, T1(SrcToOut(_subs[i].Start + _subOffset)), T1(SrcToOut(_subs[i].End + _subOffset))) : "";
                break;
            }
            case InspKind.Music:
                RightIcon.Text = "\uEC4F";
                RightTitle.Text = Loc.T("insp.head.music");
                RightSub.Text = _mp3Path != null ? Loc.F("insp.head.music_info", Path.GetFileName(_mp3Path), PMp3Vol.Value * 100) + (MusicMuted ? " · " + Loc.T("insp.head.muted") : "") : "";
                break;
            default:
                RightIcon.Text = "\uE713";
                RightTitle.Text = Loc.T("insp.head.project");
                RightSub.Text = _loaded ? Loc.F("insp.head.whole_video", T1(OutTotal)) + (MultiClip ? " · " + Loc.F("insp.head.clips", _clips.Count) : "") : Loc.T("insp.head.no_video");
                break;
        }
        UpdateTlInline();   // DD2: the inline Speed / Volume in the toolbar stays in sync with the inspector
    }

    // ================================================================ Project
    readonly Dictionary<string, Button> _aspectChips = new();
    readonly Dictionary<string, Button> _fillChips = new();
    TextBlock _projFxName;
    ParamRow _projFxK;

    void ShowProjectTab(string tab)
    {
        ProjGeneral.Visibility = tab == "general" ? Visibility.Visible : Visibility.Collapsed;
        ProjColor.Visibility = tab == "color" ? Visibility.Visible : Visibility.Collapsed;
        ProjAudio.Visibility = tab == "audio" ? Visibility.Visible : Visibility.Collapsed;
        ProjTools.Visibility = tab == "tools" ? Visibility.Visible : Visibility.Collapsed;
        UpdateAspectChips();
        UpdateFxSummaries();
    }

    void UpdateAspectChips()
    {
        if (_aspectChips.Count == 0) return;
        double ca = CurAspect();
        string cur = ReframeOn ? "9:16" : ca <= 0 ? "orig" : AspectName(ca);
        foreach (var (n, b) in _aspectChips) MarkChoice(b, n == cur);
        string f = CurFill;
        // DD fix 2: at the original aspect with all clips at the video's aspect, edges are invisible: the choice is dimmed (still selectable)
        bool fx = EdgeHasEffect();
        foreach (var (k, b) in _fillChips) { MarkChoice(b, k == f); b.IsEnabled = !ReframeOn; b.Opacity = fx ? 1 : 0.45; }
    }

    /// Selected preset button: neutral light background + thin purple border (UX round 1: solid purple only for Export)
    void MarkChoice(Button b, bool on)
    {
        b.Background = (Brush)FindResource(on ? "Bg4" : "Bg2");
        b.BorderBrush = (Brush)FindResource(on ? "Accent" : "Line");
        b.Foreground = on ? Brushes.White : (Brush)FindResource("Text");
    }

    /// Look effect summary (whole video): name, strength, "Choose effect" (library)
    StackPanel FxSummary(out TextBlock name, out ParamRow k)
    {
        var sp = new StackPanel();
        sp.Children.Add(SecTitle(Loc.T("insp.fx.title")));
        var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var nm = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        g.Children.Add(nm);
        var pick = new Button { Content = Loc.T("insp.fx.change"), Height = 28, FontSize = 12, Padding = new Thickness(10, 0, 10, 0), ToolTip = Loc.T("insp.fx.change_tip") };
        pick.Click += (s, e) => ShowLibrary("fx");
        Grid.SetColumn(pick, 1);
        g.Children.Add(pick);
        var rm = new Button { Style = (Style)FindResource("IconButton"), Content = "\uE74D", Width = 28, Height = 28, FontSize = 12, Margin = new Thickness(4, 0, 0, 0), ToolTip = Loc.T("insp.fx.remove") };
        rm.Click += (s, e) => SelectEffect("none");
        Grid.SetColumn(rm, 2);
        g.Children.Add(rm);
        sp.Children.Add(g);
        nm.Tag = (rm, pick);
        var p = NewParam(Loc.T("insp.fx.strength"), 0, 1, 1, 0.01, 100, "0");
        p.Margin = new Thickness(0, 4, 0, 0);
        p.ValueChanged += v =>
        {
            if (_fxKey == "none") return;
            PushUndo(Loc.T("insp.fx.undo_strength"), "fxk");
            _fxK = v; _pFxK.Value = v;
            _fxDebounce.Stop(); _fxDebounce.Start();
        };
        sp.Children.Add(p);
        name = nm; k = p;
        return sp;
    }

    TextBlock _cpFxName;
    ParamRow _cpFxK;

    void UpdateFxSummaries()
    {
        foreach (var (nm, k) in new[] { (_projFxName, _projFxK), (_cpFxName, _cpFxK) })
        {
            if (nm == null || k == null) continue;
            nm.Text = _fxKey == "none" ? Loc.T("insp.fx.none") : Effects.Name(_fxKey);
            if (nm.Tag is (Button rmb, Button pkb)) { rmb.Visibility = _fxKey == "none" ? Visibility.Collapsed : Visibility.Visible; pkb.Content = _fxKey == "none" ? Loc.T("insp.fx.choose") : Loc.T("insp.fx.change"); }
            k.Visibility = _fxKey == "none" ? Visibility.Collapsed : Visibility.Visible;   // without an effect the card is a single row
            nm.Foreground = (Brush)FindResource(_fxKey == "none" ? "TextDim" : "Text");
            k.IsEnabled = _fxKey != "none";
            if (!k.IsKeyboardFocusWithin) k.Value = _fxK;
        }
    }

    // ================================================================ Clip (main-track parts)
    ParamRow _cpSpeed, _cpVol, _cpBright, _cpContrast, _cpSat, _cpGamma;
    TextBlock _cpInfo, _cpDur, _cpAudioNote;
    CheckBox _cpRev, _cpPitch;
    ParamRow _cpFadeIn, _cpFadeOut;
    ToggleButton _cpMute;
    readonly Dictionary<double, Button> _cpSpeedBtns = new();
    readonly Dictionary<string, Border> _rampTiles = new();
    TextBox _cpIn, _cpOut;

    StackPanel CPCard(string title, Panel into = null)
    {
        var sp = new StackPanel();
        if (title != null) sp.Children.Add(SecTitle(title));
        (into ?? ClipPage).Children.Add(Card(sp));
        return sp;
    }

    ParamRow NewParam(string label, double min, double max, double def, double step, double scale, string fmt, bool unbounded = false)
    {
        var p = new ParamRow { Label = label, Min = min, Max = max, Default = def, Step = step, Scale = scale, Format = fmt, Unbounded = unbounded };
        p.BeginInit(); p.EndInit();
        return p;
    }

    /// Clip inspector: builds if the selection or tab changed, otherwise refreshes the values
    void SyncClipPage(string tab)
    {
        var segs = SelectedSegs();
        string sig = $"{tab}|{string.Join(",", segs)}|{_segs.Count}";
        if (sig != _clipSig) { _clipSig = sig; BuildClipPage(tab, segs); }
        UpdateClipValues();
    }

    void BuildClipPage(string tab, List<int> segs)
    {
        ClipPage.Children.Clear();
        _cpSpeed = _cpVol = _cpBright = _cpContrast = _cpSat = _cpGamma = _cpFxK = null;
        _cpInfo = _cpDur = _cpAudioNote = _cpFxName = null; _cpMute = null; _cpRev = _cpPitch = null; _cpIn = _cpOut = null; _cpFadeIn = _cpFadeOut = null;
        _cpSpeedBtns.Clear(); _rampTiles.Clear();
        _cfZoom = _cfX = _cfY = _cfAngle = null; _cfFlipH = _cfFlipV = null; _cfNote = null; _cfFill.Clear(); _cfMore = null; _cfMoreSp = null;
        if (segs.Count == 0) return;
        if (MainLocked) ClipPage.Children.Add(new TextBlock { Text = Loc.T("insp.clip.locked_note"), Foreground = (Brush)FindResource("Io"), FontSize = Fs(11.5), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 10) });
        switch (tab)
        {
            case "speed": BuildClipSpeed(segs); break;
            case "audio": BuildClipAudio(segs); break;
            case "color": BuildClipColor(segs); break;
            default: BuildClipBasic(segs); break;
        }
    }

    ClipRef ClipOfSeg(int i) => _clips.Count == 0 || i < 0 || i >= _segs.Count ? null : _clips[Math.Clamp(ClipAt(_segs[i].Start + 1e-6), 0, _clips.Count - 1)];

    (double a, double b) SegOutRange(int i)
    {
        double a = 0;
        for (int k = 0; k < i && k < _segs.Count; k++) a += _segs[k].Len / SegOps.SpeedOf(_segs[k], _g);
        return (a, a + _segs[i].Len / SegOps.SpeedOf(_segs[i], _g));
    }

    // ---- Basic
    void BuildClipBasic(List<int> segs)
    {
        // UX round 2: Basic = THIS CLIP's view (like CapCut): edges, scale, position, rotate, mirror. Rotating the whole video is in Project > General.
        BuildClipFrameCard(segs);

        // DD1: file info and the in-clip trim boxes are in Details too (numbers should not take up the main space)
        _cpInfo = new TextBlock { FontSize = 12, Foreground = (Brush)FindResource("TextDim"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 10), Cursor = Cursors.Help };
        _cfMoreSp.Children.Add(_cpInfo);

        if (segs.Count == 1)
        {
            int i = segs[0];
            var trim = new StackPanel();
            trim.Children.Add(Lbl(Loc.T("insp.clip.trim")));
            _cfMoreSp.Children.Add(trim);
            var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            TextBox Box(bool start)
            {
                var c = ClipOfSeg(i);
                double off = c?.Off ?? 0;
                return MiniBox(TimeFmt.Fmt((start ? _segs[i].Start : _segs[i].End) - off), v => { if (!MainLocked) EditSeg(i, off + v, start); });
            }
            _cpIn = Box(true); _cpOut = Box(false);
            _cpIn.Height = _cpOut.Height = 28;
            var s1 = new StackPanel { Children = { Lbl(Loc.T("insp.clip.trim_start")), _cpIn } };
            var s2 = new StackPanel { Children = { Lbl(Loc.T("insp.clip.trim_end")), _cpOut } };
            Grid.SetColumn(s2, 2);
            g.Children.Add(s1); g.Children.Add(s2);
            trim.Children.Add(g);
        }

        var ed = CPCard(Loc.T("insp.clip.edit"));
        var r1 = new UniformGrid2();
        r1.Add(IconTextBtn("\uE7A8", Loc.T("insp.clip.split"), SplitSelection, new Thickness(0, 0, 3, 0)), IconTextBtn("\uE74D", segs.Count > 1 ? Loc.F("insp.clip.delete_n", segs.Count) : Loc.T("common.delete"), () => DeleteSegs(SelectedSegs()), new Thickness(3, 0, 0, 0)));
        ((Button)r1.Grid.Children[0]).ToolTip = Loc.F("insp.clip.split_tip", KeyOf("split"));
        ((Button)r1.Grid.Children[1]).ToolTip = Loc.T("insp.clip.delete_tip");
        ed.Children.Add(r1.Grid);
        var r2 = new UniformGrid2();
        r2.Add(IconTextBtn("\uE8C8", Loc.T("insp.clip.copy"), CopySelection, new Thickness(0, 0, 3, 0)), IconTextBtn("\uE8EE", Loc.T("insp.clip.loop"), () =>
        {
            int p = _sel;
            if (p < 0) return;
            _in = _out = null; TglLoop.IsChecked = true; RefreshAll(); Seek(_segs[p].Start); Play();
        }, new Thickness(3, 0, 0, 0)));
        r2.Grid.Margin = new Thickness(0, 6, 0, 0);
        ed.Children.Add(r2.Grid);

    }

    // ---- Speed
    UniformGrid SpeedPresetGrid(Action<double> click, Dictionary<double, Button> store)
    {
        var ug = new UniformGrid { Columns = 4, Margin = new Thickness(-3, 0, -3, 8) };
        store.Clear();
        foreach (var v in SpeedPresets)
        {
            double vv = v;
            var b = new Button
            {
                Height = 40, Margin = new Thickness(3), Padding = new Thickness(0),
                Content = new TextBlock { Text = Sx(v), FontSize = 14, FontWeight = FontWeights.SemiBold },
                ToolTip = v == 1 ? Loc.T("insp.speed.normal") : v < 1 ? Loc.F("insp.speed.slow_tip", Sx(v)) : Loc.F("insp.speed.fast_tip", Sx(v)),
            };
            b.Click += (s, e) => click(vv);
            store[v] = b;
            ug.Children.Add(b);
        }
        return ug;
    }

    void MarkSpeedPresets(Dictionary<double, Button> store, double? cur)
    {
        foreach (var (v, b) in store) MarkChoice(b, cur.HasValue && Math.Abs(cur.Value - v) < 1e-3);
    }

    void BuildClipSpeed(List<int> segs)
    {
        var sp = CPCard(Loc.T("insp.speed.title"));
        sp.Children.Add(SpeedPresetGrid(v => SetSegsSpeed(SelectedSegs(), v), _cpSpeedBtns));
        _cpSpeed = NewParam(Loc.T("insp.speed.custom"), 0.1, 4, 1, 0.05, 1, "0.00", true);
        _cpSpeed.ToolTip = Loc.T("insp.speed.custom_tip");
        _cpSpeed.ValueChanged += v => { if (!_cpSync) SetSegsSpeed(SelectedSegs(), v, true); };
        sp.Children.Add(_cpSpeed);
        _cpDur = new TextBlock { FontSize = 13, Margin = new Thickness(0, 0, 0, 10) };
        sp.Children.Add(_cpDur);
        _cpRev = new CheckBox { Content = Loc.T("insp.speed.reverse"), Margin = new Thickness(0, 0, 0, 8), ToolTip = Loc.T("insp.speed.reverse_tip") };
        _cpRev.Checked += (s, e) => { if (!_cpSync) SetSegsReverse(SelectedSegs(), true); };
        _cpRev.Unchecked += (s, e) => { if (!_cpSync) SetSegsReverse(SelectedSegs(), false); };
        sp.Children.Add(_cpRev);
        // UX round 2: keep pitch (on = atempo; off = like a record, pitch changes with speed)
        _cpPitch = new CheckBox { Content = Loc.T("insp.speed.keep_pitch"), Margin = new Thickness(0, 0, 0, 2), ToolTip = Loc.T("insp.speed.keep_pitch_tip") };
        _cpPitch.Checked += (s, e) => { if (!_cpSync) SetSegsPitch(SelectedSegs(), true); };
        _cpPitch.Unchecked += (s, e) => { if (!_cpSync) SetSegsPitch(SelectedSegs(), false); };
        sp.Children.Add(_cpPitch);

        var rc = CPCard(Loc.T("insp.ramp.title"));
        var ug = new UniformGrid { Columns = 3, Margin = new Thickness(-3, 0, -3, 4) };
        ug.Children.Add(RampTile("none", Loc.T("common.none"), u => 1, Loc.T("insp.ramp.none_tip"), () => SetSegsSpeed(SelectedSegs(), 1)));
        foreach (var (k, n) in RampShort)
        {
            var r = SmartTools.Ramps.First(x => x.key == k);
            string key = k;
            ug.Children.Add(RampTile(k, n, r.f, r.name + "\n" + Loc.T("insp.ramp.seg_tip"), () => ApplyRampSegs(SelectedSegs(), key)));
        }
        rc.Children.Add(ug);
        rc.Children.Add(InfoLine(Loc.T("insp.ramp.seg_info"), 11, new Thickness(0, 4, 0, 0), Loc.T("insp.ramp.seg_info_tip")));
    }

    Border RampTile(string key, string name, Func<double, double> f, string tip, Action click)
    {
        double W = 70, H = 24;
        var pl = new Polyline { Stroke = (Brush)FindResource("AccentHover"), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        for (int k = 0; k <= 28; k++)
        {
            double u = k / 28.0, v = Math.Clamp(f(u), 0.15, 3);
            double y = H - 2 - (H - 4) * Math.Log(v / 0.15) / Math.Log(3 / 0.15);
            pl.Points.Add(new Point(W * u, y));
        }
        var mid = new Line { X1 = 0, X2 = W, Y1 = H - 2 - (H - 4) * Math.Log(1 / 0.15) / Math.Log(3 / 0.15), Stroke = (Brush)FindResource("Bg4"), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 2 } };
        mid.Y2 = mid.Y1;
        var cv = new Canvas { Width = W, Height = H, Children = { mid, pl }, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 4) };
        var b = new Border
        {
            Background = (Brush)FindResource("Bg2"), CornerRadius = new CornerRadius(8), Padding = new Thickness(4, 6, 4, 6), Margin = new Thickness(3), Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1), BorderBrush = (Brush)FindResource("Line"), ToolTip = tip,
            Child = new StackPanel { Children = { cv, new TextBlock { Text = name, FontSize = Fs(11), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } } },
        };
        b.MouseEnter += (s, e) => b.BorderBrush = (Brush)FindResource("Accent");
        b.MouseLeave += (s, e) => b.BorderBrush = (Brush)FindResource("Line");
        b.MouseLeftButtonUp += (s, e) => { if (!MainLocked) click(); };
        _rampTiles[key] = b;
        return b;
    }

    // ---- Audio
    void BuildClipAudio(List<int> segs)
    {
        var sp = CPCard(Loc.T("insp.audio.title"));
        // UX round 1: a big Mute at the top; presets 25%–300% (the level-0 "Mute" preset was removed)
        _cpMute = MuteToggle(Loc.F("insp.audio.mute_seg_tip", KeyOf("mute")));
        _cpMute.Checked += (s, e) => { if (!_cpSync) SetSegsMute(SelectedSegs(), true); };
        _cpMute.Unchecked += (s, e) => { if (!_cpSync) SetSegsMute(SelectedSegs(), false); };
        sp.Children.Add(_cpMute);
        sp.Children.Add(VolPresetGrid(v => SetSegsVolume(SelectedSegs(), Math.Abs(v - _g.Volume) < 1e-9 ? null : v), _cpVolBtns));
        _cpVol = NewParam(Loc.T("insp.audio.volume"), 0, 3, 1, 0.01, 100, "0");
        _cpVol.ValueChanged += v => { if (!_cpSync) SetSegsVolume(SelectedSegs(), Math.Abs(v - _g.Volume) < 1e-9 ? null : v, true); };
        sp.Children.Add(_cpVol);
        // if this clip (file) has several parts: same audio for all
        var clipsSel = segs.Select(ClipOfSeg).Where(c => c != null).Distinct().ToList();
        int others = Enumerable.Range(0, _segs.Count).Count(i => clipsSel.Contains(ClipOfSeg(i)) && !segs.Contains(i));
        if (others > 0)
        {
            var all = IconTextBtn("\uE8F1", Loc.T("insp.audio.apply_all"), ApplyAudioToWholeClip, new Thickness(0, 4, 0, 4));
            all.ToolTip = Loc.F(others == 1 ? "insp.audio.apply_all_tip.one" : "insp.audio.apply_all_tip.many", others);
            sp.Children.Add(all);
        }
        // UX round 2: the part's audio fade in / out (Seg.AFadeIn / AFadeOut; preview and export AudioMix.Edges)
        var fg = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        fg.ColumnDefinitions.Add(new ColumnDefinition()); fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) }); fg.ColumnDefinitions.Add(new ColumnDefinition());
        _cpFadeIn = NewParam(Loc.T("insp.audio.fade_in"), 0, 3, 0, 0.1, 1, "0.0", true);
        _cpFadeIn.ToolTip = Loc.T("insp.audio.fade_in_tip");
        _cpFadeIn.ValueChanged += v => { if (!_cpSync) SetSegsAudioFade(SelectedSegs(), v, null); };
        _cpFadeOut = NewParam(Loc.T("insp.audio.fade_out"), 0, 3, 0, 0.1, 1, "0.0", true);
        _cpFadeOut.ToolTip = Loc.T("insp.audio.fade_out_tip");
        _cpFadeOut.ValueChanged += v => { if (!_cpSync) SetSegsAudioFade(SelectedSegs(), null, v); };
        Grid.SetColumn(_cpFadeOut, 2);
        fg.Children.Add(_cpFadeIn); fg.Children.Add(_cpFadeOut);
        sp.Children.Add(fg);
        _cpAudioNote = new TextBlock { Foreground = (Brush)FindResource("Io"), FontSize = Fs(11.5), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        sp.Children.Add(_cpAudioNote);
        sp.Children.Add(InfoLine(Loc.T("insp.audio.line_info"), 11, new Thickness(0, 6, 0, 0), Loc.T("insp.audio.line_info_tip")));
    }

    /// Writes the primary part's volume and mute setting to all parts of the same clip (single step)
    void ApplyAudioToWholeClip()
    {
        if (MainLocked) { Toast(Loc.T("frame.main_locked")); return; }
        var segs = SelectedSegs();
        if (segs.Count == 0) return;
        var src = _segs[_sel >= 0 && _sel < _segs.Count ? _sel : segs[0]];
        var clips = segs.Select(ClipOfSeg).Where(c => c != null).Distinct().ToList();
        var all = Enumerable.Range(0, _segs.Count).Where(i => clips.Contains(ClipOfSeg(i))).ToList();
        PushUndo(clips.Count == 1 ? Loc.F("insp.audio.undo_all_one", Path.GetFileName(clips[0].Path)) : Loc.T("insp.audio.undo_all_many"));
        foreach (var i in all) { _segs[i].Volume = src.Volume; _segs[i].Mute = src.Mute; }
        RefreshAll(); ApplyLook();
        Toast(Loc.F("insp.audio.applied", all.Count, src.Mute ? Loc.T("insp.audio.applied_muted") : Loc.F("insp.audio.applied_vol", (src.Volume ?? _g.Volume) * 100)));
    }

    // ---- Color
    void BuildClipColor(List<int> segs)
    {
        // UX round 2: the effect applies to the whole video (no per-part effect): the clip's Color tab has NO effect card, only a link
        var sp = CPCard(null);
        var head = new Grid();
        head.Children.Add(SecTitle(segs.Count > 1 ? Loc.F("insp.color.title_segs", segs.Count) : Loc.T("insp.color.title_seg")));
        var reset = new Button { Style = (Style)FindResource("GhostButton"), Content = Loc.T("common.reset"), Height = Hit(22), FontSize = Fs(11.5), Padding = new Thickness(6, 0, 6, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, ToolTip = Loc.T("insp.color.reset_seg_tip") };
        reset.Click += (s, e) => ResetSegsColor(SelectedSegs());
        head.Children.Add(reset);
        sp.Children.Add(head);
        ParamRow P(string label, double min, double max, double def, int which)
        {
            var p = new ParamRow { Label = label, Min = min, Max = max, Default = def, Step = 0.01, Scale = 1, Format = "0.00", Centered = true };
            p.BeginInit(); p.EndInit();
            p.ValueChanged += v => { if (!_cpSync) SetSegsColor(SelectedSegs(), which, v); };
            sp.Children.Add(p);
            sp.Children.Add(ColorStrip(which));   // DD1: a colored strip shows what the slider does
            return p;
        }
        _cpBright = P(Loc.T("insp.color.bright"), -0.5, 0.5, 0, 0);
        _cpContrast = P(Loc.T("insp.color.contrast"), 0.2, 2.5, 1, 1);
        _cpSat = P(Loc.T("insp.color.sat"), 0, 3, 1, 2);
        _cpGamma = P(Loc.T("insp.color.gamma"), 0.3, 3, 1, 3);
        var fxl = new Button { Style = (Style)FindResource("GhostButton"), Height = Hit(26), FontSize = Fs(11.5), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(4, 0, 6, 0), Margin = new Thickness(-4, 2, 0, 0),
            Content = _fxKey == "none" ? Loc.T("insp.color.fx_link_none") : Loc.F("insp.color.fx_link", Effects.Name(_fxKey)), ToolTip = Loc.T("insp.color.fx_link_tip") };
        fxl.Click += (s, e) => { ClearSelection(); ShowInspectorTab(InspKind.Project, "color"); };
        sp.Children.Add(fxl);
    }

    static readonly string[] ColorWhat = { Loc.T("insp.color.what.bright"), Loc.T("insp.color.what.contrast"), Loc.T("insp.color.what.sat"), Loc.T("insp.color.what.gamma") };

    /// DD1: a thin colored strip under a color slider (left = decrease, right = increase): brightness black → white, contrast gray → sharp,
    /// saturation gray → vivid colors, gamma dark → light. Sits in ParamRow's bottom gap.
    static Border ColorStrip(int which)
    {
        static Color C(uint v) => Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        var stops = which switch
        {
            0 => new[] { C(0x050505), C(0x7A7A7A), C(0xF4F4F4) },
            1 => new[] { C(0x6E6E6E), C(0x8A8A8A), C(0x111111), C(0xFFFFFF) },
            2 => new[] { C(0x8A8A8A), C(0xFF4D6D), C(0xFFC23D), C(0x3DE08A), C(0x3DB6FF), C(0x9B6CFF) },
            _ => new[] { C(0x101010), C(0x5A5A5A), C(0xD8D8D8) },
        };
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        for (int i = 0; i < stops.Length; i++) g.GradientStops.Add(new GradientStop(stops[i], i / (double)(stops.Length - 1)));
        g.Freeze();
        return new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = g.AsBrush(), Margin = new Thickness(2, -6, 2, 12), Opacity = 0.85, IsHitTestVisible = false };
    }

    static double? GetC(Seg s, int w) => w switch { 0 => s.Bright, 1 => s.Contrast, 2 => s.Sat, _ => s.Gamma };
    static void SetC(Seg s, int w, double? v) { switch (w) { case 0: s.Bright = v; break; case 1: s.Contrast = v; break; case 2: s.Sat = v; break; default: s.Gamma = v; break; } }
    static double GetG(Look g, int w) => w switch { 0 => g.Bright, 1 => g.Contrast, 2 => g.Sat, _ => g.Gamma };

    /// The parts' color (which: 0 brightness, 1 contrast, 2 saturation, 3 gamma). A slider drag is a single step.
    void SetSegsColor(List<int> segs, int which, double v)
    {
        if (MainLocked) { Toast(Loc.T("frame.main_locked")); return; }
        segs = segs.Where(i => i >= 0 && i < _segs.Count).ToList();
        if (segs.Count == 0) return;
        PushUndo(SegsLabel(segs, ColorWhat[which]), ("segcolor", which, string.Join(",", segs)));
        double gv = GetG(_g, which);
        foreach (var i in segs) SetC(_segs[i], which, Math.Abs(v - gv) < 1e-9 ? null : v);
        _lastEff = null; ApplyCurLook(true);
        TL.Refresh(); RebuildSegList(); UpdateExportNote(); UpdateTitle();
    }

    void ResetSegsColor(List<int> segs)
    {
        if (MainLocked) { Toast(Loc.T("frame.main_locked")); return; }
        segs = segs.Where(i => i >= 0 && i < _segs.Count && Enumerable.Range(0, 4).Any(w => GetC(_segs[i], w).HasValue)).ToList();
        if (segs.Count == 0) { Toast(Loc.T("insp.color.no_custom_seg")); return; }
        PushUndo(SegsLabel(segs, Loc.T("insp.color.what.reset")));
        foreach (var i in segs) for (int w = 0; w < 4; w++) SetC(_segs[i], w, null);
        RefreshAll(); ApplyLook();
        Toast(Loc.T("insp.color.reset_done"));
    }

    /// UX round 2: the parts' audio fade in / out (s; null = unchanged). A slider drag is a single step.
    void SetSegsAudioFade(List<int> segs, double? fin, double? fout)
    {
        if (MainLocked) { Toast(Loc.T("frame.main_locked")); return; }
        segs = segs.Where(i => i >= 0 && i < _segs.Count).ToList();
        if (segs.Count == 0) return;
        PushUndo(SegsLabel(segs, fin.HasValue ? Loc.T("insp.audio.what.fade_in") : Loc.T("insp.audio.what.fade_out")), ("segafade", fin.HasValue, string.Join(",", segs)));
        foreach (var i in segs)
        {
            double len = _segs[i].Len / SegOps.SpeedOf(_segs[i], _g);
            if (fin.HasValue) _segs[i].AFadeIn = Math.Clamp(fin.Value, 0, Math.Max(0, len / 2));
            if (fout.HasValue) _segs[i].AFadeOut = Math.Clamp(fout.Value, 0, Math.Max(0, len / 2));
        }
        UpdateAudioMaps(true); TL.Refresh(); UpdateTitle(); UpdateExportNote();
    }

    /// UX round 2: keep pitch (keep = true: pitch does not change with speed)
    void SetSegsPitch(List<int> segs, bool keep)
    {
        if (MainLocked) { Toast(Loc.T("frame.main_locked")); return; }
        segs = segs.Where(i => i >= 0 && i < _segs.Count && _segs[i].PitchShift == keep).ToList();
        if (segs.Count == 0) return;
        PushUndo(SegsLabel(segs, keep ? Loc.T("insp.speed.what.pitch_kept") : Loc.T("insp.speed.what.pitch_shift")));
        foreach (var i in segs) _segs[i].PitchShift = !keep;
        ApplyCurLook(true); UpdateTitle(); UpdateExportNote();
        Toast(keep ? Loc.T("insp.speed.pitch_kept") : Loc.T("insp.speed.pitch_shift"));
    }

    /// Play the parts reversed / normally (single step)
    void SetSegsReverse(List<int> segs, bool on)
    {
        if (MainLocked) { Toast(Loc.T("frame.main_locked")); return; }
        segs = segs.Where(i => i >= 0 && i < _segs.Count).ToList();
        if (segs.Count == 0 || segs.All(i => _segs[i].Reverse == on)) return;
        PushUndo(segs.Count == 1 ? Loc.F(on ? "insp.speed.undo_rev_on.one" : "insp.speed.undo_rev_off.one", segs[0] + 1)
                                 : Loc.F(on ? "insp.speed.undo_rev_on.many" : "insp.speed.undo_rev_off.many", segs.Count));
        foreach (var i in segs) _segs[i].Reverse = on;
        RefreshAll();
        Toast(on ? Loc.T("insp.speed.rev_on_output") : Loc.T("insp.speed.rev_off"));
    }

    /// Rotates the whole video by a multiple of 90° (no per-part rotation here)
    void RotateVideo(int deg)
    {
        if (!_loaded) return;
        PushUndo(deg < 0 ? Loc.T("insp.video.undo_rot_left") : Loc.T("insp.video.undo_rot_right"));
        _rot = ((_rot + deg) % 360 + 360) % 360;
        ApplyLook();
    }

    /// Mirrors the whole video horizontally / vertically
    void ToggleFlip(bool horizontal)
    {
        if (!_loaded) return;
        var c = horizontal ? ChkFlipH : ChkFlipV;
        bool on = c.IsChecked != true;
        PushUndo(Loc.T(horizontal ? (on ? "insp.video.undo_flip_h_on" : "insp.video.undo_flip_h_off") : (on ? "insp.video.undo_flip_v_on" : "insp.video.undo_flip_v_off")));
        c.IsChecked = on;
        Toast(Loc.T(horizontal ? (on ? "insp.video.flip_h_on" : "insp.video.flip_h_off") : (on ? "insp.video.flip_v_on" : "insp.video.flip_v_off")));
    }

    /// Multiple values in a box or slider: the value if all equal, otherwise "—"
    static void SetParamValues(ParamRow p, List<double> vals)
    {
        if (p == null || vals.Count == 0 || p.Box?.IsKeyboardFocused == true) return;
        if (vals.All(v => Math.Abs(v - vals[0]) < 1e-6)) { if (Math.Abs(p.Value - vals[0]) > 1e-9 || p.Box?.Text == "—") p.Value = vals[0]; }
        else p.ShowMixed(vals[0]);
    }

    /// Refreshes the clip inspector's values from the selected parts (without rebuilding)
    void UpdateClipValues()
    {
        var segs = SelectedSegs();
        if (segs.Count == 0) return;
        _cpSync = true;
        try
        {
            var looks = segs.Select(i => _segs[i]).ToList();
            if (_cpInfo != null)
            {
                if (segs.Count == 1)
                {
                    int i = segs[0];
                    var c = ClipOfSeg(i);
                    var (oa, ob) = SegOutRange(i);
                    string res = c?.Info != null && c.Info.Width > 0 ? Loc.F("insp.info.res", c.Info.Width, c.Info.Height, c.Info.Fps) : "";
                    _cpInfo.Text = $"{Path.GetFileName(c?.Path ?? "")}" + (c?.Info != null && c.Info.Width > 0 ? $" · {c.Info.Width}×{c.Info.Height}" : "") + $" · {T1(ob - oa)}";
                    _cpInfo.ToolTip = Loc.F("insp.info.tip", c?.Path, T1(_segs[i].Start - (c?.Off ?? 0)), T1(_segs[i].End - (c?.Off ?? 0)),
                                      T1(oa), T1(ob), T1(ob - oa), res).TrimEnd();
                    if (_cpIn != null && !_cpIn.IsKeyboardFocused) _cpIn.Text = TimeFmt.Fmt(_segs[i].Start - (c?.Off ?? 0));
                    if (_cpOut != null && !_cpOut.IsKeyboardFocused) _cpOut.Text = TimeFmt.Fmt(_segs[i].End - (c?.Off ?? 0));
                }
                else
                {
                    var files = segs.Select(ClipOfSeg).Where(c => c != null).Distinct().ToList();
                    _cpInfo.Text = Loc.F("insp.info.segs", segs.Count, files.Count == 1 ? Path.GetFileName(files[0].Path) : Loc.F("insp.info.from_clips", files.Count), T1(segs.Sum(i => _segs[i].Len / SegOps.SpeedOf(_segs[i], _g))));
                    _cpInfo.ToolTip = null;
                }
            }
            // speed
            var speeds = looks.Select(s => SegOps.SpeedOf(s, _g)).ToList();
            bool same = speeds.All(v => Math.Abs(v - speeds[0]) < 1e-6);
            MarkSpeedPresets(_cpSpeedBtns, same ? speeds[0] : null);
            SetParamValues(_cpSpeed, speeds);
            if (_cpDur != null)
            {
                double before = looks.Sum(s => s.Len), after = looks.Sum(s => s.Len / SegOps.SpeedOf(s, _g));
                _cpDur.Inlines.Clear();
                _cpDur.Inlines.Add(new System.Windows.Documents.Run(Loc.T("insp.speed.duration") + "  ") { Foreground = (Brush)FindResource("TextDim") });
                _cpDur.Inlines.Add(new System.Windows.Documents.Run($"{T1(before)} → ") { Foreground = (Brush)FindResource("TextDim") });
                _cpDur.Inlines.Add(new System.Windows.Documents.Run(T1(after)) { FontWeight = FontWeights.SemiBold });
                if (!same) _cpDur.Inlines.Add(new System.Windows.Documents.Run("  · " + Loc.T("insp.speed.differ")) { Foreground = (Brush)FindResource("TextFaint"), FontSize = Fs(11.5) });
            }
            if (_cpRev != null) { bool all = looks.All(s => s.Reverse), none = looks.All(s => !s.Reverse); _cpRev.IsThreeState = !all && !none; _cpRev.IsChecked = all ? true : none ? false : null; }
            if (_cpPitch != null) { bool all = looks.All(s => !s.PitchShift), none = looks.All(s => s.PitchShift); _cpPitch.IsThreeState = !all && !none; _cpPitch.IsChecked = all ? true : none ? false : null; }
            SetParamValues(_cpFadeIn, looks.Select(s => s.AFadeIn).ToList());
            SetParamValues(_cpFadeOut, looks.Select(s => s.AFadeOut).ToList());
            // audio
            SetParamValues(_cpVol, looks.Select(s => s.Volume ?? _g.Volume).ToList());
            if (_cpMute != null) { bool all = looks.All(s => s.Mute), none = looks.All(s => !s.Mute); _cpMute.IsThreeState = !all && !none; _cpMute.IsChecked = all ? true : none ? false : null; }
            if (_cpVol != null) _cpVol.Opacity = looks.All(s => s.Mute) ? 0.5 : 1;
            {
                bool allM = looks.All(s => s.Mute), noneM = looks.All(s => !s.Mute);
                var vols = looks.Select(s => s.Volume ?? _g.Volume).ToList();
                MarkVolPresets(_cpVolBtns, allM ? true : noneM ? false : null, vols.All(v => Math.Abs(v - vols[0]) < 1e-6) ? vols[0] : null);
            }
            if (_cpAudioNote != null)
            {
                var notes = new List<string>();
                if (segs.Select(ClipOfSeg).Any(c => c?.Info != null && !c.Info.HasAudio)) notes.Add(Loc.T("insp.audio.no_audio"));
                if (ChkMute.IsChecked == true) notes.Add(Loc.T("insp.audio.v1_muted"));
                _cpAudioNote.Text = string.Join(" ", notes);
                _cpAudioNote.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            UpdateClipFrameValues(segs);   // UX round 2: Basic > View
            // color
            ParamRow[] cps = { _cpBright, _cpContrast, _cpSat, _cpGamma };
            for (int w = 0; w < 4; w++) SetParamValues(cps[w], looks.Select(s => GetC(s, w) ?? GetG(_g, w)).ToList());
            UpdateFxSummaries();
        }
        finally { _cpSync = false; }
    }

    // ================================================================ layer: speed (video)
    ParamRow _lpSpeed;
    TextBlock _lpDur;
    readonly Dictionary<double, Button> _lpSpeedBtns = new();

    void BuildLayerSpeed(OverlayLayer L)
    {
        EdCard(Loc.T("insp.speed.title"));
        if (L.Kind != LayerKind.Video) { _editorHost.Children.Add(Hint(Loc.T("insp.speed.video_only_hint"))); return; }
        _editorHost.Children.Add(SpeedPresetGrid(v => SetLayersSpeed(new List<OverlayLayer> { L }, v), _lpSpeedBtns));
        _lpSpeed = NewParam(Loc.T("insp.speed.custom"), 0.1, 4, 1, 0.05, 1, "0.00", true);
        _lpSpeed.ToolTip = Loc.T("insp.speed.custom_tip");
        _lpSpeed.Value = LayerLink.SpeedOf(L);
        _lpSpeed.ValueChanged += v => { if (!_cpSync) SetLayersSpeed(new List<OverlayLayer> { L }, v, true); };
        _editorHost.Children.Add(_lpSpeed);
        _lpDur = new TextBlock { FontSize = 13, Margin = new Thickness(0, 0, 0, 10) };
        _editorHost.Children.Add(_lpDur);
        // UX round 2: same as the clip's Speed tab: reverse + speed ramp
        var rev = new CheckBox { Content = Loc.T("insp.speed.reverse"), IsChecked = L.Reverse, Margin = new Thickness(0, 0, 0, 4), ToolTip = Loc.T("insp.speed.reverse_tip") };
        rev.Checked += (s, e) => SetLayerReverse(L, true);
        rev.Unchecked += (s, e) => SetLayerReverse(L, false);
        _editorHost.Children.Add(rev);
        _editorHost.Children.Add(InfoLine(Loc.T("insp.speed.layer_info"), 11, new Thickness(0, 4, 0, 0), Loc.T("insp.speed.layer_info_tip")));
        EdCard(Loc.T("insp.ramp.title"));
        var ug = new UniformGrid { Columns = 3, Margin = new Thickness(-3, 0, -3, 4) };
        foreach (var (k, n) in RampShort)
        {
            var r = SmartTools.Ramps.First(x => x.key == k);
            string key = k;
            ug.Children.Add(RampTile(k, n, r.f, r.name + "\n" + Loc.T("insp.ramp.layer_tip"), () => ApplyRampLayer(L, key)));
        }
        _editorHost.Children.Add(ug);
        _editorHost.Children.Add(InfoLine(Loc.T("insp.ramp.layer_info"), 11, new Thickness(0, 4, 0, 0), Loc.T("insp.ramp.layer_info_tip")));
        UpdateLayerSpeedValues(L);
    }

    void UpdateLayerSpeedValues(OverlayLayer L)
    {
        if (L == null || _lpDur == null || _selLayer != L) return;
        double sp = LayerLink.SpeedOf(L);
        _cpSync = true;
        MarkSpeedPresets(_lpSpeedBtns, sp);
        if (_lpSpeed != null && !_lpSpeed.IsKeyboardFocusWithin && Math.Abs(_lpSpeed.Value - sp) > 1e-9) _lpSpeed.Value = sp;
        _cpSync = false;
        double d = L.End - L.Start;
        _lpDur.Inlines.Clear();
        _lpDur.Inlines.Add(new System.Windows.Documents.Run(Loc.T("insp.speed.duration") + $"  {T1(d * sp)} → ") { Foreground = (Brush)FindResource("TextDim") });
        _lpDur.Inlines.Add(new System.Windows.Documents.Run(T1(d)) { FontWeight = FontWeights.SemiBold });
    }

    /// UX round 2: the video layer's Color tab (same four sliders as the clip's Color; eq on export, ColorEffect in the preview)
    void BuildLayerColor(OverlayLayer L)
    {
        var host = EdCard();
        var head = new Grid();
        head.Children.Add(SecTitle(Loc.T("insp.color.title_layer")));
        var reset = new Button { Style = (Style)FindResource("GhostButton"), Content = Loc.T("common.reset"), Height = Hit(22), FontSize = Fs(11.5), Padding = new Thickness(6, 0, 6, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, ToolTip = Loc.T("insp.color.reset_layer_tip") };
        reset.Click += (s, e) =>
        {
            if (!L.HasColor) { Toast(Loc.T("insp.color.no_custom_layer")); return; }
            PushUndo(Loc.T("insp.color.undo_layer_reset"));
            L.Bright = 0; L.Contrast = 1; L.Sat = 1; L.Gamma = 1;
            LayerVisualChanged(); BuildEditor();
        };
        head.Children.Add(reset);
        host.Children.Add(head);
        if (L.Kind != LayerKind.Video) { host.Children.Add(Hint(Loc.T("insp.color.video_only_hint"))); return; }
        void P(string label, double min, double max, double def, int which, double val)
        {
            var p = new ParamRow { Label = label, Min = min, Max = max, Default = def, Step = 0.01, Scale = 1, Format = "0.00", Centered = true };
            p.BeginInit(); p.EndInit();
            p.Value = val;
            p.ValueChanged += v =>
            {
                if (LayerLocked(L)) { Toast(Loc.F("frame.track_locked", Tracks.Name(L.Track))); return; }
                PushUndo(Loc.F("insp.color.undo_layer", ColorWhat[which]), ("laycolor", which, L));
                switch (which) { case 0: L.Bright = v; break; case 1: L.Contrast = v; break; case 2: L.Sat = v; break; default: L.Gamma = v; break; }
                LayerVisualChanged(); UpdateTitle();
            };
            host.Children.Add(p);
            host.Children.Add(ColorStrip(which));   // DD1: a colored strip shows what the slider does
        }
        P(Loc.T("insp.color.bright"), -0.5, 0.5, 0, 0, L.Bright);
        P(Loc.T("insp.color.contrast"), 0.2, 2.5, 1, 1, L.Contrast);
        P(Loc.T("insp.color.sat"), 0, 3, 1, 2, L.Sat);
        P(Loc.T("insp.color.gamma"), 0.3, 3, 1, 3, L.Gamma);
    }

    /// UX round 2: play the video layer reversed (on export; single step)
    void SetLayerReverse(OverlayLayer L, bool on)
    {
        if (L == null || L.Reverse == on || !_layers.Contains(L)) return;
        if (LayerLocked(L)) { Toast(Loc.F("frame.track_locked", Tracks.Name(L.Track))); BuildEditor(); return; }
        PushUndo(on ? Loc.T("insp.speed.undo_layer_rev_on") : Loc.T("insp.speed.undo_layer_rev_off"));
        L.Reverse = on;
        RefreshLayerBars(); UpdateExportOnlyBadge(); UpdateTitle(); UpdateExportNote();
        Toast(on ? Loc.T("insp.speed.rev_on_export") : Loc.T("insp.speed.rev_off"));
    }

    /// UX round 2: speed ramp on a video layer. The layer is split into 8 pieces (back to back on the same track, in source order; from the end if reversed),
    /// each piece's speed comes from the curve; if it does not fit (next layer / end of video) all speeds increase proportionally. Single undo step.
    void ApplyRampLayer(OverlayLayer L, string key)
    {
        if (L == null || L.Kind != LayerKind.Video || !_layers.Contains(L)) return;
        if (LayerLocked(L)) { Toast(Loc.F("frame.track_locked", Tracks.Name(L.Track))); return; }
        if (KeyAnim.Has(L)) { Toast(Loc.T("insp.ramp.keyframes")); return; }
        var r = SmartTools.Ramps.First(x => x.key == key);
        const int n = 8;
        double sp0 = LayerLink.SpeedOf(L), S = Math.Max(0.1, (L.End - L.Start) * sp0), s = S / n;
        var v = Enumerable.Range(0, n).Select(k => SegOps.ClampSpeed(r.f((k + 0.5) / n) * sp0)).ToArray();
        double total = v.Sum(x => s / x), room = Math.Max(0.2, LayerRoomEnd(L) - L.Start);
        if (total > room) { double m = total / room; for (int k = 0; k < n; k++) v[k] = SegOps.ClampSpeed(v[k] * m); }
        PushUndo(Loc.F("insp.ramp.undo_layer", RampShort.First(x => x.key == key).name));
        int at = _layers.IndexOf(L);
        double st = L.Start, src0 = L.SrcIn;
        bool in0 = L.NoAnimIn, out0 = L.NoAnimOut;
        var pieces = new List<OverlayLayer>();
        for (int k = 0; k < n; k++)
        {
            var P = k == 0 ? L : L.Clone();
            if (k > 0) { P.Frame = null; P.Link = null; }
            P.Link = null;
            P.Speed = v[k];
            P.SrcIn = src0 + (L.Reverse ? S - (k + 1) * s : k * s);
            P.Start = st; P.End = st + s / v[k]; st = P.End;
            P.NoAnimIn = k > 0 || in0; P.NoAnimOut = k < n - 1 || out0;
            pieces.Add(P);
        }
        // the first piece is L itself: the others go after it
        for (int k = 1; k < n; k++) _layers.Insert(at + k, pieces[k]);
        RefreshLayerBars(); RefreshLayerRows(); UpdateOverlays(); UpdateVideoLayers();
        SelectLayers(pieces, pieces[0]);
        Toast(Loc.F("insp.ramp.layer_done", RampShort.First(x => x.key == key).name, n));
    }

    /// Speed of video layers. The start stays in place; the duration (End − Start) changes by old speed / new speed
    /// (up to the next layer on the same track, the end of the clip and the end of the video); keyframes scale with the content. Single undo step.
    void SetLayersSpeed(List<OverlayLayer> list, double v, bool quiet = false)
    {
        var vids = list.Where(L => L.Kind == LayerKind.Video && _layers.Contains(L)).ToList();
        if (vids.Count == 0) { Toast(Loc.T("insp.speed.video_only")); return; }
        var locked = vids.Where(LayerLocked).ToList();
        vids = vids.Except(locked).ToList();
        if (vids.Count == 0) { Toast(Loc.F("frame.track_locked", Tracks.Name(locked[0].Track))); return; }
        v = SegOps.ClampSpeed(v);   // 0.1–10 (same limit as the main track; consistency-22)
        string label = vids.Count == 1 ? Loc.F("insp.speed.undo_layer", LayerTitle(vids[0])) : Loc.F("insp.speed.undo_layers", vids.Count);
        var snap = PushUndo(label, quiet ? ("layspeed", string.Join(",", vids.Select(l => _layers.IndexOf(l)))) : null);
        if (snap != null) snap.Label = label + " " + Sx(v);
        double tot = OutTotal;
        foreach (var L in vids)
        {
            double old = LayerLink.SpeedOf(L), k = old / v;
            double d = (L.End - L.Start) * k;
            L.Speed = Math.Abs(v - 1) < 1e-9 ? 1 : v;
            double next = _layers.Where(o => o != L && o.Track == L.Track && o.Start >= L.Start + 1e-6).Select(o => o.Start).DefaultIfEmpty(double.MaxValue).Min();
            double end = Math.Min(Math.Min(L.Start + d, tot), Math.Min(ClipEnd(L), next));
            L.End = Math.Max(L.Start + 0.1, end);
            if (KeyAnim.Has(L)) foreach (var key in L.Keys) key.T = Math.Clamp(key.T * k, 0, L.End - L.Start);
        }
        RefreshLayerBars(); RefreshLayerRows(); UpdateOverlays(); UpdateEditorFields(); UpdateInspHeader();
        foreach (var L in vids) { UpdateLayerSpeedValues(L); UpdateLayerSourceValues(L); }
        if (!quiet) Toast(Loc.F("insp.speed.layer_done", Sx(v), vids[0].End - vids[0].Start));
    }

    // ================================================================ subtitle line
    void SyncSubPage(string tab)
    {
        string sig = tab + "|" + (_subList?.SelectedIndex ?? -1);
        if (sig == _subSig) return;
        _subSig = sig;
        SubPage.Children.Clear();
        if (_subEditor.Parent is Panel pp) pp.Children.Remove(_subEditor);
        if (tab == "style") { BuildSubStyleCard(); return; }
        var sp = CPCard(Loc.T("insp.sub.line"), SubPage);
        sp.Children.Add(_subEditor);
        var nav = new UniformGrid2();
        nav.Add(IconTextBtn("\uE76B", Loc.T("insp.sub.prev"), () => StepSub(-1), new Thickness(0, 0, 3, 0)), IconTextBtn("\uE76C", Loc.T("insp.sub.next"), () => StepSub(1), new Thickness(3, 0, 0, 0)));
        nav.Grid.Margin = new Thickness(0, 4, 0, 0);
        sp.Children.Add(nav.Grid);
        var lib = new Button { Content = Loc.T("insp.sub.all_lines"), Height = 30, FontSize = 12, Margin = new Thickness(0, 0, 0, 10) };
        lib.Click += (s, e) => ShowLibrary("subs");
        SubPage.Children.Add(lib);
    }

    void StepSub(int d)
    {
        int i = (_subList?.SelectedIndex ?? -1) + d;
        if (i < 0 || i >= _subs.Count) return;
        SelectSub(i, true);
    }

    /// Subtitle style (all lines): presets, position, size; details in the library
    void BuildSubStyleCard()
    {
        var st = _subStyle;
        var sp = CPCard(Loc.T("insp.sub.style"), SubPage);
        sp.Children.Add(Lbl(Loc.T("insp.sub.presets")));
        var wp = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
        foreach (var p in SubStyle.Presets)
        {
            var pr = p;
            var tb = new TextBlock { Text = SubStyle.DisplayName(pr.Name), FontFamily = new FontFamily(pr.Font), FontWeight = pr.Bold ? FontWeights.Bold : FontWeights.Normal, Foreground = new SolidColorBrush(pr.Fill), FontSize = Fs(12.5) };
            var chip = new Border
            {
                Child = tb, Padding = new Thickness(10, 5, 10, 6), Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(7), Cursor = PressCursor,
                Background = pr.Box ? new SolidColorBrush(Color.FromArgb(0xFF, 0x05, 0x05, 0x07)) : (Brush)FindResource("Bg0"), BorderThickness = new Thickness(1.5),
                BorderBrush = pr.SameLook(st) ? (Brush)FindResource("Accent") : (Brush)FindResource("Line"),
            };
            chip.MouseLeftButtonUp += (s, e) => { PushUndo(Loc.F("insp.sub.undo_style", SubStyle.DisplayName(pr.Name))); _subStyle = pr.Clone(); SubStyleFromInspector(); };
            wp.Children.Add(chip);
        }
        sp.Children.Add(wp);
        sp.Children.Add(Lbl(Loc.T("insp.sub.pos")));
        var posB = new Border { Background = (Brush)FindResource("Bg0"), CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Margin = new Thickness(0, 4, 0, 12) };
        var pg = new UniformGrid { Columns = 3 };
        foreach (var (k, t) in new[] { ("bottom", Loc.T("insp.sub.pos_bottom")), ("middle", Loc.T("insp.sub.pos_middle")), ("top", Loc.T("insp.sub.pos_top")) })
        {
            var rb = new RadioButton { Style = (Style)FindResource("TabChip"), Content = t, GroupName = "inspsubpos", Height = 28, IsChecked = st.Pos == k };
            rb.Checked += (s, e) => { if (_subStyle.Pos == k) return; PushUndo(Loc.F("insp.sub.undo_pos", t)); _subStyle.Pos = k; SubStyleFromInspector(false); };
            pg.Children.Add(rb);
        }
        posB.Child = pg;
        sp.Children.Add(posB);
        sp.Children.Add(MkParam(Loc.T("insp.sub.size"), 16, 160, 54, 1, 1, "0", st.Size, v => { _subStyle.Size = v; SubStyleFromInspector(false); }, Loc.T("insp.sub.undo_size")));
        sp.Children.Add(MkCheck(Loc.T("insp.sub.upper"), st.Upper, v => { _subStyle.Upper = v; SubStyleFromInspector(false); }, Loc.T("insp.sub.undo_upper")));
        sp.Children.Add(MkCheck(Loc.T("insp.sub.box"), st.Box, v => { _subStyle.Box = v; SubStyleFromInspector(false); }, Loc.T("insp.sub.undo_box")));
        var more = new Button { Content = Loc.T("insp.sub.more"), Height = 30, FontSize = 12 };
        more.Click += (s, e) => ShowLibrary("subs");
        sp.Children.Add(more);
    }

    /// Style changed from the inspector: preview, save, library page (selection kept); rebuild: rebuild the style card (preset)
    void SubStyleFromInspector(bool rebuild = true)
    {
        SubStyleChanged();
        BuildSubTab();
        if (rebuild) { _subSig = null; SyncInspector(); }
    }

    // ================================================================ music
    void PlaceMusicBox(Panel host)
    {
        // UX round 2: on the music page the volume slider is in the Audio card (single control); the box only has file, start and loop
        PMp3Vol.Visibility = host == MusicHost ? Visibility.Visible : Visibility.Collapsed;
        if (MusicBox.Parent == host) return;
        if (MusicBox.Parent is Panel pp) pp.Children.Remove(MusicBox);
        host.Children.Add(MusicBox);
    }

    ToggleButton _mpMute;
    ParamRow _mpVol, _mpFadeIn, _mpFadeOut;
    TextBlock _mpTrim;
    Button _mpTrimReset;

    void BuildMusicPage()
    {
        MusicPage.Children.Clear();
        // UX round 2: SAME layout as the clip's Audio tab: Mute, presets, ONE slider, fade in / out; file in a separate card
        var sp = CPCard(Loc.T("insp.audio.title"), MusicPage);
        _mpMute = MuteToggle(Loc.F("insp.music.mute_tip", KeyOf("mute")));
        _mpMute.IsChecked = MusicMuted;
        _mpMute.Checked += (s, e) => { if (!_cpSync && !MusicMuted) { ToggleTrack(Tracks.Music, "mute"); UpdateMusicValues(); UpdateInspHeader(); } };
        _mpMute.Unchecked += (s, e) => { if (!_cpSync && MusicMuted) { ToggleTrack(Tracks.Music, "mute"); UpdateMusicValues(); UpdateInspHeader(); } };
        sp.Children.Add(_mpMute);
        sp.Children.Add(VolPresetGrid(v => { SetMusicVolume(v); UpdateMusicValues(); }, _mpVolBtns));
        _mpVol = NewParam(Loc.T("insp.audio.volume"), 0, 3, 1, 0.01, 100, "0");
        _mpVol.Value = PMp3Vol.Value;
        _mpVol.ValueChanged += v =>
        {
            if (_cpSync || _mp3Path == null) return;
            PushUndo(Loc.T("insp.music.undo_volume"), "mp3vol");
            PMp3Vol.Value = Math.Clamp(v, 0, FFPlayer.MaxVolume);
            if (MusicMuted) ToggleTrack(Tracks.Music, "mute");   // moving the slider unmutes (as for clips)
            TL.MusicVol = PMp3Vol.Value; TL.Refresh(); UpdateMusicValues(); UpdateInspHeader();
        };
        sp.Children.Add(_mpVol);
        var fg = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        fg.ColumnDefinitions.Add(new ColumnDefinition()); fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) }); fg.ColumnDefinitions.Add(new ColumnDefinition());
        _mpFadeIn = NewParam(Loc.T("insp.audio.fade_in"), 0, 5, 0, 0.1, 1, "0.0", true);
        _mpFadeIn.ToolTip = Loc.T("insp.music.fade_in_tip");
        _mpFadeIn.ValueChanged += v => { if (!_cpSync) SetMusicFade(v, null); };
        _mpFadeOut = NewParam(Loc.T("insp.audio.fade_out"), 0, 5, 0, 0.1, 1, "0.0", true);
        _mpFadeOut.ToolTip = Loc.T("insp.music.fade_out_tip");
        _mpFadeOut.ValueChanged += v => { if (!_cpSync) SetMusicFade(null, v); };
        Grid.SetColumn(_mpFadeOut, 2);
        fg.Children.Add(_mpFadeIn); fg.Children.Add(_mpFadeOut);
        sp.Children.Add(fg);
        // file, start in the video, loop
        var fc = CPCard(Loc.T("insp.music.file"), MusicPage);
        PlaceMusicBox(fc);
        // trimming (IP8, nle-21): from the bar's edge in the timeline; here a summary and reset (UX round 2: also up to date after undo)
        var kc = CPCard(Loc.T("insp.music.trim"), MusicPage);
        _mpTrim = new TextBlock { Foreground = (Brush)FindResource("Text"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        kc.Children.Add(_mpTrim);
        _mpTrimReset = IconTextBtn("\uE7A7", Loc.T("insp.music.trim_reset"), () => { ResetMusicTrim(); UpdateMusicValues(); }, new Thickness(0, 0, 0, 6));
        kc.Children.Add(_mpTrimReset);
        kc.Children.Add(InfoLine(Loc.T("insp.music.trim_info"), 11, new Thickness(0, 2, 0, 0), Loc.T("insp.music.trim_info_tip")));
        UpdateMusicValues();
        var t = CPCard(Loc.T("insp.music.beats"), MusicPage);
        var duck = new CheckBox { Content = Loc.T("insp.music.duck"), IsChecked = _duck, Margin = new Thickness(0, 0, 0, 10), ToolTip = Loc.T("insp.music.duck_tip") };
        duck.Checked += (s, e) => { if (_duck) return; PushUndo(Loc.T("insp.music.undo_duck_on")); _duck = true; BuildTools(); ToolsChanged(); };
        duck.Unchecked += (s, e) => { if (!_duck) return; PushUndo(Loc.T("insp.music.undo_duck_off")); _duck = false; BuildTools(); ToolsChanged(); };
        t.Children.Add(duck);
        var r = new UniformGrid2();
        r.Add(IconTextBtn("\uE8D6", Loc.T("insp.music.find_beats"), () => _ = FindBeats(), new Thickness(0, 0, 3, 0)), IconTextBtn("\uE7A8", Loc.T("insp.music.split_beats"), SplitAtBeats, new Thickness(3, 0, 0, 0)));
        t.Children.Add(r.Grid);
        t.Children.Add(Hint(Loc.T("insp.music.remove_hint"), 8));
    }

    /// Updates the mute and preset buttons on the music page
    void UpdateMusicValues()
    {
        if (_mpMute == null) return;
        _cpSync = true;
        try
        {
            if (_mpMute.IsChecked != MusicMuted) _mpMute.IsChecked = MusicMuted;
            MarkVolPresets(_mpVolBtns, MusicMuted, PMp3Vol.Value);
            if (_mpVol != null) { if (!_mpVol.IsKeyboardFocusWithin && Math.Abs(_mpVol.Value - PMp3Vol.Value) > 1e-9) _mpVol.Value = PMp3Vol.Value; _mpVol.Opacity = MusicMuted ? 0.5 : 1; }
            if (_mpFadeIn != null && !_mpFadeIn.IsKeyboardFocusWithin) _mpFadeIn.Value = _mp3FadeIn;
            if (_mpFadeOut != null && !_mpFadeOut.IsKeyboardFocusWithin) _mpFadeOut.Value = _mp3FadeOut;
            if (_mpTrim != null)
            {
                bool trimmed = _mp3In > 0.005 || _mp3Len > 0.005;
                double ma = MusicClip.Start(PMp3Off.Value), mb = MusicClip.End(PMp3Off.Value, _mp3In, _mp3Len, _mp3Dur, ChkMp3Loop.IsChecked == true, OutTotal);
                _mpTrim.Text = Loc.F("insp.music.trim_summary", T1(ma), T1(Math.Max(ma, mb)), T1(MusicClip.Skip(PMp3Off.Value, _mp3In))) + (trimmed ? " · " + Loc.T("insp.music.trimmed") : "");
                _mpTrimReset.Visibility = trimmed ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        finally { _cpSync = false; }
    }

    /// UX round 2: music fade in / out (s; null = unchanged). A slider drag is a single step.
    void SetMusicFade(double? fin, double? fout)
    {
        if (_mp3Path == null) return;
        PushUndo(fin.HasValue ? Loc.T("insp.music.undo_fade_in") : Loc.T("insp.music.undo_fade_out"), fin.HasValue ? "mp3fin" : "mp3fout");
        if (fin.HasValue) _mp3FadeIn = Math.Clamp(fin.Value, 0, 30);
        if (fout.HasValue) _mp3FadeOut = Math.Clamp(fout.Value, 0, 30);
        UpdateAudioMaps(true); UpdateMusicBar(); UpdateTitle(); UpdateExportNote();
    }

    // ================================================================ toolbar: Speed ▾ on a video layer
    void ShowLayerSpeedMenu(List<OverlayLayer> vids)
    {
        ShowInspectorTab(InspKind.Layer, "speed");
        var m = new ContextMenu { PlacementTarget = TlInlineHost, Placement = PlacementMode.Bottom };
        m.Items.Add(new MenuItem { Header = vids.Count > 1 ? Loc.F("insp.speed.menu_layers", vids.Count) : Loc.F("insp.speed.menu_layer", Sx(LayerLink.SpeedOf(vids[0]))), IsEnabled = false });
        foreach (var v in SpeedPresets)
        {
            double vv = v;
            MI(m, Sx(v) + (v == 1 ? "  (" + Loc.T("insp.speed.menu_normal") + ")" : ""), null, () => SetLayersSpeed(vids, vv), true, vids.All(L => Math.Abs(LayerLink.SpeedOf(L) - vv) < 1e-3));
        }
        OpenMenu(m);
    }
}
