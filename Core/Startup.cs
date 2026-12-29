using Microsoft.Win32;

namespace BloxCode.Core;

/// <summary>Something that opens with Windows. <paramref name="Approval"/> is where Windows keeps whether it is on; null when only an administrator can change it.</summary>
public sealed record StartupItem(string Name, string Command, string? Approval, string Value, bool IsOn)
{
    public string Key => $"startup:{Approval}|{Value}";
}

/// <summary>What opens with Windows for this user, switched on and off the way Task Manager does: nothing is removed.</summary>
public static class Startup
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<StartupItem> List()
    {
        var items = new List<StartupItem>();
        Read(Turbo.User, Run, Approved + "Run", items);
        if (!Paths.IsXdg)
        {
            Read(Registry.LocalMachine, Run, null, items);
            Read(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", null, items);
            Read(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Turbo.User, Approved + "StartupFolder", items);
            Read(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine, null, items);
        }
        return items.OrderBy(i => i.Approval is null).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>The shortcuts in one of Windows' two startup folders: this person's, or everyone's.</summary>
    private static void Read(string folder, RegistryKey root, string? approval, List<StartupItem> items)
    {
        try
        {
            if (folder.Length == 0 || !Directory.Exists(folder))
                return;
            foreach (string name in Directory.EnumerateFiles(folder).Select(f => Path.GetFileName(f)).Where(n => !n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                items.Add(new StartupItem(Path.GetFileNameWithoutExtension(name), Path.Combine(folder, name), approval, name, IsOn(root, Approved + "StartupFolder", name)));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { Logger.Warn("Startup::Read", ex.Message); }
    }

    private static void Read(RegistryKey root, string path, string? approval, List<StartupItem> items)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            foreach (string name in key?.GetValueNames() ?? Array.Empty<string>())
                if (name.Length > 0 && key!.GetValue(name) is string { Length: > 0 } command)
                    items.Add(new StartupItem(Friendly(name, command), command, approval, name,
                        IsOn(root, approval ?? Approved + (path.Contains("WOW6432") ? "Run32" : "Run"), name)));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { Logger.Warn("Startup::Read", ex.Message); }
    }

    /// <summary>The first byte says it: even is on, odd is off. Nothing there: on.</summary>
    private static bool IsOn(RegistryKey root, string approval, string value)
    {
        using var key = root.OpenSubKey(approval);
        return key?.GetValue(value) is not byte[] { Length: > 0 } state || (state[0] & 1) == 0;
    }

    /// <summary>The program's own name when its file can be read: "RobloxPlayerBeta" says less than "Roblox Game Client".</summary>
    private static string Friendly(string name, string command) => FileOf(command) is { } file && !OpensOthers.Contains(Path.GetFileNameWithoutExtension(file)) && File.Exists(file) ? Programs.FriendlyName(file) : name;

    // These only open something else: "Windows host process" or "Update" says less than the entry's own name.
    private static readonly HashSet<string> OpensOthers = new(StringComparer.OrdinalIgnoreCase) { "rundll32", "cmd", "conhost", "powershell", "pwsh", "wscript", "cscript", "mshta", "msiexec", "explorer", "java", "javaw", "update" };

    /// <summary>The program in a command line, quoted or not.</summary>
    public static string? FileOf(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.StartsWith('"'))
            return command.IndexOf('"', 1) is > 1 and var end ? command[1..end] : null;
        int exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? command[..(exe + 4)] : null;
    }

    public static bool Set(StartupItem item, bool on)
    {
        if (item.Approval is null)
            return false;
        lock (Turbo.Gate)
        try
        {
            using var key = Turbo.User.CreateSubKey(item.Approval);
            string? now = key.GetValue(item.Value) is byte[] bytes ? Convert.ToHexString(bytes) : null;
            var originals = Turbo.Data.Originals;
            var known = originals.GetValueOrDefault(item.Key);
            var original = new Original { Before = known is not null && known.Ours == now ? known.Before : now };
            // 12 bytes: the state, then when it was switched off.
            var state = new byte[12];
            state[0] = on ? (byte)2 : (byte)3;
            if (!on)
                BitConverter.TryWriteBytes(state.AsSpan(4), DateTime.UtcNow.ToFileTimeUtc());
            bool back = on == (original.Before is not { Length: > 0 } before || (Convert.FromHexString(before)[0] & 1) == 0);
            original.Ours = back ? original.Before : Convert.ToHexString(state);
            originals[item.Key] = original;
            bool done = Turbo.Save() && TryPut(key, item.Value, original.Ours);
            if (!done || back)
            {
                // Refused: what was written down before still counts.
                if (done || known is null)
                    originals.Remove(item.Key);
                else
                    originals[item.Key] = known;
                Turbo.Save();
            }
            Logger.Info("Startup::Set", $"{item.Value}: {(on ? "on" : "off")}{(done ? "" : " refused")}");
            return done;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Logger.Warn("Startup::Set", ex.Message);
            return false;
        }
    }

    private static bool TryPut(RegistryKey key, string name, string? hex)
    {
        try
        {
            Put(key, name, hex);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Logger.Warn("Startup::Set", ex.Message);
            return false;
        }
    }

    private static void Put(RegistryKey key, string name, string? hex)
    {
        if (hex is null)
            key.DeleteValue(name, throwOnMissingValue: false);
        else
            key.SetValue(name, Convert.FromHexString(hex), RegistryValueKind.Binary);
    }

    public static void UndoAll()
    {
        lock (Turbo.Gate)
        {
            foreach (var (id, original) in Turbo.Data.Originals.Where(o => o.Key.StartsWith("startup:")).ToList())
            {
                if (id["startup:".Length..].Split('|', 2) is not [var path, var name] || !path.StartsWith(Approved, StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    using var key = Turbo.User.CreateSubKey(path);
                    string? now = key.GetValue(name) is byte[] bytes ? Convert.ToHexString(bytes) : null;
                    if (now == original.Ours)
                        Put(key, name, original.Before);
                    Turbo.Data.Originals.Remove(id);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or FormatException)
                {
                    Logger.Warn("Startup::UndoAll", $"{name}: {ex.Message}");   // It stays written down, and the others go on.
                }
            }
            Turbo.Save();
        }
    }
}
