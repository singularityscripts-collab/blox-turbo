using System.Diagnostics;

namespace BloxCode.Core;

/// <summary>
/// "I'm going to play": more power, the other programs step back or close, Roblox goes first. All of it is written down
/// before it is done and put back when Roblox closes, when the person says so, or at the next start after a crash.
/// Everything happens outside Roblox, with ordinary calls of Windows.
/// </summary>
public static class PlayMode
{
    public const string Player = "RobloxPlayerBeta";
    private static bool _seen;
    private static DateTime? _goneSince;
    private static readonly TimeSpan Closed = TimeSpan.FromSeconds(15);

    public static bool IsOn => Turbo.Data.Playing is not null;

    // Voice, music and recording go on while people play: held back, they stutter.
    private static readonly HashSet<string> Heard = new(StringComparer.OrdinalIgnoreCase)
    {
        "discord", "discordptb", "discordcanary", "spotify", "obs64", "obs32", "teams", "ms-teams", "ts3client_win64", "teamspeak", "mumble", "zoom", "skype", "telegram", "whatsapp", "itunes", "applemusic", "vlc",
    };

    public static PlayRole DefaultRole(string path) => Heard.Contains(Path.GetFileNameWithoutExtension(path)) ? PlayRole.Leave : PlayRole.StepBack;

    public static PlayRole RoleOf(string path) => Turbo.Data.Roles.GetValueOrDefault(path, DefaultRole(path));

    public static void SetRole(string path, PlayRole role)
    {
        if (role == DefaultRole(path))
            Turbo.Data.Roles.Remove(path);
        else
            Turbo.Data.Roles[path] = role;
        Turbo.Save();
    }

    /// <returns>What it did: how many programs stepped back, how many closed, and whether the power changed.</returns>
    public static async Task<(int SteppedBack, int Closed, bool Power)> StartAsync(IReadOnlyList<OpenProgram> programs)
    {
        if (IsOn)
            Stop();
        (_seen, _goneSince) = (false, null);
        var undo = Turbo.Data.Playing = new PlayUndo();
        bool power = false;
        if (Turbo.Data.PlayPower && !Turbo.Pc.OnBattery && Power.Now() is { } now && Power.Best() is { } best && now != best)
        {
            (undo.PowerBefore, undo.PowerOurs) = (now, best);
            power = Turbo.Save() && Power.Set(best);
            if (!power)
                (undo.PowerBefore, undo.PowerOurs) = (null, null);
        }
        int back = 0, closed = 0;
        foreach (var program in programs)
        {
            var role = RoleOf(program.Path);
            if (role == PlayRole.StepBack)
                back += program.Processes.Count(p => Tune(p, StepBack)) > 0 ? 1 : 0;
            else if (role == PlayRole.Close && program.HasWindow && await Programs.CloseAsync(program, TimeSpan.FromSeconds(5)))
            {
                undo.Closed.Add(program.Path);
                Turbo.Save();
                closed++;
            }
        }
        Turbo.Save();
        Logger.Info("PlayMode", $"On: {back} stepped back, {closed} closed, power {(power ? "changed" : "as it was")}");
        return (back, closed, power);
    }

    /// <summary>Every few seconds while it is on. True when Roblox has closed and everything was put back.</summary>
    public static bool Tick(DateTime now)
    {
        if (!IsOn)
            return false;
        // Without a window it is the one Roblox leaves in the tray, not a game.
        var owners = Turbo.Pc.WindowOwners();
        var players = Turbo.Pc.Processes(Player).Where(p => owners?.Contains(p.Pid) != false).ToList();
        if (players.Count > 0)
        {
            (_seen, _goneSince) = (true, null);
            foreach (var player in players)
                Tune(player, First);
            return false;
        }
        if (!_seen)
            return false;
        _goneSince ??= now;
        if (now - _goneSince < Closed)
            return false;
        Stop();
        return true;
    }

    public static ProcessTuning First(ProcessTuning now) => now with
    {
        Priority = now.Priority is ProcessTuning.Normal or ProcessTuning.BelowNormal or ProcessTuning.Idle ? ProcessTuning.AboveNormal : now.Priority,
        ThrottleControl = now.ThrottleControl | ProcessTuning.ExecutionSpeed,
        ThrottleState = now.ThrottleState & ~ProcessTuning.ExecutionSpeed,
    };

    public static ProcessTuning StepBack(ProcessTuning now) => now with
    {
        Priority = now.Priority is ProcessTuning.Normal or ProcessTuning.AboveNormal or ProcessTuning.High ? ProcessTuning.BelowNormal : now.Priority,
        MemoryPriority = now.MemoryPriority is { } memory ? Math.Min(memory, 2) : null,
        ThrottleControl = now.ThrottleControl | ProcessTuning.ExecutionSpeed,
        ThrottleState = now.ThrottleState | ProcessTuning.ExecutionSpeed,
    };

    private static bool Tune(ProcessEntry process, Func<ProcessTuning, ProcessTuning> how)
    {
        var undo = Turbo.Data.Playing!;
        if (process.StartedAt is not { } started || undo.Tuned.Any(t => t.Pid == process.Pid && Same(t.StartedAt, started)))
            return false;
        if (Turbo.Pc.ReadTuning(process, out _) is not { } now || how(now) is var wanted && wanted == now)
            return false;
        var note = new TunedProgram { Pid = process.Pid, Name = process.Name, StartedAt = started, Before = now };
        undo.Tuned.Add(note);
        if (Turbo.Save() && Turbo.Pc.WriteTuning(process, wanted, out _))
            return true;
        undo.Tuned.Remove(note);
        return false;
    }

    private static bool Same(DateTime a, DateTime b) => Math.Abs((a - b).TotalSeconds) < 1;

    /// <summary>Puts everything back. At the start of the app it does what a crash left undone.</summary>
    public static void Stop(bool reopen = true)
    {
        if (Turbo.Data.Playing is not { } undo)
            return;
        if (undo.PowerOurs is not null && undo.PowerBefore is not null && Power.Now() == undo.PowerOurs)
            Power.Set(undo.PowerBefore);   // If it is something else, someone chose it meanwhile.
        foreach (var tuned in undo.Tuned)
            if (Turbo.Pc.Processes(tuned.Name).FirstOrDefault(p => p.Pid == tuned.Pid && p.StartedAt is { } at && Same(at, tuned.StartedAt)) is { } process)
                Turbo.Pc.WriteTuning(process, tuned.Before, out _);
        Turbo.Data.Playing = null;
        Turbo.Save();
        if (reopen && Turbo.Data.Reopen)
            foreach (string path in undo.Closed.Where(File.Exists))
            {
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) })?.Dispose(); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { Logger.Warn("PlayMode::Reopen", ex.Message); }
            }
        Logger.Info("PlayMode", $"Off: {undo.Tuned.Count} processes back to normal");
    }
}
