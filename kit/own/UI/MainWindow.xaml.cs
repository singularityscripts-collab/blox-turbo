using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BloxCode.Core;

namespace BloxCode.UI;

/// <summary>A page of the app: its key, its name in English, whether it is one of the small ones about the app itself, and how it is made.</summary>
public sealed record AppPage(string Key, string Title, Func<MainWindow, UserControl> Create, bool Small = false);

public partial class MainWindow : Window
{
    private readonly bool _ready;
    private string _page;

    /// <summary>The frame of the style on screen, with the menu.</summary>
    public ShellFrame Shell { get; }

    public MainWindow(string? page = null)
    {
        InitializeComponent();
        Title = AppInfo.Name;
        Shell = ThemeManager.Style == AppStyle.Fase ? new FaseShell(this) : new ManualShell(this);
        Root.Child = Shell;
        ThemeManager.ApplyChrome(this);
        // With large scaling a small screen has less room than the window wants.
        var screen = SystemParameters.WorkArea;
        (MinWidth, MinHeight) = (Math.Min(MinWidth, screen.Width), Math.Min(MinHeight, screen.Height));
        (Width, Height) = (Math.Min(Width, screen.Width), Math.Min(Height, screen.Height));

        _page = page ?? AppPages.All[0].Key;
        Navigate(_page);
        Shell.Show(AppPages.All.First(p => p.Key == _page).Create(this));
        _ready = true;
        Shell.RefreshMascot();
        Shell.SetStatus(AppPages.Status());
        Closing += (_, _) =>
        {
            if (!Store.SettingsHeld)   // Those on screen aren't the person's then.
                Store.SaveSettings();
        };
    }

    public void RefreshStatus() => Shell.SetStatus(AppPages.Status());

    /// <summary>Opens a page as if its tab was clicked.</summary>
    public void Navigate(string page)
    {
        if (Shell.Tabs.FirstOrDefault(t => (string)t.Tag == page) is { } tab)
            tab.IsChecked = true;
    }

    internal void Open(string page)
    {
        if (!_ready || AppPages.All.FirstOrDefault(p => p.Key == page) is not { } found)
            return;
        _page = page;
        var content = found.Create(this);
        Shell.Show(content);
        Motion.EnterPage(content);
        RefreshStatus();
    }

    /// <summary>The same window made again: how a new language or another style reaches everything in it.</summary>
    public void Reopen()
    {
        var next = new MainWindow(_page) { WindowStartupLocation = WindowStartupLocation.Manual };
        var place = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        (next.Left, next.Top, next.Width, next.Height) = (place.Left, place.Top, place.Width, place.Height);
        next.WindowState = WindowState;
        Application.Current.MainWindow = next;
        // This one stays under it until there is something to see there: no gap between the two. It no longer answers.
        IsHitTestVisible = false;
        PreviewKeyDown += (_, e) => e.Handled = true;
        void Leave(Window drawn)
        {
            if (drawn != next)
                return;
            ThemeManager.Drawn -= Leave;
            Close();
        }
        ThemeManager.Drawn += Leave;
        next.Show();
    }

    /// <summary>Ctrl+1 to Ctrl+9 open the pages in the menu's order.</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        int index = e.Key is >= Key.D1 and <= Key.D9 ? e.Key - Key.D1 : e.Key is >= Key.NumPad1 and <= Key.NumPad9 ? e.Key - Key.NumPad1 : -1;
        if (Keyboard.Modifiers != ModifierKeys.Control || index < 0 || index >= Shell.Tabs.Count)
            return;
        Shell.Tabs[index].IsChecked = true;
        e.Handled = true;
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        // A chromeless maximized window overhangs the screen by the resize border; pad it back in.
        bool maximized = WindowState == WindowState.Maximized;
        Root.Margin = maximized ? new Thickness(7) : new Thickness(0);
        Shell.SetMaximized(maximized);
    }
}
