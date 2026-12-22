using System.IO;
using Avalonia;
using Avalonia.Controls;
using AInput = Avalonia.Input;

namespace VideoEditor;

/// <summary>What the main window does differently on a Mac: window buttons, title bar, menu bar, files opened from Finder.</summary>
public partial class MainWindow
{
    void InitMac()
    {
        CompositionTarget.Busy = () => _playing || _srcPlayer?.Playing == true;
        // the Mac's own buttons (close, minimise, zoom) are at the top left
        BtnMin.IsVisible = BtnMax.IsVisible = BtnClose.IsVisible = false;
        void Title() => TitleLeft.Margin = new Thickness(WindowState != WindowState.FullScreen ? 92 : 16, 0, 0, 0);
        StateChanged += (_, _) => { Title(); PlaceButtons(); DispatcherTimer.RunOnce(PlaceButtons, TimeSpan.FromSeconds(1.2)); };   // again after the full-screen animation
        Title();
        SizeChanged += (_, _) => PlaceButtons(); Activated += (_, _) => PlaceButtons(); Deactivated += (_, _) => PlaceButtons(); Opened += (_, _) => PlaceButtons();
        TitleBar.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || FindParent<Button>(e.Source as AvaloniaObject) != null) return;
            if (e.ClickCount == 2) MenuZoom();
            else BeginMoveDrag(e);
        };
        // tools that aren't in the Mac package: nothing to choose, so nothing to see
        if (!FF.HasEsrgan && !FF.HasRife)
        {
            for (var p = CbUpscale.Parent; p != null; p = p.Parent) if (p is Border card) { card.IsVisible = false; break; }
            CbUpscale.SelectionChanged += (_, _) => { if (CbUpscale.SelectedIndex > 0) CbUpscale.SelectedIndex = 0; };
            CbInterp.SelectionChanged += (_, _) => { if (CbInterp.SelectedIndex > 0) CbInterp.SelectedIndex = 0; };
        }
        MacFF.Warmup();
#if SELF_TESTS
        if (App.MacTest is { } dir) { Width = 1440; Height = 900; Loaded += (_, _) => _ = MacUiTest(dir); }
