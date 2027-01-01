using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BloxCode.Core;

public sealed class SpaceFolder(string name, SpaceFolder? parent)
{
    public string Name => name;
    public SpaceFolder? Parent => parent;
    public long Size { get; internal set; }
    /// <summary>Of the files directly in it.</summary>
    public long Loose { get; internal set; }
    public List<SpaceFolder> Folders { get; } = new();
    public string Path => parent is null ? name : System.IO.Path.Combine(parent.Path, name);
}

/// <summary>What takes the space of a drive. It only looks.</summary>
public sealed class Space
{
    public const long Worth = 20L << 20;   // Folders under this aren't kept: hundreds of thousands of them say nothing.
    private const int Keep = 5000;   // Enough for the biggest ones of any folder inside to be among them.

    public SpaceFolder Root { get; private init; } = null!;
    public List<CleanFile> Biggest { get; private init; } = new();
    public long Files { get; private set; }
    public long Skipped { get; private set; }

    /// <param name="progress">How many files so far, and how much they take.</param>
    public static Space Scan(string root, IProgress<(long Files, long Bytes)>? progress, CancellationToken ct)
    {
        var top = new PriorityQueue<CleanFile, long>();
        var space = new Space { Root = new SpaceFolder(root, null) };
        long bytes = 0;
        var buffer = new byte[16 << 10];
        // Windows keeps thousands of its files under two names each, in its own folder and in WinSxS: they take their space once.
        var seen = HasFileNumbers(root) ? new HashSet<long>() : null;

        void Look(string path, SpaceFolder node)
        {
            ct.ThrowIfCancellationRequested();
            // Folders nested by the thousand, as a backup gone wrong leaves: better to miss them than to fall.
            if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            {
                space.Skipped++;
                return;
            }
            var inside = new List<string>();
            try
            {
                foreach (var entry in Entries(path, buffer))
                {
                    // A link: what is behind it is counted where it is, if it is here at all. OneDrive's folders are marked too, and are no links.
                    if (entry.IsFolder)
                    {
                        if (!entry.IsLink)
                            inside.Add(entry.Name);
                        continue;
                    }
                    // In OneDrive only: it shows a size and takes nothing here. (OFFLINE, RECALL_ON_DATA_ACCESS)
                    if ((entry.Attributes & 0x401000) != 0 || (entry.Size >= Twice && entry.Number != 0 && seen?.Add(entry.Number) == false))
                        continue;
                    node.Loose += entry.Size;
                    bytes += entry.Size;
                    if (++space.Files % 2000 == 0)
                        progress?.Report((space.Files, bytes));
                    if (entry.Size < Worth || (top.Count == Keep && top.TryPeek(out _, out long least) && entry.Size <= least))
                        continue;
                    top.Enqueue(new CleanFile(Path.Combine(path, entry.Name), entry.Size, DateTime.FromFileTimeUtc(entry.Written)), entry.Size);
                    if (top.Count > Keep)
                        top.Dequeue();
                }
            }
            catch (Win32Exception ex) when (node.Parent is null) { throw new IOException(ex.Message, ex); }   // Nothing of it can be seen.
            catch (Win32Exception) { space.Skipped++; }
            node.Size = node.Loose;
            foreach (string name in inside)
            {
                var child = new SpaceFolder(name, node);
                Look(Path.Combine(path, name), child);
                node.Size += child.Size;
                if (child.Size >= Worth)
                    node.Folders.Add(child);
            }
            node.Folders.Sort((a, b) => b.Size.CompareTo(a.Size));
        }

        Look(root, space.Root);
        // Taken out in the middle, all that was left to see was refused: what was found isn't how it is.
        if (space.Skipped > 0 && !Directory.Exists(root))
            throw new IOException(new Win32Exception(3).Message);   // ERROR_PATH_NOT_FOUND
        space.Biggest.AddRange(top.UnorderedItems.OrderByDescending(i => i.Priority).Select(i => i.Element));
        progress?.Report((space.Files, bytes));
        return space;
    }

