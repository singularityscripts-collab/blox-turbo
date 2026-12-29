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
}

public sealed class TurboData
{
    public Dictionary<string, Original> Originals { get; set; } = new();
    public PlayUndo? Playing { get; set; }
    /// <summary>What Windows wouldn't let go back at the time, as the plug's power mode while on battery.</summary>
    public Original? PowerLater { get; set; }
    public bool PlayPower { get; set; } = true;
    public bool Reopen { get; set; } = true;
    /// <summary>By the program's file: what to do with it while playing. Those not here step back.</summary>
    public Dictionary<string, PlayRole> Roles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<FrameReading> Readings { get; set; } = new();
    public DateTime? CleanedAt { get; set; }
    public long CleanedBytes { get; set; }
}

public static class Turbo
{
    private static string File => Path.Combine(Paths.StateDir, "Turbo.json");
    public static TurboData Data { get; private set; } = new();
    /// <summary>Held while the data changes or is written: the play mode looks after itself away from the window.</summary>
    public static readonly object Gate = new();
    private static bool _unread;

    public static void Load()
    {
        lock (Gate)
        {
            // An antivirus or a backup may hold the file for a moment. Taken as empty, the next change would write over how Windows was.
            _unread = !Readable(File);
            if (_unread)
            {
                Logger.Warn("Turbo::Load", "Turbo.json can't be read now: nothing will be changed");
                return;
            }
            Read();
        }
    }

    private static bool Readable(string file)
    {
        for (int attempt = 0; attempt < 20; attempt++, Thread.Sleep(100))
            try
            {
                using var open = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return true;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    private static void Read()
    {
        Data = Store.Read<TurboData>(File);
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
            return !_unread && Store.Write(File, Data);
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