#endif
        // takes the keyboard when a box gives it up: without it the box would get it back as soon as a menu closes
        var none = new Border { Focusable = true, Width = 0, Height = 0, IsHitTestVisible = false, FocusAdorner = null };
        AInput.KeyboardNavigation.SetIsTabStop(none, false);
        Root.Children.Add(none); Keyboard.Nothing = none;
    }

    /// <summary>The system's window buttons in line with the logo (from Creaps Hub, tried on a real Mac there).</summary>
    void PlaceButtons()
    {
        if (!OperatingSystem.IsMacOS()) return;
        void Now() { if (IsVisible && WindowState != WindowState.FullScreen && TryGetPlatformHandle() is { HandleDescriptor: "NSWindow" } h) MacNative.CenterWindowButtons(h.Handle, ExtendClientAreaTitleBarHeightHint, 20); }
        try { Now(); Avalonia.Threading.Dispatcher.UIThread.Post(Now, Avalonia.Threading.DispatcherPriority.Background); }   // once more after macOS has laid out its part
        catch (Exception e) { App.LogError(e); }
    }

    internal void MenuZoom() { if (WindowState != WindowState.FullScreen) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; }

    /// <summary>What the main button of the question does can't be undone: it is red, and Return doesn't press it.</summary>
    void DialogKind(bool noUndo)
    {
        _dlgNoReturn = noUndo;
        if (noUndo) DlgOk.Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#D93A4C")); else DlgOk.ClearValue(BackgroundProperty);
    }
    bool _dlgNoReturn;

    bool _startFileSeen;
    /// <summary>A file from Finder (double click, dropped on the Dock icon).</summary>
    public void OpenFromFinder(IEnumerable<string> files)
    {
        var l = files.Where(File.Exists).ToArray();
        // a file given on the command line: macOS reports it as well, but the window has already opened it
        if (!_startFileSeen && Environment.GetCommandLineArgs() is { Length: > 1 } a && l.Length == 1 && File.Exists(a[1]) && Path.GetFullPath(a[1]) == Path.GetFullPath(l[0])) { _startFileSeen = true; return; }
        if (l.Length == 0) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        DropFilesOnWindow(l);
    }

    public void ShowProblem(string title, string text) => _ = Ask(title, text, Loc.T("common.ok"), null);
    public void Say(string text) => Toast(text);

    /// <summary>An update is ready: ask, then close as always (unsaved changes are asked about).</summary>
    public async Task CloseForUpdate(string version)
    {
        if (_exCts != null || !await Ask(Loc.F("mac.update.ready", version), Loc.T("mac.update.ready_text"), Loc.T("settings.restart.now"), Loc.T("settings.restart.later"))) { Toast(Loc.T("mac.update.at_quit")); return; }
        Updates.Reopen = true;
        Close();   // if the question about unsaved changes is cancelled, Reopen is taken back (Project.cs)
    }

    /// <summary>At the start after an update that did not arrive.</summary>
    public async Task UpdateFailed(string version)
    {
        if (await Ask(Loc.T("mac.update.failed"), Loc.F("mac.update.failed_text", version), Loc.T("mac.update.open_page"), Loc.T("common.cancel"))) MacNative.Open(Updates.Page);
    }
    /// <summary>The project that is open again after a restart.</summary>
    internal string ProjectPath => _projPath;

    /// <summary>An entry of the menu bar does the same as its shortcut.</summary>
    internal void MenuAction(string act)
    {
        if (DialogOverlay.IsVisible || ExportOverlay.IsVisible) return;
        // while typing, the Edit menu belongs to the text
        if (Keyboard.FocusedElement is TextBox t)
            switch (act)
            {
                case "undo": t.Undo(); return;
                case "redo": t.Redo(); return;
                case "cut": t.Cut(); return;
                case "copy": t.Copy(); return;
                case "paste": t.Paste(); return;
                case "selectAll": t.SelectAll(); return;
                case "delete": if (t.SelectionStart != t.SelectionEnd) t.SelectedText = ""; return;
                case "duplicate": case "split": case "crop": return;
            }
        if (act == "cut") return;   // clips are copied or deleted; "cut" is for texts
        Keyboard.ClearFocus();
        Keyboard.Note(0);
        _menuAct = act;   // OnKey takes this instead of looking the key up: also works when the shortcut was removed in Settings
        try { RaiseEvent(new AInput.KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.None, Source = this }); } finally { _menuAct = null; }
    }
    string _menuAct;

    /// <summary>⌘W: closes what lies on top, otherwise the window (unsaved changes are asked about).</summary>
    internal void MenuClose()
    {
        if (DialogOverlay.IsVisible) CloseDialog(0);
        else if (ExportOverlay.IsVisible) return;   // an export is running: it has its own button
        else if (HelpOverlay.IsVisible) HelpOverlay.IsVisible = false;
        else if (ExportDlg.IsVisible || SettingsOverlay.IsVisible || GalleryOverlay.IsVisible) RaiseEvent(new AInput.KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Escape, Source = this });
        else Close();
    }
    internal bool RecordsKey => _capBtn != null && SettingsOverlay.IsVisible;
    internal void RecordKey(AInput.KeyGesture g) { Keyboard.Note(g.KeyModifiers); OnKey(this, new AInput.KeyEventArgs { RoutedEvent = KeyDownEvent, Key = g.Key, KeyModifiers = g.KeyModifiers, Source = this }); Keyboard.Note(0); }
    internal void MenuUpdates() => _ = Updates.ManualCheck(Toast);
    internal void MenuHelp() => HelpOverlay.Visibility = Visibility.Visible;
}

/// <summary>
/// The menu bar at the top of the screen. An entry whose shortcut has ⌘ gets it as its Gesture, so macOS shows it in its own column and presses it. The
/// window handles the same keys (also for a Mac where the key doesn't reach the menu): FirstTime sees to it that each press counts once.
/// Shortcuts without ⌘ (S, Space, Delete…) are not put in the menu: macOS would take these keys away from the text fields.
/// </summary>
public static class MacMenu
{
    static readonly AInput.KeyModifiers Cmd = OperatingSystem.IsMacOS() ? AInput.KeyModifiers.Meta : AInput.KeyModifiers.Control;

