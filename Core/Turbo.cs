using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace BloxCode.Core;

/// <summary>What a setting of Windows was before the app changed it, and what the app made of it.</summary>
public sealed class Original
{
    /// <summary>Null: it wasn't there.</summary>
    public string? Before { get; set; }
    public string? Ours { get; set; }
}

public enum PlayRole { StepBack, Leave, Close }

/// <summary>What has to be put back after playing. On disk before anything changes, so a crash can't leave the PC different.</summary>
public sealed class PlayUndo
{
    public string? PowerBefore { get; set; }
    public string? PowerOurs { get; set; }
    /// <summary>Started on battery, or unplugged since: more power waits for the plug.</summary>
    public bool PowerWaits { get; set; }
    public DateTime Since { get; set; }
    /// <summary>The files of the programs that stepped back: what they start meanwhile is born held back, as they are.</summary>
    public List<string> SteppedBack { get; set; } = new();
    public List<TunedProgram> Tuned { get; set; } = new();
    /// <summary>What to open again: a program's file, and after a "|" the name Windows knows it by when it came from the Store.</summary>
    public List<string> Closed { get; set; } = new();
}

public sealed class TunedProgram
{
    public int Pid { get; set; }
    public string Name { get; set; } = "";
    public DateTime StartedAt { get; set; }
    public ProcessTuning Before { get; set; } = new(ProcessTuning.Normal, null, 0, 0);
    public ProcessTuning? Ours { get; set; }
}

public sealed class TurboData
{
    public Dictionary<string, Original> Originals { get; set; } = new();
    public PlayUndo? Playing { get; set; }
    /// <summary>What Windows wouldn't let go back at the time, as the plug's power mode while on battery.</summary>
    public Original? PowerLater { get; set; }
    public bool PlayPower { get; set; } = true;
    public bool PlayMemory { get; set; } = true;
    public bool Reopen { get; set; } = true;
    /// <summary>By the program's file: what to do with it while playing. Those not here step back.</summary>
    public Dictionary<string, PlayRole> Roles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<FrameReading> Readings { get; set; } = new();
}

public static class Turbo
{
    private static string File => Path.Combine(Paths.StateDir, "Turbo.json");
    /// <summary>The same again: how Windows was before is nowhere else.</summary>
    private static string Copy => File + ".bak";
    public static TurboData Data { get; private set; } = new();
    /// <summary>Held while the data changes or is written: the play mode looks after itself away from the window.</summary>
    public static readonly object Gate = new();
    private static bool _unread;

    /// <summary>The last change is on the disk. When it isn't, nothing in Windows was changed either.</summary>
    public static bool Saved { get; private set; } = true;

    public static void Load()
    {
        lock (Gate)
        {
            var (data, how) = Store.TryRead<TurboData>(File);
            // An antivirus or a backup may hold the file. Taken as empty, the next change would write over how Windows was.
            _unread = how == Reading.Held;
            if (_unread)
                Logger.Warn("Turbo::Load", "Turbo.json can't be read now: nothing will be changed");
            if (how != Reading.Fine && Store.TryRead<TurboData>(Copy, keepDamaged: false) is (var copy, Reading.Fine))
            {
                // Undoing from an old one does no harm: it only touches what still is as the app left it.
                Logger.Warn("Turbo::Load", $"Turbo.json is {how}: its copy is used");
                data = copy;
            }
            else if (_unread)
                return;
            Data = data;
            Tidy();
            if (how == Reading.Fine && !System.IO.File.Exists(Copy))   // Written by a version that didn't keep one.
                Store.Write(Copy, Data);
        }
    }

    private static void Tidy()
    {
        // Edited by hand or half filled: no nulls past here.
        Data.Originals = (Data.Originals ?? new()).Where(o => o.Value is not null).ToDictionary(o => o.Key, o => o.Value);
        var roles = new Dictionary<string, PlayRole>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, role) in (Data.Roles ?? new()).Where(r => Enum.IsDefined(r.Value)))
            roles[Programs.Key(path)] = role;
        Data.Roles = roles;
        Data.Readings = (Data.Readings ?? new()).Where(r => r is not null).Take(FrameStats.Keep).ToList();
        if (Data.Playing is { } playing)
        {
            playing.Tuned = (playing.Tuned ?? new()).Where(t => t?.Before is not null && t.Name is not null).ToList();
            playing.Closed = (playing.Closed ?? new()).Where(c => c is not null).ToList();
            playing.SteppedBack = (playing.SteppedBack ?? new()).Where(p => p is not null).ToList();
            (playing.PowerBefore, playing.PowerOurs) = Power.Upgrade(playing.PowerBefore, playing.PowerOurs);
        }
        if (Data.Originals.TryGetValue("power", out var power))
            (power.Before, power.Ours) = Power.Upgrade(power.Before, power.Ours);
    }

    /// <summary>False when it couldn't be written: then nothing may be changed, as nothing would know how to undo it.</summary>
    public static bool Save()
    {
        lock (Gate)
        {
            Saved = !_unread && Store.Write(File, Data);
            if (Saved)
                Store.Write(Copy, Data);
            Comeback.Follow();
            return Saved;
        }
    }

    /// <summary>What reads and changes Windows. In a test folder it only reads.</summary>
    public static IOptimizerSystem Pc { get; set; } = Paths.IsXdg ? new ReadOnlyOptimizerSystem(new WindowsOptimizerSystem()) : new WindowsOptimizerSystem();

    private static IPowerModes? _modes;

    /// <summary>The power mode of the plug and of the battery, each on its own; null where Windows only speaks of the one in use.</summary>
    public static IPowerModes? Modes { get => _modes ?? (Pc is WindowsOptimizerSystem ? WindowsPowerModes.Here : null); set => _modes = value; }

    private static RegistryKey? _user;

    /// <summary>This user's part of the registry; in a test folder, a private file that starts empty.</summary>
    public static RegistryKey User => _user ??= Paths.IsXdg ? Private(Path.Combine(Paths.Base, "registry.dat")) : Registry.CurrentUser;

    public static RegistryKey Private(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        int error = RegLoadAppKey(file, out var handle, 0xF003F, 0, 0);
        return error == 0 ? RegistryKey.FromHandle(handle) : throw new System.ComponentModel.Win32Exception(error);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegLoadAppKey(string file, out SafeRegistryHandle key, int access, int options, int reserved);
}

/// <summary>
/// A power cut in the middle of a game leaves the PC at full speed, and the person may not open the app again for days.
/// While there is power to give back, Windows is asked to start the app once, without a window, at the next sign-in.
/// </summary>
public static class Comeback
{
    public const string Argument = "-giveback";
    private const string Once = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";

    /// <summary>With every save, so the request is there before the power changes and goes away with the last of it.</summary>
    public static void Follow() => Ask(Turbo.Data.Playing?.PowerOurs is not null || Turbo.Data.PowerLater is not null);

    /// <summary>Windows takes the request away before it starts the app: what still waits then, as for the plug, is asked again.</summary>
    public static void Ask(bool wanted)
    {
        try
        {
            using var key = wanted ? Turbo.User.CreateSubKey(Once) : Turbo.User.OpenSubKey(Once, writable: true);
            string command = $"\"{Paths.Process}\" {Argument}";
            if (!wanted)
                key?.DeleteValue(AppInfo.Id, throwOnMissingValue: false);
            else if (key!.GetValue(AppInfo.Id) as string != command)
                key.SetValue(AppInfo.Id, command);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { Logger.Warn("Comeback", ex.Message); }   // It goes back when the app is opened, as always.
    }
}
