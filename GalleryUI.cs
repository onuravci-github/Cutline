using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace VideoEditor;

/// Transition gallery: a small animated preview of every transition, played with the frames of the two clips (CapCut style)
public partial class MainWindow
{
    readonly DispatcherTimer _galTimer = new() { Interval = TimeSpan.FromMilliseconds(45) };
    readonly List<(Image img, List<BitmapSource> frames)> _galTiles = new();
    int _galTick;
    /// Among the library's transition tiles only the hovered one plays; the others show the transition's middle frame (UX round 1: keep tiles distinguishable)
    Image _galHoverImg;
    /// The single list of transition durations (shared by the library and the large gallery)
    static readonly double[] TransDurs = { 0.3, 0.5, 0.8, 1.0, 1.2, 1.5, 2.0 };
    CancellationTokenSource _galCts;

    void UpdateTransMarks()
    {
        TL.TransMarks = MultiClip ? _clips.Select((c, i) => (c, i)).Skip(1).Select(x => (x.c.Off, x.i, VideoEditor.Transitions.Norm(x.c.TransKind))).ToList() : null;
        TL.Refresh();
    }

    void ShowGallery(ClipRef c)
    {
        int ci = _clips.IndexOf(c);
        if (ci < 1) return;
        if (_playing) Pause();
        CloseGallery(false);
        _libTransAnim = false;
        _galCts = new CancellationTokenSource();
        var ct = _galCts.Token;

        // tile size: output aspect ratio, long side 150
        double ar = OW / Math.Max(1, OH);
        int tw = ar >= 1 ? 150 : (int)Math.Round(150 * ar / 2) * 2, th = ar >= 1 ? (int)Math.Round(150 / ar / 2) * 2 : 150;

        var card = new Border
        {
            MaxWidth = 900, MaxHeight = 680, Background = (Brush)FindResource("Bg1"), CornerRadius = new CornerRadius(14), Padding = new Thickness(22, 18, 22, 18),
            BorderBrush = (Brush)FindResource("Bg3"), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var root = new DockPanel();
        card.Child = root;

        var head = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        var title = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold };
        title.Inlines.Add(new System.Windows.Documents.Run(Loc.T("gallery.title")));
        title.Inlines.Add(new System.Windows.Documents.Run($"   {System.IO.Path.GetFileName(_clips[ci - 1].Path)} → {System.IO.Path.GetFileName(c.Path)}") { FontSize = 12, FontWeight = FontWeights.Normal, Foreground = (Brush)FindResource("TextDim") });
        head.Children.Add(title);
        var close = new Button { Content = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = Fs(11), Style = (Style)FindResource("IconButton"), HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (o, e) => CloseGallery();
        head.Children.Add(close);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        // duration picker
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        foot.Children.Add(new TextBlock { Text = Loc.T("lib.duration"), Foreground = (Brush)FindResource("TextDim"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        foreach (var d in TransDurs)
        {
            double dv = d;
            var chip = new RadioButton { GroupName = "galdur", Content = Loc.F("lib.sec", d.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture)), Style = (Style)FindResource("Chip"), Height = 28, Margin = new Thickness(0, 0, 6, 0), IsChecked = Math.Abs(c.TransDur - d) < 0.01 };
            chip.Checked += (o, e) => { PushUndo(Loc.T("lib.undo.trans_dur")); c.TransDur = dv; TransitionsChanged(c); ClipsListChanged(); };
            foot.Children.Add(chip);
        }
        var note = new TextBlock { Text = Loc.T("gallery.hint"), Foreground = (Brush)FindResource("TextFaint"), FontSize = Fs(11.5), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        foot.Children.Add(note);
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(foot);

        var wrap = new WrapPanel();
        root.Children.Add(new ScrollViewer { Content = wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _galTiles.Clear();
        string cur = VideoEditor.Transitions.Norm(c.TransKind);
        foreach (var k in VideoEditor.Transitions.All)
        {
            var kind = k;
            var img = new Image { Width = tw, Height = th, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var ph = new Border { Width = tw, Height = th, Background = (Brush)FindResource("Bg0"), CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = img };
            if (kind.Key == "none") ph.Child = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 22, Foreground = (Brush)FindResource("TextFaint"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var sp = new StackPanel();
            sp.Children.Add(ph);
            sp.Children.Add(new TextBlock { Text = kind.Name, FontSize = Fs(11.5), Margin = new Thickness(2, 6, 2, 0), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Width = tw });
            var tile = new Border
            {
                Child = sp, Padding = new Thickness(6), Margin = new Thickness(0, 0, 10, 10), CornerRadius = new CornerRadius(10), Cursor = Cursors.Hand,
                BorderThickness = new Thickness(2), BorderBrush = kind.Key == cur ? (Brush)FindResource("Accent") : Brushes.Transparent,
                Background = kind.Key == cur ? (Brush)FindResource("Bg3") : Brushes.Transparent,
            };
            tile.MouseEnter += (o, e) => { if (kind.Key != VideoEditor.Transitions.Norm(c.TransKind)) tile.Background = (Brush)FindResource("Bg2"); };
            tile.MouseLeave += (o, e) => { if (kind.Key != VideoEditor.Transitions.Norm(c.TransKind)) tile.Background = Brushes.Transparent; };
            tile.MouseLeftButtonUp += (o, e) =>
            {
                PushUndo(kind.Key == "none" ? Loc.T("lib.trans_removed") : Loc.F("lib.trans_set", kind.Name));
                c.TransKind = kind.Key;
                ClipsListChanged();
                TransitionsChanged(c);
                CloseGallery();
                Toast(kind.Key == "none" ? Loc.T("lib.trans_removed") : Loc.F("lib.trans_set", kind.Name));
            };
            wrap.Children.Add(tile);
            if (kind.Key != "none") _galTiles.Add((img, null));
        }

        GalleryOverlay.Children.Clear();
        GalleryOverlay.Children.Add(card);
        GalleryOverlay.MouseLeftButtonDown += GalleryBackdrop;
        GalleryOverlay.Visibility = Visibility.Visible;
        _ = FillGallery(_clips[ci - 1], c, tw, th, ct);
    }

    void GalleryBackdrop(object o, MouseButtonEventArgs e) { if (e.OriginalSource == GalleryOverlay) CloseGallery(); }

    /// reopenLib: if the library's Transitions page is open, restart its animated previews
    void CloseGallery(bool reopenLib = true)
    {
        _galCts?.Cancel();
        _galTimer.Stop();
        _galTiles.Clear();
        GalleryOverlay.MouseLeftButtonDown -= GalleryBackdrop;
        GalleryOverlay.Visibility = Visibility.Collapsed;
        GalleryOverlay.Children.Clear();
        if (reopenLib && _libTab == "trans" && !_libCollapsed) RefreshTransPage();
    }

    /// Grabs the edge frames of the two clips and builds a 20-frame loop for every transition
    async Task FillGallery(ClipRef ca, ClipRef cb, int w, int h, CancellationToken ct)
    {
        try
        {
            var a = await Grab(ca.Path, Math.Max(0, ca.Dur - 0.15), w, h, ct);
            var b = await Grab(cb.Path, Math.Min(0.15, cb.Dur / 2), w, h, ct);
            if (a == null || b == null || ct.IsCancellationRequested) return;
            var kinds = VideoEditor.Transitions.All.Where(k => k.Key != "none").Select(k => k.Key).ToList();
            const int n = 20;
            for (int t = 0; t < kinds.Count && t < _galTiles.Count; t++)
            {
                string kind = kinds[t];
                var frames = await Task.Run(() =>
                {
                    var ctx = TransitionFx.Prepare(kind, w, h);
                    var list = new List<BitmapSource>(n);
                    for (int i = 0; i < n; i++)
                    {
                        var dst = new byte[w * h * 4];
                        TransitionFx.Render(kind, a, b, dst, w, h, i, n, ctx);
                        var bs = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, dst, w * 4);
                        bs.Freeze();
                        list.Add(bs);
                    }
                    return list;
                }, ct);
                if (ct.IsCancellationRequested) return;
                _galTiles[t] = (_galTiles[t].img, frames);
                _galTiles[t].img.Source = _libTransAnim && GalleryOverlay.Visibility != Visibility.Visible ? frames[frames.Count / 2] : frames[0];
                if (!_galTimer.IsEnabled) { _galTick = 0; _galTimer.Start(); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Toast(Loc.F("gallery.preview_failed", ex.Message)); }
    }

    void GalleryTick()
    {
        _galTick++;
        // loop: 20 transition frames + 10 frames hold (A) + 10 frames hold (B)
        int cyc = _galTick % 40;
        bool lib = _libTransAnim && GalleryOverlay.Visibility != Visibility.Visible;
        foreach (var (img, frames) in _galTiles)
        {
            if (frames == null || frames.Count == 0) continue;
            if (lib && img != _galHoverImg) { var mid = frames[frames.Count / 2]; if (img.Source != mid) img.Source = mid; continue; }
            int i = cyc < 10 ? 0 : cyc < 30 ? cyc - 10 : frames.Count - 1;
            img.Source = frames[Math.Min(i, frames.Count - 1)];
        }
    }

    static async Task<byte[]> Grab(string path, double t, int w, int h, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(FF.FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var x in new[] { "-hide_banner", "-loglevel", "error", "-ss", TimeFmt.F(t), "-i", path, "-frames:v", "1",
                     "-vf", $"scale={w}:{h}:force_original_aspect_ratio=increase:flags=bicubic,crop={w}:{h}", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" })
            psi.ArgumentList.Add(x);
        using var p = Process.Start(psi);
        _ = p.StandardError.ReadToEndAsync();
        var buf = new byte[w * h * 4];
        int got = 0;
        var s = p.StandardOutput.BaseStream;
        while (got < buf.Length) { int k = await s.ReadAsync(buf.AsMemory(got, buf.Length - got), ct); if (k <= 0) break; got += k; }
        await p.WaitForExitAsync(ct);
        return got == buf.Length ? buf : null;
    }
}
