using System.Collections.Concurrent;
using System.Diagnostics;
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

/// The library's Media page (left): imported videos, audio, images. Click = select (Ctrl / Shift: multiple), + = add at the playhead,
/// double-click = preview, drag = onto the timeline or the preview (selected items together), Delete = remove from the library.
/// Drop logic lives in DropUI.cs.
public partial class MainWindow
{
    sealed class MediaItem
    {
        public string Path, Kind;          // video | audio | image
        public bool Render;                // output preview (not in the library; cannot be added)
        public double Dur;
        public int W, H;
        public BitmapSource Thumb;
        public Border Tile;
        public Image Img;
        public TextBlock DurText, Icon;
        public Border Used, Plus, PlusTop;
        public bool Hover;
    }

    const double DefaultMediaW = 320;
    readonly List<MediaItem> _media = new();
    /// Selected media tiles (selection inside the library; independent of the timeline selection)
    readonly HashSet<MediaItem> _mediaSel = new();
    MediaItem _mediaAnchor;
    /// Files the user removed from the library (even if used in the edit): not re-added automatically
    readonly HashSet<string> _mediaRemoved = new(StringComparer.OrdinalIgnoreCase);
    string _mediaFilter = "all";
    UniformGrid _mediaGrid;
    StackPanel _mediaEmpty;
    ScrollViewer _mediaScroll;
    Grid _mediaPage;

    // ================================================================ setup
    /// The library's "Media" page (LibraryUI.cs puts it into the library) and the drop targets (DropUI.cs)
    void InitMedia()
    {
        MediaSplitter.Template = RightSplitter.Template;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());

