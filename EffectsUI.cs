using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VideoEditor;

public partial class MainWindow
{
    string _fxKey = "none";
    double _fxK = 1;
    readonly Dictionary<string, (Border tile, Image img)> _fxTiles = new();
    CancellationTokenSource _fxThumbCts;
    readonly System.Windows.Threading.DispatcherTimer _fxDebounce = new() { Interval = TimeSpan.FromMilliseconds(250) };
    ParamRow _pFxK;
    TextBlock _fxNote;

    void InitEffects()
    {
        var sp = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = Loc.T("fx.ui.hint"), Foreground = (Brush)FindResource("TextFaint"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var refresh = new Button { Style = (Style)FindResource("GhostButton"), Height = 24, FontSize = 11.5, Padding = new Thickness(6, 0, 6, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, ToolTip = Loc.T("fx.ui.refresh_tip") };
        refresh.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = "\uE72C", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = Loc.T("fx.ui.refresh"), Margin = new Thickness(5, 0, 0, 0) } } };
        refresh.Click += (s, e) => _ = RefreshFxThumbs();
        Grid.SetColumn(refresh, 1);
        head.Children.Add(refresh);
        head.Margin = new Thickness(0, 0, 0, 8);
        sp.Children.Add(head);

        var grid = new UniformGrid { Columns = 3 };
        AutoCols(grid, 96);
        foreach (var d in Effects.All)
        {
            string key = d.Key;
            var img = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            // before / after (UX round 1): unaffected frame on the left half, a thin line in the middle; so tiles are distinguishable
            var orig = new Image { Stretch = Stretch.UniformToFill, Visibility = key == "none" ? Visibility.Collapsed : Visibility.Visible };
            RenderOptions.SetBitmapScalingMode(orig, BitmapScalingMode.HighQuality);
            var divider = new Border { Width = 1.5, Background = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)), HorizontalAlignment = HorizontalAlignment.Center, Visibility = orig.Visibility };
            orig.SizeChanged += (s, e) => orig.Clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width / 2, e.NewSize.Height));
            if (key != "none") _fxOrig.Add(orig);
            var lbl = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom, Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x0D, 0x0E, 0x11)), Padding = new Thickness(5, 2, 5, 3),
                Child = new TextBlock { Text = d.Name, FontSize = 10.5, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis },
            };
            var tile = new Border
            {
                Height = 78, Margin = new Thickness(2), CornerRadius = new CornerRadius(7), ClipToBounds = true, Cursor = Cursors.Hand,
                BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent, Background = (Brush)FindResource("Bg2"),
                Child = new Grid { Children = { img, orig, divider, lbl } }, ToolTip = d.Name + "\n" + Loc.T("fx.ui.tile_tip"),
            };
            Point? down = null;
            tile.PreviewMouseLeftButtonDown += (s, e) => down = e.GetPosition(tile);
            tile.PreviewMouseMove += (s, e) =>
            {
                if (down == null) return;
                if (e.LeftButton != MouseButtonState.Pressed) { down = null; return; }
                var p = e.GetPosition(tile);
                if (Math.Abs(p.X - down.Value.X) < DragThreshold && Math.Abs(p.Y - down.Value.Y) < DragThreshold) return;
                down = null;
                tile.Opacity = 0.55;
                try { DragDrop.DoDragDrop(tile, new DataObject("cutline-fx", key), DragDropEffects.Copy); } catch { }
                finally { tile.Opacity = 1; ClearDropFeedback(); }
            };
            tile.MouseLeave += (s, e) => { if (e.LeftButton != MouseButtonState.Pressed) down = null; };
            tile.MouseLeftButtonUp += (s, e) => { if (down == null) return; down = null; SelectEffect(key); };
            _fxTiles[key] = (tile, img);
            grid.Children.Add(tile);
        }
        sp.Children.Add(grid);

        _pFxK = new ParamRow { Label = Loc.T("fx.ui.strength"), Min = 0, Max = 1, Default = 1, Step = 0.01, Scale = 100, Format = "0", Margin = new Thickness(0, 10, 0, 0) };
        _pFxK.BeginInit(); _pFxK.EndInit();
        _pFxK.Value = 1;
        UndoParam(_pFxK, () => Loc.T("fx.ui.strength_undo"));
        _pFxK.ValueChanged += v => { _fxK = v; _fxDebounce.Stop(); _fxDebounce.Start(); };
        _fxDebounce.Tick += (s, e) => { _fxDebounce.Stop(); ApplyEffect(); };
        sp.Children.Add(_pFxK);
        _fxNote = InfoLine(Loc.T("fx.ui.note"), 11, new Thickness(0, 6, 0, 0), Loc.T("fx.ui.note_tip"));
        sp.Children.Add(_fxNote);
        FxCard.Child = sp;
        MarkEffect();
    }

    readonly List<Image> _fxOrig = new();

    void SelectEffect(string key)
    {
        if (key != _fxKey) PushUndo(key == "none" ? Loc.T("fx.ui.removed") : Loc.F("fx.ui.effect_undo", Effects.Name(key)));
        _fxKey = key;
        MarkEffect();
        ApplyEffect();
        Toast(key == "none" ? Loc.T("fx.ui.removed") : Loc.F("fx.ui.applied", Effects.Name(key)));
        // UX round 2: the effect applies to the whole video; its settings (strength, remove) are in Project > Color. A selected clip is deselected so the panel doesn't mislead.
        if (key != "none" && _loaded)
        {
            if (_insp is InspKind.Clip or InspKind.Layer or InspKind.Sub or InspKind.Music) ClearSelection();
            ShowInspectorTab(InspKind.Project, "color");
        }
    }

    void MarkEffect()
    {
        foreach (var (k, v) in _fxTiles)
            v.tile.BorderBrush = k == _fxKey ? (Brush)FindResource("Accent") : Brushes.Transparent;
        if (_pFxK != null) _pFxK.IsEnabled = _fxKey != "none";
        UpdateFxSummaries();   // effect summary in the right panel (Project > Color, Clip > Color)
    }

    void ApplyEffect()
    {
        Player?.SetEffect(_fxKey, _fxK);
        UpdateExportNote();
    }

    async Task RefreshFxThumbs()
    {
        if (!_loaded || _info == null || !_info.HasVideo) return;
        _fxThumbCts?.Cancel();
        _fxThumbCts = new CancellationTokenSource();
        var ct = _fxThumbCts.Token;
        int th = 140;
        int tw = Math.Max(2, (int)Math.Round(th * (double)_info.Width / Math.Max(1, _info.Height) / 2) * 2);
        var (src, t) = SrcAt(_pos);
        using var gate = new SemaphoreSlim(4);
        var tasks = Effects.All.Select(async d =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var png = await FF.EffectThumb(src, t, d.Key, tw, th, ct);
                if (png == null || ct.IsCancellationRequested) return;
                var bi = new BitmapImage();
                bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = new MemoryStream(png); bi.EndInit(); bi.Freeze();
                if (_fxTiles.TryGetValue(d.Key, out var v)) v.img.Source = bi;
                if (d.Key == "none") foreach (var o in _fxOrig) o.Source = bi;
            }
            catch { }
            finally { gate.Release(); }
        }).ToList();
        try { await Task.WhenAll(tasks); } catch { }
    }
}
