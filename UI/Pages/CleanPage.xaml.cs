using System.Windows;
using System.Windows.Controls;
using BloxCode.Core;

namespace BloxCode.UI.Pages;

public partial class CleanPage : UserControl
{
    private sealed record Row(CleanGroup Group, List<CleanFile> Files, CheckBox Tick);

    private readonly MainWindow _window;
    private readonly CancellationTokenSource _gone = new();
    private readonly List<Row> _rows = new();

    public CleanPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        Localizer.Apply(this);
        Loaded += async (_, _) => await LookAsync(null);
        Unloaded += (_, _) => _gone.Cancel();
    }

    private async Task LookAsync(string? news)
    {
        CleanButton.IsEnabled = false;
        var ticked = _rows.ToDictionary(r => r.Group.Key, r => r.Tick.IsChecked == true);
        Main.Description = news ?? L.T("Looking…");
        try
        {
            var found = await Task.Run(() => Cleaner.Groups().Select(g => (Group: g, Files: Cleaner.Find(g, DateTime.UtcNow, _gone.Token), Busy: Cleaner.Busy(g))).ToList());
            var bin = await Task.Run(Cleaner.RecycleBin);
            _rows.Clear();
            Groups.Children.Clear();
            foreach (var (group, files, busy) in found)
            {
                if (files.Count == 0)
                    continue;
                string title = L.T(group.Title);
                var tick = new CheckBox { IsChecked = busy is null && ticked.GetValueOrDefault(group.Key, group.Ticked), IsEnabled = busy is null, VerticalAlignment = VerticalAlignment.Center }.Styled("Check");
                System.Windows.Automation.AutomationProperties.SetName(tick, title);
                tick.Checked += (_, _) => Total(null);
                tick.Unchecked += (_, _) => Total(null);
                var row = new Row(group, files, tick);
                _rows.Add(row);
                string about = busy is null ? L.T(group.Description) : busy == PlayMode.Player ? L.T("Close Roblox first, the one by the clock too.") : L.F($"Close {Friendly(busy)} first.");
                var line = Ui.Line(title, about, new TextBlock { Text = Ui.Size(files.Sum(f => f.Size)), VerticalAlignment = VerticalAlignment.Center }.Styled("Text.H2"),
                    Ui.Button(L.T("See the files"), "Button.Ghost", () => new FilesWindow(_window, title, files).ShowDialog(), L.F($"See the files: {title}")));
                foreach (var text in ((StackPanel)line.Children[1]).Children.OfType<TextBlock>().Skip(1))
                    (text.TextTrimming, text.TextWrapping) = (TextTrimming.None, TextWrapping.Wrap);
                tick.Margin = new Thickness(-6, 0, 8, 0);
                DockPanel.SetDock(tick, Dock.Left);
                line.Children.Insert(0, tick);
                Groups.Children.Add(line);
            }
            Total(news);
            Bin.Description = bin.Count == 0 ? L.T("It is empty.") : L.F($"{bin.Count} things, {Ui.Size(bin.Bytes)}. Emptied, they can't be brought back.");
            BinButton.IsEnabled = bin.Count > 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Error("CleanPage::Look", ex);
            Main.Description = ex.Message;
        }
    }

    private static string Friendly(string process) => process switch
    {
        "RobloxStudioBeta" => "Roblox Studio", "chrome" => "Chrome", "msedge" => "Edge", "brave" => "Brave", "vivaldi" => "Vivaldi", "opera" => "Opera", "firefox" => "Firefox", _ => process,
    };

    private IEnumerable<Row> Chosen => _rows.Where(r => r.Tick.IsChecked == true);

    private void Total(string? news)
    {
        long bytes = Chosen.Sum(r => r.Files.Sum(f => f.Size));
        CleanButton.IsEnabled = bytes > 0;
        CleanButton.Content = bytes > 0 ? L.F($"Clean {Ui.Size(bytes)}") : L.T("Clean");
        Main.Description = news ?? (_rows.Count == 0 ? L.T("Nothing left behind. It is clean.") : L.T("Files that are in use stay where they are."));
    }

    private async void OnClean(object sender, RoutedEventArgs e)
    {
        var chosen = Chosen.ToList();
        long bytes = chosen.Sum(r => r.Files.Sum(f => f.Size));
        if (!MessageDialog.Ask(_window, L.F($"Delete {Ui.Size(bytes)}?"), L.F($"{string.Join(", ", chosen.Select(r => L.T(r.Group.Title)))}.") + "\n\n" + L.T("These files don't go to the Recycle Bin and can't be brought back."), L.T("Delete"), L.T("Cancel"), danger: true))
            return;
        CleanButton.IsEnabled = Groups.IsEnabled = false;
        Main.Description = L.T("Cleaning…");
        try
        {
            var results = await Task.Run(() => chosen.Where(r => Cleaner.Busy(r.Group) is null).Select(r => Cleaner.Delete(r.Group, r.Files)).ToList());
            long freed = results.Sum(r => r.Freed);
            int busy = results.Sum(r => r.InUse);
            (Turbo.Data.CleanedAt, Turbo.Data.CleanedBytes) = (DateTime.Now, freed);
            Turbo.Save();
            await LookAsync(L.F($"{Ui.Size(freed)} free again.") + (busy == 0 ? "" : " " + (busy == 1 ? L.T("1 file was in use and stayed.") : L.F($"{busy} files were in use and stayed."))));
        }
        catch (Exception ex)
        {
            Logger.Error("CleanPage::Clean", ex);
            await LookAsync(ex.Message);
        }
        finally { Groups.IsEnabled = true; }
    }

    private async void OnBin(object sender, RoutedEventArgs e)
    {
        var (bytes, count) = Cleaner.RecycleBin();
        if (count == 0 || !MessageDialog.Ask(_window, L.T("Empty the Recycle Bin?"), L.F($"{count} things, {Ui.Size(bytes)}. Emptied, they can't be brought back."), L.T("Empty it"), L.T("Cancel"), danger: true))
            return;
        BinButton.IsEnabled = false;
        bool done = await Task.Run(Cleaner.EmptyRecycleBin);
        await LookAsync(done ? L.F($"{Ui.Size(bytes)} free again.") : L.T("Windows didn't empty the Recycle Bin. Try from the desktop."));
    }

    private void OnStorage(object sender, RoutedEventArgs e) => UI.Shell.Open("ms-settings:storagesense", _window);
}
