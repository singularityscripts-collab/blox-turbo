using BloxCode.Core;
using BloxCode.UI.Pages;

namespace BloxCode.UI;

/// <summary>What the kit asks of Blox Turbo.</summary>
public static class AppPages
{
    public static IReadOnlyList<AppPage> All { get; } = new AppPage[]
    {
        new("Home", L.K("Start"), w => new HomePage(w)),
        new("Clean", L.K("Clean"), w => new CleanPage(w)),
        new("Programs", L.K("Programs"), w => new ProgramsPage(w)),
        new("Windows", "Windows", w => new WindowsPage(w)),
        new("Space", L.K("Space"), w => new SpacePage(w)),
        new("Health", L.K("Health"), w => new HealthPage(w)),
        new("Settings", L.K("Settings"), w => new SettingsPage(w), Small: true),
    };

    public static void Prepare()
    {
        Turbo.Load();
        Installer.BeforeUninstall = Leave;
        App.First = () =>
        {
            PlayMode.Stop(reopen: false);   // Left on by a crash or a power cut.
            Power.Settle();
        };
    }

    public static bool Handle(string[] args)
    {
        bool leaving = false;
        System.Windows.Application.Current.SessionEnding += (_, _) => leaving = true;
        System.Windows.Application.Current.Exit += (_, _) => PlayMode.Stop(reopen: !leaving);
        AppDomain.CurrentDomain.UnhandledException += (_, _) => PlayMode.Stop();   // Falling, it still gives everything back.
        Microsoft.Win32.SystemEvents.PowerModeChanged += async (_, e) =>
        {
            if (e.Mode != Microsoft.Win32.PowerModes.StatusChange || Turbo.Data.PowerLater is null)
                return;
            await Task.Run(Power.Settle);
            PlayTimer.Tell();
        };
        return true;
    }

    public static void UndoEverything()
    {
        Turbo.Load();   // Another window of it may have closed just now, and given back part of it.
        PlayMode.Stop();
        Tweak.UndoAll();
        Startup.UndoAll();
    }

    private static void Leave()
    {
        UndoEverything();
        Comeback.Ask(false);   // There will be no app to start.
    }

    private static string Rest => L.T("The rest of the power setting goes back when you plug the laptop in or out.");

    /// <summary>"Everything is back", unless something still waits for the plug.</summary>
    public static string Back(string text) => Power.Waits ? text + " " + Rest : text;

    /// <summary>A switch that went back by itself: whose fault it was.</summary>
    public static void Refused(MainWindow window)
    {
        if (Turbo.Saved)
            MessageDialog.Show(window, L.T("Windows didn't allow it"), L.T("Something on this PC, like a school's or a company's rules, keeps this setting."));
        else
            MessageDialog.Show(window, L.T("Nothing was changed"), L.T("The app couldn't write down how it was before, to undo it later. Check if the disk is full and try again."));
    }

    public static string UninstallWarning => L.T("What it changed in Windows goes back to how it was, and the app and its settings are removed.");

    public static string Status() => PlayMode.IsOn ? L.T("Play mode is on.")
        : Power.Waits ? Rest
        : Turbo.Data.Originals.Count switch
        {
            0 => L.T("Nothing changed in Windows."),
            1 => L.T("1 change in Windows, which can be undone."),
            var n => L.F($"{n} changes in Windows, which can be undone."),
        };
}
