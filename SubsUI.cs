using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace VideoEditor;

public partial class MainWindow
{
    readonly ObservableCollection<SubCue> _subs = new();
    SubStyle _subStyle = SubStyle.Presets[0].Clone();
    double _subOffset;
    bool _subBurn = true, _subSaveSrt;
    string _subFile, _pendingSub;
    SubVisual _subVis;
    string _subShownKey;
    ListBox _subList;
    StackPanel _subEditor;
    TextBox _subTb, _subTbS, _subTbE;
    bool _subSync, _subNoBring;

    static readonly string SubStylePath = Path.Combine(AppPaths.Data, AppPaths.SubStyleFile);

    // ================================================================ setup
    void InitSubs()
    {
        LoadSubStyle();
        _subVis = new SubVisual { St = _subStyle };
        SubCanvas.Children.Add(_subVis);
        // clicking a subtitle block: the line is edited in the right panel (inspector); the library page does not change
        TL.SubSelect += i => { if (i >= 0 && i < _subs.Count) SelectSub(i, true); };
        TL.SubDragBegin += (i, trim) => PushUndo(Loc.T(trim ? "subs.undo.duration" : "subs.undo.moved"));
        TL.SubTimeChanged += (i, a, b) =>
        {
            if (i < 0 || i >= _subs.Count) return;
            _subs[i].Start = a; _subs[i].End = b;
            SubTimesEdited(i);
        };
        BuildSubTab();
    }

    bool SubEditing => _subTb != null && (_subTb.IsKeyboardFocusWithin || _subTbS.IsKeyboardFocusWithin || _subTbE.IsKeyboardFocusWithin);

    void SyncSubTimeline()
    {
        TL.Subs = _subs.Count > 0 ? _subs.ToList() : null;
        TL.SubOffset = _subOffset;
        TL.SubSel = _subList?.SelectedIndex ?? -1;
        TL.UpdateHeight();
        TL.Refresh();
        _subShownKey = null;
        UpdateSubs();
    }

    // ================================================================ file
    void PickSubFile()
    {
        var d = new OpenFileDialog { Filter = Loc.T("subs.filter"), Title = Loc.T("subs.pick_title") };
        if (_src != null) d.InitialDirectory = Path.GetDirectoryName(_src);
        if (d.ShowDialog(this) == true) ImportSubs(d.FileName);
    }

    void ImportSubs(string path)
    {
        List<SubCue> cues;
        try { cues = SubIO.Load(path); }
        catch (Exception ex) { Toast(Loc.F("subs.read_failed", ex.Message)); return; }
        if (cues.Count == 0) { Toast(Loc.T("subs.no_lines")); return; }
        PushUndo(Loc.T(_subs.Count > 0 ? "subs.undo.file_replaced" : "subs.undo.file_added"));
        _subs.Clear();
        foreach (var c in cues) _subs.Add(c);
        _subFile = path; _subOffset = 0;
        BuildSubTab();
        SyncSubTimeline();
        ShowLibrary("subs");
        double maxT = cues.Max(c => c.End);
        Toast(Loc.F(cues.Count == 1 ? "subs.lines_added.one" : "subs.lines_added.many", cues.Count) + (_loaded && maxT > Dur + 5 ? " · " + Loc.T("subs.lines_after_end") : ""));
        UpdateExportNote();
    }

    void ClearSubs()
    {
        _subs.Clear(); _subFile = null; _subOffset = 0;
        BuildSubTab();
        SyncSubTimeline();
    }

    /// SRT in output time (cuts + speed)
    void WriteOutSrt(string path)
    {
        var pcs = SubIO.OutPieces(_subs.ToList(), _subOffset, _segs, _g);
        SubIO.SaveSrt(path, pcs.Select(p => (p.a, p.b, _subs[p.idx])));
    }

