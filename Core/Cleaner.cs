using System.Runtime.InteropServices;

namespace BloxCode.Core;

public sealed record CleanFile(string Path, long Size, DateTime Changed);

/// <summary>A folder whose contents can go. With <paramref name="Whole"/> each thing directly in it goes or stays as one: a folder where anything is recent stays.</summary>
public sealed record CleanPlace(string Folder, TimeSpan OlderThan, bool Whole = false, string Pattern = "*");

/// <summary>A kind of leftovers. Texts in English; the page translates them.</summary>
public sealed record CleanGroup(string Key, string Title, string Description, IReadOnlyList<CleanPlace> Places, bool Ticked, string? BusyWith = null);

public sealed record CleanResult(long Freed, int Deleted, int InUse);

/// <summary>
/// Finds what programs leave behind and deletes it, only from the folders listed here. It never goes through a link to
/// another folder, and it deletes exactly the files that were shown: one that changed meanwhile stays.
/// </summary>
public static class Cleaner
{
    private static readonly TimeSpan Now = TimeSpan.Zero, Day = TimeSpan.FromDays(1), Days = TimeSpan.FromDays(3);

    /// <summary>In a test folder, places inside it: never the real ones.</summary>
    private static string Local => Paths.IsXdg ? Path.Combine(Paths.Home, "AppData", "Local") : Paths.LocalAppData;
    private static string Temp => Paths.IsXdg ? Path.Combine(Local, "Temp") : Path.GetTempPath();

    public static IReadOnlyList<CleanGroup> Groups()
    {
        string local = Local, temp = Temp;
        CleanPlace All(params string[] parts) => new(Path.Combine(parts.Prepend(local).ToArray()), Now);
        var browsers = new List<CleanPlace>();
        foreach (string root in new[] { @"Google\Chrome\User Data", @"Microsoft\Edge\User Data", @"BraveSoftware\Brave-Browser\User Data", @"Vivaldi\User Data" })
            foreach (string profile in Folders(Path.Combine(local, root)).Where(f => Path.GetFileName(f) is "Default" or "Guest Profile" || Path.GetFileName(f).StartsWith("Profile ")))
                browsers.AddRange(new[] { @"Cache\Cache_Data", @"Code Cache\js", @"Code Cache\wasm", "GPUCache" }.Select(c => new CleanPlace(Path.Combine(profile, c), Now)));
        foreach (string root in new[] { @"Opera Software\Opera Stable", @"Opera Software\Opera GX Stable" })
            browsers.AddRange(new[] { @"Cache\Cache_Data", @"Default\Cache\Cache_Data" }.Select(c => new CleanPlace(Path.Combine(local, root, c), Now)));
        browsers.AddRange(Folders(Path.Combine(local, @"Mozilla\Firefox\Profiles")).Select(p => new CleanPlace(Path.Combine(p, "cache2", "entries"), Now)));

        return new CleanGroup[]
        {
            new("temp", L.K("Leftovers of programs"), L.K("Windows' temporary folder. Only what nobody has touched for 3 days."), new[] { new CleanPlace(temp, Days, Whole: true) }, true),
            new("reports", L.K("Crash reports"), L.K("What programs saved when they crashed. Only their makers would read them."),
                new[] { All("CrashDumps"), All("Microsoft", "Windows", "WER", "ReportArchive"), All("Microsoft", "Windows", "WER", "ReportQueue") }, true),
            new("roblox", L.K("Roblox's temporary files"), L.K("Old logs, installers and pictures it keeps for later. Your settings stay. Games may load slower the first time."),
                new[] { new CleanPlace(Path.Combine(local, "Roblox", "logs"), Day, Pattern: "*.log"), new CleanPlace(Path.Combine(local, "Roblox", "logs", "crashes"), Day), All("Roblox", "Downloads"), new CleanPlace(Path.Combine(temp, "Roblox"), Now) }, true, PlayMode.Player + ",RobloxStudioBeta"),
            new("browsers", L.K("Browsers' saved pages"), L.K("Pictures and pages kept to open faster. Passwords, history and logins stay. Sites open slower the first time."), browsers, false, "chrome,msedge,brave,vivaldi,opera,firefox"),
            new("shaders", L.K("Games' prepared graphics"), L.K("Games make them again, and may stutter a little until they do. Worth it only when space is short."),
                new[] { All("D3DSCache"), All("NVIDIA", "DXCache"), All("NVIDIA", "GLCache"), All("AMD", "DxCache"), All("AMD", "DxcCache") }, false),
        };
    }

