using System.Text.Json;
using System.Text.Json.Serialization;

namespace BloxCode.Core;

public enum AppTheme { System, Light, Dark }

/// <summary>Blox Code's looks: an assembly manual, or a level of Bit's game. Virada is only there, but its name comes in Blox Code's settings.</summary>
public enum AppStyle { Manual, Fase, Virada }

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

/// <summary>How reading a file went. Held: it is there, but Windows didn't let it be read, so nothing may be written over it.</summary>
public enum Reading { Fine, Missing, Damaged, Held }

/// <summary>
/// Every choice kept as text. One this version doesn't know, from a newer one or written by hand, reads as the first there is:
/// it must not cost the person everything else in the file.
/// </summary>
public sealed class KnownEnums : JsonConverterFactory
{
    public override bool CanConvert(Type type) => type.IsEnum;
    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) => (JsonConverter)Activator.CreateInstance(typeof(Known<>).MakeGenericType(type))!;

    private sealed class Known<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            string? text = reader.TokenType switch
            {
                JsonTokenType.String => reader.GetString(),
                JsonTokenType.Number when reader.TryGetInt32(out int number) => number.ToString(),
                _ => null,
            };
            reader.Skip();
            return Enum.TryParse(text, ignoreCase: true, out T value) && Enum.IsDefined(value) ? value : default;
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }
}

/// <summary>The settings and the state on disk. Only one window of each app is open at a time, so there is nobody to share them with.</summary>
public static class Store
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new KnownEnums() } };
    private static readonly object Sync = new();

    public static Settings Settings { get; private set; } = new();
    public static State State { get; private set; } = new();
    /// <summary>The settings on disk couldn't be read: these are the ones the app comes with.</summary>
    public static bool SettingsHeld { get; private set; }

    public static void Load()
    {
        (Settings, var how) = TryRead<Settings>(Paths.SettingsFile);
        SettingsHeld = how == Reading.Held;
        Settings.Style = Offered(Settings.Style);
        State = Read<State>(Paths.StateFile);
        if (how == Reading.Missing)
            TakeLookFromBloxCode(Path.Combine(Path.GetDirectoryName(Paths.Config)!, Paths.IsXdg ? "bloxcode" : "BloxCode", "Settings.json"));
    }

    /// <summary>The New Year's Eve look is only Blox Code's. It is a dress of the level, so that is the one that comes here.</summary>
    private static AppStyle Offered(AppStyle style) => style == AppStyle.Virada ? AppStyle.Fase : style;

    /// <summary>The first time, it looks like the Blox Code on this PC.</summary>
    public static void TakeLookFromBloxCode(string file)
    {
        if (!File.Exists(file))
            return;
        var theirs = Read<Settings>(file, keepDamaged: false);
        theirs.Style = Offered(theirs.Style);
        theirs.FrameBackdrop = WindowBackdrop.Off;
        theirs.AutoUpdate = true;   // A choice about Blox Code, not about this app.
        Settings = theirs;
    }

    /// <summary>Never over a file that is there and couldn't be read: the person's other choices are in it.</summary>
    public static bool SaveSettings() => !SettingsHeld && Write(Paths.SettingsFile, Settings);
    public static bool SaveState() => Write(Paths.StateFile, State);

    /// <summary>A file of the app; a missing or damaged one is the same as an empty one, and a damaged one is kept aside.</summary>
    public static T Read<T>(string path, bool keepDamaged = true) where T : new() => TryRead<T>(path, keepDamaged).Value;

    /// <summary>The same, telling an empty one from one that couldn't be read.</summary>
    public static (T Value, Reading How) TryRead<T>(string path, bool keepDamaged = true) where T : new()
    {
        lock (Sync)
        {
            try
            {
                return JsonSerializer.Deserialize<T>(ReadPatiently(path), Options) is { } value ? (value, Reading.Fine) : (new T(), Reading.Damaged);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return (new T(), Reading.Missing); }
            catch (JsonException ex)
            {
                Logger.Warn("Store::Read", $"{Path.GetFileName(path)}: {ex.Message}");
                if (keepDamaged)
                    try { File.Copy(path, path + ".damaged", overwrite: true); } catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { }
                return (new T(), Reading.Damaged);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warn("Store::Read", ex.Message);
                return (new T(), Reading.Held);
            }
        }
    }

    /// <summary>An antivirus or a backup may hold it for a moment; taken for empty, it would be written over.</summary>
    private static string ReadPatiently(string path)
    {
        for (int tries = 0; ; tries++)
            try
            {
                // Even while another program has it open to write: that alone is no reason to go without it.
                using var text = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                return text.ReadToEnd();
            }
            catch (Exception ex) when (ex is IOException and not (FileNotFoundException or DirectoryNotFoundException) or UnauthorizedAccessException && tries < 15) { Thread.Sleep(100); }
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
                // The one there may be held for a moment too.
                for (int tries = 0; ; tries++)
                    try
                    {
                        File.Move(temp, path, overwrite: true);
                        return true;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < 8) { Thread.Sleep(50); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Error("Store::Write", ex);
                return false;
            }
        }
    }
}
