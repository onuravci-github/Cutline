using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.IO.Path;

namespace VideoEditor;

/// Double-click in the library: source preview (like CapCut). Opens over the preview area; plays video / audio, shows images;
/// from here the item can be added at the playhead or on an upper track. Esc closes, Space plays / pauses, Enter adds.
public partial class MainWindow
{
    Border _srcPrev;
    Image _srcImg;
    TextBlock _srcTitle, _srcInfo, _srcTime, _srcIcon, _srcHint;
    static readonly string SrcHintText = Loc.T("media.prev.hint");
    Slider _srcSlider;
    Button _srcPlayBtn;
    StackPanel _srcActions;
    FFPlayer _srcPlayer;
    MediaItem _srcItem;
    bool _srcSync;

    bool SourcePreviewOpen => _srcPrev != null && _srcPrev.Visibility == Visibility.Visible;

    void BuildSourcePreview()
    {
        if (_srcPrev != null) return;
        var g = new Grid { Margin = new Thickness(14) };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition());
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // header: name, info, close
        var head = new DockPanel { Margin = new Thickness(2, 0, 0, 10) };
        var close = new Button { Style = (Style)FindResource("IconButton"), Content = "\uE711", Width = 30, Height = 30, ToolTip = Loc.T("media.prev.close_tip") };
        close.Click += (s, e) => CloseSourcePreview();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        // actions live in the header (so the toast at the bottom doesn't cover them)
        _srcActions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_srcActions, Dock.Right);
        head.Children.Add(_srcActions);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _srcTitle = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _srcInfo = new TextBlock { FontSize = Fs(11.5), Foreground = (Brush)FindResource("TextDim"), Margin = new Thickness(0, 2, 0, 0) };
        names.Children.Add(_srcTitle); names.Children.Add(_srcInfo);
        head.Children.Add(names);
        g.Children.Add(head);

        // picture
        var view = new Grid { Background = (Brush)FindResource("Bg0") };
        _srcIcon = new TextBlock { FontFamily = (FontFamily)FindResource("Icons"), FontSize = 54, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Music") };
        _srcImg = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(_srcImg, BitmapScalingMode.HighQuality);
        view.Children.Add(_srcIcon); view.Children.Add(_srcImg);
        view.MouseLeftButtonDown += (s, e) => { ToggleSourcePlay(); e.Handled = true; };
        var viewB = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = view };
        Grid.SetRow(viewB, 1);
        g.Children.Add(viewB);

        // play · position · duration
        var ctl = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        _srcPlayBtn = new Button { Style = (Style)FindResource("IconButton"), Content = "\uE768", Width = 34, Height = 34, ToolTip = Loc.T("media.prev.play_tip") };
        _srcPlayBtn.Click += (s, e) => ToggleSourcePlay();
        DockPanel.SetDock(_srcPlayBtn, Dock.Left);
        ctl.Children.Add(_srcPlayBtn);
        _srcTime = new TextBlock { FontSize = 12, Foreground = (Brush)FindResource("TextDim"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        DockPanel.SetDock(_srcTime, Dock.Right);
        ctl.Children.Add(_srcTime);
        _srcSlider = new Slider { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), IsMoveToPointEnabled = true };
        _srcSlider.ValueChanged += (s, e) => { if (!_srcSync && _srcPlayer != null) _srcPlayer.Position = TimeSpan.FromSeconds(e.NewValue); };
        ctl.Children.Add(_srcSlider);
        Grid.SetRow(ctl, 2);
        g.Children.Add(ctl);

        // hint
        var hint = _srcHint = new TextBlock { Text = SrcHintText, Foreground = (Brush)FindResource("TextFaint"), FontSize = Fs(11.5), Margin = new Thickness(2, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetRow(hint, 3);
        g.Children.Add(hint);

        _srcPrev = new Border { Background = (Brush)FindResource("Bg1"), CornerRadius = new CornerRadius(12), Child = g, Visibility = Visibility.Collapsed };
        var host = (Grid)DropZone.Parent;
        int at = host.Children.IndexOf(BusyOverlay);
        host.Children.Insert(at >= 0 ? at : host.Children.Count, _srcPrev);
    }

    /// Previews a library file (double-click)
    async void OpenSourcePreview(MediaItem it)
    {
        if (it == null || !File.Exists(it.Path)) return;
        BuildSourcePreview();
        CloseSourcePlayer();
        if (_playing) Pause();
        _srcItem = it;
        if (((FrameworkElement)BtnPlay.Parent).Parent is FrameworkElement bar) bar.Visibility = Visibility.Hidden;   // UX round 2: no second playback bar
        _srcTitle.Text = Path.GetFileName(it.Path);
        if (_srcHint != null) _srcHint.Text = it.Render ? Loc.T("media.prev.hint_render") : SrcHintText;
        if (_srcHint != null) _srcHint.ToolTip = it.Render ? Loc.T("media.prev.render_tip") : null;
        _srcInfo.Text = it.Kind == "image" ? Loc.T("media.kind.image") + (it.W > 0 ? $" · {it.W}×{it.H}" : "") : (it.Kind == "audio" ? Loc.T("media.kind.audio") : Loc.T("media.kind.video")) + (it.W > 0 && it.Kind == "video" ? $" · {it.W}×{it.H}" : "") + (it.Dur > 0 ? " · " + TimeFmt.Fmt(it.Dur) : "");
        _srcImg.Source = null;
        _srcIcon.Text = it.Kind == "audio" ? "\uEC4F" : it.Kind == "image" ? "\uE8B9" : "\uE714";
        _srcIcon.Foreground = (Brush)FindResource(it.Kind == "audio" ? "Music" : "TextFaint");
        bool media = it.Kind != "image";
        _srcPlayBtn.IsEnabled = _srcSlider.IsEnabled = media;
        _srcPlayBtn.Content = "\uE768";
        _srcTime.Text = "";
        _srcSync = true; _srcSlider.Value = 0; _srcSync = false;
        BuildSourceActions(it);
        _srcPrev.Visibility = Visibility.Visible;
        if (!media)
        {
            _srcImg.Source = OverlayRenderer.LoadImage(it.Path);
            return;
        }
        MediaInfo info;
        try { info = await FF.Probe(it.Path); }
        catch { _srcInfo.Text = Loc.T("media.prev.open_failed"); return; }
        if (_srcItem != it || !SourcePreviewOpen) return;
        bool video = it.Kind == "video" && info.HasVideo && info.Width > 0;
        _srcPlayer = new FFPlayer(video ? _srcImg : null, 960, true, video);
        _srcPlayer.MediaEnded += () => { if (_srcPlayBtn != null) _srcPlayBtn.Content = "\uE768"; };
        _srcPlayer.Open(it.Path, info);
        _srcSlider.Maximum = Math.Max(0.1, info.Duration);
        UpdateSourceTime();
        CompositionTarget.Rendering -= SourcePreviewTick;
        CompositionTarget.Rendering += SourcePreviewTick;
    }

    void BuildSourceActions(MediaItem it)
    {
        _srcActions.Children.Clear();
        Button B(string text, Action a, bool accent, string tip)
        {
            var b = new Button { Content = text, Height = 30, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(6, 0, 0, 0), ToolTip = tip };
            // UX round 1: Export is the only filled purple button; here the primary action gets a white border
            if (accent) { b.BorderBrush = Brushes.White; b.FontWeight = FontWeights.SemiBold; }
            b.Click += (s, e) => { a(); CloseSourcePreview(); };
            _srcActions.Children.Add(b);
            return b;
        }
        if (it.Render)
        {
            B(Loc.T("common.close"), () => { }, true, "Esc");
            return;
        }
        if (it.Kind == "video")
        {
            if (_loaded) B(Loc.T("media.prev.add_top"), () => _ = AddVideoLayers(new[] { it.Path }), false, Loc.T("media.prev.add_top_tip"));
            B(_loaded ? Loc.T("lib.add_at_playhead") : Loc.T("media.open_new_project"), () => MediaPlus(it), true, _loaded ? Loc.T("media.prev.add_main_tip") : Loc.T("media.prev.new_project_tip"));
        }
        else if (it.Kind == "image") B(Loc.T("media.prev.add_layer"), () => MediaPlus(it), true, Loc.T("media.prev.add_layer_tip")).IsEnabled = _loaded;
        else B(Loc.T("media.prev.add_music"), () => MediaPlus(it), true, Loc.T("media.prev.add_music_tip")).IsEnabled = _loaded;
    }

    void SourcePreviewTick(object s, EventArgs e)
    {
        if (_srcPlayer == null || !SourcePreviewOpen) { CompositionTarget.Rendering -= SourcePreviewTick; return; }
        _srcPlayer.Update();
        UpdateSourceTime();
    }

    void UpdateSourceTime()
    {
        if (_srcPlayer == null) return;
        double t = _srcPlayer.Position.TotalSeconds, d = _srcPlayer.Duration;
        _srcSync = true; _srcSlider.Value = Math.Clamp(t, 0, _srcSlider.Maximum); _srcSync = false;
        _srcTime.Text = $"{TimeFmt.Fmt(t)} / {TimeFmt.Fmt(d)}";
        _srcPlayBtn.Content = _srcPlayer.Playing ? "\uE769" : "\uE768";
    }

    void ToggleSourcePlay()
    {
        if (_srcPlayer == null) return;
        if (_srcPlayer.Playing) _srcPlayer.Pause();
        else
        {
            if (_srcPlayer.Position.TotalSeconds >= _srcPlayer.Duration - 0.05) _srcPlayer.Position = TimeSpan.Zero;
            _srcPlayer.Play();
        }
        UpdateSourceTime();
    }

    void CloseSourcePlayer()
    {
        CompositionTarget.Rendering -= SourcePreviewTick;
        _srcPlayer?.Close();
        _srcPlayer = null;
    }

    void CloseSourcePreview()
    {
        if (_srcPrev == null) return;
        CloseSourcePlayer();
        _srcPrev.Visibility = Visibility.Collapsed;
        _srcImg.Source = null;
        _srcItem = null;
        if (((FrameworkElement)BtnPlay.Parent).Parent is FrameworkElement bar) bar.Visibility = Visibility.Visible;
    }

    /// Keyboard while the source preview is open: Esc close, Space play, Enter add
    bool SourcePreviewKey(KeyEventArgs e)
    {
        if (!SourcePreviewOpen) return false;
        switch (e.Key)
        {
            case Key.Escape: CloseSourcePreview(); e.Handled = true; return true;
            case Key.Space: ToggleSourcePlay(); e.Handled = true; return true;
            case Key.Enter:
                var it = _srcItem;
                if (it != null && !it.Render && (_loaded || it.Kind == "video")) { CloseSourcePreview(); MediaPlus(it); }
                else if (it?.Render == true) CloseSourcePreview();
                e.Handled = true; return true;
        }
        return false;
    }
}
