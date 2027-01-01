using System.Windows;
using System.Windows.Controls;
using BloxCode.Core;

namespace BloxCode.UI.Pages;

public partial class WindowsPage : UserControl
{
    private readonly MainWindow _window;

    public WindowsPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        Localizer.Apply(this);
        Show();
        foreach (var credit in Credits.All)
            CreditList.Children.Add(Ui.Line(L.F($"{credit.Name}, by {credit.Author}"), L.T(credit.Use),
                Ui.Button(L.T("Open on GitHub"), "Button.Ghost", () => UI.Shell.Open(credit.Link, _window), L.F($"Open {credit.Name} on GitHub"))));
    }

    private void OnLicenses(object sender, RoutedEventArgs e) => MessageDialog.Show(_window, L.T("Licenses"), Credits.Licenses());

    private void Show()
    {
        Rows.Children.Clear();
        PlayRows.Children.Clear();
        foreach (var tweak in Tweak.All.Where(t => t.IsAvailable))
            (tweak.ForPlaying ? PlayRows : Rows).Children.Add(new SettingRow
            {
                Title = L.T(tweak.Title), Description = L.T(tweak.Description),
                Actions = Ui.Toggle(tweak.IsOn, L.T(tweak.Title), on =>
                {
                    bool done = tweak.Set(on);
                    if (!done)
                        AppPages.Refused(_window);
                    Refresh();
                    return done;
                }),
            });
        Refresh();
    }

    private void Refresh()
    {
        UndoButton.IsEnabled = Turbo.Data.Originals.Count > 0;
        _window.RefreshStatus();
    }

    private void OnUndo(object sender, RoutedEventArgs e)
    {
        Tweak.UndoAll();
        Startup.UndoAll();
        Show();
        UndoSection.Description = Turbo.Data.Originals.Count == 0 ? AppPages.Back(L.T("Done. Everything is as it was.")) : L.T("Windows didn't allow part of it. Try again after restarting.");
    }
}
