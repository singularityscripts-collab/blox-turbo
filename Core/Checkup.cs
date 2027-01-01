using System.Runtime.InteropServices;

namespace BloxCode.Core;

/// <summary>How the PC is, in numbers; null where it didn't say.</summary>
public sealed record PcFacts
{
    public long? MemoryTotal { get; init; }
    public long? MemoryFree { get; init; }
    public double? CpuBusy { get; init; }
    /// <summary>The program behind it, and how much of the processor it takes.</summary>
    public (string Name, double Cpu)? Busiest { get; init; }
    public (string Name, long Memory)? Biggest { get; init; }
    public long? DiskFree { get; init; }
    public long? DiskTotal { get; init; }
    public bool? HardDisk { get; init; }
    public int StartupPrograms { get; init; }
    public TimeSpan Uptime { get; init; }
    public bool OnBattery { get; init; }
    public bool BatterySaver { get; init; }
    public bool PowerSaverPlan { get; init; }
    /// <summary>How fast Windows lets the processor go, of its most.</summary>
    public double? CpuLimit { get; init; }
    public bool RecordsInBackground { get; init; }
}

/// <summary>Something that slows the PC, in English. <paramref name="Page"/> is where it is dealt with, when it is here.</summary>
public sealed record Finding(string Id, bool Important, string Title, string Advice, string? Page = null, string? Link = null);

public static class Checkup
{
    public static List<Finding> Judge(PcFacts pc)
    {
        var found = new List<Finding>();
        void Add(string id, bool important, string title, string advice, string? page = null, string? link = null) => found.Add(new Finding(id, important, title, advice, page, link));
        static string Gb(long bytes) => $"{bytes / 1073741824.0:0.#} GB";

        if (pc.BatterySaver)
            Add("saver", true, L.T("Battery saver is on"), pc.OnBattery ? L.T("It makes the PC slower on purpose. Plug it in, or turn the saver off to play.") : L.T("It makes the PC slower on purpose. Turn it off to play."), link: "ms-settings:batterysaver");
        else if (pc.OnBattery)
            Add("battery", true, L.T("Running on battery"), L.T("Most laptops go slower like this. Plug it in to play."));
        if (pc.PowerSaverPlan)
            Add("plan", true, L.T("Windows is saving power"), L.T("The power saver plan holds the processor back."), page: "Windows");
        if (pc.CpuLimit is < 0.75 && pc is { OnBattery: false, BatterySaver: false, PowerSaverPlan: false })   // Those hold it back too, and were said already.
            Add("limit", true, L.F($"The processor is held at {pc.CpuLimit * 100:0}% of its speed"), L.T("It is usually heat: clean the fans and keep the laptop on a hard surface. A power setting of Windows can also do it."), page: "Health");
        if (pc.DiskFree is { } free && pc.DiskTotal is > 0 and var size)
        {
            // A part of the drive, up to a point: 45 GB free on a big one are enough for Windows.
            if (free < 5L << 30 || free < Math.Min(size * 0.05, 20L << 30))
                Add("disk", true, L.F($"Only {Gb(free)} free on the Windows drive"), L.T("Windows slows down when it runs out of room, and updates fail."), page: "Clean");
            else if (free < Math.Min(size * 0.12, 50L << 30))
                Add("disk", false, L.F($"{Gb(free)} free on the Windows drive"), L.T("It works, but it is getting short."), page: "Space");
        }
        if (pc.MemoryTotal is > 0 and var total)
        {
            if (pc.MemoryFree is { } left && left < total * 0.15)
                Add("memory", true, L.F($"The memory is almost full: {Gb(left)} left of {Gb(total)}"),
                    pc.Biggest is { } big && big.Memory > 400L << 20 ? L.F($"The one using the most is {big.Name}, with {Gb(big.Memory)}.") : L.T("Close what you aren't using."), page: "Programs");
            else if (total < 7L << 30)
                Add("ram", false, L.F($"This PC has {Gb(total)} of memory"), L.T("It is little for today's games. More memory helps more than any setting."));
        }
        if (pc.CpuBusy is > 0.5)
            Add("cpu", true, L.F($"The processor is {pc.CpuBusy * 100:0}% busy, with Roblox closed"),
                // Windows' own work isn't among the programs: one with a small part of it isn't the reason.
                pc.Busiest is { Cpu: > 0.1 } busy && busy.Cpu > pc.CpuBusy / 3 ? L.F($"The one using the most is {busy.Name}.") : L.T("It may be an update or a scan. Wait a few minutes and look again."), page: "Programs");
        if (pc.HardDisk == true)
            Add("hdd", false, L.T("Windows is on a hard disk"), L.T("An SSD is the change that most speeds up an old PC."));
        if (pc.StartupPrograms > 6)
            Add("startup", false, L.F($"{pc.StartupPrograms} programs open with Windows"), L.T("Each one makes starting slower and stays using memory."), page: "Programs");
        if (pc.Uptime > TimeSpan.FromDays(7))
            Add("uptime", false, L.F($"The PC hasn't restarted for {pc.Uptime.TotalDays:0} days"), L.T("Use Restart, not Shut down: with Windows' fast startup, only Restart starts clean."));
        if (pc.RecordsInBackground)
            Add("recording", false, L.T("Windows is recording your games all the time"), L.T("It costs performance even if you never use the video."), page: "Windows");
        return found.OrderByDescending(f => f.Important).ToList();
    }

