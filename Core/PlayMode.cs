using System.Diagnostics;

namespace BloxCode.Core;

/// <summary>What getting ready did. <paramref name="StillOpen"/>: those asked to close that stayed, by name.</summary>
public sealed record PlayStart(int SteppedBack, int Closed, bool Power, long Freed, IReadOnlyList<string> StillOpen);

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
    // Going from one game to another closes Roblox and opens it again, and it takes a while to show its window.
    private static readonly TimeSpan Closed = TimeSpan.FromSeconds(15), Opening = TimeSpan.FromSeconds(60);
    private static readonly HashSet<ProcessEntry> Refused = new();   // Not asked again every few seconds.
    // Asked to close and still there: many ask whether to save first, and close once they are answered.
    private static readonly List<(OpenProgram Program, string Note, DateTime Until)> Answering = new();
    private static readonly TimeSpan Answer = TimeSpan.FromMinutes(3);
    private static readonly object Stopping = new();

    public static bool IsOn => Turbo.Data.Playing is not null;

    // Voice, music and recording go on while people play: held back, they stutter.
    private static readonly HashSet<string> Heard = new(StringComparer.OrdinalIgnoreCase)
    {
        "voicemod", "voicemoddesktop", "voicemeeter", "voicemeeterpro", "voicemeeter8", "voicemeeter8x64", "krisp", "nvidia broadcast", "nvidia overlay", "nvidia share", "wavelink", "steelseriessonar", "bdcam", "xsplit.core", "youtube music",
        "discord", "discordptb", "discordcanary", "spotify", "deezer", "tidal", "obs64", "obs32", "streamlabs desktop", "streamlabs obs", "medal", "guilded", "teams", "ms-teams", "ts3client_win64", "teamspeak", "mumble", "zoom", "skype", "telegram", "whatsapp", "whatsapp.root", "itunes", "applemusic", "vlc",
    };

    public static PlayRole DefaultRole(string path) => Heard.Contains(Path.GetFileNameWithoutExtension(path)) ? PlayRole.Leave : PlayRole.StepBack;

    public static PlayRole RoleOf(string path) => Turbo.Data.Roles.GetValueOrDefault(Programs.Key(path), DefaultRole(path));

    public static void SetRole(string path, PlayRole role)
    {
        lock (Turbo.Gate)
        {
            if (role == DefaultRole(path))
                Turbo.Data.Roles.Remove(Programs.Key(path));
            else
                Turbo.Data.Roles[Programs.Key(path)] = role;
            Turbo.Save();
        }
    }

    /// <summary>It may be stopped at any moment, by the person or because the app is closing: from then on it does nothing more.</summary>
    public static async Task<PlayStart> StartAsync(IReadOnlyList<OpenProgram> programs)
    {
        Stop();
        PlayUndo undo;
        bool power;
        lock (Turbo.Gate)
        {
            (_seen, _goneSince) = (false, null);
            Refused.Clear();
            Answering.Clear();
            undo = Turbo.Data.Playing = new PlayUndo { Since = DateTime.UtcNow };
            if (!Turbo.Save())   // Nothing would know how to undo it.
            {
                Turbo.Data.Playing = null;
                return new PlayStart(0, 0, false, 0, Array.Empty<string>());
            }
            power = Turbo.Data.PlayPower && PowerUp(undo);
        }
        var aside = programs.Where(p => RoleOf(p.Path) == PlayRole.StepBack).ToList();
        int back = StepAside(undo, aside);
        // All at once: each may take a while to say goodbye.
        var asked = programs.Where(p => p.HasWindow && RoleOf(p.Path) == PlayRole.Close).ToList();
        var left = await Task.WhenAll(asked.Select(p => CloseAsync(undo, p)));
        var stayed = asked.Where((_, i) => !left[i]).Select(p => p.Name).ToList();
        bool on;
        lock (Turbo.Gate)
            on = Turbo.Data.Playing == undo && Turbo.Data.PlayMemory;
        long freed = on ? await Memory.GiveBackAsync(aside.SelectMany(p => p.Processes)) : 0;
        Logger.Info("PlayMode", $"On: {back} stepped back, {asked.Count - stayed.Count} closed, power {(power ? "changed" : "as it was")}");
        return new PlayStart(back, asked.Count - stayed.Count, power, freed, stayed);
    }

    /// <summary>True when more power is in use now.</summary>
    private static bool PowerUp(PlayUndo undo)
    {
        Power.Settle();
        if (Power.Now() is not { } now || Power.ForPlaying(now) is not { } best || now == best)
            return false;
        bool battery = Turbo.Pc.OnBattery;
        undo.PowerWaits = battery && !Power.OnlyPlugged(now);
        if (undo.PowerWaits)
            return false;
        (undo.PowerBefore, undo.PowerOurs) = (now, best);
        if (Turbo.Save() && Power.Set(best))
            return !battery;
        (undo.PowerBefore, undo.PowerOurs) = (null, null);
        return false;
    }

    private static void PowerBack(PlayUndo undo)
    {
        Power.GiveBack(undo.PowerBefore, undo.PowerOurs);
        (undo.PowerBefore, undo.PowerOurs) = (null, null);
    }

    /// <summary>The plug was pulled out, or put in: a plan is for both, so on battery it goes back until then.</summary>
    private static void FollowPlug(PlayUndo undo)
    {
        bool battery = Turbo.Pc.OnBattery;
        if (battery && undo.PowerOurs is { } ours && !Power.OnlyPlugged(ours) && Power.Now(ours) == ours)
        {
            PowerBack(undo);
            undo.PowerWaits = true;
            Turbo.Save();
        }
        else if (!battery && undo.PowerWaits)
        {
            undo.PowerWaits = false;
            PowerUp(undo);
            Turbo.Save();
        }
    }

    /// <returns>How many of the programs stepped back.</returns>
    private static int StepAside(PlayUndo undo, IReadOnlyList<OpenProgram> programs)
    {
        lock (Turbo.Gate)
        {
            if (Turbo.Data.Playing != undo || programs.Count == 0)
                return 0;
            undo.SteppedBack.AddRange(programs.Select(p => p.Path));
            var tuned = Tune(undo, programs.SelectMany(p => p.Processes), StepBack);
            return programs.Count(p => p.Processes.Any(tuned.Contains));
        }
    }

    /// <summary>True when its windows are gone. One that goes on by the clock, as its X does in many, steps back there.</summary>
    private static async Task<bool> CloseAsync(PlayUndo undo, OpenProgram program)
    {
        string note = Programs.StoreName(program) is { } store ? $"{program.Path}|{store}" : program.Path;
        lock (Turbo.Gate)
        {
            if (Turbo.Data.Playing != undo)
                return false;
            undo.Closed.Add(note);   // Before it closes, so it opens again even if this ends right now.
            Turbo.Save();
        }
        bool gone = await Programs.CloseAsync(program, TimeSpan.FromSeconds(5));
        if (gone)
            return true;
        if (Turbo.Pc.WindowOwners() is { } owners && !program.Processes.Any(p => owners.Contains(p.Pid)))
        {
            StepAside(undo, new[] { program });
            return true;
        }
        lock (Turbo.Gate)
        {
            undo.Closed.Remove(note);
            Turbo.Save();
            if (Turbo.Data.Playing == undo)
                Answering.Add((program, note, DateTime.UtcNow + Answer));
        }
        return false;
    }

    /// <summary>Those that closed after the person answered them: they open again like the others.</summary>
    private static void HearAnswers(PlayUndo undo, DateTime now)
    {
        foreach (var asked in Answering.ToList())
        {
            bool closed = !Programs.StillOpen(asked.Program);
            if (!closed && now < asked.Until)
                continue;
            Answering.Remove(asked);
            if (!closed)
                continue;
            undo.Closed.Add(asked.Note);
            Turbo.Save();
        }
    }

    /// <summary>Every few seconds while it is on. True when Roblox has closed and everything was put back.</summary>
    public static bool Tick(DateTime now)
    {
        lock (Turbo.Gate)
        {
            if (Turbo.Data.Playing is not { } undo)
                return false;
            FollowPlug(undo);
            HearAnswers(undo, now);
            if (Turbo.Pc.WindowOwners() is not { } owners)
                return false;   // Windows didn't answer: the next time.
            // Without a window it is the one Roblox leaves in the tray, not a game, or one that is still opening.
            var all = Turbo.Pc.Processes(Player);
            var players = all.Where(p => owners.Contains(p.Pid)).ToList();
            if (players.Count > 0)
            {
                (_seen, _goneSince) = (true, null);
                Tune(undo, players, First, Unheld);
                return false;
            }
            if (!_seen || all.Any(p => p.StartedAt is { } started && now - started < Opening))
                return false;
            _goneSince ??= now;
            if (now - _goneSince < Closed)
                return false;
        }
        Stop();
        return true;
    }

    /// <summary>
    /// How a program would be if the one that started it weren't held back: Windows gives a new process the low priority
    /// and the low memory priority of its parent, and Roblox is often started by a browser that stepped back.
    /// </summary>
    public static ProcessTuning Unheld(ProcessTuning now) => now with
    {
        Priority = now.Priority is ProcessTuning.BelowNormal or ProcessTuning.Idle ? ProcessTuning.Normal : now.Priority,
        MemoryPriority = now.MemoryPriority is null ? null : NormalMemory,
    };

    private const uint NormalMemory = 5, HeldMemory = 2;

    public static ProcessTuning First(ProcessTuning now) => now with
    {
        MemoryPriority = now.MemoryPriority is null ? null : NormalMemory,
        Priority = now.Priority is ProcessTuning.Normal or ProcessTuning.BelowNormal or ProcessTuning.Idle ? ProcessTuning.AboveNormal : now.Priority,
        ThrottleControl = now.ThrottleControl | ProcessTuning.ExecutionSpeed,
        ThrottleState = now.ThrottleState & ~ProcessTuning.ExecutionSpeed,
    };

    public static ProcessTuning StepBack(ProcessTuning now) => now with
    {
        Priority = now.Priority is ProcessTuning.Normal or ProcessTuning.AboveNormal or ProcessTuning.High ? ProcessTuning.BelowNormal : now.Priority,
        MemoryPriority = now.MemoryPriority is { } memory ? Math.Min(memory, HeldMemory) : null,
        ThrottleControl = now.ThrottleControl | ProcessTuning.ExecutionSpeed,
        ThrottleState = now.ThrottleState | ProcessTuning.ExecutionSpeed,
    };

    /// <summary>Writes them all down first, then changes them: one trip to the disk, however many there are.</summary>
    /// <param name="before">What each goes back to, when it isn't how it is now.</param>
    /// <returns>Those that changed.</returns>
    private static HashSet<ProcessEntry> Tune(PlayUndo undo, IEnumerable<ProcessEntry> processes, Func<ProcessTuning, ProcessTuning> how, Func<ProcessTuning, ProcessTuning>? before = null)
    {
        var todo = new List<(ProcessEntry Process, ProcessTuning Wanted, TunedProgram Note)>();
        foreach (var process in processes)
        {
            if (process.StartedAt is not { } started || Refused.Contains(process) || Noted(undo, process))
                continue;
            if (Turbo.Pc.ReadTuning(process, out _) is not { } now || how(now) is var wanted && wanted == now)
                continue;
            todo.Add((process, wanted, new TunedProgram { Pid = process.Pid, Name = process.Name, StartedAt = started, Before = before?.Invoke(now) ?? now, Ours = wanted }));
        }
        var done = new HashSet<ProcessEntry>();
        if (todo.Count == 0)
            return done;
        undo.Tuned.AddRange(todo.Select(t => t.Note));
        bool written = Turbo.Save();
        foreach (var (process, wanted, note) in todo)
            if (written && Turbo.Pc.WriteTuning(process, wanted, out _))
                done.Add(process);
            else
            {
                undo.Tuned.Remove(note);
                Refused.Add(process);
            }
        if (done.Count < todo.Count)
            Turbo.Save();
        return done;
    }

    private static bool Noted(PlayUndo undo, ProcessEntry process) => undo.Tuned.Any(t => t.Pid == process.Pid && process.StartedAt is { } at && Same(at, t.StartedAt));

    private static bool Same(DateTime a, DateTime b) => Math.Abs((a - b).TotalSeconds) < 1;

    /// <summary>Puts everything back. At the start of the app it does what a crash left undone.</summary>
    public static void Stop(bool reopen = true)
    {
        lock (Stopping)   // Closing the app while the game's end is being dealt with waits for it.
        {
            List<string> closed;
            lock (Turbo.Gate)
            {
                if (Turbo.Data.Playing is not { } undo)
                    return;
                PowerBack(undo);
                foreach (var group in undo.Tuned.GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var running = Turbo.Pc.Processes(group.Key);
                    foreach (var tuned in group)
                        if (running.FirstOrDefault(p => p.Pid == tuned.Pid && p.StartedAt is { } at && Same(at, tuned.StartedAt)) is { } process)
                            GiveBack(process, tuned);
                }
                LetGo(undo);
                HearAnswers(undo, DateTime.UtcNow);
                Answering.Clear();
                closed = undo.Closed.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                Turbo.Data.Playing = null;
                Turbo.Save();
                Logger.Info("PlayMode", $"Off: {undo.Tuned.Count} processes back to normal");
            }
            if (reopen && Turbo.Data.Reopen)
                foreach (string program in closed)
                    Reopen(program.Split('|'));
        }
    }

    /// <summary>Back to how it was, except for what the program changed by itself: a browser hurries the tab in front and holds back the others.</summary>
    private static void GiveBack(ProcessEntry process, TunedProgram tuned)
    {
        if (Turbo.Pc.ReadTuning(process, out _) is not { } now)
            return;
        var (before, ours) = (tuned.Before, tuned.Ours ?? now);   // Version 1.3.0 and older didn't write down what they made of it.
        bool throttled = (now.ThrottleControl, now.ThrottleState) == (ours.ThrottleControl, ours.ThrottleState);
        var back = new ProcessTuning(now.Priority == ours.Priority ? before.Priority : now.Priority,
            now.MemoryPriority == ours.MemoryPriority ? before.MemoryPriority : now.MemoryPriority,
            throttled ? before.ThrottleControl : now.ThrottleControl, throttled ? before.ThrottleState : now.ThrottleState);
        if (back != now)
            Turbo.Pc.WriteTuning(process, back, out _);
    }

    /// <summary>What the programs that stepped back started meanwhile, their own pieces or other programs: born held back like them.</summary>
    private static void LetGo(PlayUndo undo)
    {
        var born = undo.SteppedBack.Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(path => Turbo.Pc.Processes(Path.GetFileNameWithoutExtension(path)).Where(p => path.Equals(Turbo.Pc.PathOf(p), StringComparison.OrdinalIgnoreCase)))
            .Concat(Programs.StartedBy(undo.Tuned.Select(t => (t.Pid, t.StartedAt))));
        foreach (var process in born.Distinct())
            if (process.StartedAt >= undo.Since && !Noted(undo, process) && Turbo.Pc.ReadTuning(process, out _) is { MemoryPriority: HeldMemory or null } now)
                Turbo.Pc.WriteTuning(process, now with
                {
                    Priority = now.Priority == ProcessTuning.BelowNormal ? ProcessTuning.Normal : now.Priority,
                    MemoryPriority = now.MemoryPriority is null ? null : NormalMemory,
                }, out _);
    }

    private static void Reopen(string[] closed)
    {
        string path = closed[0];
        if (!File.Exists(path) || Programs.HasWindowNow(path))   // The person opened it meanwhile.
            return;
        // A program of the Store only opens by its name there.
        var how = closed.Length > 1 ? new ProcessStartInfo(Programs.Explorer, $@"shell:AppsFolder\{closed[1]}") : new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) };
        try { Process.Start(how)?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { Logger.Warn("PlayMode::Reopen", ex.Message); }
    }
}
