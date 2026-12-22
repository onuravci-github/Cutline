using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace VideoEditor;

/// Settings window, panel layout (resizing / hiding / remembering) and applying the settings
public partial class MainWindow
{
    const double DefaultRightW = 340;
    AppSettings _edit;          // copy being edited in the settings window
    Button _capBtn;             // shortcut button waiting for a key
    string _capId;
    /// Off-screen mode (set only in local tests): the window is invisible, no dialogs open
    string _shotDir;


    void InitSettingsUI()
    {
        var s = AppSettings.Cur;
        BtnSettings.Click += (o, e) => ShowSettings();
        BtnPanel.Click += (o, e) => ToggleRightPanel();

        // ---- layout
        RightCol.Width = new GridLength(Math.Clamp(s.RightWidth, RightCol.MinWidth, RightCol.MaxWidth));
        if (s.RightHidden) SetRightHidden(true);
        RightSplitter.DragCompleted += (o, e) => { AppSettings.Cur.RightWidth = RightCol.ActualWidth; AppSettings.Cur.Save(); };
        RightSplitter.MouseDoubleClick += (o, e) => { RightCol.Width = new GridLength(DefaultRightW); AppSettings.Cur.RightWidth = DefaultRightW; AppSettings.Cur.Save(); };
        RestoreWindowPlacement();
        Closing += (o, e) => { if (!e.Cancel && _shotDir == null) SaveWindowPlacement(); };
#if LOCAL_TESTS
        InitShotMode();
#endif

        // ---- defaults
        ApplyExportDefaults();
        TglLoop.IsChecked = s.LoopDefault;
        TglSnap.IsChecked = s.SnapDefault;
        ApplyTimelineSettings();
        ApplyUiScale(s.UiScale);
        RefreshHelpKeys();
    }

    /// Tile grid: when it gets wider the tiles do not stretch, the column count grows
    static void AutoCols(System.Windows.Controls.Primitives.UniformGrid ug, double minW)
    {
        ug.SizeChanged += (o, e) =>
        {
            if (!e.WidthChanged || ug.ActualWidth <= 0) return;
            int n = Math.Max(1, (int)(ug.ActualWidth / minW));
            if (ug.Columns != n) ug.Columns = n;
        };
    }

    // ================================================================ layout
    void ToggleRightPanel()
    {
        bool hide = RightPanel.Visibility == Visibility.Visible;
        SetRightHidden(hide);
        AppSettings.Cur.RightHidden = hide; AppSettings.Cur.Save();
    }

