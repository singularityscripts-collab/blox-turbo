using System.Windows;
using System.Windows.Controls;
using BloxCode.Core;

namespace BloxCode.UI.Pages;

public partial class HealthPage : UserControl
{
    private CancellationTokenSource _gone = new();
    private static HealthReport? _last;   // Asking takes some seconds, and makes a slow PC work.
    private static DateTime _askedAt;

    public HealthPage(MainWindow window)
    {
        InitializeComponent();
        Localizer.Apply(this);
        if (_last is not null)
            Show(_last);
        Loaded += async (_, _) =>
        {
            if (_last is null || DateTime.UtcNow - _askedAt >= TimeSpan.FromMinutes(2))
                await AskAsync();
        };
        Unloaded += (_, _) => _gone.Cancel();
    }

    private async Task AskAsync()
    {
        _gone = new();
        try
        {
            Show(_last = await Health.ReadAsync(_gone.Token));
            _askedAt = DateTime.UtcNow;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Error("HealthPage", ex);
            Main.Description = L.T("Windows didn't answer. Try again.");
            var again = Ui.Button(L.T("Look again"), "Button.Secondary", async () =>
            {
                Main.Description = L.T("Asking Windows…");
                Rows.Children.Clear();
                await AskAsync();
            });
            again.HorizontalAlignment = HorizontalAlignment.Left;
            Rows.Children.Clear();
            Rows.Children.Add(again);
        }
    }

    private void Show(HealthReport report)
    {
        Main.Description = L.T("What a part doesn't say isn't here.");
        using var rows = Motion.Remake(Rows);
        Rows.Children.Clear();
        foreach (var disk in report.Disks)
            Add(disk.Name, disk.IsWell switch
            {
                true => L.T("The disk says it is well."),
                false => L.T("The disk warns that it may fail. Copy what matters to another place today."),
                _ => L.T("The disk doesn't say how it is."),
            }, string.Join(", ", new[] { disk.IsSsd switch { true => "SSD", false => L.T("hard disk"), _ => null }, disk.Size > 0 ? $"{disk.Size / 1e9:0} GB" : null }.OfType<string>()), disk.IsWell == false);
        if (report.Battery is { } battery)
            Add(L.T("Battery"), battery.Percent switch
            {
                >= 80 => L.T("It still holds almost all it did when new."),
                >= 50 => L.T("It lasts less than when new, which is normal with age."),
                _ => L.T("It is worn out: it lasts little away from the plug. Changing it is worth it if you use the laptop unplugged."),
            }, L.F($"holds {battery.Percent}% of when new") + (battery.Cycles is { } cycles ? ", " + L.F($"{cycles} charges") : ""), battery.Percent < 50);
        if (report.Celsius is { } heat)
            Add(L.T("Temperature"), heat switch
            {
                >= 90 => L.T("Too hot: the PC slows itself down to cool off."),
                >= 78 => L.T("Hot. It is normal while playing, not while resting."),
                _ => L.T("Normal."),
            }, $"{heat} °C", heat >= 90);
        if (Rows.Children.Count == 0)
            Rows.Children.Add(Ui.Note(L.T("This PC didn't say anything about its parts.")));
    }

    private void Add(string title, string text, string value, bool warn)
    {
        var amount = new TextBlock { Text = value, VerticalAlignment = VerticalAlignment.Center }.Styled("Text.H2");
        var line = Ui.Line(title, text, amount);
        // What needs doing is read before the size of the part.
        foreach (var words in ((StackPanel)line.Children[1]).Children.OfType<TextBlock>().Skip(1))
        {
            (words.TextTrimming, words.TextWrapping) = (TextTrimming.None, TextWrapping.Wrap);
            if (warn)
            {
                words.FontWeight = Ui.Strong;
                words.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Warning");
            }
        }
        Rows.Children.Add(line);
    }
}
