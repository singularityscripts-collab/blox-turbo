using System.Windows;
using System.Windows.Controls;

namespace BloxCode.UI;

/// <summary>The frame of "Manual de montar".</summary>
public partial class ManualShell : ShellFrame
{
    private string _status = "";

    public ManualShell(MainWindow window) : base(window)
    {
        InitializeComponent();
        Localizer.Apply(this);
        Brand.Text = Core.AppInfo.Name;
        bool small = false;
        Fill(Nav, (tab, page) =>
        {
            tab.Style = (Style)Resources[page.Small ? "SmallTab" : "Tab"];
            if (page.Small && !small)
                tab.Margin = new Thickness(0, 24, 0, 4);
            small |= page.Small;
        });
    }

    public override ContentControl PageHost => Host;
    protected override BitMascot Mascot => BrandMascot;

    public override void SetStatus(string text)
    {
        _status = text;
        FitStatus();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => FitStatus();

    private void FitStatus() => Status.Text = ActualWidth is > 0 and < 980 ? Short(_status) : _status;

    public override void SetMaximized(bool maximized) => MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
}
