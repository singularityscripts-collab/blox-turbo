using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BloxCode.Core;

namespace BloxCode.UI;

/// <summary>The frame of "Fase do Bit".</summary>
public partial class FaseShell : ShellFrame
{
    public FaseShell(MainWindow window) : base(window)
    {
        InitializeComponent();
        Localizer.Apply(this);
        Brand.Text = AppInfo.Name;
        Fill(Nav, (tab, _) => tab.Style = (Style)Resources["Tab"]);
        _more = Tabs.Where(t => AppPages.All.First(p => p.Key == (string)t.Tag).Small).ToArray();
        foreach (var tab in Tabs)
            tab.Checked += (_, _) => FitMenu();
        FitMenu();
    }

    private readonly RadioButton[] _more;   // The tabs that go into the menu.

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => FitMenu();

    /// <summary>What the menu and the title's strip can afford at this size.</summary>
    private void FitMenu()
    {
        bool folded = ActualWidth < 1120 && _more.Length > 1, narrow = ActualWidth < 980, close = ActualWidth < 1120, low = ActualHeight < 600;
        Brand.Margin = new Thickness(narrow ? 24 : 40, 0, narrow ? 16 : 28, 0);
        foreach (var tab in Tabs)
        {
            tab.Padding = new Thickness(close ? 10 : 14, 0, close ? 10 : 14, 0);
            tab.Margin = new Thickness(0, 0, close ? 0 : 4, 0);
        }
        foreach (var tab in _more)
            tab.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        More.Visibility = folded ? Visibility.Visible : Visibility.Collapsed;
        var open = _more.FirstOrDefault(t => t.IsChecked == true && t.Visibility != Visibility.Visible);
        MoreText.Text = open?.Content as string ?? L.T("Setup");
        More.Style = (Style)Resources[open is null ? "MoreButton" : "MoreButton.Open"];

        // Too low for the row at the bottom: what it does goes into the menu.
        bool foot = ActualHeight is 0 or >= 580;
        FootRow.Height = new GridLength(foot ? 40 : 0);
        Foot.Visibility = foot ? Visibility.Visible : Visibility.Collapsed;

        Band.Height = low ? 64 : 92;
        BandMascot.Unit = low ? 4 : 5;
        // In line with the page under it, and Bit beside the ipê.
        Band.Margin = new Thickness(Math.Max(40, Math.Floor((ActualWidth - 1120) / 2)), 0, 160, 0);
        BandIntro.Visibility = low ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnMore(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = More, Placement = PlacementMode.Bottom, VerticalOffset = 6 };
        foreach (var tab in _more.Where(t => t.Visibility != Visibility.Visible))
        {
            var item = new MenuItem { Header = tab.Content, IsCheckable = true, IsChecked = tab.IsChecked == true };
            item.Click += (_, _) => tab.IsChecked = true;
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    public override ContentControl PageHost => Host;

    protected override BitMascot Mascot => BandMascot;

    public override void SetStatus(string text) => Status.Text = text;

    public override void ShowBand(PageBand? band)
    {
        Band.Visibility = Sky.Visibility = band is null ? Visibility.Collapsed : Visibility.Visible;
        BandMascot.Mood = AppPages.All.FirstOrDefault(p => p.Key == Tabs.FirstOrDefault(t => t.IsChecked == true)?.Tag as string)?.Small == true ? MascotMood.Idle : MascotMood.Work;
        BandTitle.Text = band?.Title ?? "";
        BandIntro.Text = band?.Description ?? "";
    }

    public override void SetMaximized(bool maximized) => MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
}