    void SaveSrtDialog()
    {
        if (_subs.Count == 0) return;
        var name = (_src != null ? Path.GetFileNameWithoutExtension(_src) + "_cutline" : Loc.T("subs.srt_default_name")) + ".srt";
        var d = new SaveFileDialog { Filter = "SRT|*.srt", FileName = name, Title = Loc.T("subs.save_title") };
        if (_src != null) d.InitialDirectory = Path.GetDirectoryName(_src);
        if (d.ShowDialog(this) != true) return;
        try { WriteOutSrt(d.FileName); Toast(Loc.F("subs.saved", Path.GetFileName(d.FileName))); }
        catch (Exception ex) { Toast(Loc.F("subs.save_failed", ex.Message)); }
    }

    // ================================================================ style persistence
    void SaveSubStyle()
    {
        try
        {
            var s = _subStyle;
            string H(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
            var lines = new[]
            {
                "Name=" + s.Name, "Font=" + s.Font, "Size=" + TimeFmt.F(s.Size), "Fill=" + H(s.Fill), "OutlineColor=" + H(s.OutlineColor),
                "BoxColor=" + H(s.BoxColor), "Outline=" + TimeFmt.F(s.Outline), "BoxOpacity=" + TimeFmt.F(s.BoxOpacity), "Bold=" + s.Bold,
                "Shadow=" + s.Shadow, "Box=" + s.Box, "Upper=" + s.Upper, "Pos=" + s.Pos, "Margin=" + TimeFmt.F(s.Margin), "MaxW=" + TimeFmt.F(s.MaxW),
            };
            Directory.CreateDirectory(Path.GetDirectoryName(SubStylePath));
            File.WriteAllLines(SubStylePath, lines);
        }
        catch { }
    }

    void LoadSubStyle()
    {
        try
        {
            if (!File.Exists(SubStylePath)) return;
            var s = SubStyle.Presets[0].Clone();
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var line in File.ReadAllLines(SubStylePath))
            {
                int i = line.IndexOf('='); if (i <= 0) continue;
                string k = line[..i], v = line[(i + 1)..];
                double D() => double.Parse(v, inv);
                Color C() => (Color)ColorConverter.ConvertFromString(v);
                switch (k)
                {
                    case "Name": s.Name = v; break;
                    case "Font": s.Font = v; break;
                    case "Size": s.Size = D(); break;
                    case "Fill": s.Fill = C(); break;
                    case "OutlineColor": s.OutlineColor = C(); break;
                    case "BoxColor": s.BoxColor = C(); break;
                    case "Outline": s.Outline = D(); break;
                    case "BoxOpacity": s.BoxOpacity = D(); break;
                    case "Bold": s.Bold = bool.Parse(v); break;
                    case "Shadow": s.Shadow = bool.Parse(v); break;
                    case "Box": s.Box = bool.Parse(v); break;
                    case "Upper": s.Upper = bool.Parse(v); break;
                    case "Pos": s.Pos = v; break;
                    case "Margin": s.Margin = D(); break;
                    case "MaxW": s.MaxW = D(); break;
                }
            }
            _subStyle = s;
        }
        catch { }
    }

    void SubStyleChanged()
    {
        _subStyle.Name = SubStyle.Presets.FirstOrDefault(p => p.SameLook(_subStyle))?.Name ?? SubStyle.CustomName;   // internal name (written to file); shown via SubStyle.DisplayName
        _subVis.St = _subStyle;
        _subVis.InvalidateVisual();
        SaveSubStyle();
        MarkSubPresets();
    }

    // ================================================================ tab
    WrapPanel _subPresetPanel;

    void BuildSubTab()
    {
        // keep the selected line selected after rebuilding (the inspector's subtitle page stays open)
        int keepSel = _selKind == SelKind.Sub ? (_subList?.SelectedIndex ?? -1) : -1;
        BuildSubTabCore();
        if (keepSel >= 0 && _subList != null && keepSel < _subs.Count)
        {
            _subSync = true; _subList.SelectedIndex = keepSel; _subSync = false;
            TL.SubSel = keepSel;
            BuildSubEditor();
        }
    }

