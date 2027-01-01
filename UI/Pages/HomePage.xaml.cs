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
    private List<OpenProgram>? _programs;   // The ones on the list; null until it is made.
    private DateTime _listedAt;
    private static PcFacts? _facts;   // Kept between visits: looking takes two seconds.
    private static bool _measuring;   // Whatever page is open meanwhile.
    private static string _measured = "";   // How it goes, or how it ended.
    private static event Action? Measured;

    /// <summary>How the play mode is going, or how it ended; made when shown, as the language may change.</summary>
    internal static Func<string>? News { get; set; }

    public HomePage(MainWindow window)
    {
        _window = window;
        InitializeComponent();
        Localizer.Apply(this);
        (PlayPower.IsChecked, PlayMemory.IsChecked, Reopen.IsChecked) = (Turbo.Data.PlayPower, Turbo.Data.PlayMemory, Turbo.Data.Reopen);
        PowerRow.Visibility = Power.Best() is null ? Visibility.Collapsed : Visibility.Visible;
        ProgramList.Children.Add(Ui.Note(L.T("Looking…")));
        ShowPlaying();
        ShowReadings();
        // The mode may end while the page is open, or have ended while another one was.
        EventHandler changed = (_, _) => Dispatcher.BeginInvoke(ShowPlaying);
        Action measured = () =>
        {
            ShowMeasuring();
            ShowReadings();
        };
        // Programs may have opened or closed while the person was away: only the ones on the list are touched.
        EventHandler back = async (_, _) =>
        {
            if (DateTime.UtcNow - _listedAt > TimeSpan.FromSeconds(15) && PlayButton.IsEnabled && CheckButton.IsEnabled && !PlayMode.IsOn)
                await ListAsync();
        };
        Loaded += async (_, _) =>
        {
            PlayTimer.Changed += changed;
            Measured += measured;
            window.Activated += back;
            await LookAsync();
        };
        Unloaded += (_, _) =>
        {
            PlayTimer.Changed -= changed;
            Measured -= measured;
            window.Activated -= back;
        };
        if (_measuring)
            ShowMeasuring();
        if (_facts is not null)
            ShowFindings(_facts);
        _ready = true;
    }

    private async Task LookAsync()
    {
        CheckButton.IsEnabled = false;
        try
        {
            await ListAsync();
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

    /// <summary>Lists the programs with a window. The list stays as it is when there is nothing new on it.</summary>
    private async Task ListAsync()
    {
        try
        {
            _listedAt = DateTime.UtcNow;
            var found = (await Programs.OpenAsync(TimeSpan.FromMilliseconds(100))).Where(p => p.HasWindow).ToList();
            bool same = _programs is not null && _programs.Select(p => p.Path).ToHashSet().SetEquals(found.Select(p => p.Path));
            _programs = found;
            if (!same)
                ShowPrograms(found);
        }
        catch (Exception ex)
        {
            Logger.Error("HomePage::List", ex);
            _programs ??= new();   // Then none of them is touched.
        }
        ShowPlaying();
    }

    private void ShowPrograms(List<OpenProgram> programs)
    {
        using var rows = Motion.Remake(ProgramList);
        ProgramList.Children.Clear();
        foreach (var program in programs)
        {
            var roles = new Flow { VerticalAlignment = VerticalAlignment.Center };
            SettingsPage.Choices(roles, "role", PlayMode.RoleOf(program.Path), new[] { (PlayRole.StepBack, L.T("Step back")), (PlayRole.Leave, L.T("Leave it")), (PlayRole.Close, L.T("Close")) }, role => PlayMode.SetRole(program.Path, role));
            foreach (var choice in roles.Children.OfType<RadioButton>())   // Heard one by one, "Close" doesn't say what.
                System.Windows.Automation.AutomationProperties.SetName(choice, $"{program.Name}: {choice.Content}");
            ProgramList.Children.Add(Ui.Line(program.Name, Ui.Size(program.Memory), roles));
        }
        if (programs.Count == 0)
            ProgramList.Children.Add(Ui.Note(L.T("No other program with a window is open.")));
    }

    private void ShowPlaying()
    {
        bool on = PlayMode.IsOn;
        PlayButton.Content = on ? L.T("I'm done playing") : L.T("Get the PC ready");
        PlayButton.IsEnabled = on || _programs is not null;   // Nothing is touched before the person can see it on the list.
        PlayText.Text = News?.Invoke() ?? "";
        Motion.Show(PlayBox, PlayText.Text.Length > 0);
        Motion.Show(PlayTick, on, atOnce: true);
        ProgramList.IsEnabled = PlayPower.IsEnabled = PlayMemory.IsEnabled = !on;   // They only count at the start.
        _window.RefreshStatus();
    }

    private async void OnPlay(object sender, RoutedEventArgs e)
    {
        PlayButton.IsEnabled = ProgramList.IsEnabled = false;
        try
        {
            if (PlayMode.IsOn)
            {
                PlayTimer.Stop();
                await Task.Run(() => PlayMode.Stop());
                News = () => AppPages.Back(L.T("Everything is back to how it was."));
                await ListAsync();
                return;
            }
            PlayText.Text = L.T("Getting it ready…");
            Motion.Show(PlayBox, true);
            // Only the ones on the list: nothing is touched that the person didn't see.
            var seen = (_programs ?? new()).Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var did = await Task.Run(async () => await PlayMode.StartAsync((await Programs.OpenAsync(TimeSpan.FromMilliseconds(100))).Where(p => p.HasWindow && seen.Contains(p.Path)).ToList()));
            if (!PlayMode.IsOn)   // Stopped meanwhile, or not even started.
            {
                if (!Turbo.Saved)
                    AppPages.Refused(_window);
                return;
            }
            bool plug = !did.Power && Turbo.Pc.OnBattery && Turbo.Data.Playing is { } play && (play.PowerWaits || play.PowerOurs is not null);
            News = () => Tell(did, plug);
            PlayTimer.Start();
            await ListAsync();
        }
        catch (Exception ex)
        {
            Logger.Error("HomePage::Play", ex);
            await Task.Run(() => PlayMode.Stop());
            News = () => L.T("Windows didn't answer. Try again.");
        }
        finally { ShowPlaying(); }
    }

    private static string Tell(PlayStart start, bool plug)
    {
        var did = new List<string>();
        if (start.Power)
            did.Add(L.T("the PC is at full speed"));
        if (start.SteppedBack > 0)
            did.Add(start.SteppedBack == 1 ? L.T("1 program stepped back") : L.F($"{start.SteppedBack} programs stepped back"));
        if (start.Closed > 0)
            did.Add(start.Closed == 1 ? L.T("1 program closed") : L.F($"{start.Closed} programs closed"));
        if (start.Freed > 0)
            did.Add(L.F($"{Ui.Size(start.Freed)} of memory freed"));
        string text = did.Count > 0 ? L.F($"Ready: {string.Join(", ", did)}.") : L.T("Ready. There was little to change.");
        if (start.StillOpen.Count > 0)
            text += " " + L.F($"Still open: {string.Join(", ", start.StillOpen)}. Look there, it may be asking you something.");
        if (plug)
            text += " " + L.T("Plug the laptop in to have full speed.");
        return text + " " + L.T("Open Roblox and leave this window minimized: when you close the game, it all goes back.");
    }

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        if (!_ready)
            return;
        lock (Turbo.Gate)
            (Turbo.Data.PlayPower, Turbo.Data.PlayMemory, Turbo.Data.Reopen) = (PlayPower.IsChecked == true, PlayMemory.IsChecked == true, Reopen.IsChecked == true);
        Turbo.Save();
    }

    // ---- The check-up ----------------------------------------------------------------------------

    private void ShowFindings(PcFacts facts)
    {
        var found = Checkup.Judge(facts);
        CheckSection.Description = found.Count == 0 ? L.T("Nothing. This PC is ready to play.")
            : found.Any(f => f.Important) ? L.T("The ones at the top matter the most.") : L.T("Nothing serious, but these may help.");
        using var rows = Motion.Remake(Findings);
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
        _measuring = true;
        MeasureButton.IsEnabled = false;
        try
        {
            var owners = Turbo.Pc.WindowOwners();
            if (Turbo.Pc.Processes(PlayMode.Player).FirstOrDefault(p => owners?.Contains(p.Pid) == true) is not { } player)
            {
                Say(L.T("Open a game first, then come back and click Measure FPS."));
                return;
            }
            for (int left = 5; left > 0; left--)
            {
                Say(L.F($"Go to the game now: counting starts in {left}…"));
                await Task.Delay(1000);
            }
            Say(L.F($"Counting frames for {MeasureFor.TotalSeconds:0} seconds. Stay in the game…"));
            IntPtr game;
            using (var process = System.Diagnostics.Process.GetProcessById(player.Pid))
                game = process.MainWindowHandle;
            var times = game == IntPtr.Zero ? new() : await FrameMeter.MeasureAsync(game, MeasureFor);
            if (times is null)
                Say(L.T("This Windows doesn't let other programs count frames. It needs Windows 10 version 1903 or newer."));
            else if (FrameStats.From(times) is not { } result)
                Say(L.T("Almost no frames appeared. Was the game minimized, or closed? Try again with it on the screen."));
            else
            {
                lock (Turbo.Gate)
                {
                    Turbo.Data.Readings.Insert(0, new FrameReading { At = DateTime.Now, Fps = result.Fps, LowFps = result.LowFps, Setup = PlayMode.IsOn ? "play" : "" });
                    if (Turbo.Data.Readings.Count > FrameStats.Keep)
                        Turbo.Data.Readings.RemoveRange(FrameStats.Keep, Turbo.Data.Readings.Count - FrameStats.Keep);
                    Turbo.Save();
                }
                Say(Turbo.Pc.CurrentDisplayMode() is { } screen && result.Fps >= screen.Hz * 0.97
                    ? L.F($"{result.Fps:0} FPS. That is all your screen can show ({screen.Hz} Hz), so the game may be doing even better.")
                    : L.F($"{result.Fps:0} FPS. The slowest moments were at {result.LowFps:0}."));
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Say(L.T("The game closed before the end."));
        }
        catch (Exception ex)
        {
            Logger.Error("HomePage::Measure", ex);
            Say(L.T("Windows didn't answer. Try again."));
        }
        finally
        {
            _measuring = false;
            Measured?.Invoke();
        }
    }

    private static void Say(string text)
    {
        _measured = text;
        Measured?.Invoke();
    }

    /// <summary>On the page that is open now: it may not be the one where the button was clicked.</summary>
    private void ShowMeasuring()
    {
        MeasureSection.Description = _measured;
        MeasureButton.IsEnabled = !_measuring;
    }

    private void ShowReadings()
    {
        using var rows = Motion.Remake(Readings);
        Readings.Children.Clear();
        if (Checkup.Gain(Turbo.Data.Readings) is { } gain)
            Readings.Children.Add(Ui.Note(gain switch
            {
                >= 2 => L.F($"With the PC ready the game ran {gain:0} FPS faster than without."),
                <= -2 => L.F($"With the PC ready the game ran {-gain:0} FPS slower than without. Measure again: another place in the game changes it a lot."),
                _ => L.T("With the PC ready or not, the game ran about the same."),
            }));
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
            if (!PlayMode.IsOn)
                Timer.Stop();
            else if (await Task.Run(() => PlayMode.Tick(DateTime.UtcNow)))
            {
                Timer.Stop();
                HomePage.News = () => AppPages.Back(L.T("The game closed, and everything is back to how it was."));
                Changed?.Invoke(null, EventArgs.Empty);
            }
        }
        catch (Exception ex) { Logger.Error("PlayTimer", ex); }
        finally { _busy = false; }
    };

    public static void Start()
    {
        Timer.Start();
        Tell();   // The page where it was started may not be the one that is open now.
    }

    public static void Stop() => Timer.Stop();
    public static void Tell() => Changed?.Invoke(null, EventArgs.Empty);
}
