using System.Windows;
using BloxCode.Core;

namespace BloxCode.UI;

/// <summary>Every file a cleaning would delete.</summary>
public partial class FilesWindow : Window
{
    public FilesWindow(Window owner, string title, IReadOnlyList<CleanFile> files)
    {
        InitializeComponent();
        Localizer.Apply(this);
        ThemeManager.ApplyChrome(this);
        Owner = owner;
        Title = Heading.Text = title;
        Details.Text = L.F($"{files.Count:N0} files, {Ui.Size(files.Sum(f => f.Size))}");
        Files.ItemsSource = files.Select(f => new { f.Path, Size = Ui.Size(f.Size) }).ToList();
    }
}
