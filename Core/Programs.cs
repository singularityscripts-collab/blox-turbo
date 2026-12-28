using System.Diagnostics;

namespace BloxCode.Core;

/// <summary>A program that is open, all its processes together.</summary>
public sealed record OpenProgram(string Name, string Path, long Memory, double Cpu, IReadOnlyList<ProcessEntry> Processes, bool HasWindow);

public static class Programs
{
    // Windows itself, what its security depends on, and us.
    private static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "csrss", "wininit", "winlogon", "services", "lsass", "smss", "svchost", "system", "registry", "idle", "sihost", "ctfmon", "fontdrvhost",
        "audiodg", "taskmgr", "runtimebroker", "startmenuexperiencehost", "searchhost", "shellexperiencehost", "textinputhost", "applicationframehost", "systemsettings",
        "securityhealthsystray", "securityhealthservice", "msmpeng", "nissrv", "smartscreen", "bloxcode", "bloxturbo", "bloxcontas",
    };

    private static readonly string[] SecurityFolders =
    {
        "Windows Defender", "Microsoft Security Client", "Avast", "AVG", "Avira", "Bitdefender", "ESET", "Kaspersky", "Malwarebytes", "McAfee",
        "Norton", "Symantec", "Panda Security", "Sophos", "Trend Micro", "F-Secure", "Comodo", "Webroot",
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

    public static bool IsRoblox(string path) => Path.GetFileName(path).StartsWith("Roblox", StringComparison.OrdinalIgnoreCase);

    public static string FriendlyName(string path)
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
        var before = await Task.Run(CpuTimes);
        var clock = Stopwatch.StartNew();
        await Task.Delay(watch);
        return await Task.Run(() =>
        {
            var after = CpuTimes();
            double passed = Math.Max(0.05, clock.Elapsed.TotalSeconds) * Environment.ProcessorCount;
            var owners = Turbo.Pc.WindowOwners() ?? new HashSet<int>();
            var groups = new Dictionary<string, List<(ProcessEntry Entry, long Memory, double Cpu)>>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in Process.GetProcesses().Select(p => { using (p) return p.ProcessName; }).Distinct().Where(n => !Never.Contains(n)).ToList())
                foreach (var entry in Turbo.Pc.Processes(name))
                {
                    if (Turbo.Pc.PathOf(entry) is not { } path || !IsAllowed(path))
                        continue;
                    double cpu = after.TryGetValue(entry.Pid, out var then) && before.TryGetValue(entry.Pid, out var first) ? (then - first).TotalSeconds / passed : 0;
                    if (!groups.TryGetValue(path, out var list))
                        groups[path] = list = new();
                    list.Add((entry, MemoryOf(entry.Pid), Math.Clamp(cpu, 0, 1)));
                }
            return groups.Select(g => new OpenProgram(FriendlyName(g.Key), g.Key, g.Value.Sum(p => p.Memory), Math.Min(1, g.Value.Sum(p => p.Cpu)),
                    g.Value.Select(p => p.Entry).ToList(), g.Value.Any(p => owners.Contains(p.Entry.Pid))))
                .OrderByDescending(p => p.Memory).ToList();
        });
    }

    private static Dictionary<int, TimeSpan> CpuTimes()
    {
        var times = new Dictionary<int, TimeSpan>();
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                try { times[process.Id] = process.TotalProcessorTime; }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
        return times;
    }

    /// <summary>Its own memory, not counting what it shares with others.</summary>
    private static long MemoryOf(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return Math.Min(process.WorkingSet64, process.PrivateMemorySize64);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return 0; }
    }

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
        Thread.Sleep(300);
        return !StillOpen(program);
    }

    public static bool StillOpen(OpenProgram program) =>
        program.Processes.GroupBy(p => p.Name).Any(g => Turbo.Pc.Processes(g.Key).Any(now => g.Any(p => p.Pid == now.Pid && p.StartedAt == now.StartedAt)));
}