    void SetRightHidden(bool hide)
    {
        if (hide)
        {
            if (RightCol.ActualWidth > 0 && Root.ActualWidth >= NarrowW) AppSettings.Cur.RightWidth = RightCol.ActualWidth;   // a narrow window's 300 must not overwrite the setting
            RightPanel.Visibility = RightSplitter.Visibility = Visibility.Collapsed;
            RightCol.MinWidth = 0; RightCol.Width = new GridLength(0); SplitCol.Width = new GridLength(0);
        }
        else
        {
            RightPanel.Visibility = RightSplitter.Visibility = Visibility.Visible;
            RightCol.MinWidth = 280; SplitCol.Width = new GridLength(12);
            RightCol.Width = new GridLength(Math.Clamp(AppSettings.Cur.RightWidth, 280, 720));
            AutoCompactLayout();
        }
        BtnPanelIcon.Text = hide ? "\uE76B" : "\uE76C";
        // UX round 2: when hidden a visible labelled button stays at the edge ("Properties"); when shown a thin arrow
        BtnPanel.Width = Hit(hide ? 26 : 16); BtnPanel.Height = hide ? 104 : 46; BtnPanel.Opacity = hide ? 1 : 0.75;
        BtnPanel.Background = hide ? (Brush)FindResource("Bg3") : Brushes.Transparent;
        BtnPanel.Content = hide
            ? new StackPanel { Children = { new TextBlock { Text = "\uE76B", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) },
                                             new TextBlock { Text = Loc.T("settings.panel.properties"), FontFamily = FontFamily, FontSize = Fs(11.5), LayoutTransform = new RotateTransform(90), HorizontalAlignment = HorizontalAlignment.Center } } }
            : BtnPanelIcon;
        BtnPanel.ToolTip = Loc.F(hide ? "settings.panel.show_right" : "settings.panel.hide_right", KeyMap.Pretty(KeyMap.Get("panel")));
    }

    void RestoreWindowPlacement()
    {
        var s = AppSettings.Cur;
        if (App.ShotDir != null) return;
        if (s.WinW >= MinWidth && s.WinH >= MinHeight && !double.IsNaN(s.WinLeft) && !double.IsNaN(s.WinTop))
        {
            // is it inside one of the screens?
            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (vs.IntersectsWith(new Rect(s.WinLeft + 40, s.WinTop + 10, Math.Max(10, s.WinW - 80), 30)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = s.WinLeft; Top = s.WinTop; Width = s.WinW; Height = s.WinH;
            }
        }
        if (s.WinMax) Loaded += (o, e) => WindowState = WindowState.Maximized;
    }

    void SaveWindowPlacement()
    {
        var s = AppSettings.Cur;
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (r.Width > 100 && r.Height > 100) { s.WinLeft = r.Left; s.WinTop = r.Top; s.WinW = r.Width; s.WinH = r.Height; }
        s.WinMax = WindowState == WindowState.Maximized;
        if (RightPanel.Visibility == Visibility.Visible && RightCol.ActualWidth > 0 && Root.ActualWidth >= NarrowW) s.RightWidth = RightCol.ActualWidth;
        s.Save();
    }

    void ApplyUiScale(double k)
    {
        k = Math.Clamp(k, 0.8, 1.5);
        Root.LayoutTransform = Math.Abs(k - 1) < 0.001 ? null : new ScaleTransform(k, k);
    }

    // ================================================================ export defaults
    static void SelectTag(ComboBox cb, string tag)
    {
        var it = cb.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (i.Tag as string) == tag);
        if (it != null) cb.SelectedItem = it;
    }

    void ApplyExportDefaults()
    {
        var s = AppSettings.Cur;
        SelectTag(CbFormat, s.ExFormat); SelectTag(CbCodec, s.ExCodec); SelectTag(CbEncoder, s.ExGpu ? "gpu" : "cpu");
        SelectTag(CbRes, s.ExHeight.ToString()); SelectTag(CbFps, s.ExFps > 0 ? ((int)s.ExFps).ToString() : "0");
        SelectTag(CbAudioBr, s.ExAudioKbps.ToString());
        CbRate.SelectedIndex = 0; CbUpscale.SelectedIndex = 0; CbInterp.SelectedIndex = 0;
        PCq.Value = Math.Clamp(s.ExCq, 14, 40); PMbps.Value = PMbps.Default; ChkCopy.IsChecked = false;
        UpdateExportNote();
    }

    // ================================================================ help: shortcut list
    void RefreshHelpKeys()
    {
        HelpKeys.Children.Clear();
        foreach (var a in KeyMap.Actions.Where(a => !a.Id.EndsWith("2")))
        {
            var tb = new TextBlock { Margin = new Thickness(0, 0, 0, 6), TextTrimming = TextTrimming.CharacterEllipsis };
            tb.Inlines.Add(new System.Windows.Documents.Run(KeyMap.Pretty(KeyMap.Get(a.Id))) { FontWeight = FontWeights.SemiBold });
            tb.Inlines.Add(new System.Windows.Documents.Run("   " + Loc.Lower(a.Name)) { Foreground = (Brush)FindResource("TextDim") });
            HelpKeys.Children.Add(tb);
        }
    }

    // ================================================================ settings window
    StackPanel _setPage;
    string _setTab = "general";

    void ShowSettings()
    {
        _edit = AppSettings.Cur.Clone();
        _edit.Keys ??= new();
        _capBtn = null; _capId = null;
        SettingsOverlay.Children.Clear();

        var card = new Border
        {
            Width = 820, Height = 600, Background = (Brush)FindResource("Bg1"), CornerRadius = new CornerRadius(14),
            BorderBrush = (Brush)FindResource("Bg3"), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.RowDefinitions.Add(new RowDefinition());
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        card.Child = g;

        // left menu
        var nav = new StackPanel { Margin = new Thickness(14, 18, 8, 14) };
        nav.Children.Add(new TextBlock { Text = Loc.T("settings.title"), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 16) });
        foreach (var (key, name, icon) in new[] { ("general", Loc.T("settings.tab.general"), ""), ("export", Loc.T("settings.tab.export"), ""), ("keys", Loc.T("settings.tab.keys"), ""), ("preview", Loc.T("settings.tab.preview"), ""), ("look", Loc.T("settings.tab.look"), "") })
        {
            string k = key;
            var rb = new RadioButton { GroupName = "settab", IsChecked = k == _setTab, Height = 36, Margin = new Thickness(0, 0, 0, 4), HorizontalContentAlignment = HorizontalAlignment.Left, Style = (Style)FindResource("TabChip") };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), Width = 146, HorizontalAlignment = HorizontalAlignment.Left };
            sp.Children.Add(new TextBlock { Text = icon, FontFamily = (FontFamily)FindResource("Icons"), VerticalAlignment = VerticalAlignment.Center, Width = 22 });
            sp.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            rb.Content = sp;
            rb.Checked += (o, e) => { _setTab = k; BuildSettingsPage(); };
            nav.Children.Add(rb);
        }
        var navB = new Border { Background = (Brush)FindResource("Bg0"), CornerRadius = new CornerRadius(14, 0, 0, 14), Child = nav };
        Grid.SetRowSpan(navB, 2);
        g.Children.Add(navB);

        // content
        _setPage = new StackPanel { Margin = new Thickness(26, 22, 26, 12) };
        var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _setPage };
        Grid.SetColumn(sv, 1);
        g.Children.Add(sv);

        // bottom bar
        var bar = new Grid { Margin = new Thickness(26, 6, 22, 18) };
        var reset = new Button { Content = Loc.T("settings.reset_page"), Style = (Style)FindResource("GhostButton"), HorizontalAlignment = HorizontalAlignment.Left };
        reset.Click += (o, e) => { ResetSettingsPage(); BuildSettingsPage(); };
        bar.Children.Add(reset);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = Loc.T("common.cancel"), MinWidth = 84, Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (o, e) => CloseSettings();
        var save = new Button { Content = Loc.T("common.save"), MinWidth = 96, Style = (Style)FindResource("AccentButton") };
        save.Click += (o, e) => SaveSettings();
        right.Children.Add(cancel); right.Children.Add(save);
        bar.Children.Add(right);
        Grid.SetColumn(bar, 1); Grid.SetRow(bar, 1);
        g.Children.Add(bar);

        SettingsOverlay.Children.Add(card);
        SettingsOverlay.MouseLeftButtonDown += SettingsBackdrop;
        SettingsOverlay.Visibility = Visibility.Visible;
        BuildSettingsPage();
    }

    void SettingsBackdrop(object o, MouseButtonEventArgs e) { if (e.OriginalSource == SettingsOverlay) CloseSettings(); }

    void CloseSettings()
    {
        SettingsOverlay.MouseLeftButtonDown -= SettingsBackdrop;
        SettingsOverlay.Visibility = Visibility.Collapsed;
        SettingsOverlay.Children.Clear();
        _capBtn = null; _capId = null;
    }

    void SaveSettings()
    {
        var old = AppSettings.Cur;
        bool restart = old.Theme != _edit.Theme || !string.Equals(old.Accent, _edit.Accent, StringComparison.OrdinalIgnoreCase) || old.PreviewMaxDim != _edit.PreviewMaxDim
                       || !string.Equals(old.Language ?? "", _edit.Language ?? "", StringComparison.Ordinal);
        // layout values come from the window's current state
        _edit.RightWidth = old.RightWidth; _edit.RightHidden = old.RightHidden;
        _edit.MediaWidth = old.MediaWidth; _edit.MediaHidden = old.MediaHidden; _edit.TimelineH = old.TimelineH; _edit.LayoutVer = old.LayoutVer;
        _edit.LastExportDir = old.LastExportDir;
        _edit.LastUpdateCheckUtc = old.LastUpdateCheckUtc; _edit.SkippedUpdateVersion = old.SkippedUpdateVersion;   // written outside this window
        // if the export defaults changed, the export window opens with them (last used values are forgotten); otherwise the last used values stay
        bool exChanged = old.ExFormat != _edit.ExFormat || old.ExCodec != _edit.ExCodec || old.ExGpu != _edit.ExGpu || old.ExCq != _edit.ExCq
                         || old.ExHeight != _edit.ExHeight || old.ExFps != _edit.ExFps || old.ExAudioKbps != _edit.ExAudioKbps;
        _edit.LastExport = exChanged ? null : old.LastExport;
        if (!string.Equals(old.ExportDir ?? "", _edit.ExportDir ?? "", StringComparison.OrdinalIgnoreCase)) _edit.LastExportDir = "";
        AppSettings.Replace(_edit);
#if MAC
        MacMenu.Keys();   // changed shortcuts in the menu bar
#endif
        // applied immediately
        _autoTimer.Interval = TimeSpan.FromSeconds(Math.Max(10, _edit.AutoSaveSec));
        if (_edit.AutoSaveSec > 0) _autoTimer.Start(); else _autoTimer.Stop();
        ApplyUiScale(_edit.UiScale);
        if (exChanged) ApplyExportDefaults();
        RefreshHelpKeys();
        ApplyTimelineSettings();
        SetRightHidden(RightPanel.Visibility != Visibility.Visible);
        CloseSettings();
        if (restart) _ = AskRestart();
        else Toast(Loc.T("settings.saved"));
    }

    async Task AskRestart()
    {
        if (!await Ask(Loc.T("settings.restart.title"), Loc.T("settings.restart.text"), Loc.T("settings.restart.now"), Loc.T("settings.restart.later"))) { Toast(Loc.T("settings.saved_next_start")); return; }
#if MAC
        Updates.Reopen = true;
#else
        var exe = Environment.ProcessPath;
        Closed += (o, e) => { try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Arguments = _projPath != null ? $"\"{_projPath}\"" : "" }); } catch { } };
