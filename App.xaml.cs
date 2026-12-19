using System.Globalization;
using System.Windows;

namespace VideoEditor;

public partial class App : Application
{
    static string _lastErr;
    static DateTime _lastErrAt;

    static string Arg(string name) => Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith(name))?[name.Length..].Trim('"');
#if LOCAL_TESTS
    /// Off-screen interaction tests: --ui-test=scenario[,scenario…] or all (Tests\UiInteractionTests.cs)
    public static string UiTest => Arg("--ui-test=");
    /// Off-screen mode (window invisible, no dialogs): --ui-shot=folder; if --ui-test is given without a folder, %TEMP%\Cutline\ui-test
    public static string ShotDir => Arg("--ui-shot=") is { Length: > 0 } d ? d
        : UiTest != null ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Cutline", "ui-test") : null;
#else
    public static string UiTest => null;
    public static string ShotDir => null;
#endif

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appID);

    public App()
    {
        // language before anything else: display names in the tables are filled in the selected language on first access (the app restarts on a language change)
        Loc.Init(AppSettings.Cur.Language);
        try { SetCurrentProcessExplicitAppUserModelID(AppPaths.AppId); } catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // numbers always go to ffmpeg with a decimal point
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;

        DispatcherUnhandledException += (s, ex) =>
        {
            ex.Handled = true;
            // in off-screen shot / test mode (--ui-shot) no dialog opens: the error is written to the folder (no visible window)
            var shot = ShotDir;
            if (shot != null)
            {
                try { System.IO.Directory.CreateDirectory(shot); System.IO.File.AppendAllText(System.IO.Path.Combine(shot, "unexpected_error.txt"), DateTime.Now.ToString("HH:mm:ss ") + ex.Exception + "\n\n"); } catch { }
                return;
            }
            // don't flood dialogs for the same repeated error (e.g. on every mouse move)
            var now = DateTime.UtcNow;
            if (ex.Exception.Message == _lastErr && (now - _lastErrAt).TotalSeconds < 5) return;
            _lastErr = ex.Exception.Message; _lastErrAt = now;
            System.Windows.Input.Mouse.Capture(null);   // don't let a half-finished drag keep the mouse captured
            MessageBox.Show(ex.Exception.Message, Loc.T("app.unexpected_error"), MessageBoxButton.OK, MessageBoxImage.Warning);
            _lastErrAt = DateTime.UtcNow;
        };
        // theme and accent color: before the window is created (StaticResource picks up the new brushes)
        AppSettings.Cur.ApplyTheme(Resources);
        base.OnStartup(e);
    }
}