    void BuildSubTabCore()
    {
        SubTab.Children.Clear();
        _subTb = _subTbS = _subTbE = null;

        // ---- file
        var f = new StackPanel();
        f.Children.Add(SecTitle(Loc.T("subs.file_title")));
        if (_subs.Count == 0)
        {
            f.Children.Add(InfoLine(Loc.T("subs.file_info"), 11.5, new Thickness(0, 0, 0, 10), Loc.T("subs.file_info_detail")));
            var g = new UniformGrid2();
            g.Add(IconTextBtn("", Loc.T("subs.open_file"), PickSubFile, new Thickness(0, 0, 4, 0)), IconTextBtn("", Loc.T("subs.type_manually"), AddSubAtNow, new Thickness(4, 0, 0, 0)));
            f.Children.Add(g.Grid);
            if (_src != null)
            {
                var near = SubIO.Ext.Select(e => Path.ChangeExtension(_src, e)).FirstOrDefault(File.Exists);
                if (near != null)
                {
                    var nb = new Button { Content = Loc.F("subs.next_to_video", Path.GetFileName(near)), Margin = new Thickness(0, 8, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Left };
                    nb.Click += (s, e) => ImportSubs(near);
                    f.Children.Add(nb);
                }
            }
        }
        else
        {
            var name = new TextBlock { Text = _subFile != null ? Path.GetFileName(_subFile) : Loc.T("subs.manual_subs"), Foreground = (Brush)FindResource("Text"), FontSize = Fs(12.5), TextTrimming = TextTrimming.CharacterEllipsis };
            f.Children.Add(name);
            f.Children.Add(new TextBlock { Text = Loc.F(_subs.Count == 1 ? "subs.line_count.one" : "subs.line_count.many", _subs.Count), Foreground = (Brush)FindResource("TextDim"), FontSize = Fs(11.5), Margin = new Thickness(0, 2, 0, 10) });
            var row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var b1 = IconTextBtn("", Loc.T("subs.replace"), PickSubFile, new Thickness(0, 0, 4, 0));
            var b2 = IconTextBtn("", Loc.T("subs.save_srt"), SaveSrtDialog, new Thickness(4, 0, 4, 0));
            b2.ToolTip = Loc.T("subs.save_srt_tip");
            var b3 = new Button { Content = "", FontFamily = (FontFamily)FindResource("Icons"), Width = 36, Height = 36, Margin = new Thickness(4, 0, 0, 0), ToolTip = Loc.T("subs.remove_tip"), Foreground = (Brush)FindResource("Danger") };
            b3.Click += async (s, e) => { if (await Ask(Loc.T("subs.ask_remove_title"), Loc.T("subs.ask_remove_text"), Loc.T("subs.remove"), Loc.T("common.cancel"))) { PushUndo(Loc.T("subs.undo.removed")); ClearSubs(); } };
            Grid.SetColumn(b2, 1); Grid.SetColumn(b3, 2);
#if MAC
            // larger texts: "Save SRT" gets a row of its own
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            b1.Margin = new Thickness(0, 0, 4, 6); b3.Margin = new Thickness(4, 0, 0, 6); b2.Margin = new Thickness(0); Grid.SetColumnSpan(b1, 2); Grid.SetRow(b2, 1); Grid.SetColumn(b2, 0); Grid.SetColumnSpan(b2, 3);
#endif
            row.Children.Add(b1); row.Children.Add(b2); row.Children.Add(b3);
            f.Children.Add(row);
            f.Children.Add(MkCheck(Loc.T("subs.burn"), _subBurn, v => { _subBurn = v; _subShownKey = null; UpdateSubs(); UpdateExportNote(); }, Loc.T("subs.undo.burn")));
            f.Children.Add(MkCheck(Loc.T("subs.save_srt_too"), _subSaveSrt, v => _subSaveSrt = v, Loc.T("subs.undo.save_srt_too")));
            var off = MkParam(Loc.T("subs.offset"), -10, 10, 0, 0.05, 1, "0.00", _subOffset, v => { _subOffset = v; SyncSubTimeline(); }, Loc.T("subs.undo.offset"));
            off.Unbounded = true;
            off.ToolTip = Loc.T("subs.offset_tip");
            f.Children.Add(off);
        }
        SubTab.Children.Add(LibCard(f));

        // ---- appearance
        var st = _subStyle;
        var v2 = new StackPanel();
        v2.Children.Add(SecTitle(Loc.T("subs.look")));
        _subPresetPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var p in SubStyle.Presets)
        {
            var pr = p;
            var tb = new TextBlock { Text = SubStyle.DisplayName(pr.Name), FontFamily = new FontFamily(pr.Font), FontWeight = pr.Bold ? FontWeights.Bold : FontWeights.Normal, Foreground = new SolidColorBrush(pr.Fill), FontSize = Fs(12.5) };
            var chip = new Border
            {
                Child = tb, Padding = new Thickness(10, 5, 10, 6), Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(7), Cursor = PressCursor,
                Background = pr.Box ? new SolidColorBrush(Color.FromArgb(0xFF, 0x05, 0x05, 0x07)) : (Brush)FindResource("Bg0"), BorderThickness = new Thickness(1.5), Tag = pr,
            };
            chip.MouseLeftButtonUp += (s, e) => { PushUndo(Loc.F("subs.undo.style", SubStyle.DisplayName(pr.Name))); _subStyle = pr.Clone(); SubStyleChanged(); BuildSubTab(); };
            _subPresetPanel.Children.Add(chip);
        }
        v2.Children.Add(Lbl(Loc.T("subs.presets")));
        v2.Children.Add(_subPresetPanel);
        MarkSubPresets();

        v2.Children.Add(Lbl(Loc.T("subs.font")));
        var cb = new ComboBox { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var fn in Templates.Fonts.Concat(new[] { "Arial", "Calibri", "Verdana", "Tahoma", "Georgia", "Trebuchet MS", "Times New Roman", "Consolas", st.Font }).Distinct())
            cb.Items.Add(new ComboBoxItem { Content = fn, FontFamily = new FontFamily(fn), Tag = fn, FontSize = 14 });
        cb.SelectedItem = cb.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == st.Font);
        cb.SelectionChanged += (s, e) => { if (cb.SelectedItem is ComboBoxItem it) { PushUndo(Loc.T("subs.undo.font")); _subStyle.Font = (string)it.Tag; SubStyleChanged(); } };
        v2.Children.Add(cb);
        v2.Children.Add(MkParam(Loc.T("subs.size"), 16, 160, 54, 1, 1, "0", st.Size, v => { _subStyle.Size = v; SubStyleChanged(); }, Loc.T("subs.undo.size")));
        var chk = new WrapPanel();
        var c1 = MkCheck(Loc.T("subs.bold"), st.Bold, v => { _subStyle.Bold = v; SubStyleChanged(); }, Loc.T("subs.undo.bold")); c1.Margin = new Thickness(0, 0, 16, 10);
        var c2 = MkCheck(Loc.T("subs.upper"), st.Upper, v => { _subStyle.Upper = v; SubStyleChanged(); }, Loc.T("subs.undo.upper")); c2.Margin = new Thickness(0, 0, 16, 10);
        var c3 = MkCheck(Loc.T("subs.shadow"), st.Shadow, v => { _subStyle.Shadow = v; SubStyleChanged(); }, Loc.T("subs.undo.shadow"));
        chk.Children.Add(c1); chk.Children.Add(c2); chk.Children.Add(c3);
        v2.Children.Add(chk);
        v2.Children.Add(Swatches(Loc.T("subs.text_color"), () => _subStyle.Fill, c => _subStyle.Fill = c, SubStyleChanged, Loc.T("subs.undo.text_color")));
        v2.Children.Add(MkParam(Loc.T("subs.outline"), 0, 14, 3.5, 0.1, 1, "0.0", st.Outline, v => { _subStyle.Outline = v; SubStyleChanged(); }, Loc.T("subs.undo.outline")));
        v2.Children.Add(Swatches(Loc.T("subs.outline_color"), () => _subStyle.OutlineColor, c => _subStyle.OutlineColor = c, SubStyleChanged, Loc.T("subs.undo.outline_color")));
        v2.Children.Add(MkCheck(Loc.T("subs.box"), st.Box, v => { _subStyle.Box = v; SubStyleChanged(); }, Loc.T("subs.undo.box")));
        v2.Children.Add(Swatches(Loc.T("subs.box_color"), () => _subStyle.BoxColor, c => _subStyle.BoxColor = c, SubStyleChanged, Loc.T("subs.undo.box_color")));
        v2.Children.Add(MkParam(Loc.T("subs.box_opacity"), 0, 1, 0.6, 0.01, 100, "0", st.BoxOpacity, v => { _subStyle.BoxOpacity = v; SubStyleChanged(); }, Loc.T("subs.undo.box_opacity")));

