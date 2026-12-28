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
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if (Directory.Exists(folder))
                foreach (string file in Directory.EnumerateFiles(folder).Where(f => !Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                    items.Add(new StartupItem(Path.GetFileNameWithoutExtension(file), file, Approved + "StartupFolder", Path.GetFileName(file), IsOn(Turbo.User, Approved + "StartupFolder", Path.GetFileName(file))));
        }
        return items.OrderBy(i => i.Approval is null).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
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
    private static string Friendly(string name, string command) => FileOf(command) is { } file && File.Exists(file) ? Programs.FriendlyName(file) : name;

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
        try
        {
            using var key = Turbo.User.CreateSubKey(item.Approval);
            string? now = key.GetValue(item.Value) is byte[] bytes ? Convert.ToHexString(bytes) : null;
            var originals = Turbo.Data.Originals;
            if (!originals.TryGetValue(item.Key, out var original) || original.Ours != now)
                original = new Original { Before = now };
            // 12 bytes: the state, then when it was switched off.
            var state = new byte[12];
            state[0] = on ? (byte)2 : (byte)3;
            if (!on)
                BitConverter.TryWriteBytes(state.AsSpan(4), DateTime.UtcNow.ToFileTimeUtc());
            bool back = on == (original.Before is null || (Convert.FromHexString(original.Before)[0] & 1) == 0);
            original.Ours = back ? original.Before : Convert.ToHexString(state);
            originals[item.Key] = original;
            if (!Turbo.Save())
                return false;
            Put(key, item.Value, original.Ours);
            if (back)
            {
                originals.Remove(item.Key);
                Turbo.Save();
            }
            Logger.Info("Startup::Set", $"{item.Value}: {(on ? "on" : "off")}");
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
        foreach (var (id, original) in Turbo.Data.Originals.Where(o => o.Key.StartsWith("startup:")).ToList())
        {
            if (id["startup:".Length..].Split('|', 2) is not [var path, var name] || !path.StartsWith(Approved, StringComparison.OrdinalIgnoreCase))
                continue;
            using var key = Turbo.User.CreateSubKey(path);
            string? now = key.GetValue(name) is byte[] bytes ? Convert.ToHexString(bytes) : null;
            if (now == original.Ours)
                Put(key, name, original.Before);
            Turbo.Data.Originals.Remove(id);
        }
        Turbo.Save();
    }
}
