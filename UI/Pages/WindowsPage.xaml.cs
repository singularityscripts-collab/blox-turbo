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
    }

    private void Show()
    {
        Rows.Children.Clear();
        foreach (var tweak in Tweak.All.Where(t => t.IsAvailable))
            Rows.Children.Add(new SettingRow
            {
                Title = L.T(tweak.Title), Description = L.T(tweak.Description),
                Actions = Ui.Toggle(tweak.IsOn, L.T(tweak.Title), on =>
                {
                    bool done = tweak.Set(on);
                    if (!done)
                        MessageDialog.Show(_window, L.T("Windows didn't allow it"), L.T("Something on this PC, like a school's or a company's rules, keeps this setting."));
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