        v2.Children.Add(Lbl(Loc.T("subs.position")));
        var posB = new Border { Background = (Brush)FindResource("Bg0"), CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Margin = new Thickness(0, 0, 0, 12) };
        var pg = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
        AutoCols(pg, 96);
        foreach (var (k, t) in new[] { ("bottom", Loc.T("subs.pos.bottom")), ("middle", Loc.T("subs.pos.middle")), ("top", Loc.T("subs.pos.top")) })
        {
            var rb = new RadioButton { Style = (Style)FindResource("TabChip"), Content = t, GroupName = "subpos", Height = 28, IsChecked = st.Pos == k };
            rb.Checked += (s, e) => { PushUndo(Loc.F("subs.undo.position", t)); _subStyle.Pos = k; SubStyleChanged(); };
            pg.Children.Add(rb);
        }
        posB.Child = pg;
        v2.Children.Add(posB);
        v2.Children.Add(MkParam(Loc.T("subs.margin"), 0, 0.45, 0.06, 0.005, 100, "0.0", st.Margin, v => { _subStyle.Margin = v; SubStyleChanged(); }, Loc.T("subs.undo.margin")));
        v2.Children.Add(MkParam(Loc.T("subs.line_width"), 0.3, 1, 0.86, 0.01, 100, "0", st.MaxW, v => { _subStyle.MaxW = v; SubStyleChanged(); }, Loc.T("subs.undo.line_width")));
        SubTab.Children.Add(LibCard(v2));