    /// <summary>How many more frames the last measurement with the PC ready had than the last one without; null until there are both.</summary>
    public static double? Gain(IReadOnlyList<FrameReading> readings) =>
        readings.FirstOrDefault(r => r.Setup == "play") is { } ready && readings.FirstOrDefault(r => r.Setup != "play") is { } before ? ready.Fps - before.Fps : null;

    public static async Task<PcFacts> LookAsync()
    {
        var watching = CpuBusyAsync(TimeSpan.FromSeconds(1.2));   // Both look at the same moment.
        var programs = await Programs.OpenAsync(TimeSpan.FromSeconds(1.2));
        double? busy = await watching;
        return await Task.Run(() =>
        {
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            bool known = GlobalMemoryStatusEx(ref memory);
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            var plan = Turbo.Pc.ActivePowerPlan();
            var busiest = programs.MaxBy(p => p.Cpu);
            var owners = Turbo.Pc.WindowOwners();
            bool playing = Turbo.Pc.Processes(PlayMode.Player).Any(p => owners?.Contains(p.Pid) == true);
            return new PcFacts
            {
                MemoryTotal = known ? (long)memory.TotalPhys : null,
                MemoryFree = known ? (long)memory.AvailPhys : null,
                CpuBusy = playing ? null : busy,
                Busiest = busiest is null ? null : (busiest.Name, busiest.Cpu),
                Biggest = programs.Count == 0 ? null : (programs[0].Name, programs[0].Memory),
                DiskFree = drive.AvailableFreeSpace,
                DiskTotal = drive.TotalSize,
                HardDisk = IsHardDisk(drive.Name),
                StartupPrograms = Startup.List().Count(i => i.IsOn),
                Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
                OnBattery = Turbo.Pc.OnBattery,
                BatterySaver = WindowsOptimizerSystem.BatterySaver == true,
                PowerSaverPlan = Turbo.Pc.PowerPlans().Any(p => p.Id == plan && p.IsPowerSaver),
                CpuLimit = CpuLimit(),
                RecordsInBackground = !Tweak.All.First(t => t.Key == "recording").IsOn,
            };
        });
    }

    /// <summary>How busy the processor is with everything but this app, which is working to find out.</summary>
    private static async Task<double?> CpuBusyAsync(TimeSpan watch)
    {
        var before = Environment.CpuUsage.TotalTime;
        if (!GetSystemTimes(out long idle1, out long kernel1, out long user1))
            return null;
        await Task.Delay(watch);
        if (!GetSystemTimes(out long idle2, out long kernel2, out long user2))
            return null;
        double all = kernel2 - kernel1 + (user2 - user1), ours = (Environment.CpuUsage.TotalTime - before).Ticks;   // Kernel time includes the idle time.
        return all <= 0 ? null : Math.Clamp(1 - (idle2 - idle1 + ours) / all, 0, 1);
    }

    private static double? CpuLimit()
    {
        int cpus = Environment.ProcessorCount, size = Marshal.SizeOf<ProcessorPower>();
        var info = new ProcessorPower[cpus];
        return CallNtPowerInformation(11, IntPtr.Zero, 0, info, size * cpus) != 0 || info.Any(i => i.MaxMhz == 0) ? null : info.Min(i => i.MhzLimit / (double)i.MaxMhz);
    }

    /// <summary>Whether reading somewhere else costs the disk time: only one with moving parts says yes.</summary>
    private static bool? IsHardDisk(string drive)
    {
        using var volume = CreateFile(@"\\.\" + drive.TrimEnd('\\'), 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (volume.IsInvalid)
            return null;
        byte[] query = new byte[12], answer = new byte[12];
        query[0] = 7;   // StorageDeviceSeekPenaltyProperty
        return DeviceIoControl(volume, 0x2D1400, query, query.Length, answer, answer.Length, out int read, IntPtr.Zero) && read >= 9 ? answer[8] != 0 : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPower { public uint Number, MaxMhz, CurrentMhz, MhzLimit, MaxIdleState, CurrentIdleState; }

    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("powrprof.dll")] private static extern uint CallNtPowerInformation(int level, IntPtr input, int inputSize, [Out] ProcessorPower[] output, int outputSize);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);
}
