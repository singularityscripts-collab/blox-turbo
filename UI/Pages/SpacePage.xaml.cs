using System.Windows;
using System.Windows.Controls;
using BloxCode.Core;

namespace BloxCode.UI.Pages;

public partial class SpacePage : UserControl
{
    private readonly MainWindow _window;
    private CancellationTokenSource? _search;
    private static Space? _space;   // Kept between visits: looking may take minutes.
    private SpaceFolder? _folder;

    public SpacePage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        Localizer.Apply(this);
        if (_space is not null)
            Show(_space.Root);
        Loaded += async (_, _) => await ShowDrivesAsync();
        Unloaded += (_, _) => _search?.Cancel();
    }

    /// <summary>Away from the window: a disk that sleeps, or a card reader, may take seconds to answer. The network's aren't even asked.</summary>
    private static List<(string Name, long Free, long Size)> ReadDrives()
    {
        var drives = new List<(string, long, long)>();
        foreach (var drive in DriveInfo.GetDrives())
            try
            {
                if (drive is { DriveType: DriveType.Fixed or DriveType.Removable, IsReady: true, TotalSize: > 0 })
                    drives.Add((drive.Name, drive.AvailableFreeSpace, drive.TotalSize));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Logger.Info("SpacePage::Drives", $"{drive.Name} {ex.Message}"); }   // Locked, or just taken out.
        return drives;
    }

    private async Task ShowDrivesAsync()
    {
        var drives = await Task.Run(ReadDrives);
        if (_search is not null)
            return;
        Drives.Children.Clear();
        foreach (var (root, free, size) in drives)
            Drives.Children.Add(Ui.Line(L.F($"Drive {root.TrimEnd('\\')}"), L.F($"{Ui.Size(free)} free of {Ui.Size(size)}"), Share(size - free, size),
                Ui.Button(_space?.Root.Path == root ? L.T("Look again") : L.T("Look inside"), _space is null ? "Button.Primary" : "Button.Secondary", async () => await LookAsync(root, size - free), L.F($"Look inside drive {root.TrimEnd('\\')}"))));
    }

    private async Task LookAsync(string root, long used)
    {
        if (_search is not null)
            return;
        var search = _search = new CancellationTokenSource();
        Drives.Children.Clear();
        var stop = Ui.Button(L.T("Stop"), "Button.Secondary", search.Cancel);
        stop.HorizontalAlignment = HorizontalAlignment.Left;
        Drives.Children.Add(stop);
        (Bar.Value, Bar.Visibility) = (0, Visibility.Visible);
        FolderSection.Visibility = FileSection.Visibility = Visibility.Collapsed;
        try
        {
            var progress = new Progress<(long Files, long Bytes)>(p =>
            {
                if (search.IsCancellationRequested)
                    return;
                Bar.Value = Math.Min(100, 100.0 * p.Bytes / Math.Max(1, used));
                Main.Description = L.F($"{p.Files:N0} files so far, {Ui.Size(p.Bytes)}…");
            });
            // Below the others: it reads the whole drive.
            _space = await Task.Factory.StartNew(() =>
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                return Space.Scan(root, progress, search.Token);
            }, search.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Show(_space.Root);
            Main.Description = L.F($"{_space.Files:N0} files, {Ui.Size(_space.Root.Size)}.") + (_space.Skipped > 0 ? " " + L.T("Some of Windows' own folders can't be seen, so it adds up to less than the drive says.") : "");
        }
        catch (OperationCanceledException)
        {
            Main.Description = L.T("Stopped.");
            if (_space is not null)
                Show(_space.Root);   // What was seen the last time.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn("SpacePage", ex.Message);
            Main.Description = ex.Message;
        }
        finally
        {
            _search = null;
            Bar.Visibility = Visibility.Collapsed;
            await ShowDrivesAsync();
        }
    }

    private void Show(SpaceFolder folder)
    {
        _folder = folder;
        FolderSection.Visibility = FileSection.Visibility = Visibility.Visible;
        FolderSection.Title = L.T("Folders");
        FolderSection.Description = $"{folder.Path}  ·  {Ui.Size(folder.Size)}";
        UpButton.Visibility = folder.Parent is null ? Visibility.Collapsed : Visibility.Visible;
        FolderList.Children.Clear();
        bool deep = folder.Folders.Take(20).Any(f => f.Folders.Count > 0);
        foreach (var child in folder.Folders.Take(20))
        {
            var pieces = new List<UIElement> { Share(child.Size, folder.Size), new TextBlock { Text = Ui.Size(child.Size), Width = 70, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }.Styled("Text.H2") };
            // Kept in its place where there is nothing inside, so that the bars stand one under the other.
            var look = Ui.Button(L.T("Look inside"), "Button.Secondary", () => { Show(child); Scroller.ScrollToTop(); UpButton.Focus(); }, L.F($"Look inside {child.Name}"));
            look.Visibility = child.Folders.Count > 0 ? Visibility.Visible : deep ? Visibility.Hidden : Visibility.Collapsed;
            pieces.Add(look);
            pieces.Add(Ui.Button(L.T("Open"), "Button.Ghost", () => Open(child.Path), L.F($"Open {child.Name}")));
            FolderList.Children.Add(Ui.Line(child.Name, Space.Explain(child.Path) is { } what ? L.T(what) : null, pieces.ToArray()));
        }
        if (folder.Loose > Space.Worth)
            FolderList.Children.Add(Ui.Note(L.F($"Files directly in this folder: {Ui.Size(folder.Loose)}")));
        if (FolderList.Children.Count == 0)
            FolderList.Children.Add(Ui.Note(L.T("Only small things in here.")));

        FileList.Children.Clear();
        string inside = folder.Path.TrimEnd('\\') + "\\";
        foreach (var file in _space!.Biggest.Where(f => f.Path.StartsWith(inside, StringComparison.OrdinalIgnoreCase)).Take(20))
            FileList.Children.Add(Ui.Line(Path.GetFileName(file.Path), Space.Explain(file.Path) is { } what ? L.T(what) : Path.GetDirectoryName(file.Path),
                new TextBlock { Text = Ui.Size(file.Size), VerticalAlignment = VerticalAlignment.Center }.Styled("Text.H2"),
                Ui.Button(L.T("Show it"), "Button.Ghost", () => Reveal(file.Path), L.F($"Show {Path.GetFileName(file.Path)}"))));
        if (FileList.Children.Count == 0)
            FileList.Children.Add(Ui.Note(L.T("No big files here.")));
    }

    /// <summary>A bar as long as its part of the whole.</summary>
    private static UIElement Share(long part, long whole) =>
        new ProgressBar { Width = 120, Height = 8, Value = whole <= 0 ? 0 : 100.0 * part / whole, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false }.Styled("Progress");

    private void Open(string folder)
    {
        if (Directory.Exists(folder))
            UI.Shell.Open(folder, _window);
        else
            Gone(folder);
    }

    private void Gone(string path) => MessageDialog.Show(_window, L.T("It isn't there any more"), path);

    private void Reveal(string file)
    {
        if (!File.Exists(file))
        {
            Gone(file);
            return;
        }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Programs.Explorer, $"/select,\"{file}\""))?.Dispose(); }
        catch (System.ComponentModel.Win32Exception ex) { Logger.Warn("SpacePage::Reveal", ex.Message); }
    }

    private void OnUp(object sender, RoutedEventArgs e)
    {
        if (_folder?.Parent is { } parent)
            Show(parent);
    }
}