        // toolbar: import + filter
        var bar = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var imp = new Button { Height = 32, ToolTip = Loc.T("media.import_tip") };
        var isp = new StackPanel { Orientation = Orientation.Horizontal };
        isp.Children.Add(new TextBlock { Text = "\uE710", FontFamily = (FontFamily)FindResource("Icons"), Foreground = (Brush)FindResource("AccentHover"), VerticalAlignment = VerticalAlignment.Center });
        isp.Children.Add(new TextBlock { Text = Loc.T("media.import"), Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        imp.Content = isp;
        imp.Click += (o, e) => PickMediaFiles();
        bar.Children.Add(imp);
        var filt = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
        foreach (var (k, ic, tip) in new[] { ("all", "\uE8A9", Loc.T("media.filter.all")), ("video", "\uE714", Loc.T("media.filter.videos")), ("image", "\uE8B9", Loc.T("media.filter.images")) })
        {
            string key = k;
            var rb = new RadioButton { GroupName = "medfilt", Style = (Style)FindResource("Chip"), Width = 32, Height = 32, Margin = new Thickness(2, 0, 0, 0), IsChecked = key == "all", ToolTip = tip, Padding = new Thickness(0),
                Content = new TextBlock { Text = ic, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center } };
            rb.Checked += (o, e) => { _mediaFilter = key; RebuildMediaTiles(); };
            filt.Children.Add(rb);
        }
        Grid.SetColumn(filt, 1);
        bar.Children.Add(filt);
        root.Children.Add(bar);

        // content
        var host = new Grid();
        _mediaGrid = new UniformGrid { Columns = 2, VerticalAlignment = VerticalAlignment.Top };
        AutoCols(_mediaGrid, 100);
        _mediaEmpty = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 40, 8, 0) };
        _mediaEmpty.Children.Add(new TextBlock { Text = "\uE8B9", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 30, Foreground = (Brush)FindResource("TextFaint"), HorizontalAlignment = HorizontalAlignment.Center });
        _mediaEmpty.Children.Add(new TextBlock { Text = Loc.T("media.empty"), Foreground = (Brush)FindResource("TextDim"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 10, 0, 6) });
        _mediaEmpty.Children.Add(new TextBlock { Text = Loc.T("media.empty_hint"), Foreground = (Brush)FindResource("TextFaint"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        _mediaScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _mediaGrid, Margin = new Thickness(-3, 0, -3, 0), Focusable = true, FocusVisualStyle = null, Background = Brushes.Transparent };
        // click on empty space: clears the media selection (keyboard focus stays in the library)
        _mediaScroll.PreviewMouseLeftButtonDown += (o, e) => { _mediaScroll.Focus(); if (e.OriginalSource is DependencyObject d && FindTile(d) == null) ClearMediaSelection(); };
        host.Children.Add(_mediaEmpty); host.Children.Add(_mediaScroll);
        Grid.SetRow(host, 1);
        root.Children.Add(host);
        _mediaPage = root;

        // files dropped from outside onto the library → import (the library's own tiles can't be dropped inside the panel: drag-7)
        MediaPanel.DragOver += (o, e) =>
        {
            var pl = PayloadOf(e.Data);
            e.Handled = true;
            if (pl.Internal || !pl.IsFiles) { e.Effects = DragDropEffects.None; MediaPanel.BorderThickness = new Thickness(0); return; }
            e.Effects = DragDropEffects.Copy;
            MediaPanel.BorderBrush = (Brush)FindResource("Accent"); MediaPanel.BorderThickness = new Thickness(1.5);
        };
        MediaPanel.DragLeave += (o, e) => MediaPanel.BorderThickness = new Thickness(0);
        MediaPanel.Drop += (o, e) =>
        {
            MediaPanel.BorderThickness = new Thickness(0);
            var pl = PayloadOf(e.Data);
            e.Handled = true;
            if (pl.Internal || !pl.IsFiles) return;
            _ = DropFilesOnLibrary(pl.Files);
        };

        InitDrop();

        // layout
        MediaCol.Width = new GridLength(Math.Clamp(AppSettings.Cur.MediaWidth, MediaCol.MinWidth, MediaCol.MaxWidth));
        if (AppSettings.Cur.MediaHidden) SetMediaHidden(true); else SetMediaHidden(false);
        MediaSplitter.DragCompleted += (o, e) => { AppSettings.Cur.MediaWidth = MediaCol.ActualWidth; AppSettings.Cur.Save(); };
        MediaSplitter.MouseDoubleClick += (o, e) => { MediaCol.Width = new GridLength(DefaultMediaW); AppSettings.Cur.MediaWidth = DefaultMediaW; AppSettings.Cur.Save(); };
        Closing += (o, e) => { if (!e.Cancel && _shotDir == null && !_libCollapsed && MediaCol.ActualWidth > 0) { AppSettings.Cur.MediaWidth = MediaCol.ActualWidth; AppSettings.Cur.Save(); } };

        RebuildMediaTiles();
    }

    void ToggleMediaPanel()
    {
        bool hide = !_libCollapsed;
        SetMediaHidden(hide);
        _libAutoCollapsed = false;
        AppSettings.Cur.MediaHidden = hide; AppSettings.Cur.Save();
    }

    void SetMediaHidden(bool hide)
    {
        // UX round 1: hiding collapses the page; the icon strip stays (like CapCut). Clicking a tab in the strip reopens it.
        if (hide)
        {
            if (MediaCol.ActualWidth > LibStripW + 1 && !_libCollapsed) AppSettings.Cur.MediaWidth = MediaCol.ActualWidth;
            _libCollapsed = true;
            MediaSplitter.Visibility = Visibility.Collapsed;
            if (_libArea != null) _libArea.Visibility = Visibility.Collapsed;
            MediaCol.MinWidth = LibStripW; MediaCol.Width = new GridLength(LibStripW); MediaSplitCol.Width = new GridLength(12);
        }
        else
        {
            _libCollapsed = false;
            MediaPanel.Visibility = MediaSplitter.Visibility = Visibility.Visible;
            if (_libArea != null) _libArea.Visibility = Visibility.Visible;
            MediaCol.MinWidth = 240; MediaSplitCol.Width = new GridLength(12);
            MediaCol.Width = new GridLength(Math.Clamp(AppSettings.Cur.MediaWidth, 240, 600));
        }
        BtnMedia.Content = hide ? "\uE76C" : "\uE76B";
        BtnMedia.ToolTip = (hide ? Loc.T("media.lib_open") : Loc.T("media.lib_collapse")) + $" ({KeyMap.Pretty(KeyMap.Get("media"))})";
    }

    // ================================================================ file types
    static readonly string MediaFilter = Loc.T("media.filter_name") + "|*.mp4;*.mov;*.mkv;*.avi;*.webm;*.m4v;*.wmv;*.flv;*.ts;*.mts;*.m2ts;*.3gp;*.mpg;*.mpeg;*.mp3;*.wav;*.m4a;*.aac;*.flac;*.ogg;*.opus;*.wma;*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif|" + Loc.T("lib.all_files") + "|*.*";

    static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mkv", ".avi", ".webm", ".m4v", ".wmv", ".flv", ".ts", ".mts", ".m2ts", ".3gp", ".mpg", ".mpeg",
        ".mxf", ".vob", ".dv", ".ogv", ".f4v", ".asf", ".divx", ".y4m", ".hevc", ".h264", ".h265",
    };

