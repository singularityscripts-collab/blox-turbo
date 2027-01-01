using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using BloxCode.Core;
using BloxCode.UI;

namespace BloxCode;

/// <summary>
/// Starts an app of the kit. Arguments: -install (what Blox Code passes to the file it downloaded), -uninstall [-quiet],
/// -upgrade (the updater's), -noupdate, -giveback (only <see cref="First"/>, without a window), and whatever the app
/// itself takes (<see cref="AppPages.Handle"/>).
/// </summary>
public partial class App : Application
{
    public static readonly HttpClient Http = CreateHttpClient();
    private static Mutex? _only;
    private bool _reporting;

    /// <summary>What the app does before looking for updates: undoing what a crash left behind can't wait for the internet.</summary>
    public static Action? First { get; set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Logger.Error("App", args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString()));
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Logger.Error("App::Task", args.Exception);
            args.SetObserved();
        };
        try
        {
            foreach (string folder in new[] { Paths.Base, Paths.Config, Paths.StateDir, Paths.Logs })
                Directory.CreateDirectory(folder);
            Logger.Initialize();
            Logger.Info("App", $"{AppInfo.Name} {Updater.Current} - {string.Join(' ', e.Args)}");
            await StartAsync(e.Args);
        }
        catch (Exception ex)
        {
            Logger.Error("App::OnStartup", ex);
            MessageDialog.Show(null, L.F($"{AppInfo.Name} couldn't start"), $"{ex.Message}\n\nLog: {Logger.FilePath}");
            Shutdown(1);
        }
    }

    private async Task StartAsync(string[] args)
    {
        bool Has(string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);
        var rest = args.Where(a => !a.Equals("-upgrade", StringComparison.OrdinalIgnoreCase) && !a.Equals("-install", StringComparison.OrdinalIgnoreCase)).ToArray();

        Store.Load();
        L.Use(Store.Settings.Language);
        ThemeManager.Apply(Store.Settings.Theme);
        ThemeManager.FollowSystemTheme();
        Updater.AfterUpgrade = Installer.RefreshAfterUpgrade;
        AppPages.Prepare();

        if (Has("-upgrade"))
        {
            if (!Updater.ApplyUpgrade(rest))
            {
                MessageDialog.Show(null, L.T("Update didn't finish"), L.T("The version you had goes on working. It tries again next time."));
                Updater.RunInstalled(rest);
            }
            Shutdown();
            return;
        }
        if (Has("-uninstall"))
        {
            if (Has("-quiet") || MessageDialog.Ask(null, L.F($"Uninstall {AppInfo.Name}?"), AppPages.UninstallWarning, L.T("Uninstall"), L.T("Cancel"), danger: true))
                Installer.Uninstall();
            Shutdown();
            return;
        }
        if (Has("-install"))
        {
            Installer.Install(desktopShortcut: false);
            // The installed copy carries on, so this one can be deleted.
            if (Updater.RunInstalled(rest))
            {
                Shutdown();
                return;
            }
        }

        Updater.CleanupUpdatesFolder();
        Updater.NoteInstalledVersion();

        _only = new Mutex(true, $"{AppInfo.Id}-{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Paths.Config.ToLowerInvariant())))[..12]}", out bool first);
        bool quiet = Has("-giveback");
        if (!first && (quiet || FocusOther() || !Freed(_only)))
        {
            if (!quiet)
                FocusOther();   // It was only starting: by now it may have its window.
            Shutdown();
            return;
        }
        if (!first)
        {
            // What was read at the start is from before the other copy's last changes: written back, it would undo them.
            Store.Load();
            AppPages.Prepare();
        }

        First?.Invoke();
        if (quiet)
        {
            Shutdown();
            return;
        }

        if (!Has("-noupdate") && Store.Settings.AutoUpdate && Paths.IsRunningInstalled && Updater.IsConfigured)
        {
            try
            {
                if (await Updater.CheckAsync(Http, TimeSpan.FromSeconds(4), CancellationToken.None) is { } update
                    && await UpdateWindow.RunAsync(null, update, rest))
                {
                    Shutdown();
                    return;
                }
            }
            catch (Exception ex) { Logger.Warn("App::Update", ex.Message); }   // No internet: it opens all the same.
        }

        if (!AppPages.Handle(args))
        {
            Shutdown();
            return;
        }
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    /// <summary>Brings the copy that is already open to the front, whatever its file is called: a browser may have named this one "(1)".</summary>
    /// <returns>False when it has no window: it is closing, or only came to give something back.</returns>
    private static bool FocusOther()
    {
        // By the title, the front ones first: the app's own questions have it too, and come before the window behind them.
        for (var window = IntPtr.Zero; (window = FindWindowEx(IntPtr.Zero, window, null, AppInfo.Name)) != IntPtr.Zero; )
        {
            _ = GetWindowThreadProcessId(window, out int owner);
            if (owner == Environment.ProcessId || !IsWindowVisible(window) || !IsThisApp(owner))
                continue;
            if (IsIconic(window))
                ShowWindow(window, 9);   // SW_RESTORE; one that fills the screen stays so.
            SetForegroundWindow(window);
            return true;
        }
        return false;
    }

    /// <summary>The other copy ended, and this one goes on in its place.</summary>
    private static bool Freed(Mutex only)
    {
        try { return only.WaitOne(TimeSpan.FromSeconds(6)); }
        catch (AbandonedMutexException) { return true; }   // It ended without saying so: it is ours all the same.
    }

    /// <summary>A folder or a page may have the same title.</summary>
    private static bool IsThisApp(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return process.MainModule?.FileVersionInfo.ProductName == AppInfo.Name;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(10) }) { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppInfo.Id}/{Updater.Current}");
        return http;
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Logger.Error("App::OnUnhandledException", e.Exception);
        e.Handled = true;
        if (_reporting)
            return;   // The message itself failed.
        _reporting = true;
        try { MessageDialog.Show(null, L.T("Something went wrong"), $"{e.Exception.Message}\n\nLog: {Logger.FilePath}"); }
        catch (Exception ex) { Logger.Error("App::OnUnhandledException", ex); }
        finally { _reporting = false; }
        if (!Windows.OfType<Window>().Any(w => w.IsVisible))
            Shutdown(1);
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? kind, string title);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int how);
}
