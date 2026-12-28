using System.Reflection;

namespace BloxCode.Core;

/// <summary>Which of the apps this is. The rest of the kit is the same in all of them.</summary>
public static class AppInfo
{
    private static readonly Assembly Me = typeof(AppInfo).Assembly;

    /// <summary>"BloxTurbo": the program's file, its folder and its name in the registry.</summary>
    public static string Id { get; } = Me.GetName().Name!;

    /// <summary>"Blox Turbo": the name people see.</summary>
    public static string Name { get; } = Me.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? Id;

    public static string Exe => Id + ".exe";

    /// <summary>Its folder when it runs in a test folder.</summary>
    public static string Folder { get; } = Id.ToLowerInvariant();
}
