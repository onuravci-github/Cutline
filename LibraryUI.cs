using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace VideoEditor;

/// Left library (UI1): vertical tab strip Media │ Audio │ Text │ Titles │ Effects │ Transitions │ Subtitles │ AI.
/// Everything to add lives here: a tile's + adds at the playhead, tiles can be dragged onto the timeline, right-click shows options.
public partial class MainWindow
{
    /// Subtitles page (formerly the "Subtitles" tab of the right panel; filled by SubsUI.BuildSubTab)
    readonly StackPanel SubTab = new();
    /// Effects gallery (filled by EffectsUI.InitEffects)
    readonly Border FxCard = new();

    static readonly (string key, string icon, string name, string tip)[] LibTabs =
    {
        ("media", "\uE8B9", Loc.T("lib.tab.media"), Loc.T("lib.tab.media_tip")),
        ("audio", "\uEC4F", Loc.T("lib.tab.audio"), Loc.T("lib.tab.audio_tip")),
        ("text", "\uE8D2", Loc.T("lib.tab.text"), Loc.T("lib.tab.text_tip")),
        ("title", "\uE7C3", Loc.T("lib.tab.title"), Loc.T("lib.tab.title_tip")),
        ("fx", "\uE790", Loc.T("lib.tab.fx"), Loc.T("lib.tab.fx_tip")),
        ("trans", "\uE8AB", Loc.T("lib.tab.trans"), Loc.T("lib.tab.trans_tip")),
        ("subs", "\uED1E", Loc.T("lib.tab.subs"), Loc.T("lib.tab.subs_tip")),
        ("ai", "\uE99A", Loc.T("lib.tab.ai"), Loc.T("lib.tab.ai_tip")),
    };

    string _libTab = "media";
    readonly Dictionary<string, RadioButton> _libTabBtns = new();
    readonly Dictionary<string, FrameworkElement> _libPages = new();
    TextBlock _libTitle;
    StackPanel _audioList, _audioMusic, _textPage, _titlePage, _transPage;
    /// Factories for new layers dragged from tiles (data: "cutline-new-layer" → key)
    readonly Dictionary<string, Func<OverlayLayer>> _layerMakers = new();

