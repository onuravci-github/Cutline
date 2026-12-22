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
        void Title() => TitleLeft.Margin = new Thickness(OperatingSystem.IsMacOS() && WindowState != WindowState.FullScreen ? 84 : 14, 0, 0, 0);
        StateChanged += (_, _) => Title();
        Title();
        TitleBar.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || FindParent<Button>(e.Source as AvaloniaObject) != null) return;
            if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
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
                case "copy": t.Copy(); return;
                case "paste": t.Paste(); return;
                case "selectAll": t.SelectAll(); return;
                case "delete": if (t.SelectionStart != t.SelectionEnd) t.SelectedText = ""; return;
                case "duplicate": case "split": case "crop": return;
            }
        Keyboard.ClearFocus();
        Keyboard.Note(0);
        _menuAct = act;   // OnKey takes this instead of looking the key up: also works when the shortcut was removed in Settings
        try { RaiseEvent(new AInput.KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.None, Source = this }); } finally { _menuAct = null; }
    }
    string _menuAct;

    internal void MenuUpdates() => _ = Updates.ManualCheck(Toast);
    internal void MenuHelp() => HelpOverlay.Visibility = Visibility.Visible;
}

/// <summary>The menu bar at the top of the screen.</summary>
public static class MacMenu
{
    static NativeMenuItem I(string text, Action<MainWindow> act)
    {
        var i = new NativeMenuItem(text.TrimEnd('…'));
        i.Click += (_, _) => { if (System.Windows.Window.Main is MainWindow w) act(w); };
        return i;
    }
    // no key equivalents: the window handles the shortcuts (they can be changed in Settings), a second handler would run them twice
    static NativeMenuItem K(string id) => I(KeyMap.Actions.First(a => a.Id == id).Name.Split(" (")[0] + "\t" + KeyMap.Pretty(KeyMap.Get(id)), w => w.MenuAction(id));

    /// <summary>The app's own menu. Set in App.Initialize: later macOS would show Avalonia's.</summary>
    public static void App(Application app) =>
        NativeMenu.SetMenu(app, new NativeMenu { I(Loc.T("mac.menu.settings"), w => w.MenuAction("settings")), I(Loc.T("update.check_now"), w => w.MenuUpdates()) });

    public static void Install(MainWindow w)
    {
        NativeMenuItem Sub(string title, params NativeMenuItemBase[] items) { var m = new NativeMenu(); foreach (var i in items) m.Add(i); return new NativeMenuItem(title) { Menu = m }; }
        NativeMenuItemSeparator S() => new();
        NativeMenu.SetMenu(w, new NativeMenu
        {
            Sub(Loc.T("mac.menu.file"), K("new"), K("open"), K("openproj"), K("import"), S(), K("save"), K("saveas"), S(), K("export"), K("outprev"), K("snapshot")),
            Sub(Loc.T("mac.menu.edit"), K("undo"), K("redo"), S(), K("copy"), K("paste"), K("duplicate"), K("delete"), K("selectAll"), S(), K("split"), K("crop")),
            Sub(Loc.T("mac.menu.view"), K("media"), K("panel"), S(), K("zoomin"), K("zoomout"), K("fit"), S(), K("pvin"), K("pvout"), K("pvfit")),
            Sub(Loc.T("main.help"), I(Loc.T("main.help.title"), x => x.MenuHelp())),
        });
    }
}
