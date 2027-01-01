namespace BloxCode.Core;

/// <summary>An open source project that part of this app comes from. <paramref name="Use"/> in English; the page translates it.</summary>
public sealed record Credit(string Name, string Author, string Link, string Use);

public static class Credits
{
    public static IReadOnlyList<Credit> All { get; } = new Credit[]
    {
        new("MemCleaner", "DosX", "https://github.com/DosX-dev/MemCleaner", L.K("Freeing memory before the game.")),
        new("Sophia Script for Windows", "farag2", "https://github.com/farag2/Sophia-Script-for-Windows", L.K("Shift five times and the mouse without acceleration.")),
        new("Win11Debloat", "Raphire", "https://github.com/Raphire/Win11Debloat", L.K("The list of Windows' suggestions to turn off.")),
    };

    /// <summary>The copyright of each one and the license they share, which has to come along with the app.</summary>
    public static string Licenses()
    {
        using var stream = typeof(Credits).Assembly.GetManifestResourceStream("ThirdParty.txt");
        return stream is null ? "" : new StreamReader(stream).ReadToEnd().Trim();
    }
}
