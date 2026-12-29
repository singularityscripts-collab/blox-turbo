using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BloxCode.Core;

/// <summary>
/// One setting of Windows that this user can change without an administrator. "On" is the lighter choice. The first
/// change writes down how it was, and undoing goes back to exactly that, unless someone changed it since.
/// </summary>
public abstract class Tweak(string key, string title, string description)
{
    public string Key => key;
    /// <summary>In English; the page translates it.</summary>
    public string Title => title;
    public string Description => description;

    /// <summary>The setting now; null when it was never chosen.</summary>
    protected abstract string? Read();
    /// <summary>Null takes the choice away.</summary>
    protected abstract bool Write(string? value);
    protected abstract string OnValue { get; }
    protected abstract string OffValue { get; }
    /// <summary>What Windows does when nothing was chosen.</summary>
    protected virtual string Default => OffValue;
    public virtual bool IsAvailable => true;

    public bool IsOn => (Read() ?? Default) == OnValue;
    public bool IsChanged => Turbo.Data.Originals.ContainsKey(key);

    public bool Set(bool on)
    {
        if (on == IsOn)
            return true;
        lock (Turbo.Gate)
            return Change(on);
    }

    /// <summary>What undoing gives when the setting is <paramref name="now"/>: how it was, unless someone changed it since.</summary>
    protected virtual string? Back(Original original, string? now) => now == original.Ours ? original.Before : now;

    private bool Change(bool on)
    {
        string? now = Read();
        var originals = Turbo.Data.Originals;
        var original = new Original { Before = originals.TryGetValue(key, out var known) ? Back(known, now) : now };
        // Back to how it was: exactly that, which may be "never chosen".
        string? value = (original.Before ?? Default) == OnValue == on ? original.Before : on ? OnValue : OffValue;
        original.Ours = value;
        originals[key] = original;
        if (!Turbo.Save())
            return false;
        bool done = Write(value) && IsOn == on;
        if (!done || value == original.Before)
        {
            originals.Remove(key);
            Turbo.Save();
        }
        Logger.Info("Tweak", $"{key}: {now ?? "nothing"} -> {value ?? "nothing"}{(done ? "" : " refused")}");
        return done;
    }

    public void Undo()
    {
        lock (Turbo.Gate)
        {
            if (!Turbo.Data.Originals.TryGetValue(key, out var original))
                return;
            string? now = Read(), back = Back(original, now);
            if (back != now && !Write(back))
                return;   // Tried again another time.
            Turbo.Data.Originals.Remove(key);
            Turbo.Save();
        }
        Logger.Info("Tweak", $"{key}: undone");
    }

