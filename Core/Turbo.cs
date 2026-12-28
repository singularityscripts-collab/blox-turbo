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
    public List<TunedProgram> Tuned { get; set; } = new();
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

    public static void Load()
    {
        Data = Store.Read<TurboData>(File);
        // Edited by hand or half filled: no nulls past here.
        Data.Originals = (Data.Originals ?? new()).Where(o => o.Value is not null).ToDictionary(o => o.Key, o => o.Value);
        Data.Roles = new((Data.Roles ?? new()).Where(r => Enum.IsDefined(r.Value)), StringComparer.OrdinalIgnoreCase);
        Data.Readings = (Data.Readings ?? new()).Where(r => r is not null).Take(FrameStats.Keep).ToList();
        if (Data.Playing is { } playing)
        {
            playing.Tuned = (playing.Tuned ?? new()).Where(t => t?.Before is not null && t.Name is not null).ToList();
            playing.Closed = (playing.Closed ?? new()).Where(c => c is not null).ToList();
        }
    }

    public static bool Save() => Store.Write(File, Data);

    /// <summary>What reads and changes Windows. In a test folder it only reads.</summary>
    public static IOptimizerSystem Pc { get; set; } = Paths.IsXdg ? new ReadOnlyOptimizerSystem(new WindowsOptimizerSystem()) : new WindowsOptimizerSystem();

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
