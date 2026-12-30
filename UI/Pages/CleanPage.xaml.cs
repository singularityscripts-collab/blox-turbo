using System.Windows;
using System.Windows.Controls;
using BloxCode.Core;

namespace BloxCode.UI.Pages;

public partial class CleanPage : UserControl
{
    private sealed record Row(CleanGroup Group, List<CleanFile> Files, CheckBox Tick);

    private readonly MainWindow _window;
    private CancellationTokenSource _gone = new();
    private static Task<string>? _cleaning;   // It goes on when another page is opened, and says how it went to the one that is open then.
    private readonly List<Row> _rows = new();
    private readonly Dictionary<string, bool> _choices = new();   // What the person ticked or unticked, kept when it looks again.

    public CleanPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        Localizer.Apply(this);
        Loaded += async (_, _) =>
        {
            _gone = new();
            await LookAsync(null);
        };
        Unloaded += (_, _) => _gone.Cancel();
    }

    private async Task LookAsync(string? news)
    {
        // What is on the list is about to change: nothing is chosen from the old one.
        CleanButton.IsEnabled = LookButton.IsEnabled = BinButton.IsEnabled = Groups.IsEnabled = false;
        var gone = _gone.Token;
        Main.Description = news ?? L.T("Looking…");
        try
        {
            if (_cleaning is { } cleaning)
            {
                Main.Description = L.T("Cleaning…");
                news = await cleaning;
                gone.ThrowIfCancellationRequested();   // The next page tells it.
                _cleaning = null;
                Main.Description = news;
            }
            var found = await Task.Run(() => Cleaner.Groups().Select(g => (Group: g, Files: Cleaner.Find(g, DateTime.UtcNow, gone), Busy: Cleaner.Busy(g), Open: Cleaner.Open(g))).ToList(), gone);
            var bin = await Task.Run(Cleaner.RecycleBin);
            _rows.Clear();
            using var moves = Motion.Remake(Groups);
            Groups.Children.Clear();
            foreach (var (group, all, busy, open) in found)
            {
                if (all.Count == 0)
                    continue;
                string title = L.T(group.Title);
                // An open browser keeps its own pages; the others' can go.
                var waiting = open.Where(p => all.Any(f => Cleaner.Waits(group, f, new[] { p }))).ToList();
                var free = all.Where(f => !Cleaner.Waits(group, f, waiting)).ToList();
                string names = string.Join(", ", waiting.Select(Friendly));
                bool can = busy is null && free.Count > 0;
                var files = can ? free : all;
                var tick = new CheckBox { IsChecked = can && _choices.GetValueOrDefault(group.Key, group.Ticked), IsEnabled = can, VerticalAlignment = VerticalAlignment.Center }.Styled("Check");
                System.Windows.Automation.AutomationProperties.SetName(tick, title);
                void Chose(object sender, RoutedEventArgs e)
                {
                    _choices[group.Key] = tick.IsChecked == true;
                    Total(null);
                }
                tick.Checked += Chose;
                tick.Unchecked += Chose;
                var row = new Row(group, files, tick);
                _rows.Add(row);
                string about = busy?.StartsWith("RobloxPlayer") == true ? L.T("Close Roblox first, the one by the clock too.") : busy is not null ? L.F($"Close {Friendly(busy)} first.")
                    : !can ? L.F($"Close {names} first.") : L.T(group.Description) + (waiting.Count > 0 ? " " + L.F($"Not included, for being open: {names}.") : "");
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
            Bin.Description = bin.Count == 0 ? L.T("It is empty.") : Things(bin.Bytes, bin.Count);
            BinButton.IsEnabled = bin.Count > 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Error("CleanPage::Look", ex);
            Main.Description = ex.Message;
        }
        finally { LookButton.IsEnabled = Groups.IsEnabled = true; }
    }

    private async void OnLook(object sender, RoutedEventArgs e) => await LookAsync(null);

    private static string Things(long bytes, long count) => count == 1 ? L.F($"1 thing, {Ui.Size(bytes)}. Emptied, it can't be brought back.") : L.F($"{count} things, {Ui.Size(bytes)}. Emptied, they can't be brought back.");

    private static string Friendly(string process) => process switch
    {
        "RobloxStudioBeta" or "RobloxStudioInstaller" => "Roblox Studio", "chrome" => "Chrome", "msedge" => "Edge", "brave" => "Brave", "vivaldi" => "Vivaldi", "opera" => "Opera", "firefox" => "Firefox", _ => process,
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
        _cleaning = CleanAsync(chosen);
        await LookAsync(null);
    }

    /// <returns>How it went.</returns>
    private async Task<string> CleanAsync(List<Row> chosen)
    {
        try
        {
            int total = chosen.Sum(r => r.Files.Count), before = 0;
            var progress = new Progress<int>(done => Main.Description = L.F($"Cleaning… {100.0 * done / total:0}%"));
            var results = await Task.Run(() => chosen.Select(r =>
            {
                int start = before;
                before += r.Files.Count;
                // Opened since the list was made: it all stays.
                return Cleaner.Busy(r.Group) is null ? Cleaner.Delete(r.Group, r.Files, new Step(progress, start)) : new CleanResult(0, 0, r.Files.Count);
            }).ToList());
            long freed = results.Sum(r => r.Freed);
            int busy = results.Sum(r => r.InUse);
            lock (Turbo.Gate)
                (Turbo.Data.CleanedAt, Turbo.Data.CleanedBytes) = (DateTime.Now, freed);
            Turbo.Save();
            return (freed == 0 ? L.T("Nothing could go this time.") : L.F($"{Ui.Size(freed)} free again.")) + (busy == 0 ? "" : " " + (busy == 1 ? L.T("1 file was in use and stayed.") : L.F($"{busy} files were in use and stayed.")));
        }
        catch (Exception ex)
        {
            Logger.Error("CleanPage::Clean", ex);
            return ex.Message;
        }
    }

    /// <summary>One group's count, in the count of them all.</summary>
    private sealed class Step(IProgress<int> all, int start) : IProgress<int>
    {
        public void Report(int done) => all.Report(start + done);
    }

    private void OnSeeBin(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Programs.Explorer, "shell:RecycleBinFolder"))?.Dispose(); }
        catch (System.ComponentModel.Win32Exception ex) { Logger.Warn("CleanPage::SeeBin", ex.Message); }
    }

    private async void OnBin(object sender, RoutedEventArgs e)
    {
        BinButton.IsEnabled = false;
        var (bytes, count) = await Task.Run(Cleaner.RecycleBin);   // Counted again: a full one takes a while.
        if (count == 0 || !MessageDialog.Ask(_window, L.T("Empty the Recycle Bin?"), Things(bytes, count), L.T("Empty it"), L.T("Cancel"), danger: true))
        {
            BinButton.IsEnabled = count > 0;
            return;
        }
        bool done = await Task.Run(Cleaner.EmptyRecycleBin);
        await LookAsync(done ? L.F($"{Ui.Size(bytes)} free again.") : L.T("Windows didn't empty the Recycle Bin. Try from the desktop."));
    }

    private void OnStorage(object sender, RoutedEventArgs e) => UI.Shell.Open("ms-settings:storagesense", _window);
}
