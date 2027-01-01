using System.Windows;
using BloxCode.Core;

namespace BloxCode.UI;

/// <summary>Downloads a newer version and hands over to it.</summary>
public partial class UpdateWindow : Window
{
    private static UpdateWindow? _open;
    private readonly CancellationTokenSource _skip = new();

    private UpdateWindow(UpdateInfo update)
    {
        InitializeComponent();
        Localizer.Apply(this);
        ThemeManager.ApplyChrome(this);
        Title = AppInfo.Name;
        Heading.Text = L.F($"Updating {AppInfo.Name} to {update.Version}");
        Closed += (_, _) =>
        {
            _open = null;
            _skip.Cancel();
        };
    }

    /// <summary>True when the new version is starting and this one should close.</summary>
    public static async Task<bool> RunAsync(Window? owner, UpdateInfo update, IEnumerable<string> forward)
    {
        if (_open is not null)
        {
            _open.Activate();   // Asked for again meanwhile: it is the one that is downloading.
            return false;
        }
        var window = _open = new UpdateWindow(update);
        if (owner is { IsVisible: true })
            (window.Owner, window.WindowStartupLocation) = (owner, WindowStartupLocation.CenterOwner);
        window.Show();
        try
        {
            var progress = new Progress<(long Done, long Total)>(p =>
            {
                window.Bar.Value = p.Total == 0 ? 0 : 100.0 * p.Done / p.Total;
                window.Details.Text = $"{p.Done / 1048576.0:0.0} / {p.Total / 1048576.0:0.0} MB";
            });
            string file = await Updater.DownloadAsync(App.Http, update, progress, window._skip.Token);
            Updater.LaunchUpgrade(file, forward);
            return true;
        }
        catch (OperationCanceledException) when (window._skip.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            Logger.Warn("UpdateWindow", ex.Message);
            MessageDialog.Show(window, L.T("Couldn't update"), Updater.Explain(ex));
            return false;
        }
        finally { window.Close(); }
    }

    private void OnSkip(object sender, RoutedEventArgs e) => _skip.Cancel();
}
