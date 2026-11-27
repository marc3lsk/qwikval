using System.Windows;
using System.Windows.Interop;
using QwikVal.Core;
using QwikVal.Native;
using QwikVal.UI;

namespace QwikVal;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        switch (args.FirstOrDefault())
        {
            case "--install":
                Installer.RunCli(false);
                return 0;
            case "--uninstall":
                Installer.RunCli(true);
                return 0;
        }
        // qwikval_<ver>_x64_setup.exe double-clicked: run the setup wizard.
        if (Installer.IsSetupExe(args))
        {
            Installer.RunSetupWizard();
            return 0;
        }

        // One instance per user: a second start just shows the running window.
        if (SingleInstance.AnotherIsRunning()) return 0;
        // --background: start hidden in the tray (used by autostart).
        bool background = args.Contains("--background");

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // A tray app must not vanish silently: log unexpected errors, keep running.
        app.DispatcherUnhandledException += (_, e) =>
        {
            LogError(e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogError(e.ExceptionObject as Exception);
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/qwikval;component/UI/Styles.xaml"),
        });
        var store = Store.Load();
        Theme.Apply(store.Theme);

        var main = new MainWindow(store);
        // Create the native window now (hotkeys, tray, clipboard listener) without showing it.
        new WindowInteropHelper(main).EnsureHandle();
        if (!background) main.ShowMain();
        return app.Run();
    }

    private static void LogError(Exception? e)
    {
        try
        {
            Directory.CreateDirectory(Store.DataDir());
            File.AppendAllText(Path.Combine(Store.DataDir(), "crash.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {e}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }
}
