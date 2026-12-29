using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BloxCode.Core;

public sealed record DiskHealth(string Name, bool? IsSsd, bool? IsWell, long Size);
/// <summary>Capacities in mWh.</summary>
public sealed record BatteryHealth(int Design, int Full, int? Cycles)
{
    public int Percent => (int)Math.Round(100.0 * Full / Design);
}
public sealed record HealthReport(IReadOnlyList<DiskHealth> Disks, BatteryHealth? Battery, int? Celsius);

/// <summary>What Windows itself knows about the disks, the battery and the temperature. Nothing is changed; what the PC doesn't say stays unknown.</summary>
public static class Health
{
    /// <summary>Windows answers in a second or two; one that is stuck isn't waited for.</summary>
    public static Task<HealthReport> ReadAsync(CancellationToken ct = default) => Task.Run(Read, ct).WaitAsync(TimeSpan.FromSeconds(40), ct);

    private static HealthReport Read()
    {
        var disks = Ask(@"root\Microsoft\Windows\Storage", "SELECT FriendlyName, MediaType, HealthStatus, Size FROM MSFT_PhysicalDisk", "FriendlyName", "MediaType", "HealthStatus", "Size");
        // The raw one: the ready-made one takes two looks at every counter, for the same number.
        var heats = Ask(@"root\cimv2", "SELECT HighPrecisionTemperature FROM Win32_PerfRawData_Counters_ThermalZoneInformation", "HighPrecisionTemperature");
        return new HealthReport(disks.Select(Disk).ToList(), HasBattery() ? Battery() : null, Heat(heats.Select(h => h[0])));
    }

    /// <summary>What Windows' own management service answers, a row for each thing; nothing when it doesn't.</summary>
    private static List<string?[]> Ask(string place, string question, params string[] names)
    {
        var rows = new List<string?[]>();
        try
        {
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", throwOnError: true)!)!;
            foreach (dynamic row in locator.ConnectServer(".", place).ExecQuery(question))
            {
                var values = new string?[names.Length];
                for (int i = 0; i < names.Length; i++)
                    values[i] = Convert.ToString((object?)row.Properties_.Item(names[i]).Value, CultureInfo.InvariantCulture);
                rows.Add(values);
            }
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or TypeLoadException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { Logger.Warn("Health::Ask", $"{place}: {ex.Message}"); }
        return rows;
    }

    /// <summary>Name, kind, health and size, as the service writes them.</summary>
    public static DiskHealth Disk(string?[] row) => new(
        row[0]?.Trim() is { Length: > 0 } name ? name : "?",
        row[1] switch { "3" => false, "4" => true, _ => null },
        row[2] switch { "0" => true, "1" or "2" => false, _ => null },
        long.TryParse(row[3], NumberStyles.None, CultureInfo.InvariantCulture, out long size) ? size : 0);

    /// <summary>Tenths of a kelvin. Some PCs answer with a fixed or absurd number: better nothing than that.</summary>
    public static int? Heat(IEnumerable<string?> tenths)
    {
        var heats = tenths.Select(t => double.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out double n) ? n / 10 - 273.15 : 0).Where(c => c is > 15 and < 115).ToList();
        return heats.Count > 0 ? (int)Math.Round(heats.Max()) : null;
    }

    // ---- The battery -----------------------------------------------------------------------------

    /// <summary>A new battery may hold a little more than it says; one that says nonsense says nothing.</summary>
    public static BatteryHealth? Judge(long design, long full, long cycles) => design is > 0 and < int.MaxValue && full > 0 && full < design * 1.5
        ? new BatteryHealth((int)design, (int)Math.Min(design, full), cycles is > 0 and < 100_000 ? (int)cycles : null) : null;

    /// <summary>Asked of the battery itself, as Windows' own battery report does.</summary>
    private static BatteryHealth? Battery()
    {
        var kind = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");   // GUID_DEVCLASS_BATTERY
        if (CM_Get_Device_Interface_List_Size(out int length, ref kind, null, 0) != 0 || length <= 1)
            return null;
        var names = new char[length];
        if (CM_Get_Device_Interface_List(ref kind, null, names, length, 0) != 0)
            return null;
        foreach (string name in new string(names).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            using var battery = CreateFile(name, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            int wait = 0;
            // Its number changes when it is taken out and put back; the questions need it.
            if (battery.IsInvalid || !DeviceIoControl(battery, 0x294040, ref wait, 4, out int tag, 4, out _, IntPtr.Zero) || tag == 0)
                continue;
            var question = new BatteryQuestion { Tag = tag };   // BatteryInformation
            var info = new uint[9];
            if (DeviceIoControl(battery, 0x294044, ref question, Marshal.SizeOf<BatteryQuestion>(), info, 36, out int got, IntPtr.Zero) && got == 36
                && Judge(info[3], info[4], info[8]) is { } health)
                return health;
        }
        return null;
    }

    private static bool HasBattery() => GetSystemPowerStatus(out var status) && (status.Flags & 128) == 0 && status.Flags != 255;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte Plugged, Flags, Percent, Saver; public int Left, Full; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryQuestion { public int Tag, What, Rate; }

    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_List_SizeW")] private static extern int CM_Get_Device_Interface_List_Size(out int length, ref Guid kind, string? device, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_Interface_ListW")] private static extern int CM_Get_Device_Interface_List(ref Guid kind, string? device, [Out] char[] names, int length, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref int input, int inputSize, out int output, int outputSize, out int returned, IntPtr overlapped);
    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref BatteryQuestion input, int inputSize, [Out] uint[] output, int outputSize, out int returned, IntPtr overlapped);
}