    private const long Twice = 16 << 10;   // Smaller ones counted twice change nothing, and remembering them all takes memory.

    private static bool HasFileNumbers(string root)
    {
        try { return new DriveInfo(Path.GetPathRoot(root)!).DriveFormat == "NTFS"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    // ---- What is in a folder ---------------------------------------------------------------------
    // Asked of Windows directly: .NET doesn't tell a link from a folder of OneDrive, nor which file it is that has two names.

    private readonly record struct Entry(string Name, uint Attributes, uint Tag, long Size, long Written, long Number)
    {
        public bool IsFolder => (Attributes & 0x10) != 0;
        /// <summary>To another place (the "name surrogate" bit): a junction, a symbolic link, a drive inside a folder.</summary>
        public bool IsLink => (Attributes & 0x400) != 0 && (Tag & 0x20000000) != 0;
    }

    private static List<Entry> Entries(string folder, byte[] buffer)
    {
        using var handle = CreateFile(@"\\?\" + folder, 1, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);   // FILE_LIST_DIRECTORY, everyone may go on using it, FILE_FLAG_BACKUP_SEMANTICS
        if (handle.IsInvalid)
            throw new Win32Exception();
        var found = new List<Entry>();
        int kind = 19, name = 88;   // FileIdExtdDirectoryInfo
        while (true)
        {
            if (!GetFileInformationByHandleEx(handle, kind, buffer, buffer.Length))
            {
                int error = Marshal.GetLastWin32Error();
                if (error is 18 or 2)   // No more, or nothing at all, not even itself: an empty drive.
                    return found;
                if (kind != 19 || found.Count > 0)
                    throw new Win32Exception(error);
                (kind, name) = (14, 68);   // FileFullDirectoryInfo: a kind of disk that doesn't number its files.
                continue;
            }
            for (int at = 0; ; )
            {
                var entry = buffer.AsSpan(at);
                var text = MemoryMarshal.Cast<byte, char>(entry.Slice(name, BitConverter.ToInt32(entry[60..])));
                if (text is not ("." or ".."))
                {
                    uint attributes = BitConverter.ToUInt32(entry[56..]);
                    long size = BitConverter.ToInt64(entry[40..]);
                    if ((attributes & 0xA00) != 0)   // Compressed, or with holes: what it really takes.
                        size = Math.Min(size, BitConverter.ToInt64(entry[48..]));
                    found.Add(new Entry(text.ToString(), attributes, BitConverter.ToUInt32(entry[(kind == 19 ? 68 : 64)..]), size, BitConverter.ToInt64(entry[24..]), kind == 19 ? BitConverter.ToInt64(entry[72..]) : 0));
                }
                int next = BitConverter.ToInt32(entry);
                if (next == 0)
                    break;
                at += next;
            }
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle folder, int kind, byte[] buffer, int size);

    /// <summary>What a well-known file or folder is, in English; null for the others.</summary>
    public static string? Explain(string path)
    {
        string name = Path.GetFileName(path.TrimEnd('\\')).ToLowerInvariant();
        bool atRoot = path.Count(c => c == '\\') == 1;
        return name switch
        {
            "hiberfil.sys" when atRoot => L.K("Windows': what lets the PC hibernate and start fast"),
            "pagefile.sys" or "swapfile.sys" when atRoot => L.K("Windows': memory it keeps on the disk"),
            "windows" when atRoot => L.K("Windows itself"),
            "windows.old" when atRoot => L.K("The Windows from before an upgrade. Windows' Storage settings can remove it."),
            "program files" or "program files (x86)" when atRoot => L.K("Installed programs"),
            "$recycle.bin" when atRoot => L.K("The Recycle Bin"),
            "system volume information" => L.K("Windows': restore points"),
            "winsxs" => L.K("Windows': parts for its updates. Deleting them breaks it."),
            _ => null,
        };
    }
}
