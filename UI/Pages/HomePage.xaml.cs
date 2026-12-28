using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using BloxCode.Core;

namespace BloxCode.UI.Pages;

public partial class HomePage : UserControl
{
    private static readonly TimeSpan MeasureFor = TimeSpan.FromSeconds(10);
    private readonly MainWindow _window;
    private readonly bool _ready;
    private List<OpenProgram> _programs = new();
    private static PcFacts? _facts;   // Kept between visits: looking takes two seconds.

    public HomePage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        Localizer.Apply(this);
        (PlayPower.IsChecked, Reopen.IsChecked) = (Turbo.Data.PlayPower, Turbo.Data.Reopen);
        PowerRow.Visibility = Power.Best() is null ? Visibility.Collapsed : Visibility.Visible;
        ShowPlaying();
        ShowReadings();
        // The mode may end while the page is open, or have ended while another one was.
        EventHandler changed = (_, _) => Dispatcher.BeginInvoke(ShowPlaying);
        PlayTimer.Changed += changed;
        Unloaded += (_, _) => PlayTimer.Changed -= changed;
        Loaded += async (_, _) => await LookAsync();
        if (_facts is not null)
            ShowFindings(_facts);
        _ready = true;
    }

    private async Task LookAsync()
    {
        CheckButton.IsEnabled = false;
        try
        {
            _programs = (await Programs.OpenAsync(TimeSpan.FromMilliseconds(300))).Where(p => p.HasWindow).ToList();
            ShowPrograms();
            _facts = await Checkup.LookAsync();
            ShowFindings(_facts);
        }
        catch (Exception ex)
        {
            Logger.Error("HomePage::Look", ex);
            CheckSection.Description = L.T("Windows didn't answer. Try again.");
        }
        finally { CheckButton.IsEnabled = true; }
    }

    private async void OnCheck(object sender, RoutedEventArgs e) => await LookAsync();

    // ---- Playing ---------------------------------------------------------------------------------

    private void ShowPrograms()
    {
        ProgramList.Children.Clear();
        foreach (var program in _programs)
        {
            var roles = new Flow { VerticalAlignment = VerticalAlignment.Center };
            SettingsPage.Choices(roles, "role", PlayMode.RoleOf(program.Path), new[] { (PlayRole.StepBack, L.T("Step back")), (PlayRole.Leave, L.T("Leave it")), (PlayRole.Close, L.T("Close")) }, role => PlayMode.SetRole(program.Path, role));
            ProgramList.Children.Add(Ui.Line(program.Name, Ui.Size(program.Memory), roles));
        }
        if (_programs.Count == 0)
            ProgramList.Children.Add(Ui.Note(L.T("No other program with a window is open.")));
    }

    private void ShowPlaying()
    {
        bool on = PlayMode.IsOn;
        PlayButton.Content = on ? L.T("I'm done playing") : L.T("Get the PC ready");
        if (!on)
            PlayText.Visibility = Visibility.Collapsed;
        ProgramList.IsEnabled = !on;
        _window.RefreshStatus();
    }

    private async void OnPlay(object sender, RoutedEventArgs e)
    {
        PlayButton.IsEnabled = false;
        try
        {
            if (PlayMode.IsOn)
            {
                PlayMode.Stop();
                PlayTimer.Stop();
                ShowPlaying();
                return;
            }
            // Only the ones on the list: nothing is touched that the person didn't see.
            _programs = (await Programs.OpenAsync(TimeSpan.FromMilliseconds(100))).Where(p => p.HasWindow).ToList();
            var (back, closed, power) = await PlayMode.StartAsync(_programs);
            PlayTimer.Start();
            ShowPlaying();
            var did = new List<string>();
            if (power)
                did.Add(L.T("the PC is at full speed"));
            if (back > 0)
                did.Add(back == 1 ? L.T("1 program stepped back") : L.F($"{back} programs stepped back"));
            if (closed > 0)
                did.Add(closed == 1 ? L.T("1 program closed") : L.F($"{closed} programs closed"));
            PlayText.Text = (did.Count > 0 ? L.F($"Ready: {string.Join(", ", did)}.") : L.T("Ready. There was little to change.")) + " " + L.T("Open Roblox and leave this window minimized: when you close the game, it all goes back.");
            PlayText.Visibility = Visibility.Visible;
            _programs = _programs.Where(Programs.StillOpen).ToList();
            ShowPrograms();
        }
        finally { PlayButton.IsEnabled = true; }
    }

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        if (!_ready)
            return;
        (Turbo.Data.PlayPower, Turbo.Data.Reopen) = (PlayPower.IsChecked == true, Reopen.IsChecked == true);
        Turbo.Save();
    }

    // ---- The check-up ----------------------------------------------------------------------------

    private void ShowFindings(PcFacts facts)
    {
        var found = Checkup.Judge(facts);
        CheckSection.Description = found.Count == 0 ? L.T("Nothing. This PC is ready to play.")
            : found.Any(f => f.Important) ? L.T("The ones at the top matter the most.") : L.T("Nothing serious, but these may help.");
        Findings.Children.Clear();
        foreach (var finding in found)
        {
            Button? go = finding.Page is { } page ? Ui.Button(L.T("Take me there"), "Button.Secondary", () => _window.Navigate(page), L.F($"Take me there: {finding.Title}"))
                : finding.Link is { } link ? Ui.Button(L.T("Open settings"), "Button.Secondary", () => UI.Shell.Open(link, _window), L.F($"Open settings: {finding.Title}")) : null;
            var line = Ui.Line(finding.Title, finding.Advice, go is null ? Array.Empty<UIElement>() : new UIElement[] { go });
            foreach (var text in ((StackPanel)line.Children[1]).Children.OfType<TextBlock>())
                (text.TextTrimming, text.TextWrapping) = (TextTrimming.None, TextWrapping.Wrap);
            if (finding.Important)
                ((TextBlock)((StackPanel)line.Children[1]).Children[0]).SetResourceReference(TextBlock.ForegroundProperty, "Brush.Warning");
            Findings.Children.Add(line);
        }
    }

    // ---- FPS -------------------------------------------------------------------------------------

    private async void OnMeasure(object sender, RoutedEventArgs e)
    {
        MeasureButton.IsEnabled = false;
        try
        {
            var owners = Turbo.Pc.WindowOwners();
            if (Turbo.Pc.Processes(PlayMode.Player).FirstOrDefault(p => owners?.Contains(p.Pid) == true) is not { } player)
            {
                MeasureSection.Description = L.T("Open a game first, then come back and click Measure FPS.");
                return;
            }
            for (int left = 5; left > 0; left--)
            {
                MeasureSection.Description = L.F($"Go to the game now: counting starts in {left}…");
                await Task.Delay(1000);
            }
            MeasureSection.Description = L.F($"Counting frames for {MeasureFor.TotalSeconds:0} seconds. Stay in the game…");
            IntPtr game;
            using (var process = System.Diagnostics.Process.GetProcessById(player.Pid))
                game = process.MainWindowHandle;
            var times = await FrameMeter.MeasureAsync(game, MeasureFor);
            if (times is null)
                MeasureSection.Description = L.T("This Windows doesn't let other programs count frames. It needs Windows 10 version 1903 or newer.");
            else if (FrameStats.From(times) is not { } result)
                MeasureSection.Description = L.T("Almost no frames appeared. Was the game minimized, or closed? Try again with it on the screen.");
            else
            {
                Turbo.Data.Readings.Insert(0, new FrameReading { At = DateTime.Now, Fps = result.Fps, LowFps = result.LowFps, Setup = PlayMode.IsOn ? "play" : "" });
                if (Turbo.Data.Readings.Count > FrameStats.Keep)
                    Turbo.Data.Readings.RemoveRange(FrameStats.Keep, Turbo.Data.Readings.Count - FrameStats.Keep);
                Turbo.Save();
                MeasureSection.Description = Turbo.Pc.CurrentDisplayMode() is { } screen && result.Fps >= screen.Hz * 0.97
                    ? L.F($"{result.Fps:0} FPS. That is all your screen can show ({screen.Hz} Hz), so the game may be doing even better.")
                    : L.F($"{result.Fps:0} FPS. The slowest moments were at {result.LowFps:0}.");
                ShowReadings();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MeasureSection.Description = L.T("The game closed before the end.");
        }
        finally { MeasureButton.IsEnabled = true; }
    }

    private void ShowReadings()
    {
        Readings.Children.Clear();
        foreach (var reading in Turbo.Data.Readings)
            Readings.Children.Add(Ui.Line(L.F($"{reading.Fps:0} FPS"),
                $"{reading.At:g}" + (reading.Setup == "play" ? ", " + L.T("with the PC ready") : "") + ", " + L.F($"slowest moments {reading.LowFps:0}")));
    }
}

/// <summary>Looks after the play mode whatever page is open.</summary>
public static class PlayTimer
{
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private static bool _busy;
    public static event EventHandler? Changed;

    static PlayTimer() => Timer.Tick += async (_, _) =>
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            if (await Task.Run(() => PlayMode.Tick(DateTime.UtcNow)))
            {
                Timer.Stop();
                Changed?.Invoke(null, EventArgs.Empty);
            }
        }
        catch (Exception ex) { Logger.Error("PlayTimer", ex); }
        finally { _busy = false; }
    };

    public static void Start() => Timer.Start();
    public static void Stop() => Timer.Stop();
}
