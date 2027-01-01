using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BloxCode.Core;

public interface IMemory
{
    /// <summary>What is free now, in bytes; null when Windows doesn't say.</summary>
    long? Free();
    /// <summary>Asks Windows to take from a process the memory it isn't using. False when it isn't allowed.</summary>
    bool Trim(ProcessEntry process);
}

/// <summary>
/// Room in the memory before a game. The idea of asking each program for what it isn't using comes from MemCleaner, by
/// DosX (MIT, see Resources/ThirdParty.txt). Here it is done once, never over and over: a program that is being used
/// reads everything back at once, and that is a stutter.
/// </summary>
public static class Memory
{
    /// <summary>In a test folder the programs are the real PC's: none of them is touched.</summary>
    public static IMemory? Pc { get; set; } = Paths.IsXdg ? null : new WindowsMemory();

    /// <summary>Less than this is the ordinary coming and going.</summary>
    public const long Worth = 50L << 20;

    /// <summary>Windows writes part of it to the disk before counting it as free.</summary>
    public static TimeSpan Settling { get; set; } = TimeSpan.FromSeconds(1.5);

    /// <returns>How much more is free, in bytes; 0 when it isn't worth telling.</returns>
    public static async Task<long> GiveBackAsync(IEnumerable<ProcessEntry> processes)
    {
        if (Pc is not { } pc)
            return 0;
        long? before = pc.Free();
        int asked = await Task.Run(() => processes.Count(pc.Trim));
        if (asked == 0)
            return 0;
        await Task.Delay(Settling);
        long freed = pc.Free() - before ?? 0;
        Logger.Info("Memory", $"{asked} processes gave back memory: {freed >> 20} MB more free");
        return freed >= Worth ? freed : 0;
    }

    /// <summary>The ones that may be asked: voice, music and recording, and what the person chose to leave, stay as they are.</summary>
    public static IEnumerable<ProcessEntry> From(IEnumerable<OpenProgram> programs) =>
        programs.Where(p => PlayMode.RoleOf(p.Path) != PlayRole.Leave).SelectMany(p => p.Processes);
}

public sealed class WindowsMemory : IMemory
{
    public long? Free()
    {
        var status = new Status { Length = (uint)Marshal.SizeOf<Status>() };
        return GlobalMemoryStatusEx(ref status) ? (long)status.AvailPhys : null;
    }

    public bool Trim(ProcessEntry entry)
    {
        using var process = OpenProcess(0x1100, false, entry.Pid);   // PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION
        // The number may be another program's by now.
        if (process.IsInvalid || entry.StartedAt is not { } started || !GetProcessTimes(process, out long created, out _, out _, out _)
            || Math.Abs((DateTime.FromFileTimeUtc(created) - started.ToUniversalTime()).TotalSeconds) > 1)
            return false;
        return EmptyWorkingSet(process);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref Status status);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet")] private static extern bool EmptyWorkingSet(SafeProcessHandle process);
}
