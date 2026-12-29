using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;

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
    public static async Task<HealthReport> ReadAsync(CancellationToken ct = default)
    {
        var hardware = PowerShellAsync("""
            $d = @(Get-CimInstance -Namespace root/Microsoft/Windows/Storage -ClassName MSFT_PhysicalDisk -ErrorAction SilentlyContinue | Select-Object FriendlyName,MediaType,HealthStatus,Size)
            $t = @(Get-CimInstance Win32_PerfFormattedData_Counters_ThermalZoneInformation -ErrorAction SilentlyContinue | ForEach-Object { $_.HighPrecisionTemperature })
            ConvertTo-Json -Compress -Depth 3 @{ disks = $d; heat = $t }
            """, ct);
        var battery = BatteryAsync(ct);
        var (disks, celsius) = ParseHardware(await hardware);
        return new HealthReport(disks, await battery, celsius);
    }

    public static (List<DiskHealth> Disks, int? Celsius) ParseHardware(string json)
    {
        var disks = new List<DiskHealth>();
        int? celsius = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var disk in Many(doc.RootElement, "disks"))
                disks.Add(new DiskHealth(
                    disk.GetProperty("FriendlyName").GetString()?.Trim() ?? "?",
                    Number(disk, "MediaType") switch { 3 => false, 4 => true, _ => null },
                    Number(disk, "HealthStatus") switch { 0 => true, 1 or 2 => false, _ => null },
                    Number(disk, "Size") ?? 0));
            // Tenths of a kelvin. Some PCs answer with a fixed or absurd number: better nothing than that.
            var heats = Many(doc.RootElement, "heat").Where(h => h.ValueKind == JsonValueKind.Number).Select(h => h.GetDouble() / 10 - 273.15).Where(c => c is > 15 and < 115).ToList();
            celsius = heats.Count > 0 ? (int)Math.Round(heats.Max()) : null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { Logger.Warn("Health::Parse", ex.Message); }
        return (disks, celsius);

        static IEnumerable<JsonElement> Many(JsonElement root, string name) =>
            root.TryGetProperty(name, out var value) ? value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToList() : value.ValueKind == JsonValueKind.Null ? Array.Empty<JsonElement>() : new[] { value } : Array.Empty<JsonElement>();
        static long? Number(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : null;
    }

    private static async Task<BatteryHealth?> BatteryAsync(CancellationToken ct)
    {
        if (Turbo.Pc is null || !HasBattery())
            return null;
        string file = Path.Combine(Paths.Cache, "battery.xml");
        try
        {
            Directory.CreateDirectory(Paths.Cache);
            await RunAsync(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), new[] { "/batteryreport", "/xml", "/output", file }, ct);
            return File.Exists(file) ? ParseBattery(await File.ReadAllTextAsync(file, ct)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Logger.Warn("Health::Battery", ex.Message); return null; }
        finally { try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    public static BatteryHealth? ParseBattery(string xml)
    {
        try
        {
            var battery = XDocument.Parse(xml).Descendants().FirstOrDefault(e => e.Name.LocalName == "Battery");
            int? Read(string name) => int.TryParse(battery?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : null;
            // A new battery may hold a little more than it says; one that says nonsense says nothing.
            return Read("DesignCapacity") is > 0 and var design && Read("FullChargeCapacity") is > 0 and var full && full < design * 1.5
                ? new BatteryHealth(design, Math.Min(design, full), Read("CycleCount") is > 0 and var cycles ? cycles : null) : null;
        }
        catch (System.Xml.XmlException ex) { Logger.Warn("Health::ParseBattery", ex.Message); return null; }
    }

    private static bool HasBattery() => GetSystemPowerStatus(out var status) && (status.Flags & 128) == 0 && status.Flags != 255;

    private static Task<string> PowerShellAsync(string script, CancellationToken ct) =>
        RunAsync(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes("$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script)) }, ct);

    private static async Task<string> RunAsync(string exe, string[] args, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(40));
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        foreach (string arg in args)
            info.ArgumentList.Add(arg);
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(info)!;
        try
        {
            string text = await process.StandardOutput.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            return text;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            ct.ThrowIfCancellationRequested();
            return "";
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct PowerStatus { public byte Plugged, Flags, Percent, Saver; public int Left, Full; }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
}