    public static IReadOnlyList<Tweak> All { get; } = new Tweak[]
    {
        new RegistryTweak("transparency", L.K("Windows without transparency"), L.K("The taskbar and menus become solid. It spares the graphics card."),
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", on: 0, off: 1, standard: 1, seen: true),
        new AnimationTweak("animations", L.K("Windows without animations"), L.K("Windows and menus open at once, instead of sliding.")),
        new RegistryTweak("recording", L.K("No recording in the background"), L.K("The Xbox Game Bar stops recording what you play all the time. Recording by hand still works."),
            @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled", on: 0, off: 1, standard: 0),
        new RegistryTweak("gamemode", L.K("Windows' Game Mode"), L.K("Windows holds back updates and other work while a game is in front."),
            @"Software\Microsoft\GameBar", "AutoGameModeEnabled", on: 1, off: 0, standard: 1),
        new PowerTweak("power", L.K("Best performance all the time"), L.K("The PC stops holding back to save power. On a laptop the battery lasts less and the fan runs more.")),
    };

    public static void UndoAll()
    {
        foreach (var tweak in All)
            try { tweak.Undo(); }
            catch (Exception ex) { Logger.Error("Tweak::Undo", ex); }   // The others still go back.
    }
}

public sealed class RegistryTweak(string key, string title, string description, string path, string name, int on, int off, int standard, bool seen = false) : Tweak(key, title, description)
{
    protected override string OnValue => on.ToString();
    protected override string OffValue => off.ToString();
    protected override string Default => standard.ToString();

    protected override string? Read()
    {
        using var folder = Turbo.User.OpenSubKey(path);
        return folder?.GetValue(name)?.ToString();
    }

    protected override bool Write(string? value)
    {
        try
        {
            using var folder = Turbo.User.CreateSubKey(path);
            if (value is null)
                folder.DeleteValue(name, throwOnMissingValue: false);
            else if (int.TryParse(value, out int number))
                folder.SetValue(name, number, RegistryValueKind.DWord);
            else
                return false;
            // WM_SETTINGCHANGE: whoever shows it, shows it now. Only for what is seen, as every window answers by drawing
            // itself again; and from another thread, as one that is stuck would hold this one.
            if (seen && !Paths.IsXdg)
                Task.Run(() => SendMessageTimeout(0xFFFF, 0x1A, 0, "ImmersiveColorSet", 2, 500, out _));   // SMTO_ABORTIFHUNG
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Logger.Warn("RegistryTweak", ex.Message);
            return false;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr first, string second, uint how, uint milliseconds, out IntPtr result);
}

/// <summary>"Animation effects" in Windows' settings: the menus' and the windows' own.</summary>
public sealed class AnimationTweak(string key, string title, string description) : Tweak(key, title, description)
{
    protected override string OnValue => "0/0";
    protected override string OffValue => "1/1";
    private static string? _pretend;   // In a test folder the screen is the real PC's.

    protected override string? Read()
    {
        if (Paths.IsXdg)
            return _pretend;
        var window = new AnimationInfo { Size = 8 };
        return SystemParametersInfo(0x1042, 0, out int content, 0) && SystemParametersInfo(0x48, 8, ref window, 0)
            ? $"{(content != 0 ? 1 : 0)}/{(window.Animate != 0 ? 1 : 0)}" : null;
    }

    protected override bool Write(string? value)
    {
        value ??= OffValue;
        if (Paths.IsXdg)
        {
            _pretend = value;
            return true;
        }
        const int keep = 3;   // SPIF_UPDATEINIFILE | SPIF_SENDCHANGE
        var window = new AnimationInfo { Size = 8, Animate = value.EndsWith('1') ? 1 : 0 };
        return SystemParametersInfo(0x1043, 0, value.StartsWith('1') ? 1 : 0, keep) & SystemParametersInfo(0x49, 8, ref window, keep);
    }

    public override bool IsAvailable => Read() is not null || Paths.IsXdg;

    [StructLayout(LayoutKind.Sequential)]
    private struct AnimationInfo { public int Size, Animate; }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static extern bool SystemParametersInfo(int what, int size, out int value, int how);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static extern bool SystemParametersInfo(int what, int size, nint value, int how);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static extern bool SystemParametersInfo(int what, int size, ref AnimationInfo value, int how);
}

/// <summary>A high performance plan where there is one, and "Best performance" in Windows' power mode where there isn't.</summary>
public sealed class PowerTweak(string key, string title, string description) : Tweak(key, title, description)
{
    // While the play mode has the power, this setting is the one that comes back after it.
    private static PlayUndo? Playing => Turbo.Data.Playing is { PowerBefore: not null, PowerOurs: not null } play && Power.Now() is { } now && Power.Back(play.PowerBefore, play.PowerOurs, now) != now ? play : null;

    protected override string? Read() => Playing is { } play ? Power.Back(play.PowerBefore!, play.PowerOurs!, Power.Now()!) : Power.Now();

    protected override bool Write(string? value)
    {
        if (value is null)
            return false;
        if (Playing is not { } play)
            return Power.Set(value);
        play.PowerBefore = value;
        return Turbo.Save();
    }

    protected override string? Back(Original original, string? now) =>
        original.Before is { } before && original.Ours is { } ours && now is not null ? Power.Back(before, ours, now) : base.Back(original, now);

    protected override string OnValue => Power.Best() ?? "none";
    protected override string OffValue => Power.Ordinary() ?? "none";
    public override bool IsAvailable => Power.Now() is not null && Power.Best() is not null;
}

/// <summary>Windows' power mode for the plug and for the battery. It keeps one for each: changing "the" mode changes only the one in use.</summary>
public interface IPowerModes
{
    Guid? Mode(bool plugged);
    bool SetMode(bool plugged, Guid mode);
}

public sealed class WindowsPowerModes : IPowerModes
{
    /// <summary>Null on a Windows without these calls.</summary>
    public static WindowsPowerModes? Here { get; } = Has() ? new() : null;

    private static bool Has() => NativeLibrary.TryLoad("powrprof.dll", typeof(WindowsPowerModes).Assembly, DllImportSearchPath.System32, out var library)
        && new[] { "PowerGetUserConfiguredACPowerMode", "PowerGetUserConfiguredDCPowerMode", "PowerSetUserConfiguredACPowerMode", "PowerSetUserConfiguredDCPowerMode" }.All(name => NativeLibrary.TryGetExport(library, name, out _));

    public Guid? Mode(bool plugged) => (plugged ? GetPlugged(out var mode) : GetBattery(out mode)) == 0 ? mode : null;
    public bool SetMode(bool plugged, Guid mode) => (plugged ? SetPlugged(ref mode) : SetBattery(ref mode)) == 0 && Mode(plugged) == mode;

    [DllImport("powrprof.dll", EntryPoint = "PowerGetUserConfiguredACPowerMode")] private static extern uint GetPlugged(out Guid mode);
    [DllImport("powrprof.dll", EntryPoint = "PowerGetUserConfiguredDCPowerMode")] private static extern uint GetBattery(out Guid mode);
    [DllImport("powrprof.dll", EntryPoint = "PowerSetUserConfiguredACPowerMode")] private static extern uint SetPlugged(ref Guid mode);
    [DllImport("powrprof.dll", EntryPoint = "PowerSetUserConfiguredDCPowerMode")] private static extern uint SetBattery(ref Guid mode);
}

/// <summary>How the PC spends power, as one word: "plan:…" or, over the balanced plan, "modes:plug/battery" ("mode:…" where Windows only tells the one in use).</summary>
public static class Power
{
    private static readonly Guid BestMode = new("ded574b5-45a0-4f42-8737-46345c09c238"), Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    private static bool ByPlan => Turbo.Pc.PowerPlans().Any(p => p.IsHighPerformance);

    public static string? Now() => ByPlan ? Turbo.Pc.ActivePowerPlan() is { } plan ? $"plan:{plan}" : null
        : Turbo.Pc.PowerMode() is { } mode ? Each() ?? $"mode:{mode}" : null;

    private static string? Each() => Turbo.Modes is { } modes && modes.Mode(plugged: true) is { } plug && modes.Mode(plugged: false) is { } battery ? $"modes:{plug}/{battery}" : null;

    private static string[]? Parts(string value) => value.StartsWith("modes:") && value[6..].Split('/') is [_, _] parts ? parts : null;

    /// <summary>What <paramref name="now"/> goes back to: how it was, where it still is as we left it. The plug and the battery each on its own.</summary>
    public static string Back(string before, string ours, string now) =>
        Parts(before) is { } was && Parts(ours) is { } left && Parts(now) is { } here
            ? $"modes:{(here[0] == left[0] ? was[0] : here[0])}/{(here[1] == left[1] ? was[1] : here[1])}"
            : now == ours ? before : now;

    /// <summary>Version 1.0.0 wrote down one mode, without saying whether it was the plug's or the battery's: it is the one that still is as it was left.</summary>
    public static (string? Before, string? Ours) Upgrade(string? before, string? ours) =>
        before?.StartsWith("mode:") == true && ours?.StartsWith("mode:") == true && before != ours && Now() is { } now && Parts(now) is { } here
            ? ($"modes:{(here[0] == ours[5..] ? before[5..] : here[0])}/{(here[1] == ours[5..] ? before[5..] : here[1])}", now) : (before, ours);

    /// <summary>For playing: the battery's own mode stays as it is.</summary>
    public static string? ForPlaying(string now) => Parts(now) is { } here ? $"modes:{BestMode}/{here[1]}" : Best();

    /// <summary>It only counts with the plug in, so it can stay on when it is pulled out.</summary>
    public static bool OnlyPlugged(string value) => Parts(value) is not null;

    /// <summary>The active one when it is of the fast kind already; else the first of them.</summary>
    public static string? Best()
    {
        var fast = Turbo.Pc.PowerPlans().Where(p => p.IsHighPerformance).ToList();
        if (fast.Count > 0)
            return $"plan:{(fast.FirstOrDefault(p => p.Id == Turbo.Pc.ActivePowerPlan()) ?? fast[0]).Id}";
        return Turbo.Pc.PowerMode() is null ? null : Each() is null ? $"mode:{BestMode}" : $"modes:{BestMode}/{BestMode}";
    }

    public static string? Ordinary()
    {
        if (!ByPlan)
            return Each() is null ? $"mode:{Guid.Empty}" : $"modes:{Guid.Empty}/{Guid.Empty}";
        var others = Turbo.Pc.PowerPlans().Where(p => !p.IsHighPerformance).ToList();
        return (others.FirstOrDefault(p => p.Id == Balanced) ?? others.FirstOrDefault(p => !p.IsPowerSaver) ?? others.FirstOrDefault()) is { } plan ? $"plan:{plan.Id}" : null;
    }

    public static bool Set(string value)
    {
        if (Parts(value) is { } both)
        {
            if (Turbo.Modes is not { } modes || !Guid.TryParse(both[0], out var plug) || !Guid.TryParse(both[1], out var battery))
                return false;
            // Only what is different: a refusal over one of them doesn't matter when it is right already.
            return (modes.Mode(plugged: true) == plug || modes.SetMode(plugged: true, plug)) & (modes.Mode(plugged: false) == battery || modes.SetMode(plugged: false, battery));
        }
        if (value.Split(':') is not [var kind, var id] || !Guid.TryParse(id, out var guid))
            return false;
        return kind == "plan" ? Turbo.Pc.SetPowerPlan(guid) : Turbo.Pc.SetPowerMode(guid);
    }
}
