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
        ShowDrives();
        if (_space is not null)
            Show(_space.Root);
        Unloaded += (_, _) => _search?.Cancel();
    }

    private void ShowDrives()
    {
        Drives.Children.Clear();
        foreach (var drive in DriveInfo.GetDrives().Where(d => d is { IsReady: true, DriveType: DriveType.Fixed or DriveType.Removable }))
        {
            string name = L.F($"{drive.Name.TrimEnd('\\')} {Ui.Size(drive.AvailableFreeSpace)} free of {Ui.Size(drive.TotalSize)}");
            Drives.Children.Add(Ui.Button(name, "Button.Secondary", async () => await LookAsync(drive.Name)));
        }
    }

    private async Task LookAsync(string root)
    {
        if (_search is not null)
            return;
        var search = _search = new CancellationTokenSource();
        Drives.Children.Clear();
        Drives.Children.Add(Ui.Button(L.T("Stop"), "Button.Secondary", search.Cancel));
        long used = new DriveInfo(root) is var drive ? Math.Max(1, drive.TotalSize - drive.AvailableFreeSpace) : 1;
        (Bar.Value, Bar.Visibility) = (0, Visibility.Visible);
        FolderSection.Visibility = FileSection.Visibility = Visibility.Collapsed;
        try
        {
            var progress = new Progress<(long Files, long Bytes)>(p =>
            {
                Bar.Value = Math.Min(100, 100.0 * p.Bytes / used);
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
        catch (OperationCanceledException) { Main.Description = L.T("Stopped."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn("SpacePage", ex.Message);
            Main.Description = ex.Message;
        }
        finally
        {
            _search = null;
            Bar.Visibility = Visibility.Collapsed;
            ShowDrives();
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
        foreach (var child in folder.Folders.Take(20))
        {
            var pieces = new List<UIElement> { Share(child.Size, folder.Size), new TextBlock { Text = Ui.Size(child.Size), Width = 70, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }.Styled("Text.H2") };
            if (child.Folders.Count > 0)
                pieces.Add(Ui.Button(L.T("Look inside"), "Button.Secondary", () => { Show(child); Scroller.ScrollToTop(); }, L.F($"Look inside {child.Name}")));
            pieces.Add(Ui.Button(L.T("Open"), "Button.Ghost", () => UI.Shell.Open(child.Path, _window), L.F($"Open {child.Name}")));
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

    private void Reveal(string file)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{file}\""))?.Dispose(); }
        catch (System.ComponentModel.Win32Exception ex) { Logger.Warn("SpacePage::Reveal", ex.Message); }
    }

    private void OnUp(object sender, RoutedEventArgs e)
    {
        if (_folder?.Parent is { } parent)
            Show(parent);
    }
}