    // ---------------------------------------------------------------- each key once
    static (AInput.Key, AInput.KeyModifiers) _last; static bool _byMenu; static double _event;
    /// <summary>When macOS recorded the key press being handled: the same both times it arrives, different for every other press. 0 = unknown.</summary>
    internal static Func<double> EventTime = MacNative.EventTime;
    static bool Done((AInput.Key, AInput.KeyModifiers) k, bool menu) => _last == k && _byMenu != menu && _event != 0 && _event == EventTime();
    static bool Mine((AInput.Key, AInput.KeyModifiers) k, bool menu)
    {
        if (Done(k, menu)) return false;
        _last = k; _byMenu = menu; _event = EventTime(); return true;
    }
    static readonly List<(NativeMenuItem item, string id)> Items = new();

    /// <summary>Asked by the window for every key before anything acts on it: false if the menu has just handled this very press.</summary>
    static bool FirstTime(MainWindow w, AInput.KeyEventArgs e)
    {
        var k = (e.Key, e.KeyModifiers);
        if (!Items.Any(i => i.item.Gesture is { } g && g.Key == k.Key && g.KeyModifiers == k.KeyModifiers)) return true;
        // a text field acts only on its own keys; the others are still the menu's
        if (Keyboard.FocusedElement is TextBox && !(e.KeyModifiers == Cmd && e.Key is AInput.Key.X or AInput.Key.C or AInput.Key.V or AInput.Key.A or AInput.Key.Z)) return !Done(k, false);
        return Mine(k, false);
    }

    // ---------------------------------------------------------------- entries
    static NativeMenuItem Item(string text, AInput.KeyGesture key, Action<MainWindow> act)
    {
        var i = new NativeMenuItem(text) { Gesture = key };
        i.Click += (_, _) =>
        {
            if (System.Windows.Window.Main is not MainWindow w || i.Gesture is { } g && !Mine((g.Key, g.KeyModifiers), true)) return;
            if (w.RecordsKey && i.Gesture is { } r) w.RecordKey(r); else act(w);   // Settings is waiting for a new shortcut: this is it
        };
        return i;
    }
    static NativeMenuItem Command(string id, string text, Action<MainWindow> act = null)
    {
        var i = Item(text, null, act ?? (w => w.MenuAction(id)));
        Items.Add((i, id)); return i;
    }
    static NativeMenuItem K(string id, bool dots = false) => Command(id, Title(KeyMap.Actions.First(a => a.Id == id).Name.Split(" (")[0].TrimEnd('…')) + (dots ? "…" : ""));
    /// <summary>Menu entries start every word with a capital letter on a Mac: "Save Project As…", "Projeyi Farklı Kaydet…".</summary>
    static string Title(string s)
    {
        var c = System.Globalization.CultureInfo.GetCultureInfo(Loc.IsTr ? "tr-TR" : "en-US");
        return string.Join(' ', s.Split(' ').Select((t, n) => t.Length == 0 || n > 0 && t is "as" or "to" or "in" or "the" or "at" or "of" ? t : c.TextInfo.ToUpper(t[0]) + t[1..]));
    }
    static NativeMenuItem Fixed(string text, AInput.Key key, Action<MainWindow> act) { var i = Item(text, new AInput.KeyGesture(key, Cmd), act); Items.Add((i, null)); return i; }

    /// <summary>The shortcuts as they are now (they can be changed in Settings). A key that two entries have belongs to the first one.</summary>
    public static void Keys()
    {
        var used = new HashSet<(AInput.Key, AInput.KeyModifiers)>(Items.Where(i => i.id == null).Select(i => (i.item.Gesture.Key, i.item.Gesture.KeyModifiers)));
        foreach (var (item, id) in Items)
        {
            if (id == null) continue;
            AInput.KeyGesture g = null;
            foreach (var key in id == "redo" ? new[] { "redo2", "redo" } : [id])   // ⇧⌘Z is the Mac's own
                if (g == null && (id == "cut" ? "Ctrl+X" : KeyMap.Get(key)) is var s && KeyMap.TryParse(s, out var k, out var m) && m.HasFlag(ModifierKeys.Control))
                {
                    var mods = Cmd | (m.HasFlag(ModifierKeys.Shift) ? AInput.KeyModifiers.Shift : 0) | (m.HasFlag(ModifierKeys.Alt) ? AInput.KeyModifiers.Alt : 0);
                    if (used.Add(((AInput.Key)k, mods))) g = new AInput.KeyGesture((AInput.Key)k, mods);
                }
            item.Gesture = g;
        }
    }