        // ---- lines
        if (_subs.Count > 0)
        {
            var l = new StackPanel();
            var head = new Grid();
            head.Children.Add(SecTitle(Loc.F("subs.lines_title", _subs.Count)));
            var addB = SmallIcon("", Loc.T("subs.add_line_tip"), AddSubAtNow, 26);
            addB.HorizontalAlignment = HorizontalAlignment.Right; addB.VerticalAlignment = VerticalAlignment.Top; addB.Margin = new Thickness(0, -4, -4, 0);
            head.Children.Add(addB);
            l.Children.Add(head);
            _subList = new ListBox
            {
                Height = 250, Background = (Brush)FindResource("Bg0"), BorderThickness = new Thickness(0), Padding = new Thickness(3),
                ItemContainerStyle = (Style)FindResource("SubListItem"), ItemTemplate = (DataTemplate)FindResource("SubRowTpl"), ItemsSource = _subs,
                Margin = new Thickness(0, 0, 0, 10),
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_subList, ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetIsVirtualizing(_subList, true);
            VirtualizingPanel.SetVirtualizationMode(_subList, VirtualizationMode.Recycling);
            ScrollViewer.SetCanContentScroll(_subList, true);
            var list = _subList;   // a list that was replaced by a new one no longer counts
            list.SelectionChanged += (s, e) => { if (!_subSync && _subList == list) SelectSub(list.SelectedIndex, true); };
            // don't scroll the outer panel while following
            var wrap = new Border { Child = _subList };
            wrap.RequestBringIntoView += (s, e) => { if (_subNoBring) e.Handled = true; };
            l.Children.Add(wrap);
            l.Children.Add(LibHint(Loc.T("subs.list_hint"), 0));
            SubTab.Children.Add(LibCard(l));
        }
        else _subList = null;
    }