    private static IEnumerable<string> Folders(string path)
    {
        try { return Directory.Exists(path) ? Directory.GetDirectories(path) : Array.Empty<string>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// <summary>The program that has to close before this group can go, or null.</summary>
    public static string? Busy(CleanGroup group) => group.BusyWith?.Split(',').FirstOrDefault(name => Turbo.Pc.Processes(name).Count > 0);

    /// <summary>In the temporary folder, but not leftovers of programs: Roblox has its own group, and the others are ours.</summary>
    private static readonly HashSet<string> NotLeftovers = new(StringComparer.OrdinalIgnoreCase) { "Roblox", "BloxCode", "BloxTurbo", "BloxContas" };

    /// <summary>When this person's session began: what a program made since may still be in use, however old.</summary>
    private static DateTime SessionStart(DateTime now) => Turbo.Pc.Processes("explorer").Select(p => p.StartedAt).Min() ?? now;

    private static readonly EnumerationOptions Here = new() { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
    private static readonly EnumerationOptions Within = new() { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true, RecurseSubdirectories = true };

    /// <summary>What would go, the biggest first.</summary>
    public static List<CleanFile> Find(CleanGroup group, DateTime now, CancellationToken ct = default)
    {
        var found = new List<CleanFile>();
        foreach (var place in group.Places)
        {
            if (!IsSafe(place.Folder) || !Directory.Exists(place.Folder))
                continue;
            var limit = now - place.OlderThan;
            if (place.Whole && SessionStart(now) is var began && began < limit)
                limit = began;
            try
            {
                if (!place.Whole)
                {
                    found.AddRange(Files(new DirectoryInfo(place.Folder), place.Pattern, Within).Where(f => f.Changed <= limit));
                    continue;
                }
                foreach (var entry in new DirectoryInfo(place.Folder).EnumerateFileSystemInfos("*", Here))
                {
                    ct.ThrowIfCancellationRequested();
                    if (NotLeftovers.Contains(entry.Name))
                        continue;
                    var files = entry is DirectoryInfo folder ? Files(folder, "*", Within).ToList() : new() { Describe((FileInfo)entry) };
                    if (files.All(f => f.Changed <= limit))
                        found.AddRange(files);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Logger.Info("Cleaner::Find", ex.Message); }
        }
        return found.DistinctBy(f => f.Path).OrderByDescending(f => f.Size).ToList();
    }

    private static IEnumerable<CleanFile> Files(DirectoryInfo folder, string pattern, EnumerationOptions how) => folder.EnumerateFiles(pattern, how).Select(Describe);

    /// <summary>A copied file keeps its old date of writing, but was created now: the later of the two.</summary>
    private static CleanFile Describe(FileInfo file) =>
        new(file.FullName, file.Length, file.CreationTimeUtc > file.LastWriteTimeUtc ? file.CreationTimeUtc : file.LastWriteTimeUtc);

    /// <summary>Never a whole drive, the user's folder or Windows, whatever a variable of the system says.</summary>
    public static bool IsSafe(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
            return false;
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (full.Split('\\', '/').Length < 4)   // C:\Users\someone is three.
            return false;
        // Reached through a link, it could be anywhere.
        for (var up = new DirectoryInfo(full); up is not null; up = up.Parent)
            if (up.Exists && up.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return false;
        return new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData }
            .Select(Environment.GetFolderPath).All(p => p.Length == 0 || !(p + "\\").StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase));
    }

    public static CleanResult Delete(CleanGroup group, IReadOnlyList<CleanFile> files, IProgress<int>? progress = null)
    {
        long freed = 0;
        int deleted = 0, busy = 0, done = 0;
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = group.Places.Where(p => IsSafe(p.Folder)).Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.Folder))).ToList();
        foreach (var file in files)
        {
            if (++done % 50 == 0)
                progress?.Report(done);
            var root = roots.FirstOrDefault(r => file.Path.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            if (root is null)
                continue;
            try
            {
                var now = new FileInfo(file.Path);
                if (!now.Exists || now.Length != file.Size || Describe(now) != file || Linked(now.Directory, root))
                    continue;
                if (now.IsReadOnly)
                    now.IsReadOnly = false;
                now.Delete();
                freed += file.Size;
                deleted++;
                for (string? up = now.DirectoryName; up is not null && up.Length > root.Length; up = Path.GetDirectoryName(up))
                    folders.Add(up);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { busy++; }
        }
        // The deepest first; one with something left in it refuses, which is what is wanted.
        foreach (string folder in folders.OrderByDescending(f => f.Length))
            try { Directory.Delete(folder); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Logger.Info("Cleaner::Delete", $"{group.Key}: {deleted} files, {freed} bytes; {busy} in use");
        return new CleanResult(freed, deleted, busy);
    }

    /// <summary>A folder on the way that became a link since the search.</summary>
    private static bool Linked(DirectoryInfo? folder, string root)
    {
        for (; folder is not null && folder.FullName.Length > root.Length; folder = folder.Parent)
            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return true;
        return false;
    }

    // ---- The Recycle Bin -------------------------------------------------------------------------

    public static (long Bytes, long Count) RecycleBin()
    {
        if (Paths.IsXdg)
            return (0, 0);
        var info = new BinInfo { Size = Marshal.SizeOf<BinInfo>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? (info.Bytes, info.Count) : (0, 0);
    }

    public static bool EmptyRecycleBin() => !Paths.IsXdg && SHEmptyRecycleBin(IntPtr.Zero, null, 7) == 0;   // No question (asked already), no window, no sound.

    [StructLayout(LayoutKind.Sequential)]
    private struct BinInfo { public int Size; public long Bytes, Count; }

    [DllImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? drive, ref BinInfo info);
    [DllImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr window, string? drive, int how);
}
