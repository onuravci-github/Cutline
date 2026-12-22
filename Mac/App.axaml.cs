using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace VideoEditor;

public partial class App : Application
{
    static string _lastErr;
    static DateTime _lastErrAt;

    static string Arg(string name) => Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith(name))?[name.Length..].Trim('"');
#if LOCAL_TESTS || SELF_TESTS
    /// <summary>Tests without a window, the same as on Windows: --ui-test=scenario[,…] and --ui-shot=folder (Tests\).</summary>
    public static string UiTest => Arg("--ui-test=");
    public static string MacTest => Arg("--mactest=");
    public static string MacTestPart => Arg("--mactest-part=");
    public static string ShotDir => MacTest ?? (Arg("--ui-shot=") is { Length: > 0 } d ? d : UiTest != null ? Path.Combine(Path.GetTempPath(), "Cutline", "ui-test") : null);
#else
    public static string UiTest => null;
    public static string ShotDir => null;
#endif

    public override void Initialize()
    {
        // WPF's default: an element is scaled and turned around its top left corner
        Visual.RenderTransformOriginProperty.OverrideDefaultValue<Control>(RelativePoint.TopLeft);
        AvaloniaXamlLoader.Load(this);
        Mouse.Install();
        MacMenu.App(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
        {
            Dispatcher.UIThread.UnhandledException += (_, e) => { e.Handled = true; Unexpected(e.Exception); };
            TaskScheduler.UnobservedTaskException += (_, e) => { LogError(e.Exception); e.SetObserved(); };
            AppSettings.Cur.ApplyTheme(Resources);
            var w = new MainWindow();
            life.MainWindow = w;
            life.ShutdownMode = ShutdownMode.OnMainWindowClose;
            MacMenu.Install(w);
            Dispatcher.UIThread.Post(() => MacMenu.Translate(this));   // Avalonia has added its own entries by now
            life.Exit += (_, _) => Updates.AtExit();
            // projects and videos opened from Finder
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime act)
                act.Activated += (_, e) =>
                {
                    if (e is FileActivatedEventArgs f) w.OpenFromFinder(f.Files.Select(x => Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(x)).Where(x => x != null));
                    else if (e.Kind == ActivationKind.Reopen && w.WindowState == WindowState.Minimized) { w.WindowState = WindowState.Normal; w.Activate(); }
                };
        }
        base.OnFrameworkInitializationCompleted();
    }

    static void Unexpected(Exception ex)
    {
        LogError(ex);
        if (ShotDir is { } shot)
        {
            try { Directory.CreateDirectory(shot); File.AppendAllText(Path.Combine(shot, "unexpected_error.txt"), DateTime.Now.ToString("HH:mm:ss ") + ex + "\n\n"); } catch { }
            return;
        }
        // not one dialog after the other for the same error (e.g. on every mouse move)
        var now = DateTime.UtcNow;
        if (ex.Message == _lastErr && (now - _lastErrAt).TotalSeconds < 5) return;
        _lastErr = ex.Message; _lastErrAt = now;
        Mouse.Capture(null);
        Alert(Loc.T("app.unexpected_error"), ex.Message);
    }

    public static void Alert(string title, string text) { if (System.Windows.Window.Main is MainWindow m) m.ShowProblem(title, text); }

    public static void LogError(Exception ex)
    {
        try { Directory.CreateDirectory(AppPaths.Data); File.AppendAllText(Path.Combine(AppPaths.Data, "error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n"); } catch { }
    }
}