    // ================================================================ setup
    void InitLibrary()
    {
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LibStripW) });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        // tab strip
        var strip = new StackPanel { Margin = new Thickness(5, 8, 5, 8) };
        foreach (var (key, icon, name, tip) in LibTabs)
        {
            string k = key;
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = icon, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = name, FontSize = Sz(10, 12), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center });
            var rb = new RadioButton { GroupName = "lib", Style = (Style)FindResource("LibTab"), Content = sp, ToolTip = tip, IsChecked = k == _libTab };
            rb.Checked += (s, e) => { ShowLibraryPage(k); if (_libCollapsed && !_libSync) LibTabClicked(k); };
            // clicking the open tab again collapses / expands the page (the icon strip stays, like CapCut)
            bool wasOn = false;
            rb.PreviewMouseLeftButtonDown += (s, e) => wasOn = rb.IsChecked == true;
            rb.PreviewMouseLeftButtonUp += (s, e) => { if (wasOn) LibTabClicked(k); wasOn = false; };
            _libTabBtns[k] = rb;
            strip.Children.Add(rb);
        }
        var stripHost = new Border
        {
            BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = strip, Focusable = false },
        };
        root.Children.Add(stripHost);

        // page area
        var area = _libArea = new DockPanel { Margin = new Thickness(12, 10, 8, 8) };
        _libTitle = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 2, 0, 12) };
        DockPanel.SetDock(_libTitle, Dock.Top);
        area.Children.Add(_libTitle);
        var host = new Grid();
        area.Children.Add(host);
        Grid.SetColumn(area, 1);
        root.Children.Add(area);
        MediaPanel.Child = root;

        ScrollViewer Scroll(UIElement c) => new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = c, Margin = new Thickness(0, 0, -4, 0), Padding = new Thickness(0, 0, 4, 0) };
        void Page(string key, FrameworkElement el) { el.Visibility = Visibility.Collapsed; _libPages[key] = el; host.Children.Add(el); }

        Page("media", _mediaPage);
        Page("audio", BuildAudioPage());
        _textPage = new StackPanel(); _titlePage = new StackPanel();
        BuildTextPages();
        Page("text", Scroll(_textPage));
        Page("title", Scroll(_titlePage));
        Page("fx", Scroll(FxCard));
        _transPage = new StackPanel();
        Page("trans", Scroll(_transPage));
        var subs = new StackPanel();
        subs.Children.Add(BuildAutoSubsCard());
        subs.Children.Add(SubTab);
        Page("subs", Scroll(subs));
        Page("ai", Scroll(_aiHost ?? new StackPanel()));
        ShowLibraryPage(_libTab);
        if (_libCollapsed) area.Visibility = Visibility.Collapsed;   // if it was left collapsed in settings (InitMedia runs first)
    }

    /// Library card (one shade lighter than the page background)
    Border LibCard(UIElement child) => new() { Background = (Brush)FindResource("Bg2"), CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 10, 10, 10), Margin = new Thickness(0, 0, 0, 10), Child = child };

    TextBlock LibHint(string t, double top = 0) => InfoLine(t, 11.5, new Thickness(0, top, 0, 10));

    /// Width of the library's tab strip; when the library is collapsed only this strip remains (UX round 1)
    static readonly double LibStripW = Sz(72, 86);
    DockPanel _libArea;
    /// Page collapsed (only the icon strip is visible)
    bool _libCollapsed;
    bool _libSync;

    /// A strip tab was clicked (mouse): expands if collapsed, collapses if the open tab was clicked again
    void LibTabClicked(string key)
    {
        if (_libCollapsed) { SetMediaHidden(false); AppSettings.Cur.MediaHidden = false; _libAutoCollapsed = false; }
        else if (key == _libTab) { SetMediaHidden(true); AppSettings.Cur.MediaHidden = true; }
        try { AppSettings.Cur.Save(); } catch { }
    }

    /// Opens a library tab (also expands the library if collapsed)
    void ShowLibrary(string key)
    {
        if (!_libTabBtns.ContainsKey(key)) return;
        if (_libCollapsed) { SetMediaHidden(false); AppSettings.Cur.MediaHidden = false; _libAutoCollapsed = false; }
        _libSync = true;
        try { if (_libTabBtns[key].IsChecked != true) _libTabBtns[key].IsChecked = true; else ShowLibraryPage(key); }
        finally { _libSync = false; }
    }

    void ShowLibraryPage(string key)
    {
        if (!_libPages.ContainsKey(key)) return;
        string prev = _libTab;
        _libTab = key;
        foreach (var (k, p) in _libPages) p.Visibility = k == key ? Visibility.Visible : Visibility.Collapsed;
        _libTitle.Text = LibTabs.First(t => t.key == key).name;
        if (key == "subs") SubFollow(true);
        if (key == "trans") RefreshTransPage();
        else if (prev == "trans") StopLibTransAnim();
        if (key == "fx" && _loaded && _fxTiles.Values.All(v => v.img.Source == null)) _ = RefreshFxThumbs();
        if (key == "audio") RebuildAudioList();
    }

    /// Clip list changed (add / remove / reorder / project): library usage marks and the transitions page
    void ClipsListChanged()
    {
        SyncMediaUsage();
        if (_libTab == "trans") RefreshTransPage();
    }

    // ================================================================ Audio
    FrameworkElement BuildAudioPage()
    {
        var dp = new DockPanel();
        var imp = new Button { Height = 32, Margin = new Thickness(0, 0, 0, 10), ToolTip = Loc.T("lib.audio_import_tip") };
        var isp = new StackPanel { Orientation = Orientation.Horizontal };
        isp.Children.Add(new TextBlock { Text = "\uE710", FontFamily = (FontFamily)FindResource("Icons"), VerticalAlignment = VerticalAlignment.Center });   // UX round 2: neutral (no non-accent color)
        isp.Children.Add(new TextBlock { Text = Loc.T("lib.audio_import"), Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        imp.Content = isp;
        imp.Click += (s, e) =>
        {
            var d = new OpenFileDialog { Filter = Loc.T("lib.audio_files") + "|*.mp3;*.wav;*.m4a;*.aac;*.ogg;*.flac;*.opus;*.wma|" + Loc.T("lib.all_files") + "|*.*", Title = Loc.T("lib.audio_add_title"), Multiselect = true };
            if (d.ShowDialog(this) == true) _ = ImportMedia(d.FileNames, true);
        };
        DockPanel.SetDock(imp, Dock.Top);
        dp.Children.Add(imp);
        _audioMusic = new StackPanel();
        DockPanel.SetDock(_audioMusic, Dock.Top);
        dp.Children.Add(_audioMusic);
        _audioList = new StackPanel();
        dp.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _audioList, Margin = new Thickness(0, 0, -4, 0), Padding = new Thickness(0, 0, 4, 0) });
        return dp;
    }

    /// Audio page: the project's music + audio files in the library (a + on every row)
    void RebuildAudioList()
    {
        if (_audioList == null) return;
        _audioMusic.Children.Clear();
        var mus = new StackPanel();
        mus.Children.Add(new TextBlock { Text = Loc.T("lib.music_in_project"), Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(0, 0, 0, 6) });
        if (_mp3Path == null) mus.Children.Add(new TextBlock { Text = Loc.T("lib.no_music"), Foreground = (Brush)FindResource("TextDim"), FontSize = Fs(11.5), TextWrapping = TextWrapping.Wrap });
        else
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = "\u266A  " + Path.GetFileName(_mp3Path), Foreground = (Brush)FindResource("Music"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            var bp = new StackPanel { Orientation = Orientation.Horizontal };
            bp.Children.Add(SmallIcon("\uE713", Loc.T("lib.music_settings_tip"), SelectMusic, 28));
            bp.Children.Add(SmallIcon("\uE74D", Loc.T("lib.remove_music"), () => { RemoveMp3(); Toast(Loc.T("lib.music_removed")); }, 28));
            Grid.SetColumn(bp, 1);
            g.Children.Add(bp);
            mus.Children.Add(g);
        }
        _audioMusic.Children.Add(LibCard(mus));

        _audioList.Children.Clear();
        var auds = _media.Where(m => m.Kind == "audio").ToList();
        _audioList.Children.Add(new TextBlock { Text = auds.Count > 0 ? Loc.F("lib.audio_files_n", auds.Count) : Loc.T("lib.audio_files"), Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(0, 4, 0, 8) });
        if (auds.Count == 0) _audioList.Children.Add(LibHint(Loc.T("lib.no_audio")));
        foreach (var it in auds)
        {
            var item = it;
            var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = "\uEC4F", FontFamily = (FontFamily)FindResource("Icons"), Foreground = (Brush)FindResource("Music"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center });
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
            names.Children.Add(new TextBlock { Text = Path.GetFileName(item.Path), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = string.Equals(item.Path, _mp3Path, StringComparison.OrdinalIgnoreCase) ? (Brush)FindResource("Music") : (Brush)FindResource("Text") });
            names.Children.Add(new TextBlock { Text = item.Dur > 0 ? TimeFmt.Fmt(item.Dur) : "…", FontSize = Fs(10.5), Foreground = (Brush)FindResource("TextFaint") });
            Grid.SetColumn(names, 1); g.Children.Add(names);
            var plus = SmallIcon("\uE710", Loc.T("lib.add_music_tip"), () => MediaPlus(item), 28);
            Grid.SetColumn(plus, 2); g.Children.Add(plus);
            var row = new Border { Child = g, Padding = new Thickness(4, 5, 4, 5), CornerRadius = new CornerRadius(8), Background = (Brush)FindResource("Bg2"), Cursor = Cursors.Hand,
                ToolTip = Loc.F("lib.audio_row_tip", Path.GetFileName(item.Path)) };
            row.MouseEnter += (s, e) => row.Background = (Brush)FindResource("Bg3");
            row.MouseLeave += (s, e) => row.Background = (Brush)FindResource("Bg2");
            Point? down = null;
            row.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (e.OriginalSource is DependencyObject d0 && IsWithin(d0, plus, row)) return;
                if (e.ClickCount == 2) { down = null; OpenSourcePreview(item); e.Handled = true; return; }
                down = e.GetPosition(row);
            };
            row.PreviewMouseMove += (s, e) =>
            {
                if (down == null) return;
                if (e.LeftButton != MouseButtonState.Pressed) { down = null; return; }
                var p = e.GetPosition(row);
                if (Math.Abs(p.X - down.Value.X) < DragThreshold && Math.Abs(p.Y - down.Value.Y) < DragThreshold) return;
                down = null;
                var data = new DataObject("cutline-media", new[] { item.Path });
                data.SetData(DataFormats.FileDrop, new[] { item.Path });
                row.Opacity = 0.55;
                try { DragDrop.DoDragDrop(row, data, DragDropEffects.Copy); } catch { }
                finally { row.Opacity = 1; ClearDropFeedback(); }
            };
            row.PreviewMouseLeftButtonUp += (s, e) => down = null;
            row.MouseLeave += (s, e) => { if (e.LeftButton != MouseButtonState.Pressed) down = null; };
            row.MouseRightButtonUp += (s, e) => { MediaMenu(item); e.Handled = true; };
            _audioList.Children.Add(row);
        }
    }

    // ================================================================ Text and Titles
    void BuildTextPages()
    {
        if (_textPage == null) return;
        _layerMakers.Clear();
        _textPage.Children.Clear();
        _textPage.Children.Add(LibHint(Loc.T("lib.tile_hint")));
        var tg = new UniformGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 8) };
        AutoCols(tg, 100);
        OverlayLayer Txt(Action<OverlayLayer> f) { var l = new OverlayLayer { Kind = LayerKind.Text, Name = Loc.T("lib.layer_text"), Text = Loc.T("lib.text_placeholder"), Font = "Segoe UI Semibold", Y = 0.82 }; StyleStore.Apply(l); f?.Invoke(l); return l; }
        foreach (var (key, name, make) in new (string, string, Func<OverlayLayer>)[]
        {
            ("txt_box", Loc.T("lib.layer_text"), () => Txt(null)),
            ("txt_outline", Loc.T("lib.style.outline"), () => Txt(l => { l.Bg = false; l.Outline = true; l.Font = "Segoe UI Black"; })),
            ("txt_big", Loc.T("lib.style.big_title"), () => Txt(l => { l.Bg = false; l.Outline = false; l.Shadow = true; l.Font = "Segoe UI Black"; l.Scale = 1.6; l.Y = 0.5; l.Text = Loc.T("lib.title_sample"); })),
            ("txt_yellow", Loc.T("lib.style.yellow"), () => Txt(l => { l.Bg = false; l.Outline = true; l.Font = "Segoe UI Black"; l.TextColor = Color.FromRgb(0xFF, 0xD2, 0x3F); })),
            ("txt_soft", Loc.T("lib.style.soft_box"), () => Txt(l => { l.Bg = true; l.BgOpacity = 0.35; })),
            ("txt_light", Loc.T("lib.style.thin"), () => Txt(l => { l.Bg = false; l.Outline = false; l.Shadow = true; l.Font = "Segoe UI Light"; l.Scale = 1.2; })),
        })
        {
            string k = key; var mk = make;
            _layerMakers[k] = mk;
            var sample = mk(); if (sample.Text == Loc.T("lib.text_placeholder")) sample.Text = Loc.T("lib.text_sample");
            tg.Children.Add(LibLayerTile(k, sample, name, 70));
        }
        _textPage.Children.Add(tg);
        _textPage.Children.Add(new TextBlock { Text = Loc.T("lib.drawings"), Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(2, 4, 0, 8) });
        var sg = new UniformGrid { Columns = 3, Margin = new Thickness(-3, 0, -3, 8) };
        AutoCols(sg, 68);
        foreach (var (key, name) in Templates.Shapes)
        {
            string sk = key, sn = name;
            OverlayLayer Mk() { var l = new OverlayLayer { Kind = LayerKind.Shape, Key = sk, Name = sn, C1 = Color.FromRgb(0xFF, 0xD2, 0x3F), Shadow = true }; StyleStore.Apply(l); return l; }
            _layerMakers["shape_" + sk] = Mk;
            sg.Children.Add(LibLayerTile("shape_" + sk, Mk(), sn, 58));
        }
        _textPage.Children.Add(sg);
        _textPage.Children.Add(LibHint(Loc.T("lib.styled_hint"), 4));

        _titlePage.Children.Clear();
        _titlePage.Children.Add(LibHint(Loc.T("lib.tile_hint")));
        var bg = new UniformGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 8) };
        AutoCols(bg, 100);
        foreach (var d in Templates.All)
        {
            var def = d;
            string k = "tpl_" + def.Key;
            _layerMakers[k] = () => NewFromTemplate(def);
            bg.Children.Add(LibLayerTile(k, NewFromTemplate(def), def.Name, 76));
        }
        _titlePage.Children.Add(bg);
    }

    /// Text / title / drawing tile: click or + = add at the playhead, drag = onto the timeline, right-click = options
    Border LibLayerTile(string key, OverlayLayer sample, string name, double h)
    {
        var vb = new Viewbox { Child = OverlayRenderer.Build(sample), Margin = new Thickness(8, 6, 8, 18), Stretch = Stretch.Uniform };
        var lbl = new TextBlock { Text = (StyleStore.Has(sample) ? "✦ " : "") + name, FontSize = Fs(10.5), Foreground = (Brush)FindResource("TextDim"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(7, 0, 6, 4), TextTrimming = TextTrimming.CharacterEllipsis };
        var plus = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x0D, 0x0E, 0x11)), HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 4, 0), VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed,
            Child = new TextBlock { Text = "\uE710", FontFamily = (FontFamily)FindResource("Icons"), FontSize = Fs(9.5), Foreground = (Brush)FindResource("Bg0"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        plus.Background = Brushes.White;   // UX round 1: + shows on hover (so the name isn't clipped), not purple
        var bgB = new LinearGradientBrush(Color.FromRgb(0x3A, 0x42, 0x56), Color.FromRgb(0x1C, 0x20, 0x2B), 60);
        var b = new Border
        {
            Height = h, Margin = new Thickness(3), CornerRadius = new CornerRadius(8), Background = bgB.AsBrush(), Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1), BorderBrush = (Brush)FindResource("Line"), ClipToBounds = true,
            Child = new Grid { Children = { vb, lbl, plus } }, ToolTip = Loc.F("lib.tile_tip", name),
        };
        b.MouseEnter += (s, e) => { b.BorderBrush = (Brush)FindResource("Text"); plus.Visibility = Visibility.Visible; };
        b.MouseLeave += (s, e) => { b.BorderBrush = (Brush)FindResource("Line"); plus.Visibility = Visibility.Collapsed; };
        Point? down = null;
        b.PreviewMouseLeftButtonDown += (s, e) => down = e.GetPosition(b);
        b.PreviewMouseMove += (s, e) =>
        {
            if (down == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { down = null; return; }
            var p = e.GetPosition(b);
            if (Math.Abs(p.X - down.Value.X) < DragThreshold && Math.Abs(p.Y - down.Value.Y) < DragThreshold) return;
            down = null;
            b.Opacity = 0.55;
            try { DragDrop.DoDragDrop(b, new DataObject("cutline-new-layer", key), DragDropEffects.Copy); } catch { }
            finally { b.Opacity = 1; ClearDropFeedback(); }
        };
        b.MouseLeftButtonUp += (s, e) => { if (down == null) return; down = null; AddLibLayer(key, null, -1); };
        b.MouseLeave += (s, e) => { if (e.LeftButton != MouseButtonState.Pressed) down = null; };
        b.MouseRightButtonUp += (s, e) =>
        {
            var m = new ContextMenu { Placement = PlacementMode.MousePoint };
            MI(m, Loc.T("lib.add_at_playhead"), null, () => AddLibLayer(key, null, -1), _loaded);
            MI(m, Loc.T("lib.add_at_start"), null, () => AddLibLayer(key, 0, -1), _loaded);
            MI(m, Loc.T("lib.show_whole"), null, () => { var L = AddLibLayer(key, 0, -1, OutTotal); }, _loaded);
            m.IsOpen = true; e.Handled = true;
        };
        return b;
    }

    /// Adds a layer from the library (at: output second, null = playhead; track: track, −1 = first free)
    OverlayLayer AddLibLayer(string key, double? at, int track, double len = 4)
    {
        if (!_layerMakers.TryGetValue(key, out var mk)) return null;
        if (!_loaded) { Toast(Loc.T("lib.need_video_media")); return null; }
        return AddLayer(mk(), len, at, track);
    }

    // ================================================================ Transitions
    double _libTransDur = 0.8;
    readonly List<(Image img, Border tile, string key)> _libTransTiles = new();
    bool _libTransAnim;

    /// Clip boundary the transition applies to (clip index ≥ 1: the entry into that clip). With a selected part, the boundary at its
    /// start (at its end for the first clip), otherwise the boundary nearest the playhead. −1: single clip.
    int TransTarget()
    {
        if (!MultiClip) return -1;
        if (_transPin >= 1 && _transPin < _clips.Count && _selKind != SelKind.Seg) return _transPin;
        if (_selKind == SelKind.Seg && _sel >= 0 && _sel < _segs.Count)
        {
            int ci = ClipAt(_segs[_sel].Start + 1e-4);
            return ci >= 1 ? ci : 1;
        }
        double o = SrcToOut(_pos);
        int best = 1; double bd = double.MaxValue;
        for (int i = 1; i < _clips.Count; i++) { double d = Math.Abs(SrcToOut(_clips[i].Off) - o); if (d < bd) { bd = d; best = i; } }
        return best;
    }

    /// UX round 2: boundary marker on the timeline: that boundary becomes the target in the library's Transitions tab (single gallery)
    int _transPin = -1;
    void ShowTransitionsFor(int ci)
    {
        if (_selKind == SelKind.Seg) ClearSelection();
        _transPin = ci;
        ShowLibrary("trans");
        RefreshTransPage();
    }

    void RefreshTransPage()
    {
        if (_transPage == null) return;
        StopLibTransAnim();
        _transPage.Children.Clear();
        _libTransTiles.Clear();
        int ci = TransTarget();
        if (ci < 1)
        {
            _transPage.Children.Add(LibCard(new TextBlock { Text = Loc.T("lib.trans_need_two_long"), TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextDim"), FontSize = 12 }));
        }
        else
        {
            var c = _clips[ci];
            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = Loc.F("lib.trans_between", ci, ci + 1), FontWeight = FontWeights.SemiBold, FontSize = Fs(12.5) });
            info.Children.Add(new TextBlock { Text = VideoEditor.Transitions.IsNone(c.TransKind) ? Loc.F("lib.trans_current", VideoEditor.Transitions.Get(c.TransKind).Name) : Loc.F("lib.trans_current_dur", VideoEditor.Transitions.Get(c.TransKind).Name, c.TransDur), Foreground = (Brush)FindResource("TextDim"), FontSize = Fs(11.5), Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            info.Children.Add(InfoLine(_selKind == SelKind.Seg && _sel >= 0 ? Loc.T("lib.boundary_seg") : ci == _transPin ? Loc.T("lib.boundary_pinned") : Loc.T("lib.boundary_nearest"), 11, new Thickness(0, 4, 0, 0),
                Loc.T("lib.boundary_tip")));
            _transPage.Children.Add(LibCard(info));
            _libTransDur = VideoEditor.Transitions.IsNone(c.TransKind) ? _libTransDur : c.TransDur;
        }
        // duration
        _transPage.Children.Add(new TextBlock { Text = Loc.T("lib.duration"), Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(2, 2, 0, 6) });
        var dur = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        // UX round 2: if the current duration isn't in the list (e.g. 0.6 s) it is shown as a selected chip too
        var durs = TransDurs.ToList();
        if (!durs.Any(d => Math.Abs(d - _libTransDur) < 0.01)) { durs.Add(Math.Round(_libTransDur, 2)); durs.Sort(); }
        foreach (var d in durs)
        {
            double dv = d;
            var chip = new RadioButton { GroupName = "libtdur", Content = Loc.F("lib.sec", d.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture)), Style = (Style)FindResource("Chip"), Height = Hit(26), FontSize = Fs(11.5), Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 4, 4),
                IsChecked = Math.Abs(_libTransDur - d) < 0.01 };
            chip.Checked += (s, e) =>
            {
                _libTransDur = dv;
                int t = TransTarget();
                if (t >= 1 && !VideoEditor.Transitions.IsNone(_clips[t].TransKind) && Math.Abs(_clips[t].TransDur - dv) > 1e-3) { PushUndo(Loc.T("lib.undo.trans_dur")); _clips[t].TransDur = dv; TransitionsChanged(_clips[t]); }
            };
            dur.Children.Add(chip);
        }
        _transPage.Children.Add(dur);
        // tiles
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 8) };
        AutoCols(grid, 100);
        string cur = ci >= 1 ? VideoEditor.Transitions.Norm(_clips[ci].TransKind) : null;
        foreach (var k in VideoEditor.Transitions.All)
        {
            var kind = k;
            var img = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var ph = new Border { Height = 58, Background = (Brush)FindResource("Bg0"), CornerRadius = new CornerRadius(6), ClipToBounds = true,
                Child = kind.Key == "none" ? new TextBlock { Text = "\uE711", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 18, Foreground = (Brush)FindResource("TextFaint"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    : new Grid { Children = { new TextBlock { Text = "\uE8AB", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 16, Foreground = (Brush)FindResource("Bg4"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, img } } };
            var sp = new StackPanel();
            sp.Children.Add(ph);
            sp.Children.Add(new TextBlock { Text = kind.Name, FontSize = Fs(10.5), Margin = new Thickness(2, 5, 2, 0), TextWrapping = TextWrapping.Wrap, Height = Sz(28, 34), Foreground = (Brush)FindResource("TextDim") });
            bool on = kind.Key == cur;
            var tile = new Border { Child = sp, Padding = new Thickness(4), Margin = new Thickness(3), CornerRadius = new CornerRadius(9), Cursor = Cursors.Hand, BorderThickness = new Thickness(1.5),
                BorderBrush = on ? (Brush)FindResource("Accent") : Brushes.Transparent, Background = on ? (Brush)FindResource("Bg3") : Brushes.Transparent,
                ToolTip = Loc.F("lib.trans_tile_tip", kind.Name) };
            tile.MouseEnter += (s, e) => { if (!on) tile.Background = (Brush)FindResource("Bg2"); _galHoverImg = img; _galTick = 9; };
            tile.MouseLeave += (s, e) => { if (!on) tile.Background = Brushes.Transparent; if (_galHoverImg == img) _galHoverImg = null; };
            Point? down = null;
            tile.PreviewMouseLeftButtonDown += (s, e) => down = e.GetPosition(tile);
            tile.PreviewMouseMove += (s, e) =>
            {
                if (down == null) return;
                if (e.LeftButton != MouseButtonState.Pressed) { down = null; return; }
                if (!MultiClip) return;
                var p = e.GetPosition(tile);
                if (Math.Abs(p.X - down.Value.X) < DragThreshold && Math.Abs(p.Y - down.Value.Y) < DragThreshold) return;
                down = null;
                tile.Opacity = 0.55;
                try { DragDrop.DoDragDrop(tile, new DataObject("cutline-trans", kind.Key), DragDropEffects.Copy); } catch { }
                finally { tile.Opacity = 1; ClearDropFeedback(); }
            };
            tile.MouseLeave += (s, e) => { if (e.LeftButton != MouseButtonState.Pressed) down = null; };
            tile.MouseLeftButtonUp += (s, e) => { if (down == null) return; down = null; ApplyTransition(TransTarget(), kind.Key); };
            tile.MouseRightButtonUp += (s, e) =>
            {
                var m = new ContextMenu { Placement = PlacementMode.MousePoint };
                MI(m, Loc.T("lib.apply_selected_boundary"), null, () => ApplyTransition(TransTarget(), kind.Key), MultiClip);
                MI(m, Loc.T("lib.apply_all_boundaries"), null, () => ApplyTransitionAll(kind.Key), MultiClip);
                m.IsOpen = true; e.Handled = true;
            };
            grid.Children.Add(tile);
            if (kind.Key != "none") _libTransTiles.Add((img, tile, kind.Key));
        }
        _transPage.Children.Add(grid);
        if (MultiClip)
        {
            var all = new Button { Content = Loc.T("lib.remove_all_trans"), Height = 30, Margin = new Thickness(0, 2, 0, 8) };
            all.Click += (s, e) => ApplyTransitionAll("none");
            all.IsEnabled = _clips.Skip(1).Any(c => !VideoEditor.Transitions.IsNone(c.TransKind));
            _transPage.Children.Add(all);
        }
        // animated previews (with the frames on both sides of the boundary)
        if (ci >= 1 && _loaded && GalleryOverlay.Visibility != Visibility.Visible)
        {
            _galCts?.Cancel();
            _galCts = new CancellationTokenSource();
            _galTiles.Clear();
            foreach (var t in _libTransTiles) _galTiles.Add((t.img, null));
            _libTransAnim = true;
            _ = FillGallery(_clips[ci - 1], _clips[ci], 96, 58, _galCts.Token);
        }
    }

    void StopLibTransAnim()
    {
        if (!_libTransAnim) return;
        _libTransAnim = false;
        if (GalleryOverlay.Visibility == Visibility.Visible) return;   // the large gallery manages its own loop
        _galCts?.Cancel();
        _galTimer.Stop();
        _galTiles.Clear();
    }

    void ApplyTransition(int ci, string key)
    {
        if (ci < 1 || ci >= _clips.Count) { Toast(Loc.T("lib.trans_need_two")); return; }
        var c = _clips[ci];
        if (VideoEditor.Transitions.Norm(c.TransKind) == VideoEditor.Transitions.Norm(key) && (VideoEditor.Transitions.IsNone(key) || Math.Abs(c.TransDur - _libTransDur) < 1e-3)) return;
        PushUndo(VideoEditor.Transitions.IsNone(key) ? Loc.T("lib.trans_removed") : Loc.F("lib.trans_set", VideoEditor.Transitions.Get(key).Name));
        c.TransKind = key;
        if (!VideoEditor.Transitions.IsNone(key)) c.TransDur = _libTransDur;
        TransitionsChanged(c);
        if (_libTab == "trans") RefreshTransPage();
        Toast(VideoEditor.Transitions.IsNone(key) ? Loc.F("lib.trans_removed_between", ci, ci + 1) : Loc.F("lib.trans_set_between", VideoEditor.Transitions.Get(key).Name, ci, ci + 1));
    }

    void ApplyTransitionAll(string key)
    {
        if (!MultiClip) return;
        PushUndo(VideoEditor.Transitions.IsNone(key) ? Loc.T("lib.undo.trans_removed_all") : Loc.F("lib.undo.trans_all", VideoEditor.Transitions.Get(key).Name));
        foreach (var c in _clips.Skip(1)) { c.TransKind = key; if (!VideoEditor.Transitions.IsNone(key)) c.TransDur = _libTransDur; }
        TransitionsChanged(_clips[1]);
        if (_libTab == "trans") RefreshTransPage();
        Toast(VideoEditor.Transitions.IsNone(key) ? Loc.T("lib.trans_removed_all") : Loc.F("lib.trans_all", VideoEditor.Transitions.Get(key).Name));
    }

    /// Clip boundary nearest to this (source) time (clip index ≥ 1) and its distance (pixels)
    (int ci, double px) NearestBoundary(double t)
    {
        int best = -1; double bd = double.MaxValue;
        for (int i = 1; i < _clips.Count; i++) { double d = Math.Abs(TL.X(_clips[i].Off) - TL.X(t)); if (d < bd) { bd = d; best = i; } }
        return (best, bd);
    }

    // ================================================================ Subtitles: auto-subtitles card
    UIElement BuildAutoSubsCard()
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = Loc.T("lib.autosubs.title"), Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(0, 0, 0, 4) });
        sp.Children.Add(AiService.Available ? InfoLine(Loc.T("lib.autosubs.info"), 11.5, new Thickness(0, 0, 0, 10), Loc.T("lib.autosubs.info_tip"))
            : new TextBlock { Text = Loc.T("lib.ai_optional_short"), ToolTip = Loc.T("ai.optional_missing"), Foreground = (Brush)FindResource("TextDim"), FontSize = Fs(11.5), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var b1 = IconTextBtn("\uED1E", Loc.T("lib.autosubs.sentences"), () => _ = AutoSubs(false), new Thickness(0, 0, 0, 6)); b1.ToolTip = Loc.T("lib.autosubs.sentences_tip"); b1.Height = 32;
        var b2 = IconTextBtn("\uE8D2", Loc.T("lib.autosubs.short"), () => _ = AutoSubs(true), new Thickness(0)); b2.ToolTip = Loc.T("lib.autosubs.short_tip"); b2.Height = 32;
        b1.IsEnabled = b2.IsEnabled = AiService.Available;
        sp.Children.Add(b1); sp.Children.Add(b2);
        return LibCard(sp);
    }
}