#endif
        Close();
    }

    void ResetSettingsPage()
    {
        var d = new AppSettings();
        switch (_setTab)
        {
            case "general": _edit.ExportDir = d.ExportDir; _edit.ProjectDir = d.ProjectDir; _edit.NamePattern = d.NamePattern; _edit.AutoSaveSec = d.AutoSaveSec; _edit.RecentCount = d.RecentCount; _edit.OpenFolderAfterExport = d.OpenFolderAfterExport; _edit.Notifications = d.Notifications; _edit.CheckForUpdatesAutomatically = d.CheckForUpdatesAutomatically; break;
            case "export": _edit.ExFormat = d.ExFormat; _edit.ExCodec = d.ExCodec; _edit.ExGpu = d.ExGpu; _edit.ExCq = d.ExCq; _edit.ExHeight = d.ExHeight; _edit.ExFps = d.ExFps; _edit.ExAudioKbps = d.ExAudioKbps; break;
            case "keys": _edit.Keys = new(); break;
            case "preview": _edit.PreviewMaxDim = d.PreviewMaxDim; _edit.LoopDefault = d.LoopDefault; _edit.SnapDefault = d.SnapDefault; _edit.DefaultTrans = d.DefaultTrans; _edit.DefaultTransDur = d.DefaultTransDur; _edit.ShowCutGaps = d.ShowCutGaps; _edit.LayersFollow = d.LayersFollow; _edit.LayersFollowCrop = d.LayersFollowCrop; _edit.WheelZoom = d.WheelZoom; _edit.VideoLayerLayout = d.VideoLayerLayout; break;
            case "look": _edit.Theme = d.Theme; _edit.Accent = d.Accent; _edit.UiScale = d.UiScale; break;
        }
    }

    // ---- page helpers
    TextBlock PageTitle(string t, string sub)
    {
        var tb = new TextBlock { Margin = new Thickness(0, 0, 0, 18), TextWrapping = TextWrapping.Wrap };
        tb.Inlines.Add(new System.Windows.Documents.Run(t) { FontSize = 18, FontWeight = FontWeights.SemiBold });
        if (sub != null) { tb.Inlines.Add(new System.Windows.Documents.LineBreak()); tb.Inlines.Add(new System.Windows.Documents.Run(sub) { Foreground = (Brush)FindResource("TextDim"), FontSize = 12 }); }
        return tb;
    }

    void Row(string label, UIElement ctl, string hint = null)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, hint == null ? 14 : 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Text"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0) });
        Grid.SetColumn(ctl, 1);
        g.Children.Add(ctl);
        _setPage.Children.Add(g);
        if (hint != null) _setPage.Children.Add(InfoLine(hint, 11.5, new Thickness(200, 0, 0, 14)));   // DD3: long description goes into the ⓘ tooltip
    }

    ComboBox Combo<T>(IEnumerable<(T val, string name)> items, T cur, Action<T> set)
    {
        var cb = new ComboBox { Height = 30 };
        foreach (var (v, n) in items) cb.Items.Add(new ComboBoxItem { Content = n, Tag = v });
        cb.SelectedItem = cb.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, cur)) ?? cb.Items[0];
        cb.SelectionChanged += (o, e) => { if (cb.SelectedItem is ComboBoxItem it) set((T)it.Tag); };
        return cb;
    }

    CheckBox Check(string text, bool cur, Action<bool> set)
    {
        var c = new CheckBox { Content = text, IsChecked = cur, Margin = new Thickness(0, 0, 0, 12) };
        c.Checked += (o, e) => set(true); c.Unchecked += (o, e) => set(false);
        return c;
    }

    UIElement FolderPicker(string cur, string emptyText, Action<string> set)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tb = new TextBox { Text = cur ?? "", Height = 30, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = emptyText };
        var hint = new TextBlock { Text = emptyText, Foreground = (Brush)FindResource("TextFaint"), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0), FontSize = 12 };
        hint.Visibility = string.IsNullOrEmpty(tb.Text) ? Visibility.Visible : Visibility.Collapsed;
        tb.TextChanged += (o, e) => { set(tb.Text.Trim()); hint.Visibility = string.IsNullOrEmpty(tb.Text) ? Visibility.Visible : Visibility.Collapsed; };
        g.Children.Add(tb); g.Children.Add(hint);
        var pick = new Button { Content = Loc.T("settings.folder.pick"), Height = 30, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 0, 10, 0) };
        pick.Click += (o, e) =>
        {
            var d = new OpenFolderDialog { Title = Loc.T("settings.folder.pick_title") };
            if (!string.IsNullOrEmpty(tb.Text) && Directory.Exists(tb.Text)) d.InitialDirectory = tb.Text;
            if (d.ShowDialog(this) == true) tb.Text = d.FolderName;
        };
        Grid.SetColumn(pick, 1); g.Children.Add(pick);
        var clr = new Button { Content = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = Fs(10), Width = 30, Height = 30, Margin = new Thickness(4, 0, 0, 0), ToolTip = Loc.T("settings.folder.reset_tip"), Style = (Style)FindResource("IconButton") };
        clr.Click += (o, e) => tb.Text = "";
        Grid.SetColumn(clr, 2); g.Children.Add(clr);
        return g;
    }

    void BuildSettingsPage()
    {
        if (_setPage == null) return;
        _setPage.Children.Clear();
        _capBtn = null; _capId = null;
        var e = _edit;
        switch (_setTab)
        {
            case "general":
            {
                _setPage.Children.Add(PageTitle(Loc.T("settings.tab.general"), Loc.T("settings.general.sub")));
                string defProj = Path.GetFileName(AppPaths.DefaultProjects);
                Row(Loc.T("settings.general.export_dir"), FolderPicker(e.ExportDir, Loc.T("settings.general.export_dir_empty"), v => e.ExportDir = v), Loc.F("settings.general.export_dir_hint", Path.Combine(defProj, Loc.T("export.default_folder"))));
                Row(Loc.T("settings.general.project_dir"), FolderPicker(e.ProjectDir, Loc.F("settings.general.project_dir_empty", defProj), v => e.ProjectDir = v));
                var name = new TextBox { Text = e.NamePattern, Height = 30, VerticalContentAlignment = VerticalAlignment.Center };
                var ex = new TextBlock { Foreground = (Brush)FindResource("TextFaint"), FontSize = Fs(11.5), Margin = new Thickness(200, 0, 0, 14), TextWrapping = TextWrapping.Wrap };
                ex.ToolTip = Loc.T("settings.general.name_tokens");   // Turkish UI shows {ad} {tarih} {saat}, English {name} {date} {time}; both are accepted
                void Ex() { e.NamePattern = name.Text; ex.Text = Loc.F("settings.general.name_example", e.OutName(_projPath ?? _src ?? Loc.T("settings.general.sample_project") + AppPaths.ProjectExt) + ".mp4"); }
                name.TextChanged += (o, a) => Ex();
                Row(Loc.T("settings.general.name_pattern"), name, null);
                _setPage.Children.Add(ex); Ex();
                Row(Loc.T("settings.general.autosave"), Combo(new[] { (0, Loc.T("common.off")), (15, Loc.F("settings.general.autosave_sec", 15)), (30, Loc.F("settings.general.autosave_sec", 30)), (45, Loc.F("settings.general.autosave_sec", 45)), (60, Loc.T("settings.general.autosave_min1")), (120, Loc.F("settings.general.autosave_min", 2)), (300, Loc.F("settings.general.autosave_min", 5)) }, e.AutoSaveSec, v => e.AutoSaveSec = v),
                    Loc.T("settings.general.autosave_hint"));
                Row(Loc.T("settings.general.recent"), Combo(new[] { 4, 6, 8, 12, 15 }.Select(n => (n, Loc.F("settings.general.recent_n", n))), e.RecentCount, v => e.RecentCount = v));
                _setPage.Children.Add(Check(Loc.T("settings.general.open_folder"), e.OpenFolderAfterExport, v => e.OpenFolderAfterExport = v));
                _setPage.Children.Add(Check(Loc.T("settings.general.notifications"), e.Notifications, v => e.Notifications = v));
                // language: "" = by Windows; changing it asks to restart ("Turkish" written as its endonym, escaped to keep the source ASCII)
                Row("Language / Dil", Combo(new[] { ("", Loc.T("settings.general.lang_auto")), ("en", "English"), ("tr", "T\u00fcrk\u00e7e") }, e.Language ?? "", v => e.Language = v),
                    Loc.T("settings.general.lang_hint"));
                // updates (installed copies only; a dev build shows just the version)
                var upd = new StackPanel { Orientation = Orientation.Horizontal };
                upd.Children.Add(new TextBlock { Text = Loc.F("update.version_line", Updates.CurrentVersion) + (Updates.Installed == null ? " · " + Loc.T("update.dev_build") : ""), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("TextDim"), Margin = new Thickness(0, 0, 12, 0) });
                if (Updates.Installed != null)
                {
                    var chk = new Button { Content = Loc.T("update.check_now"), Height = 30, Padding = new Thickness(12, 0, 12, 0) };
                    chk.Click += async (o, a) => { chk.IsEnabled = false; chk.Content = Loc.T("update.checking"); try { await Updates.ManualCheck(Toast); } finally { chk.Content = Loc.T("update.check_now"); chk.IsEnabled = true; } };
                    upd.Children.Add(chk);
                }
                Row(Loc.T("update.title"), upd);
                if (Updates.Installed != null)
                    _setPage.Children.Add(Check(Loc.T("update.auto"), e.CheckForUpdatesAutomatically, v => e.CheckForUpdatesAutomatically = v));
                // Creaps: Hub, feedback, coffee (act immediately, nothing to save)
                Row("Creaps", CreapsRow());
                break;
            }
            case "export":
            {
                // DD3: same visual language as the export window: short title, colored summary chips, quality cards
                var ptitle = PageTitle(Loc.T("settings.tab.export"), Loc.T("settings.export.sub"));
                ptitle.ToolTip = Loc.T("settings.export.sub_tip");
                _setPage.Children.Add(ptitle);
                var sumChips = new WrapPanel { Margin = new Thickness(0, -6, 0, 16) };
                void Sum()
                {
                    sumChips.Children.Clear();
                    sumChips.Children.Add(ExChip(e.ExFormat == "mp3" ? "MP3" : e.ExFormat.ToUpperInvariant(), ChipPurple, Loc.T("export.format")));
                    if (e.ExFormat != "mp3")
                    {
                        sumChips.Children.Add(ExChip(e.ExHeight > 0 ? $"{e.ExHeight}p" : Loc.T("settings.export.chip_orig_size"), ChipBlue, Loc.T("export.resolution")));
                        sumChips.Children.Add(ExChip(e.ExFps > 0 ? $"{e.ExFps:0} fps" : Loc.T("settings.export.chip_orig_fps"), ChipGreen, Loc.T("export.fps")));
                        sumChips.Children.Add(ExChip(ExQualities.FirstOrDefault(x => x.cq == e.ExCq).name ?? $"CQ {e.ExCq}", ChipAmber, Loc.T("export.quality")));
                        sumChips.Children.Add(ExChip((e.ExCodec switch { "hevc" => "H.265", "av1" => "AV1", _ => "H.264" }) + " · " + Loc.T(e.ExGpu ? "export.gpu" : "export.cpu"), ChipPurple, Loc.T("settings.export.codec_encoder")));
                    }
                    sumChips.Children.Add(ExChip($"{e.ExAudioKbps} kbps", ChipGreen, Loc.T("export.audio_quality")));
                }
                _setPage.Children.Add(sumChips);
                Row(Loc.T("export.format"), Combo(new[] { ("mp4", "MP4"), ("mkv", "MKV"), ("mov", "MOV"), ("mp3", Loc.T("settings.export.mp3_audio_only")) }, e.ExFormat, v => { e.ExFormat = v; Sum(); }));
                // UX round 2: the SAME names as the export window and the same Low / Recommended / High buttons
                Row(Loc.T("export.resolution"), Combo(new[] { (0, Loc.T("settings.export.original")), (2160, "2160p (4K)"), (1440, "1440p"), (1080, "1080p"), (720, "720p"), (480, "480p") }, e.ExHeight, v => { e.ExHeight = v; Sum(); }));
                Row(Loc.T("export.fps"), Combo(new[] { (0.0, Loc.T("settings.export.original")), (24.0, "24 fps"), (25.0, "25 fps"), (30.0, "30 fps"), (60.0, "60 fps") }, e.ExFps, v => { e.ExFps = v; Sum(); }));
                {
                    var qg = new UniformGrid { Rows = 1, Margin = new Thickness(0, 0, -8, 0) };
                    var qb = new Dictionary<int, Button>();
                    void MarkQ() { foreach (var (q, b) in qb) MarkCard(b, e.ExCq == q); }
                    foreach (var (qn, cq, sub, tip) in ExQualities)
                    {
                        int q = cq;
                        var b = QualityCard(qn, sub, tip, 50);
                        b.Click += (o, a) => { e.ExCq = q; MarkQ(); Sum(); };
                        qb[q] = b; qg.Children.Add(b);
                    }
                    MarkQ();
                    Row(Loc.T("export.quality"), qg, ExQualities.Any(x => x.cq == e.ExCq) ? null : Loc.F("settings.export.custom_cq", e.ExCq));
                }
                Row(Loc.T("export.codec"), Combo(new[] { ("h264", Loc.T("settings.export.codec_h264")), ("hevc", Loc.T("settings.export.codec_hevc")), ("av1", Loc.T("settings.export.codec_av1")) }, e.ExCodec, v => { e.ExCodec = v; Sum(); }));
                Row(Loc.T("export.encoder"), Combo(new[] { (true, Loc.T("settings.export.enc_gpu")), (false, Loc.T("settings.export.enc_cpu")) }, e.ExGpu, v => { e.ExGpu = v; Sum(); }));
                Row(Loc.T("export.audio_quality"), Combo(new[] { (128, "128 kbps"), (192, "192 kbps"), (256, "256 kbps"), (320, "320 kbps") }, e.ExAudioKbps, v => { e.ExAudioKbps = v; Sum(); }));
                Sum();
                break;
            }
            case "keys": BuildKeysPage(); break;
            case "preview":
            {
                _setPage.Children.Add(PageTitle(Loc.T("settings.tab.preview"), null));
                Row(Loc.T("settings.preview.quality"), Combo(new[] { (720, Loc.T("settings.preview.q720")), (1080, Loc.T("settings.preview.q1080")), (1440, Loc.T("settings.preview.q1440")), (2160, Loc.T("settings.preview.q2160")) }, e.PreviewMaxDim, v => e.PreviewMaxDim = v),
                    Loc.T("settings.preview.quality_hint"));
                _setPage.Children.Add(Check(Loc.T("settings.preview.loop_default"), e.LoopDefault, v => e.LoopDefault = v));
                _setPage.Children.Add(Check(Loc.T("settings.preview.snap_default"), e.SnapDefault, v => e.SnapDefault = v));
                _setPage.Children.Add(Check(Loc.T("settings.preview.layers_follow"), e.LayersFollow, v => e.LayersFollow = v));
                _setPage.Children.Add(Check(Loc.T("settings.preview.layers_follow_crop"), e.LayersFollowCrop, v => e.LayersFollowCrop = v));
                // UX round 2: description paragraphs go into tooltips
                var cg = Check(Loc.T("settings.preview.cut_gaps"), e.ShowCutGaps, v => e.ShowCutGaps = v);
                cg.ToolTip = Loc.T("settings.preview.cut_gaps_tip");
                _setPage.Children.Add(cg);
                var wz = Check(Loc.T("settings.preview.wheel_zoom"), e.WheelZoom, v => e.WheelZoom = v);
                wz.ToolTip = Loc.T("settings.preview.wheel_zoom_tip");
                _setPage.Children.Add(wz);
                Row(Loc.T("settings.preview.video_layer"), Combo(new[] { ("full", Loc.T("settings.preview.video_layer_full")), ("pip", Loc.T("settings.preview.video_layer_pip")) }, e.VideoLayerLayout == "pip" ? "pip" : "full", v => e.VideoLayerLayout = v),
                    Loc.T("settings.preview.video_layer_hint"));
                _setPage.Children.Add(new TextBlock { Text = Loc.T("settings.preview.new_clips"), Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(0, 10, 0, 12) });
                Row(Loc.T("settings.preview.default_trans"), Combo(VideoEditor.Transitions.All.Select(k => (k.Key, k.Name)), VideoEditor.Transitions.Norm(e.DefaultTrans), v => e.DefaultTrans = v),
                    Loc.T("settings.preview.default_trans_hint"));
                Row(Loc.T("settings.preview.trans_dur"), Combo(new[] { (0.3, "0.3"), (0.5, "0.5"), (0.8, "0.8"), (1.0, "1"), (1.5, "1.5"), (2.0, "2") }.Select(x => (x.Item1, Loc.F("settings.preview.trans_dur_sec", x.Item2))), e.DefaultTransDur, v => e.DefaultTransDur = v));
                break;
            }
            case "look":
            {
                _setPage.Children.Add(PageTitle(Loc.T("settings.tab.look"), Loc.T("settings.look.sub")));
                Row(Loc.T("settings.look.theme"), Combo(AppSettings.Themes.Select(t => (t.key, t.name)), e.Theme, v => e.Theme = v));
                var sw = new WrapPanel();
                var hex = new TextBox { Text = e.Accent, Width = 90, Height = 28, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
                var sws = new List<Border>();
                void Mark() { foreach (var b in sws) b.BorderThickness = new Thickness(string.Equals((string)b.Tag, e.Accent, StringComparison.OrdinalIgnoreCase) ? 2 : 0); }
                foreach (var c in AppSettings.AccentPresets)
                {
                    var b = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 0, 8, 6), Cursor = PressCursor, Tag = c, BorderBrush = Brushes.White,
                        Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)) };
                    b.MouseLeftButtonUp += (o, a) => { e.Accent = c; hex.Text = c; Mark(); };
                    sws.Add(b); sw.Children.Add(b);
                }
                hex.TextChanged += (o, a) => { try { ColorConverter.ConvertFromString(hex.Text); e.Accent = hex.Text.Trim(); Mark(); } catch { } };
                sw.Children.Add(hex);
                Mark();
                Row(Loc.T("settings.look.accent"), sw);
                Row(Loc.T("settings.look.ui_scale"), Combo(new[] { (0.9, Loc.T("settings.look.scale_small")), (1.0, Loc.F("settings.look.scale_pct", 100)), (1.1, Loc.F("settings.look.scale_pct", 110)), (1.25, Loc.T("settings.look.scale_large")) }, e.UiScale, v => e.UiScale = v), Loc.T("settings.look.ui_scale_hint"));
                break;
            }
        }
    }

    // ---- shortcuts page
    void BuildKeysPage()
    {
        _setPage.Children.Add(PageTitle(Loc.T("settings.tab.keys"), Loc.T("settings.keys.sub")));
        var warn = new TextBlock { Foreground = (Brush)FindResource("Danger"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed };
        _setPage.Children.Add(warn);
        // one click J / K / L for the Premiere / CapCut habit (nle-15): the defaults never change silently
        var preset = new Button { Content = Loc.T("settings.keys.premiere"), Height = 30, Margin = new Thickness(0, 0, 0, 4), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 0, 12, 0),
            ToolTip = Loc.T("settings.keys.premiere_tip") };
        preset.Click += (o, e) => { foreach (var (id, key) in KeyMap.PremierePreset) _edit.Keys[id] = key; _setPage.Children.Clear(); BuildKeysPage(); };
        _setPage.Children.Add(preset);
        _setPage.Children.Add(InfoLine(Loc.T("settings.keys.applied_on_save"), 11.5, new Thickness(0, 0, 0, 12), Loc.T("settings.keys.premiere_info")));
        foreach (var a in KeyMap.Actions)
        {
            var act = a;
            var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            // UX round 1: long names must not touch the key box (line wraps, with a gap)
            g.Children.Add(new TextBlock { Text = a.Name, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 14, 0) });
            string cur = _edit.Keys.TryGetValue(a.Id, out var k) ? k : a.Default;
            var btn = new Button { Content = KeyMap.Pretty(cur), Height = 30, FontFamily = new FontFamily("Segoe UI Semibold"), Tag = a.Id };
            if (cur != a.Default) btn.BorderBrush = (Brush)FindResource("Accent");
            btn.Click += (o, e) =>
            {
                if (_capBtn != null && _capBtn != btn) _capBtn.Content = KeyMap.Pretty(_edit.Keys.TryGetValue(_capId, out var pk) ? pk : KeyMap.Actions.First(x => x.Id == _capId).Default);
                _capBtn = btn; _capId = act.Id;
                btn.Content = Loc.T("settings.keys.press_key");
                warn.Visibility = Visibility.Collapsed;
            };
            Grid.SetColumn(btn, 1); g.Children.Add(btn);
            var rs = new Button { Content = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = Fs(11), Width = 30, Height = 30, Margin = new Thickness(4, 0, 0, 0), Style = (Style)FindResource("IconButton"), ToolTip = Loc.F("settings.keys.default_tip", KeyMap.Pretty(a.Default)) };
            rs.Click += (o, e) => { _edit.Keys.Remove(act.Id); btn.Content = KeyMap.Pretty(act.Default); btn.ClearValue(Border.BorderBrushProperty); if (_capBtn == btn) { _capBtn = null; _capId = null; } };
            Grid.SetColumn(rs, 2); g.Children.Add(rs);
            _setPage.Children.Add(g);
        }
        _keyWarn = warn;
    }

    TextBlock _keyWarn;

    /// Keyboard while settings / gallery is open: key capture and Esc
    bool OverlayKey(KeyEventArgs e)
    {
        if (GalleryOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { CloseGallery(); e.Handled = true; }
            return true;
        }
        if (SettingsOverlay.Visibility != Visibility.Visible) return false;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_capBtn != null)
        {
            e.Handled = true;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return true;
            var a = KeyMap.Actions.First(x => x.Id == _capId);
            if (key == Key.Escape)
            {
                _capBtn.Content = KeyMap.Pretty(_edit.Keys.TryGetValue(_capId, out var pk) ? pk : a.Default);
            }
            else
            {
                string g = key is Key.Delete or Key.Back && Keyboard.Modifiers == ModifierKeys.None && _capId != "delete" ? "" : KeyMap.Format(key, Keyboard.Modifiers);
                var clash = g == "" ? null : KeyMap.Conflict(_capId, g, _edit.Keys);
                if (clash != null && _keyWarn != null) { _keyWarn.Text = Loc.F("settings.keys.conflict", KeyMap.Pretty(g), clash); _keyWarn.Visibility = Visibility.Visible; _capBtn.Content = KeyMap.Pretty(_edit.Keys.TryGetValue(_capId, out var pk2) ? pk2 : a.Default); }
                else
                {
                    if (g == a.Default) _edit.Keys.Remove(_capId); else _edit.Keys[_capId] = g;
                    _capBtn.Content = KeyMap.Pretty(g);
                    if (g != a.Default) _capBtn.BorderBrush = (Brush)FindResource("Accent"); else _capBtn.ClearValue(Border.BorderBrushProperty);
                }
            }
            _capBtn = null; _capId = null;
            return true;
        }
        if (Keyboard.FocusedElement is TextBox) return true;
        if (key == Key.Escape) { CloseSettings(); e.Handled = true; }
        else if (key == Key.Enter) { SaveSettings(); e.Handled = true; }
        return true;
    }
}

public partial class MainWindow
{
    void InitTimelineSplitter()
    {
        TimelineRow.Height = new GridLength(Math.Clamp(AppSettings.Cur.TimelineH, 190, 900));
        TimelineSplitter.DragCompleted += (o, e) => { AppSettings.Cur.TimelineH = TimelineRow.ActualHeight; AppSettings.Cur.Save(); };
        TimelineSplitter.MouseDoubleClick += (o, e) => { double d = DefaultTimelineH(); TimelineRow.Height = new GridLength(d); AppSettings.Cur.TimelineH = d; AppSettings.Cur.Save(); };
    }
}