    void MarkSubPresets()
    {
        if (_subPresetPanel == null) return;
        foreach (Border b in _subPresetPanel.Children)
            b.BorderBrush = ((SubStyle)b.Tag).SameLook(_subStyle) ? (Brush)FindResource("Accent") : (Brush)FindResource("Line");
    }

    // ================================================================ line editing
    void SelectSub(int i, bool seek)
    {
        if (_subList == null) return;
        // single selection model: selecting a subtitle clears the part / layer / music selection
        if (i >= 0 && i < _subs.Count) SelectionBecame(SelKind.Sub);
        else if (_selKind == SelKind.Sub) _selKind = SelKind.None;
        _subSync = true;
        _subList.SelectedIndex = i;
        if (i >= 0) _subList.ScrollIntoView(_subs[i]);
        _subSync = false;
        TL.SubSel = i; TL.Refresh();
        BuildSubEditor();
        SyncInspector();   // right panel: subtitle line
        if (seek && i >= 0 && _loaded)
        {
            double t = Math.Clamp(_subs[i].Start + _subOffset + 0.001, 0, Dur);
            if (SegOps.IndexAt(_segs, t) >= 0 || !_playing) Seek(t);
        }
    }

    void BuildSubEditor()
    {
        if (_subEditor == null) return;
        _subEditor.Children.Clear();
        _subTb = _subTbS = _subTbE = null;
        int i = _subList?.SelectedIndex ?? -1;
        if (i < 0 || i >= _subs.Count)
        {
            _subEditor.Children.Add(InfoLine(Loc.T("subs.editor_empty"), 11.5, new Thickness(0), Loc.T("subs.editor_empty_detail")));
            return;
        }
        var c = _subs[i];
        _subTb = new TextBox { Text = c.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 58, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(6, 5, 6, 5), Margin = new Thickness(0, 0, 0, 8) };
        var tbx = _subTb;
        _subTb.TextChanged += (s, e) => { PushUndo(Loc.F("subs.undo.text", i + 1), tbx); c.Text = _subTb.Text.Replace("\r\n", "\n").Replace('\r', '\n'); TL.Subs = _subs.ToList(); TL.Refresh(); _subShownKey = null; UpdateSubs(); };
        _subEditor.Children.Add(_subTb);

        var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        TextBox TimeBox(Func<double> get, Action<double> set)
        {
            var tb = new TextBox { Text = TimeFmt.Fmt(get()), Height = 28, HorizontalContentAlignment = HorizontalAlignment.Center, FontFamily = new FontFamily("Consolas") };
            void Commit() { if (TimeFmt.TryParse(tb.Text, out var t) && Math.Abs(t - get()) > 1e-4) set(t); tb.Text = TimeFmt.Fmt(get()); }
            tb.KeyDown += (s, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } };
            tb.LostKeyboardFocus += (s, e) => Commit();
            return tb;
        }
        _subTbS = TimeBox(() => c.Start, t => { if (t < c.End - 0.05) { PushUndo(Loc.T("subs.undo.start")); c.Start = t; SubTimesEdited(i); } });
        _subTbE = TimeBox(() => c.End, t => { if (t > c.Start + 0.05) { PushUndo(Loc.T("subs.undo.end")); c.End = t; SubTimesEdited(i); } });
        var sp1 = new StackPanel(); sp1.Children.Add(Lbl(Loc.T("subs.start"))); sp1.Children.Add(_subTbS);
        var sp2 = new StackPanel(); sp2.Children.Add(Lbl(Loc.T("subs.end"))); sp2.Children.Add(_subTbE);
        Grid.SetColumn(sp2, 2);
        g.Children.Add(sp1); g.Children.Add(sp2);
        _subEditor.Children.Add(g);

