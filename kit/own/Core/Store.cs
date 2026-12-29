using System.Text.Json;
using System.Text.Json.Serialization;

namespace BloxCode.Core;

public enum AppTheme { System, Light, Dark }

/// <summary>Blox Code's two looks: an assembly manual, or a level of Bit's game.</summary>
public enum AppStyle { Manual, Fase }

public enum AccentColor { Mint, Sky, Violet, Rose, Amber }

public enum WindowBackdrop { Off, Mica, Acrylic }

/// <summary>What every app of the kit lets people choose.</summary>
public sealed class Settings
{
    public AppTheme Theme { get; set; } = AppTheme.System;
    public AppStyle Style { get; set; } = AppStyle.Manual;
    public AccentColor Accent { get; set; } = AccentColor.Mint;
    public WindowBackdrop FrameBackdrop { get; set; } = WindowBackdrop.Off;
    public AppLanguage Language { get; set; } = AppLanguage.System;
    public bool Animations { get; set; } = true;
    public bool AnimateMascot { get; set; } = true;
    public bool AutoUpdate { get; set; } = true;
}

public sealed class State
{
    public string? JustUpdatedTo { get; set; }
    public string? InstalledVersion { get; set; }
}

/// <summary>The settings and the state on disk. Only one window of each app is open at a time, so there is nobody to share them with.</summary>
public static class Store
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private static readonly object Sync = new();

    public static Settings Settings { get; private set; } = new();
    public static State State { get; private set; } = new();

    public static void Load()
    {
        bool first = !File.Exists(Paths.SettingsFile);
        Settings = Read<Settings>(Paths.SettingsFile);
        State = Read<State>(Paths.StateFile);
        if (first)
            TakeLookFromBloxCode(Path.Combine(Path.GetDirectoryName(Paths.Config)!, Paths.IsXdg ? "bloxcode" : "BloxCode", "Settings.json"));
    }

    /// <summary>The first time, it looks like the Blox Code on this PC.</summary>
    public static void TakeLookFromBloxCode(string file)
    {
        if (!File.Exists(file))
            return;
        var theirs = Read<Settings>(file, keepDamaged: false);
        theirs.FrameBackdrop = WindowBackdrop.Off;
        theirs.AutoUpdate = true;   // A choice about Blox Code, not about this app.
        Settings = theirs;
    }

    public static bool SaveSettings() => Write(Paths.SettingsFile, Settings);
    public static bool SaveState() => Write(Paths.StateFile, State);

    /// <summary>A file of the app; a missing or damaged one is the same as an empty one, and a damaged one is kept aside.</summary>
    public static T Read<T>(string path, bool keepDamaged = true) where T : new()
    {
        lock (Sync)
        {
            try
            {
                return File.Exists(path) ? JsonSerializer.Deserialize<T>(ReadPatiently(path), Options) ?? new T() : new T();
            }
            catch (JsonException ex)
            {
                Logger.Warn("Store::Read", $"{Path.GetFileName(path)}: {ex.Message}");
                if (keepDamaged)
                    try { File.Copy(path, path + ".damaged", overwrite: true); } catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { }
                return new T();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warn("Store::Read", ex.Message);
                return new T();
            }
        }
    }

    /// <summary>An antivirus or a backup may hold it for a moment; taken for empty, it would be written over.</summary>
    private static string ReadPatiently(string path)
    {
        for (int tries = 0; ; tries++)
            try { return File.ReadAllText(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < 10) { Thread.Sleep(100); }
    }

    /// <summary>Whole or not at all: a power cut never leaves half a file. False when it couldn't be written.</summary>
    public static bool Write<T>(string path, T value)
    {
        lock (Sync)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = path + ".tmp";
                using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write))
                {
                    JsonSerializer.Serialize(file, value, Options);
                    file.Flush(flushToDisk: true);
                }
                File.Move(temp, path, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Error("Store::Write", ex);
                return false;
            }
        }
    }
}