    // ---------------------------------------------------------------- the app's own menu
    /// <summary>Set in App.Initialize: later macOS would show Avalonia's.</summary>
    public static void App(Application app)
    {
        Items.Clear();
        NativeMenu.SetMenu(app, new NativeMenu
        {
            Item(Loc.T("mac.menu.about"), null, _ => MacNative.ShowAbout()), new NativeMenuItemSeparator(),
            Command("settings", Loc.T("mac.menu.settings")), Item(Loc.T("mac.menu.updates"), null, w => w.MenuUpdates()),
        });
    }

    /// <summary>Avalonia adds Services, Hide, Hide Others, Show All and Quit to the same menu, always in English: named like the rest here.</summary>
    public static void Translate(Application app)
    {
        foreach (var i in NativeMenu.GetMenu(app).Items.OfType<NativeMenuItem>())
        {
            string key = i.Header switch { "Services" => "services", "Hide Others" => "hide_others", "Show All" => "show_all", "Quit" or "Quit Cutline" => "quit", "Hide Cutline" => "hide", _ => null };
            if (key == null) continue;
            if (key == "hide_others") i.Gesture = new AInput.KeyGesture(AInput.Key.H, AInput.KeyModifiers.Meta | AInput.KeyModifiers.Alt);   // Avalonia gives it ⌥⌘Q
            i.Header = Loc.T("mac.menu." + key);
        }
    }

    // ---------------------------------------------------------------- File, Edit, View, Window, Help
    public static void Install(MainWindow w)
    {
        static NativeMenuItem Sub(string key, params NativeMenuItemBase[] items) { var m = new NativeMenu(); foreach (var i in items) m.Add(i); return new NativeMenuItem(Loc.T(key)) { Menu = m }; }
        NativeMenuItemSeparator S() => new();
        NativeMenu.SetMenu(w, new NativeMenu
        {
            Sub("mac.menu.file", K("new"), K("open", true), K("openproj", true), K("import", true), S(), Fixed(Loc.T("mac.menu.close"), AInput.Key.W, x => x.MenuClose()), K("save"), K("saveas", true), S(), K("export", true), K("outprev"), K("snapshot")),
            Sub("mac.menu.edit", K("undo"), K("redo"), S(), Command("cut", Loc.T("mac.menu.cut")), K("copy"), K("paste"), K("duplicate"), K("delete"), K("selectAll"), S(), K("split"), K("crop")),
            Sub("mac.menu.view", K("media"), K("panel"), S(), K("zoomin"), K("zoomout"), K("fit"), S(), K("pvin"), K("pvout"), K("pvfit")),
            Sub("mac.menu.window", Fixed(Loc.T("mac.menu.minimize"), AInput.Key.M, x => x.WindowState = WindowState.Minimized), Item(Loc.T("mac.menu.zoom"), null, x => x.MenuZoom())),
            Sub("main.help", Item(Loc.T("main.help.title"), null, x => x.MenuHelp())),
        });
        Keys();
        w.AddHandler(AInput.InputElement.KeyDownEvent, (_, e) =>
        {
            if (!FirstTime(w, e)) { e.Handled = true; return; }
            if (e.KeyModifiers != Cmd || w.RecordsKey) return;
            if (e.Key == AInput.Key.W) { e.Handled = true; w.MenuClose(); }
            else if (e.Key == AInput.Key.M) { e.Handled = true; w.WindowState = WindowState.Minimized; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

#if SELF_TESTS
    internal static IEnumerable<NativeMenuItem> All(NativeMenu m) => m.Items.OfType<NativeMenuItem>().SelectMany(i => i.Menu == null ? [i] : new[] { i }.Concat(All(i.Menu)));
#endif
}
