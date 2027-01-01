using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace BloxCode.Core;

/// <summary>A program that is open, all its processes together.</summary>
public sealed record OpenProgram(string Name, string Path, long Memory, double Cpu, IReadOnlyList<ProcessEntry> Processes, bool HasWindow);

public static partial class Programs
{
    // Windows itself, what its security depends on, and us.
    private static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "csrss", "wininit", "winlogon", "services", "lsass", "smss", "svchost", "system", "registry", "idle", "sihost", "ctfmon", "fontdrvhost",
        "audiodg", "taskmgr", "runtimebroker", "startmenuexperiencehost", "searchhost", "shellexperiencehost", "textinputhost", "applicationframehost", "systemsettings",
        "securityhealthsystray", "securityhealthservice", "sechealthui", "msmpeng", "nissrv", "smartscreen", "bloxcode", "bloxturbo", "bloxcontas",
    };

    private static readonly string[] SecurityFolders =
    {
        "Windows Defender", "Microsoft Security Client", "Avast", "AVG", "Avira", "Bitdefender", "ESET", "Kaspersky", "Malwarebytes", "McAfee",
        "Norton", "Symantec", "Panda Security", "Sophos", "Trend Micro", "F-Secure", "Comodo", "Webroot", "360", "PSafe", "TotalAV",
        "G DATA", "Emsisoft", "DrWeb", "K7 Computing", "Quick Heal", "CheckPoint", "Fortinet", "SentinelOne", "CrowdStrike",
        "Diebold", "Topaz OFD", "GbPlugin", "Trusteer",   // What banks install.
    };

    /// <summary>Whether it may be told to step back or close. One whose file can't be read runs above us: no.</summary>
    public static bool IsAllowed(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || Never.Contains(Path.GetFileNameWithoutExtension(path)) || IsRoblox(path))
            return false;
        string windows = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) + Path.DirectorySeparatorChar;
        return !path.StartsWith(windows, StringComparison.OrdinalIgnoreCase)
            && !path.Split('\\', '/').SkipLast(1).Any(folder => SecurityFolders.Any(s => folder.StartsWith(s, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Also the one from the Store, whose program has another name.</summary>
    public static bool IsRoblox(string path) => Path.GetFileName(path).StartsWith("Roblox", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\ROBLOXCORPORATION.", StringComparison.OrdinalIgnoreCase);

    /// <summary>The same for every version of a program that keeps each one in a folder of its own ("app-1.0.9168"), as many do.</summary>
    public static string Key(string path) => Version().Replace(path, "*");

    [GeneratedRegex(@"\d+(\.\d+)+")]
    private static partial Regex Version();

    private static readonly ConcurrentDictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What it calls itself. Remembered: it is written in the file, and an old disk takes its time.</summary>
    public static string FriendlyName(string path) => Names.GetOrAdd(path, ReadName);

    private static string ReadName(string path)
    {
        try
        {
            if (FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() is { Length: > 0 } name)
                return name;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { }
        return Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>The programs that may be touched, the biggest first. Takes <paramref name="watch"/>, to see how busy each one is.</summary>
    public static async Task<List<OpenProgram>> OpenAsync(TimeSpan watch)
    {
        var before = await Task.Run(() => Running().ToDictionary(p => p.Entry.Pid, p => p.Cpu));
        var clock = Stopwatch.StartNew();
        await Task.Delay(watch);
        return await Task.Run(() =>
        {
            double passed = Math.Max(0.05, clock.Elapsed.TotalSeconds) * Environment.ProcessorCount;
            var owners = Turbo.Pc.WindowOwners() ?? new HashSet<int>();
            var groups = new Dictionary<string, List<(ProcessEntry Entry, long Memory, double Cpu)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (entry, then, memory) in Running())
            {
                if (Turbo.Pc.PathOf(entry) is not { } path || !IsAllowed(path))
                    continue;
                double cpu = before.TryGetValue(entry.Pid, out var first) ? (then - first).TotalSeconds / passed : 0;
                if (!groups.TryGetValue(path, out var list))
                    groups[path] = list = new();
                list.Add((entry, memory, Math.Clamp(cpu, 0, 1)));
            }
            return groups.Select(g => new OpenProgram(FriendlyName(g.Key), g.Key, g.Value.Sum(p => p.Memory), Math.Min(1, g.Value.Sum(p => p.Cpu)),
                    g.Value.Select(p => p.Entry).ToList(), g.Value.Any(p => owners.Contains(p.Entry.Pid))))
                .OrderByDescending(p => p.Memory).ToList();
        });
    }

    /// <summary>This person's processes, in one look: asking Windows by each name takes over a hundred. The memory is its own, not counting what it shares.</summary>
    private static List<(ProcessEntry Entry, TimeSpan Cpu, long Memory)> Running()
    {
        var found = new List<(ProcessEntry, TimeSpan, long)>();
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                try
                {
                    if (process.SessionId == Session && !Never.Contains(process.ProcessName))
                        found.Add((new ProcessEntry(process.Id, process.ProcessName, process.StartTime.ToUniversalTime()), process.TotalProcessorTime, Math.Min(process.WorkingSet64, process.PrivateMemorySize64)));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }   // Ended, or it runs above us.
            }
        return found;
    }

    /// <summary>This person's processes that were started by these, or by what these started. Windows remembers who started each one even after that one ends.</summary>
    public static List<ProcessEntry> StartedBy(IEnumerable<(int Pid, DateTime StartedAt)> parents)
    {
        var found = new List<ProcessEntry>();
        using var look = CreateToolhelp32Snapshot(2, 0);   // TH32CS_SNAPPROCESS
        if (look.IsInvalid)
            return found;
        var all = new List<(int Pid, int Parent)>();
        var one = new Running32 { Size = Marshal.SizeOf<Running32>() };
        for (bool more = Process32First(look, ref one); more; more = Process32Next(look, ref one))
            all.Add((one.Pid, one.Parent));
        var children = all.ToLookup(p => p.Parent, p => p.Pid);
        // Another program may have the number of one that ended, as after the PC restarts: what that one started isn't meant.
        var todo = new Queue<(int Pid, DateTime StartedAt)>(parents.Where(p => children.Contains(p.Pid) && (Own(p.Pid) is not { } now || Math.Abs((now.StartedAt!.Value - p.StartedAt).TotalSeconds) <= 1)));
        var seen = new HashSet<int>(todo.Select(p => p.Pid));
        while (todo.TryDequeue(out var parent))
            foreach (int pid in children[parent.Pid])
                // Older than its parent: that one only got the number of the real one.
                if (!seen.Contains(pid) && Own(pid) is { } child && child.StartedAt >= parent.StartedAt)
                {
                    seen.Add(pid);
                    found.Add(child);
                    todo.Enqueue((pid, child.StartedAt.Value));
                }
        return found;
    }

    /// <summary>One of this person's processes; null when it ended, or runs above us.</summary>
    private static ProcessEntry? Own(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.SessionId == Session ? new ProcessEntry(pid, process.ProcessName, process.StartTime.ToUniversalTime()) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static readonly int Session = OwnSession();

    private static int OwnSession()
    {
        using var self = Process.GetCurrentProcess();
        return self.SessionId;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Running32
    {
        public int Size, Usage, Pid;
        public nint Heap;
        public int Module, Threads, Parent, Priority, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
    }

    private sealed class Snapshot() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [DllImport("kernel32.dll")] private static extern Snapshot CreateToolhelp32Snapshot(uint what, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] private static extern bool Process32First(Snapshot look, ref Running32 one);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] private static extern bool Process32Next(Snapshot look, ref Running32 one);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);

    /// <summary>Whether a program shows a window now, minimized or not.</summary>
    public static bool HasWindowNow(string path) => Turbo.Pc.WindowOwners() is { } owners
        && Turbo.Pc.Processes(Path.GetFileNameWithoutExtension(path)).Any(p => p.Pid != Environment.ProcessId && owners.Contains(p.Pid) && path.Equals(Turbo.Pc.PathOf(p), StringComparison.OrdinalIgnoreCase));

    /// <summary>Windows' own, wherever this app was started from.</summary>
    public static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>The name Windows opens a Store program by; null for all the others.</summary>
    public static string? StoreName(OpenProgram program)
    {
        if (!program.Path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            return null;
        foreach (var process in program.Processes)
        {
            using var handle = OpenProcess(0x1000, false, process.Pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            var name = new StringBuilder(200);
            uint length = (uint)name.Capacity;
            if (!handle.IsInvalid && GetApplicationUserModelId(handle, ref length, name) == 0 && name.Length > 0)
                return name.ToString();
        }
        return null;
    }

    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref uint length, StringBuilder name);

    /// <summary>Asks its windows to close, as their X does, and waits a little. True once nothing of it is left.</summary>
    public static async Task<bool> CloseAsync(OpenProgram program, TimeSpan patience)
    {
        foreach (var process in program.Processes)
            Turbo.Pc.AskToClose(process, hidden: false);
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < patience; await Task.Delay(200))
            if (!StillOpen(program))
                return true;
        return !StillOpen(program);
    }

    /// <summary>Ends what is left of it, as Task Manager does. What wasn't saved is lost: only after the person says so.</summary>
    public static bool End(OpenProgram program)
    {
        foreach (var process in program.Processes)
            if (!Turbo.Pc.End(process, out string? problem) && problem is not null)
                Logger.Info("Programs::End", $"{process.Name} ({process.Pid}): {problem}");
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(4); Thread.Sleep(200))
            if (!StillOpen(program))
                return true;
        return !StillOpen(program);
    }

    public static bool StillOpen(OpenProgram program) =>
        program.Processes.GroupBy(p => p.Name).Any(g => Turbo.Pc.Processes(g.Key).Any(now => g.Any(p => p.Pid == now.Pid && p.StartedAt == now.StartedAt)));
}