    /// Extensions that are definitely not media (rejected without probing; "not allowed" cursor while dragging)
    static readonly HashSet<string> NonMediaExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".pdf", ".doc", ".docx", ".rtf", ".odt", ".xls", ".xlsx", ".csv", ".ppt", ".pptx", ".zip", ".rar", ".7z", ".tar", ".gz",
        ".exe", ".msi", ".dll", ".bat", ".cmd", ".ps1", ".lnk", ".url", ".htm", ".html", ".json", ".xml", ".ini", ".log", ".md",
        ".cs", ".py", ".js", ".psd", ".ai", ".svg", ".eps", ".ttf", ".otf", ".heic", ".heif", ".avif", ".cube", ".kesit-sablon", ".cutline-template", ".iso", ".torrent", ".db",   // legacy: ".kesit-sablon" = old template extension
    };

    /// Probed kind of files with unknown extensions (video / audio / null = unsupported)
    static readonly ConcurrentDictionary<string, string> ProbedKind = new(StringComparer.OrdinalIgnoreCase);

    /// File kind: "video" | "audio" | "image" | null (subtitle, project, folder, unsupported). A file with an unknown extension counts as
    /// "video" until probed (ResolveKinds probes: video if it has a picture, audio if only sound, unsupported if it can't be opened).
    static string KindOf(string p)
    {
        if (string.IsNullOrEmpty(p) || Directory.Exists(p)) return null;
        if (IsAudio(p)) return "audio";
        if (IsImage(p)) return "image";
        var ext = Path.GetExtension(p);
        if (VideoExt.Contains(ext)) return "video";
        if (SubIO.IsSub(p) || AppPaths.IsProject(p) || NonMediaExt.Contains(ext) || ext.Length == 0) return null;
        return ProbedKind.TryGetValue(p, out var k) ? k : "video";
    }

    /// Media candidate with an unknown extension that hasn't been probed yet
    static bool NeedsProbe(string p)
    {
        if (string.IsNullOrEmpty(p) || ProbedKind.ContainsKey(p) || !File.Exists(p)) return false;
        var ext = Path.GetExtension(p);
        return ext.Length > 0 && !IsAudio(p) && !IsImage(p) && !VideoExt.Contains(ext) && !NonMediaExt.Contains(ext) && !SubIO.IsSub(p) && !AppPaths.IsProject(p);
    }

    static async Task ResolveKinds(IEnumerable<string> files)
    {
        foreach (var f in files.Where(NeedsProbe).ToList())
        {
            try { var mi = await FF.Probe(f); ProbedKind[f] = mi.HasVideo && mi.Width > 0 ? "video" : mi.HasAudio ? "audio" : null; }
            catch { ProbedKind[f] = null; }
        }
    }

    // ================================================================ import
    void PickMediaFiles()
    {
        var d = new OpenFileDialog { Filter = MediaFilter, Title = Loc.T("media.add_title"), Multiselect = true };
        if (_src != null) d.InitialDirectory = Path.GetDirectoryName(_src);
        if (d.ShowDialog(this) == true) _ = ImportMedia(d.FileNames, true);
    }

    /// Dropped onto the library from File Explorer: a project file is opened, subtitles are imported, the rest (folders included) goes to the library
    async Task DropFilesOnLibrary(string[] files)
    {
        var list = ExpandFolders(files).ToList();
        _dropExpand.Clear();
        var proj = list.FirstOrDefault(IsProjectFile);
        if (proj != null) { _ = OpenProject(proj); return; }
        var sub = list.FirstOrDefault(SubIO.IsSub);
        if (sub != null) { if (_loaded) ImportSubs(sub); else Toast(Loc.T("media.need_video_for_subs")); }
        var rest = list.Where(f => !SubIO.IsSub(f)).ToList();
        if (rest.Count > 0 || files.Any(Directory.Exists)) await ImportMedia(rest, true);
    }

    /// Adds files to the library (not to the edit). announce: toast + the relevant tab. auto: added automatically because it is used
    /// in the edit (files the user removed don't come back). Folders are expanded; files with unknown extensions are probed.
    async Task ImportMedia(IEnumerable<string> files, bool announce, bool auto = false)
    {
        var list = ExpandFolders(files).Where(f => !string.IsNullOrEmpty(f)).ToList();
        if (list.Any(NeedsProbe)) await ResolveKinds(list);
        int added = 0, dup = 0;
        var bad = new List<string>();
        foreach (var f in list)
        {
            if (!File.Exists(f)) continue;
            var kind = KindOf(f);
            if (kind == null) { if (!SubIO.IsSub(f) && !IsProjectFile(f)) bad.Add(f); continue; }
            if (auto && _mediaRemoved.Contains(f)) continue;
            _mediaRemoved.Remove(f);
            if (_media.Any(m => m.Path.Equals(f, StringComparison.OrdinalIgnoreCase))) { dup++; continue; }
            var it = new MediaItem { Path = f, Kind = kind };
            _media.Add(it);
            added++;
            _ = LoadMediaInfo(it);
        }
        if (added > 0) RebuildMediaTiles();
        if (!announce) return;
        if (added > 0) ShowLibrary(list.Where(f => KindOf(f) != null).All(f => KindOf(f) == "audio") ? "audio" : "media");
        var parts = new List<string>();
        if (added > 0) parts.Add(added == 1 ? Loc.T("media.added_one") : Loc.F("media.added_n", added));
        if (dup > 0) parts.Add(dup == 1 && added == 0 ? Loc.T("media.dup_this") : Loc.F(dup == 1 ? "media.dup_n.one" : "media.dup_n.many", dup));
        if (bad.Count > 0) parts.Add(UnsupportedText(bad));
        if (parts.Count == 0) parts.Add(Loc.T("media.nothing_to_add"));
        Toast(string.Join(" · ", parts));
    }

    async Task LoadMediaInfo(MediaItem it)
    {
        try
        {
            if (it.Kind != "image")
            {
                var mi = await FF.Probe(it.Path);
                it.Dur = mi.Duration; it.W = mi.Width; it.H = mi.Height;
                if (it.Kind == "video" && (!mi.HasVideo || mi.Width <= 0))
                {
                    if (!mi.HasAudio) throw new InvalidDataException();
                    it.Kind = "audio";
                }
            }
            else
            {
                var bi = OverlayRenderer.LoadImage(it.Path);
                if (bi == null) throw new InvalidDataException();
                it.W = bi.PixelWidth; it.H = bi.PixelHeight;
            }
            it.Thumb = it.Kind == "audio" ? null : await Task.Run(() => MediaThumb(it.Path, it.Kind == "image", Math.Min(1.0, it.Dur / 3)));
        }
        catch
        {
            // a file that can't be opened must not stay in the library as "…" forever
            if (!UsedMedia().Contains(it.Path))
            {
                _media.Remove(it); _mediaSel.Remove(it);
                RebuildMediaTiles();
                Toast(Loc.F("media.open_failed", Path.GetFileName(it.Path)));
                return;
            }
        }
        if (it.Kind == "audio") { if (it.Tile != null) { it.Tile = null; _mediaSel.Remove(it); RebuildMediaTiles(); } else RebuildAudioList(); }
        UpdateMediaTile(it);
    }

    static BitmapSource MediaThumb(string path, bool image, double t)
    {
        try
        {
            if (image)
            {
                var bi = new BitmapImage();
                bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = 240;
                bi.StreamSource = new MemoryStream(File.ReadAllBytes(path));
                bi.EndInit(); bi.Freeze();
                return bi;
            }
            var psi = new ProcessStartInfo(FF.FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var x in new[] { "-hide_banner", "-loglevel", "error", "-ss", TimeFmt.F(t), "-i", path, "-frames:v", "1", "-vf", "scale=240:-2", "-f", "image2pipe", "-vcodec", "png", "pipe:1" }) psi.ArgumentList.Add(x);
            using var p = Process.Start(psi);
            _ = p.StandardError.ReadToEndAsync();
            var ms = new MemoryStream();
            p.StandardOutput.BaseStream.CopyTo(ms);
            p.WaitForExit(5000);
            if (ms.Length == 0) return null;
            ms.Position = 0;
            var b = new BitmapImage();
            b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = ms; b.EndInit(); b.Freeze();
            return b;
        }
        catch { return null; }
    }

    /// Adds files used in the edit to the media list (except those the user removed) and updates the "in use" marks
    void SyncMediaUsage()
    {
        if (_mediaGrid == null) return;
        var used = UsedMedia();
        var missing = used.Where(u => !_mediaRemoved.Contains(u) && !_media.Any(m => m.Path.Equals(u, StringComparison.OrdinalIgnoreCase))).ToList();
        if (missing.Count > 0) _ = ImportMedia(missing, false, true);
        foreach (var m in _media) if (m.Used != null) m.Used.Visibility = used.Contains(m.Path) ? Visibility.Visible : Visibility.Collapsed;
    }

    HashSet<string> UsedMedia()
    {
        var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in _clips) if (c.Path != null) s.Add(c.Path);
        if (_mp3Path != null) s.Add(_mp3Path);
        foreach (var L in _layers) { if (L.ImagePath != null) s.Add(L.ImagePath); if (L.VideoPath != null) s.Add(L.VideoPath); }
        return s;
    }

    // ================================================================ tiles
    /// Visible (filter-matching) media tiles, in grid order
    List<MediaItem> VisibleMedia() => _media.Where(m => m.Kind != "audio" && (_mediaFilter == "all" || m.Kind == _mediaFilter)).ToList();

    void RebuildMediaTiles()
    {
        if (_mediaGrid == null) return;
        _mediaGrid.Children.Clear();
        // audio files are listed on the "Audio" tab
        var vis = VisibleMedia();
        _mediaSel.RemoveWhere(m => !vis.Contains(m));
        foreach (var it in vis)
        {
            if (it.Tile == null) BuildMediaTile(it);
            _mediaGrid.Children.Add(it.Tile);
            PaintMediaTile(it);
        }
        _mediaEmpty.Visibility = _media.Count(m => m.Kind != "audio") == 0 ? Visibility.Visible : Visibility.Collapsed;
        RebuildAudioList();
        SyncMediaUsage();
    }

    MediaItem FindTile(DependencyObject d)
    {
        while (d != null && d != _mediaScroll)
        {
            if (d is Border b && b.Tag is MediaItem mi) return mi;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    void BuildMediaTile(MediaItem it)
    {
        var thumbHost = new Grid { Height = 74 };
        var thumbBg = new Border { CornerRadius = new CornerRadius(7), ClipToBounds = true, Background = (Brush)FindResource("Bg0") };
        it.Img = new Image { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(it.Img, BitmapScalingMode.HighQuality);
        it.Icon = new TextBlock { FontFamily = (FontFamily)FindResource("Icons"), FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        thumbBg.Child = new Grid { Children = { it.Icon, it.Img } };
        thumbHost.Children.Add(thumbBg);
        it.DurText = new TextBlock { FontSize = 10, Foreground = Brushes.White, Margin = new Thickness(4, 1, 4, 1) };
        var durB = new Border { Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x0D, 0x0E, 0x11)), CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 4, 4), Child = it.DurText };
        thumbHost.Children.Add(durB);
        // "in edit" badge (text, so it isn't confused with the selection border)
        var usedSp = new StackPanel { Orientation = Orientation.Horizontal };
        usedSp.Children.Add(new TextBlock { Text = "\uE73E", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 8.5, Foreground = (Brush)FindResource("Music"), VerticalAlignment = VerticalAlignment.Center });
        usedSp.Children.Add(new TextBlock { Text = Loc.T("media.in_edit"), FontSize = 9.5, Foreground = Brushes.White, Margin = new Thickness(3, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center });
        it.Used = new Border { Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x0D, 0x0E, 0x11)), CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 1, 5, 1), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(4), Visibility = Visibility.Collapsed,
            ToolTip = Loc.T("media.in_edit_tip"), Child = usedSp };
        thumbHost.Children.Add(it.Used);
        // + : add at the playhead (video to the main track, image to an upper track)
        var plusTxt = new TextBlock { Text = "\uE710", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 11, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var plus = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 4, 0), Cursor = Cursors.Hand, Child = plusTxt, Tag = "plus",
            ToolTip = it.Kind == "image" ? Loc.T("media.plus_tip_image") : Loc.T("media.plus_tip_video") };
        it.Plus = plus;
        thumbHost.Children.Add(plus);
        // UX round 1: make adding to an upper track discoverable: hovering a video tile shows an "Upper track" button next to +
        Border plusTop = null;
        if (it.Kind == "video")
        {
            plusTop = new Border { Height = 24, CornerRadius = new CornerRadius(12), Padding = new Thickness(8, 0, 8, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(4, 4, 0, 0), Cursor = Cursors.Hand, Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x1A, 0x1C, 0x22)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = Loc.T("media.plus_top"), FontSize = 10.5, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                ToolTip = Loc.T("media.plus_top_tip") };
            it.PlusTop = plusTop;
            thumbHost.Children.Add(plusTop);
        }
        var name = new TextBlock { Text = Path.GetFileName(it.Path), FontSize = 11, Foreground = (Brush)FindResource("TextDim"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 5, 2, 0) };
        var sp = new StackPanel { Children = { thumbHost, name } };
        var tile = new Border { Child = sp, Padding = new Thickness(4), Margin = new Thickness(3), CornerRadius = new CornerRadius(9), Cursor = Cursors.Hand, BorderThickness = new Thickness(1.5), Tag = it,
            ToolTip = Loc.F("media.tile_tip", Path.GetFileName(it.Path)) };
        it.Tile = tile;
        tile.MouseEnter += (o, e) => { it.Hover = true; PaintMediaTile(it); };
        tile.MouseLeave += (o, e) => { it.Hover = false; PaintMediaTile(it); };
        Point? down = null;
        bool pressSelected = false;
        tile.PreviewMouseLeftButtonDown += (o, e) =>
        {
            _mediaScroll.Focus();
            if (e.OriginalSource is DependencyObject d0 && IsWithin(d0, plus, tile)) { down = null; MediaPlus(it); e.Handled = true; return; }
            if (plusTop != null && e.OriginalSource is DependencyObject d1 && IsWithin(d1, plusTop, tile)) { down = null; MediaPlusTop(it); e.Handled = true; return; }
            if (e.ClickCount == 2) { down = null; OpenSourcePreview(it); e.Handled = true; return; }
            down = e.GetPosition(tile);
            pressSelected = _mediaSel.Contains(it);
            // pressing an unselected tile (no modifier) selects it immediately: dragging then moves that one
            if (!pressSelected && Keyboard.Modifiers == ModifierKeys.None) SelectMedia(new[] { it }, it);
            e.Handled = true;
        };
        tile.PreviewMouseMove += (o, e) =>
        {
            if (down == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { down = null; return; }
            var p = e.GetPosition(tile);
            if (Math.Abs(p.X - down.Value.X) < DragThreshold && Math.Abs(p.Y - down.Value.Y) < DragThreshold) return;
            down = null;
            if (!_mediaSel.Contains(it)) SelectMedia(new[] { it }, it);
            StartMediaDrag(it);
        };
        tile.PreviewMouseLeftButtonUp += (o, e) =>
        {
            if (down == null) return;
            down = null;
            MediaClicked(it, Keyboard.Modifiers, pressSelected);
        };
        tile.MouseLeave += (o, e) => { if (e.LeftButton != MouseButtonState.Pressed) down = null; };
        tile.MouseRightButtonUp += (o, e) => { if (!_mediaSel.Contains(it)) SelectMedia(new[] { it }, it); MediaMenu(it); e.Handled = true; };
        UpdateMediaTile(it);
    }

    /// Tile appearance: selected (purple border), hovered (lighter background), normal
    void PaintMediaTile(MediaItem it)
    {
        if (it.Tile == null) return;
        bool sel = _mediaSel.Contains(it);
        it.Tile.Background = sel ? (Brush)FindResource("Bg3") : it.Hover ? (Brush)FindResource("Bg2") : Brushes.Transparent;
        it.Tile.BorderBrush = sel ? (Brush)FindResource("Accent") : it.Hover ? (Brush)FindResource("Line") : Brushes.Transparent;
        // UX round 1: + is not purple; white on hover (Export is the only filled purple button)
        if (it.Plus != null)
        {
            it.Plus.Background = it.Hover || sel ? Brushes.White : new SolidColorBrush(Color.FromArgb(0xD8, 0x1A, 0x1C, 0x22));
            if (it.Plus.Child is TextBlock pt) pt.Foreground = it.Hover || sel ? (Brush)FindResource("Bg0") : Brushes.White;
        }
        if (it.PlusTop != null)
        {
            it.PlusTop.Visibility = it.Hover && _loaded ? Visibility.Visible : Visibility.Collapsed;
            if (it.Used != null) it.Used.Opacity = it.PlusTop.Visibility == Visibility.Visible ? 0 : 1;   // takes the place of the "in edit" badge
        }
    }

    void UpdateMediaTile(MediaItem it)
    {
        if (it.Img != null) it.Img.Source = it.Thumb;
        if (it.Icon != null)
        {
            it.Icon.Text = it.Kind == "audio" ? "\uEC4F" : it.Kind == "image" ? "\uE8B9" : "\uE714";
            it.Icon.Foreground = (Brush)FindResource(it.Kind == "audio" ? "Music" : "TextFaint");
        }
        if (it.DurText != null)
        {
            it.DurText.Text = it.Kind == "image" ? Loc.T("media.kind.image") : it.Dur > 0 ? TimeFmt.Fmt(it.Dur) : "…";
            ((Border)it.DurText.Parent).Visibility = Visibility.Visible;
        }
    }

    /// Whether d is inside target (walking up the visual tree until stop)
    static bool IsWithin(DependencyObject d, DependencyObject target, DependencyObject stop)
    {
        while (d != null && d != stop) { if (d == target) return true; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d); }
        return false;
    }

    // ================================================================ media selection
    /// Tile clicked (without dragging): plain = only it, Ctrl = add / remove, Shift = range from the last clicked
    void MediaClicked(MediaItem it, ModifierKeys mods, bool wasSelected)
    {
        var vis = VisibleMedia();
        if (mods.HasFlag(ModifierKeys.Shift) && _mediaAnchor != null && vis.Contains(_mediaAnchor))
        {
            int a = vis.IndexOf(_mediaAnchor), b = vis.IndexOf(it);
            var range = vis.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1);
            SelectMedia(mods.HasFlag(ModifierKeys.Control) ? _mediaSel.Concat(range) : range, _mediaAnchor);
            return;
        }
        if (mods.HasFlag(ModifierKeys.Control))
        {
            var set = _mediaSel.ToHashSet();
            if (wasSelected) set.Remove(it); else set.Add(it);
            SelectMedia(set, it);
            return;
        }
        SelectMedia(new[] { it }, it);
    }

    void SelectMedia(IEnumerable<MediaItem> items, MediaItem anchor)
    {
        var set = items.ToHashSet();
        _mediaSel.Clear(); _mediaSel.UnionWith(set);
        _mediaAnchor = anchor;
        foreach (var m in _media) PaintMediaTile(m);
    }

    void ClearMediaSelection()
    {
        if (_mediaSel.Count == 0) return;
        _mediaSel.Clear();
        foreach (var m in _media) PaintMediaTile(m);
    }

    /// Selected media (in grid order)
    List<MediaItem> SelectedMedia() => VisibleMedia().Where(_mediaSel.Contains).ToList();

    /// Whether keyboard focus is on the library's media page
    bool MediaFocused => Keyboard.FocusedElement is DependencyObject fe && _mediaScroll != null && IsWithin(fe, _mediaScroll, null);

    /// Keyboard in the library: Delete / Backspace = remove, Enter = add at the playhead, Ctrl+A = select all, Esc = clear selection
    bool MediaKey(KeyEventArgs e)
    {
        if (!MediaFocused || _libTab != "media") return false;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        switch (key)
        {
            case Key.Delete or Key.Back when mods == ModifierKeys.None && _mediaSel.Count > 0:
                _ = RemoveMediaItems(SelectedMedia()); e.Handled = true; return true;
            case Key.Enter when mods == ModifierKeys.None && _mediaSel.Count > 0:
                AddSelectedMedia(); e.Handled = true; return true;
            case Key.A when mods == ModifierKeys.Control:
                SelectMedia(VisibleMedia(), VisibleMedia().FirstOrDefault()); e.Handled = true; return true;
            case Key.Escape when _mediaSel.Count > 0:
                ClearMediaSelection(); e.Handled = true; return true;
        }
        return false;
    }

    /// Adds the selected media at the playhead: videos to the main track (in sequence), images to an upper track
    void AddSelectedMedia()
    {
        var sel = SelectedMedia();
        if (sel.Count == 1) { MediaPlus(sel[0]); return; }
        var vids = sel.Where(m => m.Kind == "video").Select(m => m.Path).ToList();
        var imgs = sel.Where(m => m.Kind == "image").Select(m => m.Path).ToList();
        if (vids.Count > 0) _ = InsertClipsAt(vids, _pos);
        else if (imgs.Count > 0 && _loaded) { using (UndoStep(imgs.Count == 1 ? Loc.T("media.undo.image_added") : Loc.F("media.undo.images_added", imgs.Count))) { double o = OutNow; foreach (var f in imgs) { var L = AddImageLayer(f, o, -1); if (L != null) o = L.End; } } SyncMediaUsage(); }
    }

    /// Removes media from the library (the file is untouched). Asks if any is used in the edit; items in the edit stay.
    async Task RemoveMediaItems(List<MediaItem> items)
    {
        if (items.Count == 0) return;
        var used = UsedMedia();
        int nUsed = items.Count(m => used.Contains(m.Path));
        if (nUsed > 0)
        {
            string msg = items.Count == 1 ? Loc.F("media.remove_used_one", Path.GetFileName(items[0].Path)) : Loc.F("media.remove_used_many", items.Count, nUsed);
            if (!await Ask(Loc.T("media.remove_q"), msg, Loc.T("media.remove"), Loc.T("common.cancel"))) return;
        }
        foreach (var m in items) { _media.Remove(m); _mediaSel.Remove(m); if (used.Contains(m.Path)) _mediaRemoved.Add(m.Path); }
        RebuildMediaTiles();
        Toast(items.Count == 1 ? Loc.F("media.removed_one", Path.GetFileName(items[0].Path)) : Loc.F("media.removed_n", items.Count));
    }

    /// Dragging from a tile: all selected tiles together ("cutline-media" = path array; as files for external apps)
    void StartMediaDrag(MediaItem it)
    {
        var sel = SelectedMedia();
        if (!sel.Contains(it)) sel = new List<MediaItem> { it };
        var paths = sel.Select(m => m.Path).ToArray();
        var data = new DataObject("cutline-media", paths);
        data.SetData(DataFormats.FileDrop, paths);
        foreach (var m in sel) if (m.Tile != null) m.Tile.Opacity = 0.55;
        try { DragDrop.DoDragDrop(it.Tile, data, DragDropEffects.Copy); }
        catch { }
        finally
        {
            foreach (var m in sel) if (m.Tile != null) m.Tile.Opacity = 1;
            ClearDropFeedback();
        }
    }

    /// The tile's "Upper track" button: video as a layer at the playhead, on the first free upper track
    void MediaPlusTop(MediaItem it)
    {
        if (!_loaded) { MediaPlus(it); return; }
        if (it.Kind == "video") _ = AddVideoLayers(new[] { it.Path });
        else MediaPlus(it);
    }

    /// The tile's + (the row's + on the Audio page): video → main track at the playhead (splits if mid-clip), image → layer on an upper track, audio → music (from the playhead)
    void MediaPlus(MediaItem it)
    {
        if (it.Kind == "video") { _ = InsertClipsAt(new List<string> { it.Path }, _pos); return; }
        if (!_loaded) { Toast(Loc.T("media.need_video_plus")); return; }
        if (it.Kind == "image") { using (UndoStep(Loc.T("media.undo.image_added"))) AddImageLayer(it.Path); SyncMediaUsage(); return; }
        SetMusicAt(it.Path, OutNow);
    }

    /// Adds / replaces / moves the music; it starts at this output second (single undo step; the strip is at its new place right away: drag-11)
    void SetMusicAt(string path, double outStart)
    {
        if (!_loaded) { Toast(Loc.T("media.need_video")); return; }
        string old = _mp3Path;
        bool same = string.Equals(old, path, StringComparison.OrdinalIgnoreCase);
        using (UndoStep(old == null ? Loc.T("media.undo.music_added") : same ? Loc.T("media.undo.music_moved") : Loc.T("media.undo.music_changed")))
        {
            PMp3Off.Value = Math.Round(Math.Max(0, outStart), 1);   // a new song doesn't inherit the old one's start setting
            if (!same) SetMp3(path, true);
            ApplyLook();
            UpdateMusicBar();
        }
        SyncMediaUsage();
        Toast((old == null ? Loc.F("media.music_new", Path.GetFileName(path)) : same ? Loc.F("media.music_moved", Path.GetFileName(path)) : Loc.F("media.music_changed", Path.GetFileName(path), Path.GetFileName(old)))
              + " · " + (outStart > 0.05 ? Loc.F("media.music_starts_at", TimeFmt.Fmt(outStart)) : Loc.T("media.music_from_start")) + (old != null && !same ? " · " + Loc.T("media.undo_hint") : ""));
    }

    void MediaMenu(MediaItem it)
    {
        var m = new ContextMenu { Placement = PlacementMode.MousePoint };
        MenuItem It(string h, Action a, bool en = true) { var mi = new MenuItem { Header = h, IsEnabled = en }; mi.Click += (s, e) => a(); m.Items.Add(mi); return mi; }
        var sel = SelectedMedia();
        bool multi = sel.Count > 1 && sel.Contains(it);
        if (multi)
        {
            It(Loc.F("media.menu.add_selected", sel.Count), AddSelectedMedia, _loaded || sel.Any(x => x.Kind == "video"));
            m.Items.Add(new Separator());
        }
        if (it.Kind == "video")
        {
            It(_loaded ? Loc.T("media.menu.add_main") : Loc.T("common.open"), () => MediaPlus(it));
            It(Loc.T("media.menu.add_layer"), () => { if (_loaded) _ = AddVideoLayers(new[] { it.Path }); }, _loaded);
            It(Loc.T("media.menu.add_end"), () => _ = AddPathsToEdit(new[] { it.Path }, null), _loaded);
            It(Loc.T("media.menu.preview"), () => OpenSourcePreview(it));
            m.Items.Add(new Separator());
            It(Loc.T("media.open_new_project"), () => _ = OpenAsNewProject(new List<string> { it.Path }));
        }
        else if (it.Kind == "audio")
        {
            It(Loc.T("media.menu.music_playhead"), () => SetMusicAt(it.Path, OutNow), _loaded);
            It(Loc.T("media.menu.music_start"), () => SetMusicAt(it.Path, 0), _loaded);
            It(Loc.T("media.menu.listen"), () => OpenSourcePreview(it));
        }
        else
        {
            It(Loc.T("media.menu.add_layer_playhead"), () => MediaPlus(it), _loaded);
            It(Loc.T("media.menu.add_full"), () => { if (!_loaded) return; using (UndoStep(Loc.T("media.undo.image_added"))) { var L = AddImageLayer(it.Path); if (L != null) { Layouts.Apply(L, "full", OW, OH); LayerVisualChanged(); } } }, _loaded);
            It(Loc.T("media.menu.preview"), () => OpenSourcePreview(it));
        }
        m.Items.Add(new Separator());
        It(Loc.T("media.menu.show_file"), () => { try { Process.Start("explorer.exe", $"/select,\"{it.Path}\""); } catch { } });
        var targets = multi ? sel : new List<MediaItem> { it };
        var rm = It(targets.Count > 1 ? Loc.F("media.menu.remove_n", targets.Count) : Loc.T("media.menu.remove"), () => _ = RemoveMediaItems(targets));
        rm.InputGestureText = "Delete";
        m.IsOpen = true;
    }

    // ================================================================ adding to the edit
    /// at = source time (null: video → at the end, image → at the playhead)
    void AddMediaToEdit(MediaItem it, double? at) => _ = AddPathsToEdit(new[] { it.Path }, at);

    async Task AddPathsToEdit(IEnumerable<string> paths, double? at)
    {
        var list = paths.Where(File.Exists).ToList();
        var vids = list.Where(p => KindOf(p) == "video").ToList();
        var auds = list.Where(p => KindOf(p) == "audio").ToList();
        var imgs = list.Where(p => KindOf(p) == "image").ToList();
        if (!_loaded)
        {
            if (vids.Count > 0) { if (vids.Count > 1) _pendingAppend = vids.Skip(1).ToList(); OpenFile(vids[0]); }
            else if (auds.Count + imgs.Count > 0) Toast(Loc.T("media.need_video_open"));
            return;
        }
        // everything dropped is a single undo step
        string label = vids.Count > 0 && auds.Count + imgs.Count == 0 ? (vids.Count == 1 ? Loc.T("media.undo.video_added") : Loc.F("media.undo.videos_added", vids.Count))
            : auds.Count > 0 && vids.Count + imgs.Count == 0 ? Loc.T("media.undo.music_added")
            : imgs.Count > 0 && vids.Count + auds.Count == 0 ? (imgs.Count == 1 ? Loc.T("media.undo.image_added") : Loc.F("media.undo.images_added", imgs.Count))
            : Loc.T("media.undo.media_added");
        using var step = UndoStep(label);
        if (vids.Count > 0)
        {
            int index = at.HasValue ? InsertIndexAt(at.Value) : _clips.Count;
            await InsertClips(vids, index);
        }
        double o = at.HasValue ? SrcToOut(at.Value) : OutNow;
        if (auds.Count > 0) SetMusicAt(auds[0], at.HasValue ? o : 0);
        foreach (var im in imgs) { var L = AddImageLayer(im, o, -1); if (L != null) o = L.End; }
        SyncMediaUsage();
    }

    /// Which position a video dropped at this time goes to (first half of a clip → before it, second half → after it)
    int InsertIndexAt(double t)
    {
        if (_clips.Count == 0) return 0;
        int ci = ClipAt(Math.Clamp(t, 0, Dur));
        var c = _clips[ci];
        if (t >= Dur) return _clips.Count;
        return t > (c.Off + c.End) / 2 ? ci + 1 : ci;
    }

    async Task InsertClips(List<string> paths, int index)
    {
        using var step = UndoStep(paths.Count == 1 ? Loc.T("media.undo.video_added") : Loc.F("media.undo.videos_added", paths.Count));   // adding + moving into place is a single step
        int before = _clips.Count;
        await AppendClips(paths);
        int n = _clips.Count - before;
        if (n <= 0 || index >= before) return;
        var order = _clips.Take(index).Concat(_clips.Skip(before)).Concat(_clips.Skip(index).Take(before - index)).ToList();
        ReorderClips(order);
        Toast(n == 1 ? Loc.F("media.video_inserted_at", index + 1) : Loc.F("media.videos_inserted_at", n, index + 1));
    }

    /// Adds images / videos as layers on this track at this moment (single undo step). t: SOURCE time. The playhead doesn't move.
    /// Several files are placed in sequence; if the track is occupied at that moment, the first free track above is used. Video dropped on a track is full screen (drag-12).
    async Task<List<OverlayLayer>> AddToTrack(string[] files, double t, int lane)
    {
        if (!_loaded) return new();
        if (Tracks.IsLocked(_tracks, lane)) { Toast(Loc.F("drop.track_locked", Tracks.Name(lane))); return new(); }
        using var step = UndoStep(Loc.F("media.undo.layer_added_on", Tracks.Name(lane)));
        var added = await AddFilesAsLayers(files, SrcToOut(t), lane);
        if (step.Snap != null && added.Count > 0) step.Snap.Label = added.Count == 1 ? Loc.F("media.undo.layer_added_on", Tracks.Name(added[0].Track)) : Loc.F("media.undo.layers_added", added.Count);
        if (added.Count > 1) Toast(Loc.F("media.layers_added_seq", added.Count));
        else if (added.Count == 1 && added[0].Track != lane) Toast(Loc.F("media.put_on_new_track", Tracks.Name(added[0].Track)));
        SyncMediaUsage();
        return added;
    }
}
