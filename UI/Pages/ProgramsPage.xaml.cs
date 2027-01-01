using System.Windows;
using System.Windows.Controls;
using BloxCode.Core;

namespace BloxCode.UI.Pages;

public partial class ProgramsPage : UserControl
{
    private readonly MainWindow _window;

    public ProgramsPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        Localizer.Apply(this);
        Loaded += async (_, _) =>
        {
            await ShowStartupAsync();
            await LookAsync();
        };
    }

    private async Task ShowStartupAsync()
    {
        List<StartupItem> items;
        try { items = await Task.Run(Startup.List); }   // It reads each program's file for its name.
        catch (Exception ex)
        {
            Logger.Error("ProgramsPage::Startup", ex);
            items = new();
        }
        using var rows = Motion.Remake(StartupList);
        StartupList.Children.Clear();
        foreach (var item in items)
        {
            if (item.Approval is null)
                StartupList.Children.Add(Ui.Line(item.Name, item.IsOn ? L.T("Opens for everyone on this PC: only Windows' settings change it.") : L.T("Switched off in Windows' settings."),
                    Ui.Button(L.T("Open settings"), "Button.Ghost", () => UI.Shell.Open("ms-settings:startupapps", _window), L.F($"Open settings: {item.Name}"))));
            else
                StartupList.Children.Add(Ui.Line(item.Name, Startup.FileOf(item.Command) ?? item.Command, Ui.Toggle(item.IsOn, L.F($"{item.Name} opens with Windows"), on =>
                {
                    bool done = Startup.Set(item, on);
                    if (!done)
                        AppPages.Refused(_window);
                    _window.RefreshStatus();
                    return done;
                })));
        }
        if (items.Count == 0)
            StartupList.Children.Add(Ui.Note(L.T("Nothing opens with Windows.")));
        StartupList.Children.Add(Ui.Button(L.T("See all in Windows' settings"), "Button.Ghost", () => UI.Shell.Open("ms-settings:startupapps", _window)));
        ((FrameworkElement)StartupList.Children[^1]).HorizontalAlignment = HorizontalAlignment.Left;
        ((FrameworkElement)StartupList.Children[^1]).Margin = new Thickness(-16, 4, 0, 0);
    }

    private async Task LookAsync()
    {
        RefreshButton.IsEnabled = false;
        try
        {
            var programs = await Programs.OpenAsync(TimeSpan.FromSeconds(1.5));
            using var rows = Motion.Remake(NowList);
            NowList.Children.Clear();
            foreach (var program in programs.Where(p => p.Memory > 60L << 20 || p.Cpu > 0.02).Take(14))
                NowList.Children.Add(Ui.Line(program.Name, L.F($"{Ui.Size(program.Memory)} of memory, {program.Cpu * 100:0}% of the processor"),
                    Ui.Button(L.T("Close"), "Button.Secondary", async () => await CloseAsync(program), L.F($"Close {program.Name}"))));
            NowSection.Description = L.T("Windows and the antivirus aren't on the list.");
        }
        catch (Exception ex)
        {
            Logger.Error("ProgramsPage::Look", ex);
            NowSection.Description = L.T("Windows didn't answer. Try again.");
        }
        finally { RefreshButton.IsEnabled = true; }
    }

    private async Task CloseAsync(OpenProgram program)
    {
        if (program.HasWindow && !MessageDialog.Ask(_window, L.F($"Close {program.Name}?"), L.T("Save what you were doing in it first."), L.T("Close"), L.T("Cancel")))
            return;
        NowList.IsEnabled = RefreshButton.IsEnabled = false;   // One at a time.
        try
        {
            if (program.HasWindow)
            {
                NowSection.Description = L.F($"Closing {program.Name}…");
                if (await Task.Run(() => Programs.CloseAsync(program, TimeSpan.FromSeconds(6))))
                    return;
            }
            // It may be asking whether to save, live by the clock, or be stuck.
            bool end = program.HasWindow
                ? MessageDialog.Ask(_window, L.F($"{program.Name} is still open"), L.T("It may be asking you something: look at its window first. Ending it now loses what wasn't saved."), L.T("End it"), L.T("Leave it"), danger: true)
                : MessageDialog.Ask(_window, L.F($"End {program.Name}?"), L.T("It works without a window, so it can't be asked to close. Ending it loses what wasn't saved, and what depends on it stops until you open it again."), L.T("End it"), L.T("Leave it"), danger: true);
            if (end && !await Task.Run(() => Programs.End(program)))
                MessageDialog.Show(_window, L.T("Windows didn't allow it"), L.F($"{program.Name} may be running as administrator."));
        }
        catch (Exception ex) { Logger.Error("ProgramsPage::Close", ex); }
        finally
        {
            NowList.IsEnabled = true;
            await LookAsync();
        }
    }

    private async void OnRefresh(object sender, RoutedEventArgs e) => await LookAsync();

    /// <summary>Nothing closes and nothing is lost: each program only gives back what it isn't using.</summary>
    private async void OnFree(object sender, RoutedEventArgs e)
    {
        FreeButton.IsEnabled = false;
        try
        {
            NowSection.Description = L.T("Freeing up memory…");
            long freed = await Memory.GiveBackAsync(Memory.From(await Programs.OpenAsync(TimeSpan.FromMilliseconds(100))));
            await LookAsync();
            NowSection.Description = freed > 0 ? L.F($"{Ui.Size(freed)} of memory freed. Nothing was closed.") : L.T("There was almost nothing to free. Closing a program you aren't using helps more.");
        }
        catch (Exception ex)
        {
            Logger.Error("ProgramsPage::Free", ex);
            NowSection.Description = L.T("Windows didn't answer. Try again.");
        }
        finally { FreeButton.IsEnabled = true; }
    }
}