        var bt = new WrapPanel();
        Button B(string text, string tip, Action a)
        {
            var b = new Button { Content = text, ToolTip = tip, Height = 28, FontSize = Fs(11.5), Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(0, 0, 6, 6) };
            b.Click += (s, e) => a();
            return b;
        }
        double Now() => _pos - _subOffset;
        bt.Children.Add(B(Loc.T("subs.start_now"), Loc.T("subs.start_now_tip"), () => { if (Now() < c.End - 0.05) { PushUndo(Loc.T("subs.undo.start")); c.Start = Now(); SubTimesEdited(i); } }));
        bt.Children.Add(B(Loc.T("subs.end_now"), Loc.T("subs.end_now_tip"), () => { if (Now() > c.Start + 0.05) { PushUndo(Loc.T("subs.undo.end")); c.End = Now(); SubTimesEdited(i); } }));
        bt.Children.Add(B(Loc.T("subs.insert_after"), Loc.T("subs.insert_after_tip"), () => InsertSub(c.End + 0.05)));
        var del = B(Loc.T("common.delete"), Loc.T("subs.delete_line_tip"), () => DeleteSub(i));
        del.Foreground = (Brush)FindResource("Danger");
        bt.Children.Add(del);
        _subEditor.Children.Add(bt);
    }

    void SubTimesEdited(int i)
    {
        if (i < 0 || i >= _subs.Count) return;
        if (_subTbS != null && _subList?.SelectedIndex == i && !SubEditing) { _subTbS.Text = TimeFmt.Fmt(_subs[i].Start); _subTbE.Text = TimeFmt.Fmt(_subs[i].End); }
        TL.Subs = _subs.ToList(); TL.Refresh();
        _subShownKey = null; UpdateSubs();
    }

    void AddSubAtNow() => InsertSub(_loaded ? _pos - _subOffset : 0);

    void InsertSub(double at)
    {
        at = Math.Max(0, at);
        PushUndo(Loc.T("subs.undo.line_added"));
        var c = new SubCue { Start = at, End = at + 2, Text = Loc.T("subs.new_line_text") };
        int idx = 0;
        while (idx < _subs.Count && _subs[idx].Start <= at) idx++;
        bool first = _subs.Count == 0;
        _subs.Insert(idx, c);
        if (first) { BuildSubTab(); ShowLibrary("subs"); }
        else BuildSubTab();
        SyncSubTimeline();
        SelectSub(idx, false);
        _subTb?.Focus(); _subTb?.SelectAll();
    }

    void DeleteSub(int i)
    {
        if (i < 0 || i >= _subs.Count) return;
        PushUndo(Loc.F("subs.undo.line_deleted", i + 1));
        _subs.RemoveAt(i);
        if (_subs.Count == 0) { ClearSubs(); return; }
        BuildSubTab();
        SyncSubTimeline();
        SelectSub(Math.Min(i, _subs.Count - 1), false);
    }

    /// While playing, follow the current line in the list
    void SubFollow(bool force = false)
    {
        if (_subList == null || _libTab != "subs" || SubEditing) return;
        if (!_playing && !force) return;
        if (_selKind is SelKind.Seg or SelKind.Layer or SelKind.Music) return;   // UI2: don't steal the clip / layer / music selection (right panel) while playing
        double p = _pos - _subOffset;
        int cur = -1;
        for (int i = 0; i < _subs.Count; i++) if (_subs[i].Start <= p && p < _subs[i].End) { cur = i; break; }
        if (cur >= 0 && cur != _subList.SelectedIndex)
        {
            _subNoBring = true;
            SelectSub(cur, false);
            Dispatcher.BeginInvoke(() => _subNoBring = false, DispatcherPriority.ContextIdle);
        }
    }

    // ================================================================ preview
    void UpdateSubs()
    {
        if (_subVis == null) return;
        if (_subVis.Width != OW || _subVis.Height != OH) { _subVis.Width = OW; _subVis.Height = OH; _subShownKey = null; }
        string text = ""; bool it = false;
        if (_subs.Count > 0)
        {
            double p = _pos - _subOffset;
            var act = new List<SubCue>();
            foreach (var c in _subs) if (c.Start <= p && p < c.End) act.Add(c);
            if (act.Count > 0) { text = string.Join("\n", act.Select(c => c.Text)); it = act.All(c => c.Italic); }
        }
        string key = (it ? "i" : "n") + (_subBurn ? "1" : "0") + text;
        if (key == _subShownKey) return;
        _subShownKey = key;
        _subVis.Text = text; _subVis.Italic = it;
        _subVis.Opacity = _subBurn ? 1 : 0.5;
        _subVis.InvalidateVisual();
        if (_playing) SubFollow();
    }

    // ================================================================ export
    bool BurnSubs(ExportOpts eo) => _subBurn && _subs.Count > 0 && eo.Format != "mp3" && _info?.HasVideo == true;

    /// Draws the subtitle images on a separate STA thread (so the UI doesn't freeze). segs / tot: a window of the edit (EditState.Window;
    /// frame capture, output preview): subtitles are in source time, so they land on the right moment with the window's parts automatically.
    Task<(string list, int y)> RenderSubsForExport(string dir, Action<double> prog, List<Seg> segsOverride = null, double totOverride = -1)
    {
        var cues = _subs.Select(c => c.Clone()).ToList();
        var st = _subStyle.Clone();
        var segs = SegOps.Clone(segsOverride ?? _segs);
        var g = _g;
        double off = _subOffset, tot = totOverride > 0 ? totOverride : OutTotal;
        int W = (int)Math.Round(OW), H = (int)Math.Round(OH);
        var tcs = new TaskCompletionSource<(string, int)>();
        DrawOnThread(() =>
        {
            try { var l = SubIO.RenderForExport(cues, off, st, segs, g, tot, W, H, dir, out int y, prog); tcs.SetResult((l, y)); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }
}

/// Two equal columns. In narrow places (library, narrow panel) the two buttons stack vertically so their text isn't clipped.
class UniformGrid2
{
    public readonly Grid Grid = new();
    const double StackBelow = 250;   // if it can't be measured
    FrameworkElement _a, _b;
    Thickness _ma, _mb;
    bool _stacked;
    public UniformGrid2()
    {
        Grid.ColumnDefinitions.Add(new ColumnDefinition()); Grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SizeChanged += (s, e) => { if (e.WidthChanged) Restack(e.NewSize.Width); };
    }
    public void Add(UIElement a, UIElement b)
    {
        Grid.SetColumn(b, 1); Grid.Children.Add(a); Grid.Children.Add(b);
        _a = a as FrameworkElement; _b = b as FrameworkElement;
        if (_a != null) _ma = _a.Margin;
        if (_b != null) _mb = _b.Margin;
    }
    void Restack(double w)
    {
        if (_a == null || _b == null) return;
        // stack if they don't fit: width needed for both buttons (widest × 2)
        double need = StackBelow;
        try
        {
            var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
            _a.Measure(inf); _b.Measure(inf);
            need = 2 * Math.Max(_a.DesiredSize.Width - _a.Margin.Left - _a.Margin.Right, _b.DesiredSize.Width - _b.Margin.Left - _b.Margin.Right) + 8;
        }
        catch { }
        bool st = w > 0 && w < need;
        if (st == _stacked) return;
        _stacked = st;
        if (st)
        {
            Grid.ColumnDefinitions[1].Width = new GridLength(0);
            if (Grid.RowDefinitions.Count == 0) { Grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); Grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); }
            Grid.SetColumn(_b, 0); Grid.SetRow(_b, 1);
            _a.Margin = new Thickness(0, _ma.Top, 0, 6); _b.Margin = new Thickness(0, 0, 0, _mb.Bottom);
        }
        else
        {
            Grid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(_b, 1); Grid.SetRow(_b, 0);
            Grid.RowDefinitions.Clear();
            _a.Margin = _ma; _b.Margin = _mb;
        }
    }
}
