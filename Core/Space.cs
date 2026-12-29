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
        var how = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };

        void Look(DirectoryInfo folder, SpaceFolder node)
        {
            ct.ThrowIfCancellationRequested();
            // Folders nested by the thousand, as a backup gone wrong leaves: better to miss them than to fall.
            if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            {
                space.Skipped++;
                return;
            }
            List<DirectoryInfo> inside = new();
            try
            {
                foreach (var entry in folder.EnumerateFileSystemInfos("*", how))
                {
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry is DirectoryInfo)
                        continue;   // A link: what is behind it is counted where it is, if it is here at all.
                    if (entry is DirectoryInfo next)
                    {
                        inside.Add(next);
                        continue;
                    }
                    var file = (FileInfo)entry;
                    // In OneDrive only: it shows a size and takes nothing here. (OFFLINE, RECALL_ON_DATA_ACCESS)
                    if (((int)file.Attributes & 0x401000) != 0)
                        continue;
                    long size = file.Length;
                    node.Loose += size;
                    bytes += size;
                    if (++space.Files % 2000 == 0)
                        progress?.Report((space.Files, bytes));
                    if (size < Worth || (top.Count == Keep && top.TryPeek(out _, out long least) && size <= least))
                        continue;
                    top.Enqueue(new CleanFile(file.FullName, size, file.LastWriteTimeUtc), size);
                    if (top.Count > Keep)
                        top.Dequeue();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { space.Skipped++; }
            node.Size = node.Loose;
            foreach (var next in inside)
            {
                var child = new SpaceFolder(next.Name, node);
                Look(next, child);
                node.Size += child.Size;
                if (child.Size >= Worth)
                    node.Folders.Add(child);
            }
            node.Folders.Sort((a, b) => b.Size.CompareTo(a.Size));
        }

        Look(new DirectoryInfo(root), space.Root);
        space.Biggest.AddRange(top.UnorderedItems.OrderByDescending(i => i.Priority).Select(i => i.Element));
        progress?.Report((space.Files, bytes));
        return space;
    }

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
