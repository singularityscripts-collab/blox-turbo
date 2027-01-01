using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BloxCode.Core;

public sealed record CleanFile(string Path, long Size, DateTime Changed);

/// <summary>A folder whose contents can go. With <paramref name="Whole"/> each thing directly in it goes or stays as one: a folder where anything is recent, or in use, stays.</summary>
/// <param name="Program">While it is open its place stays as it is, and the group's others can go.</param>
public sealed record CleanPlace(string Folder, TimeSpan OlderThan, bool Whole = false, string Pattern = "*", string? Program = null);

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
        foreach (var (root, program) in new[] { (@"Google\Chrome\User Data", "chrome"), (@"Microsoft\Edge\User Data", "msedge"), (@"BraveSoftware\Brave-Browser\User Data", "brave"), (@"Vivaldi\User Data", "vivaldi") })
            foreach (string profile in Folders(Path.Combine(local, root)).Where(f => Path.GetFileName(f) is "Default" or "Guest Profile" || Path.GetFileName(f).StartsWith("Profile ")))
                browsers.AddRange(new[] { @"Cache\Cache_Data", @"Code Cache\js", @"Code Cache\wasm", "GPUCache" }.Select(c => new CleanPlace(Path.Combine(profile, c), Now, Program: program)));
        foreach (string root in new[] { @"Opera Software\Opera Stable", @"Opera Software\Opera GX Stable" })
            browsers.AddRange(new[] { @"Cache\Cache_Data", @"Default\Cache\Cache_Data" }.Select(c => new CleanPlace(Path.Combine(local, root, c), Now, Program: "opera")));
        browsers.AddRange(Folders(Path.Combine(local, @"Mozilla\Firefox\Profiles")).Select(p => new CleanPlace(Path.Combine(p, "cache2", "entries"), Now, Program: "firefox")));

        return new CleanGroup[]
        {
            new("temp", L.K("Leftovers of programs"), L.K("Windows' temporary folder. Only what nobody has touched for 3 days."), IsTemporary(temp) ? new[] { new CleanPlace(temp, Days, Whole: true) } : Array.Empty<CleanPlace>(), true),
            new("reports", L.K("Crash reports"), L.K("What programs saved when they crashed. Only their makers would read them."),
                new[] { All("CrashDumps"), All("Microsoft", "Windows", "WER", "ReportArchive"), All("Microsoft", "Windows", "WER", "ReportQueue") }, true),
            new("roblox", L.K("Roblox's temporary files"), L.K("Old logs, installers and pictures it keeps for later. Your settings stay. Games may load slower the first time."),
                new[] { new CleanPlace(Path.Combine(local, "Roblox", "logs"), Day, Pattern: "*.log"), new CleanPlace(Path.Combine(local, "Roblox", "logs", "crashes"), Day), All("Roblox", "Downloads"), new CleanPlace(Path.Combine(temp, "Roblox"), Now) }, true, PlayMode.Player + ",RobloxPlayerInstaller,RobloxPlayerLauncher,RobloxStudioBeta,RobloxStudioInstaller"),
            new("browsers", L.K("Browsers' saved pages"), L.K("Pictures and pages kept to open faster. Passwords, history and logins stay. Sites open slower the first time."), browsers, false),
            new("shaders", L.K("Games' prepared graphics"), L.K("Games make them again, and may stutter a little until they do. Worth it only when space is short."),
                new[] { All("D3DSCache"), All("NVIDIA", "DXCache"), All("NVIDIA", "GLCache"), All("AMD", "DxCache"), All("AMD", "DxcCache") }, false),
        };
    }

    /// <summary>Someone may have pointed Windows' temporary folder at one of their own.</summary>
    public static bool IsTemporary(string folder) => folder.Split('\\', '/').Any(f => f.EndsWith("temp", StringComparison.OrdinalIgnoreCase) || f.EndsWith("tmp", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> Folders(string path)
    {
        try { return Directory.Exists(path) ? Directory.GetDirectories(path) : Array.Empty<string>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// <summary>The program that has to close before this group can go, or null.</summary>
    public static string? Busy(CleanGroup group) => group.BusyWith?.Split(',').FirstOrDefault(name => Turbo.Pc.Processes(name).Count > 0);

    /// <summary>Those whose own places in the group have to wait for them to close.</summary>
    public static IReadOnlyList<string> Open(CleanGroup group) => group.Places.Select(p => p.Program).OfType<string>().Distinct().Where(name => Turbo.Pc.Processes(name).Count > 0).ToList();

    /// <summary>Whether a file belongs to one of the programs that are <paramref name="open"/>.</summary>
    public static bool Waits(CleanGroup group, CleanFile file, IReadOnlyCollection<string> open) =>
        open.Count > 0 && group.Places.Any(p => p.Program is { } program && open.Contains(program) && file.Path.StartsWith(Root(p) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    private static string Root(CleanPlace place) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(place.Folder));

    /// <summary>
    /// In the temporary folder, but not leftovers of programs: Roblox has its own group, some are ours, and .net is where
    /// programs like this one keep pieces they load again and again, however old, without holding the files.
    /// </summary>
    private static readonly HashSet<string> NotLeftovers = new(StringComparer.OrdinalIgnoreCase) { "Roblox", "BloxCode", "BloxTurbo", "BloxContas", ".net" };

    /// <summary>When this person's session began: what a program made since may still be in use, however old. Explorer alone may have started again.</summary>
    private static DateTime SessionStart(DateTime now) => new[] { "explorer", "sihost", "taskhostw" }.SelectMany(name => Turbo.Pc.Processes(name)).Select(p => p.StartedAt).Min() ?? now;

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
                    foreach (var file in Files(new DirectoryInfo(place.Folder), place.Pattern, Within))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (file.Changed <= limit)
                            found.Add(file);
                    }
                    continue;
                }
                foreach (var entry in new DirectoryInfo(place.Folder).EnumerateFileSystemInfos("*", Here))
                {
                    ct.ThrowIfCancellationRequested();
                    if (NotLeftovers.Contains(entry.Name))
                        continue;
                    try
                    {
                        var files = new List<CleanFile>();
                        bool quiet = true;
                        foreach (var file in entry is DirectoryInfo folder ? Files(folder, "*", Within) : new[] { Describe((FileInfo)entry) })
                        {
                            ct.ThrowIfCancellationRequested();
                            files.Add(file);
                            if (!(quiet = file.Changed <= limit))
                                break;   // One is enough: the rest of a big folder in use isn't even looked at.
                        }
                        if (quiet)
                            found.AddRange(files);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // Its program is working on it: it stays.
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
        var open = Open(group);   // Asked again: it may have been opened since.
        var places = group.Places.Where(p => IsSafe(p.Folder)).Select(p => (Root: Root(p), Place: p)).ToList();
        var shown = files.ToHashSet();
        var whole = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (++done % 50 == 0)
                progress?.Report(done);
            var (root, place) = places.FirstOrDefault(p => file.Path.StartsWith(p.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            if (root is null)
                continue;
            if (place.Program is { } program && open.Contains(program))
            {
                busy++;
                continue;
            }
            bool checkedAlready = false;
            if (place.Whole && file.Path.IndexOf(Path.DirectorySeparatorChar, root.Length + 1) is > 0 and var end)
            {
                string folder = file.Path[..end];
                if (!whole.TryGetValue(folder, out bool quiet))
                    whole[folder] = quiet = !Linked(new DirectoryInfo(folder), root) && IsQuiet(folder, shown);
                if (!quiet)
                {
                    busy++;
                    continue;
                }
                checkedAlready = true;
            }
            bool locked = false;
            var now = new FileInfo(file.Path);
            try
            {
                if (!now.Exists || Describe(now) != file || Linked(now.Directory, root))
                    continue;
                // Some programs let what they have open be deleted under them. It is in use all the same: it stays.
                if (!checkedAlready && !IsFree(now))
                {
                    busy++;
                    continue;
                }
                locked = now.IsReadOnly;
                if (locked)
                    now.IsReadOnly = false;
                now.Delete();
                freed += file.Size;
                deleted++;
                for (string? up = now.DirectoryName; up is not null && up.Length > root.Length; up = Path.GetDirectoryName(up))
                    folders.Add(up);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                busy++;
                if (locked)
                    try { now.IsReadOnly = true; } catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
            }
        }
        // The deepest first; one with something left in it refuses, which is what is wanted.
        foreach (string folder in folders.OrderByDescending(f => f.Length))
            try { Directory.Delete(folder); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Logger.Info("Cleaner::Delete", $"{group.Key}: {deleted} files, {freed} bytes; {busy} in use");
        return new CleanResult(freed, deleted, busy);
    }

    /// <summary>Nothing in the folder is new, changed or open: half of a program's files gone is worse than all of them there.</summary>
    private static bool IsQuiet(string folder, HashSet<CleanFile> shown)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", Within).All(file => shown.Contains(Describe(file)) && IsFree(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Nobody has it open, nor runs it. Asked only for leave to delete it: opened to be read, an antivirus looks inside each
    /// one first, which takes some thirty times longer than deleting it.
    /// </summary>
    private static bool IsFree(FileInfo file)
    {
        using var handle = CreateFile(file.FullName.StartsWith(@"\\") ? file.FullName : @"\\?\" + file.FullName, 0x10000, 0, 0, 3, 0x200000, 0);   // DELETE, shared with nobody, itself when it is a link
        if (handle.IsInvalid)
            return false;
        if (file.IsReadOnly)
            return true;   // Windows would say no for that alone.
        // A program that runs, or a piece of one, doesn't count as open: marking it says so. The mark goes at once.
        byte mark = 1, none = 0;
        return SetFileInformationByHandle(handle, 4, ref mark, 1) && SetFileInformationByHandle(handle, 4, ref none, 1);   // FileDispositionInfo
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll")]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref byte value, int size);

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
