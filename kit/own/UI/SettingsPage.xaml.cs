using System.Windows;
using System.Windows.Controls;
using BloxCode.Core;

namespace BloxCode.UI.Pages;

public partial class SettingsPage : UserControl
{
    private readonly MainWindow _window;
    private readonly bool _ready;

    public SettingsPage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        Localizer.Apply(this);
        StyleManual.Content = new StylePreview(AppStyle.Manual);
        StyleFase.Content = new StylePreview(AppStyle.Fase);
        (Store.Settings.Style == AppStyle.Fase ? StyleFase : StyleManual).IsChecked = true;
        Choices(Themes, "theme", Store.Settings.Theme, new[] { (AppTheme.System, L.T("System")), (AppTheme.Light, L.T("Light")), (AppTheme.Dark, L.T("Dark")) }, theme =>
        {
            Store.Settings.Theme = theme;
            Store.SaveSettings();
            ThemeManager.Apply(theme);
        });
        Choices(Languages, "language", Store.Settings.Language, new[] { (AppLanguage.System, L.T("System")), (AppLanguage.English, "English"), (AppLanguage.Portuguese, "Português") }, language =>
        {
            Store.Settings.Language = language;
            Store.SaveSettings();
            L.Use(language);
            // After the click is done with this page.
            Dispatcher.BeginInvoke(_window.Reopen);
        });
        Animations.IsChecked = Store.Settings.Animations;
        AutoUpdate.IsChecked = Store.Settings.AutoUpdate;
        AboutSection.Title = L.F($"{AppInfo.Name} {Updater.Current}");
        InstallButton.Visibility = Installer.IsInstalled ? Visibility.Collapsed : Visibility.Visible;
        UninstallButton.Visibility = Installer.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        SourceButton.Visibility = Updater.Homepage is null ? Visibility.Collapsed : Visibility.Visible;
        CheckButton.Visibility = Updater.IsConfigured ? Visibility.Visible : Visibility.Collapsed;
        _ready = true;
    }

    /// <summary>A row of segments, one of them on.</summary>
    public static void Choices<T>(Panel panel, string group, T current, IEnumerable<(T Value, string Label)> choices, Action<T> choose) where T : notnull
    {
        panel.Children.Clear();
        foreach (var (value, label) in choices)
        {
            var segment = new RadioButton { Content = label, GroupName = group + panel.GetHashCode(), IsChecked = value.Equals(current) };
            segment.SetResourceReference(StyleProperty, "Segment");
            segment.Checked += (_, _) => choose(value);
            panel.Children.Add(segment);
        }
    }

    private void OnStyle(object sender, RoutedEventArgs e)
    {
        if (!_ready)
            return;
        Store.Settings.Style = StyleFase.IsChecked == true ? AppStyle.Fase : AppStyle.Manual;
        Store.SaveSettings();
        if (ThemeManager.Apply(Store.Settings.Theme))
            Dispatcher.BeginInvoke(_window.Reopen);
    }

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        if (!_ready)
            return;
        (Store.Settings.Animations, Store.Settings.AutoUpdate) = (Animations.IsChecked == true, AutoUpdate.IsChecked == true);
        Store.Settings.AnimateMascot = Store.Settings.Animations;
        Store.SaveSettings();
        _window.Shell.RefreshMascot();
    }

    private async void OnCheck(object sender, RoutedEventArgs e)
    {
        using var busy = CheckButton.Busy();
        try
        {
            if (await Updater.CheckAsync(App.Http, TimeSpan.FromSeconds(15), CancellationToken.None) is not { } update)
                MessageDialog.Show(_window, L.T("Nothing newer"), L.F($"{AppInfo.Name} {Updater.Current} is the latest version."));
            else if (!Installer.IsInstalled)
                MessageDialog.Show(_window, L.F($"Version {update.Version} is out"), L.T("Install the app to have it update by itself."));
            else if (await UpdateWindow.RunAsync(_window, update, Array.Empty<string>()))
                Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Logger.Warn("SettingsPage::Check", ex.Message);
            MessageDialog.Show(_window, L.T("Couldn't check for updates"), Updater.Explain(ex));
        }
    }

    private void OnInstall(object sender, RoutedEventArgs e)
    {
        try
        {
            Installer.Install(desktopShortcut: true);
            InstallButton.Visibility = Visibility.Collapsed;
            UninstallButton.Visibility = Installer.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
            MessageDialog.Show(_window, L.T("Installed"), L.T("It is in the Start menu and on the desktop now."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Error("SettingsPage::Install", ex);
            MessageDialog.Show(_window, L.T("Couldn't install"), ex.Message);
        }
    }

    private void OnUninstall(object sender, RoutedEventArgs e)
    {
        if (!MessageDialog.Ask(_window, L.F($"Uninstall {AppInfo.Name}?"), AppPages.UninstallWarning, L.T("Uninstall"), L.T("Cancel"), danger: true))
            return;
        Installer.Uninstall();
        Application.Current.Shutdown();
    }

    private void OnFolder(object sender, RoutedEventArgs e) => UI.Shell.Open(Paths.Base, _window);
    private void OnSource(object sender, RoutedEventArgs e) => UI.Shell.Open(Updater.Homepage!, _window);
}
