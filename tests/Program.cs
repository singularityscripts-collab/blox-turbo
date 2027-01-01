using System.Diagnostics;
using System.IO;
using BloxCode.Core;
using BugHunt;

if (Environment.GetEnvironmentVariable("TURBO_DUMMY") == "1")
{
    var thread = new Thread(() => new System.Windows.Application().Run(new System.Windows.Window { Title = "Turbo dummy", Width = 200, Height = 100, WindowState = System.Windows.WindowState.Minimized, ShowActivated = false }));
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    if (!thread.Join(60000))
        Environment.Exit(1);
    return 0;
}
if (args is ["--look"])   // The real folders, only counting.
{
    foreach (var g in Cleaner.Groups())
    {
        var watch = Stopwatch.StartNew();
        var files = Cleaner.Find(g, DateTime.UtcNow);
        Console.WriteLine($"{g.Key,-9} {files.Count,6} arquivos {files.Sum(f => f.Size) / 1048576.0,8:0.0} MB  {watch.ElapsedMilliseconds} ms  ocupado: {Cleaner.Busy(g)}  pastas: {string.Join(", ", files.Select(f => string.Join('\\', Path.GetRelativePath(Path.GetDirectoryName(g.Places.First(p => f.Path.StartsWith(p.Folder, StringComparison.OrdinalIgnoreCase)).Folder.TrimEnd('\\'))!, f.Path).Split('\\').Take(2))).Distinct().Take(8))}");
    }
    Console.WriteLine("lixeira " + Cleaner.RecycleBin());
    foreach (var item in Startup.List())
        Console.WriteLine($"{item.Name} | {(item.IsOn ? "ligado" : "desligado")} | {(item.Approval is null ? "do PC" : "da pessoa")}");
    return 0;
}

string sandbox = Path.Combine(Path.GetTempPath(), "bloxturbo-testes-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(sandbox);
Environment.SetEnvironmentVariable("BLOXCODE_LAYOUT", "xdg");
Environment.SetEnvironmentVariable("HOME", sandbox);
foreach (var v in new[] { "XDG_DATA_HOME", "XDG_CONFIG_HOME", "XDG_STATE_HOME", "XDG_CACHE_HOME" })
    Environment.SetEnvironmentVariable(v, null);
if (!Paths.Base.StartsWith(sandbox) || Turbo.Pc is not ReadOnlyOptimizerSystem)
    throw new Exception("Not in the sandbox: " + Paths.Base);

int bugs = 0, ok = 0;
async Task Check(string id, string name, Func<Task> body)
{
    if (args.Length > 0 && !args.Any(id.StartsWith))
        return;
    try { await body(); ok++; Console.WriteLine($"ok    {id} {name}"); }
    catch (Exception ex) { bugs++; Console.WriteLine($"BUG   {id} {name}\n      -> {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains(".cs:"))}"); }
}
void Expect(bool condition, string what) { if (!condition) throw new Exception(what); }
void Same<T>(T got, T wanted, string what) { if (!EqualityComparer<T>.Default.Equals(got, wanted)) throw new Exception($"{what}: {got}, not {wanted}"); }
(int, int, bool) Did(PlayStart did) => (did.SteppedBack, did.Closed, did.Power);
FakePc Pc() { var pc = new FakePc(); Turbo.Pc = pc; Turbo.Modes = null; Turbo.Data.Originals.Clear(); Turbo.Data.Roles.Clear(); Turbo.Data.Playing = null; Turbo.Data.PowerLater = null; Turbo.Data.PlayPower = Turbo.Data.Reopen = true; Turbo.Save(); return pc; }
OpenProgram Open(params FakePc.Proc[] procs) => new(procs[0].Entry.Name, procs[0].Path!, 100, 0, procs.Select(p => p.Entry).ToList(), procs.Any(p => p.Window));
var now = DateTime.UtcNow;
string local = Path.Combine(sandbox, "AppData", "Local"), temp = Path.Combine(local, "Temp");
string Put(string path, int size, double daysOld)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, new byte[size]);
    File.SetCreationTimeUtc(path, now.AddDays(-daysOld));
    File.SetLastWriteTimeUtc(path, now.AddDays(-daysOld));
    return path;
}
void Junction(string link, string target)
{
    using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
    p.WaitForExit();
    Expect(Directory.Exists(link), "no junction");
}
CleanGroup Group(string key) => Cleaner.Groups().First(g => g.Key == key);

// ---- Cleaning ----
await Check("C1", "temp: só o que ninguém mexe há 3 dias, a pasta inteira ou nada", async () =>
{
    Pc();
    string old = Put(Path.Combine(temp, "old", "a.tmp"), 500, 9), deep = Put(Path.Combine(temp, "old", "b", "c.tmp"), 10, 5);
    string mixed = Put(Path.Combine(temp, "mixed", "old.dll"), 700, 30); Put(Path.Combine(temp, "mixed", "sub", "new.txt"), 1, 0.1);
    string loose = Put(Path.Combine(temp, "loose.log"), 20, 4), fresh = Put(Path.Combine(temp, "fresh.log"), 20, 1);
    string net = Put(Path.Combine(temp, ".net", "BloxTurbo", "abc", "D3DCompiler_47_cor3.dll"), 5, 40);   // Loaded only when needed, by a program that is open.
    string ours = Put(Path.Combine(temp, "BloxCode", "x"), 5, 40), roblox = Put(Path.Combine(temp, "Roblox", "x"), 5, 40);
    var found = Cleaner.Find(Group("temp"), now).Select(f => f.Path).ToHashSet();
    Expect(found.SetEquals(new[] { old, deep, loose }), "found " + string.Join(", ", found));
    Cleaner.Delete(Group("temp"), Cleaner.Find(Group("temp"), now));
    Expect(!Directory.Exists(Path.Combine(temp, "old")) && !File.Exists(loose), "still there");
    Expect(File.Exists(mixed) && File.Exists(fresh) && File.Exists(ours) && File.Exists(roblox) && File.Exists(net) && Directory.Exists(temp), "deleted too much");
    await Task.CompletedTask;
});
await Check("C2", "temp: nada criado desde que a pessoa entrou no Windows", async () =>
{
    var pc = Pc();
    pc.Start("explorer", now.AddDays(-20));
    string since = Put(Path.Combine(temp, "since", "a"), 5, 10), before = Put(Path.Combine(temp, "before", "a"), 5, 25);
    var found = Cleaner.Find(Group("temp"), now).Select(f => f.Path).ToList();
    Expect(found.Contains(before) && !found.Contains(since), string.Join(", ", found));
    // Explorer started again yesterday: the session didn't.
    pc.Running.Clear();
    pc.Start("explorer", now.AddDays(-1)); pc.Start("sihost", now.AddDays(-20));
    Expect(Cleaner.Find(Group("temp"), now).All(f => f.Path != since), "forgot when the session began");
    await Task.CompletedTask;
});
await Check("C3", "nunca atravessa um atalho para outra pasta", async () =>
{
    Pc();
    string outside = Put(Path.Combine(sandbox, "Documents", "homework.txt"), 50, 90);
    Put(Path.Combine(temp, "linked", "a"), 5, 90);
    Junction(Path.Combine(temp, "linked", "docs"), Path.GetDirectoryName(outside)!);
    Junction(Path.Combine(temp, "direct"), Path.GetDirectoryName(outside)!);
    var files = Cleaner.Find(Group("temp"), now);
    Expect(files.All(f => !f.Path.Contains("homework")), "it saw through the link");
    // A list that names it anyway, and a folder that became a link after the search.
    var info = new FileInfo(outside);
    Cleaner.Delete(Group("temp"), new[] { new CleanFile(outside, 50, info.LastWriteTimeUtc), new CleanFile(Path.Combine(temp, "direct", "homework.txt"), 50, info.LastWriteTimeUtc), new CleanFile(Path.Combine(temp, "..", "..", "..", "Documents", "homework.txt"), 50, info.LastWriteTimeUtc) });
    Cleaner.Delete(Group("temp"), files);
    Expect(File.Exists(outside), "homework gone");
    await Task.CompletedTask;
});
await Check("C4", "o que mudou depois da busca, ou está em uso, fica", async () =>
{
    Pc();
    string changed = Put(Path.Combine(temp, "c4changed"), 5, 9), busy = Put(Path.Combine(temp, "c4busy"), 7, 9), locked = Put(Path.Combine(temp, "c4readonly"), 11, 9);
    File.SetAttributes(locked, FileAttributes.ReadOnly);
    var files = Cleaner.Find(Group("temp"), now).Where(f => f.Path.Contains("c4")).ToList();
    Same(files.Count, 3, "files");
    File.WriteAllText(changed, "still in use");
    using (File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.Read))
        Same(Cleaner.Delete(Group("temp"), files), new CleanResult(11, 1, 1), "result");
    Expect(File.Exists(changed) && File.Exists(busy) && !File.Exists(locked), "wrong ones");
    await Task.CompletedTask;
});
await Check("C8", "temp: uma pasta com algo em uso, ou novo desde a busca, fica inteira", async () =>
{
    Pc();
    string part = Put(Path.Combine(temp, "c8a", "part.dll"), 5, 9), used = Put(Path.Combine(temp, "c8a", "sub", "used.dll"), 7, 9);
    string old = Put(Path.Combine(temp, "c8b", "old"), 5, 9), gone = Put(Path.Combine(temp, "c8c", "gone"), 3, 9);
    var files = Cleaner.Find(Group("temp"), now).Where(f => f.Path.Contains(@"\c8")).ToList();
    Same(files.Count, 4, "files");
    Put(Path.Combine(temp, "c8b", "new"), 5, 0);
    using (File.Open(used, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        Same(Cleaner.Delete(Group("temp"), files), new CleanResult(3, 1, 3), "result");
    Expect(File.Exists(part) && File.Exists(used) && File.Exists(old) && !File.Exists(gone), "half of a folder went");
    await Task.CompletedTask;
});
await Check("C9", "pasta temporária apontada para uma pasta comum não é limpa", async () =>
{
    Expect(Cleaner.IsTemporary(@"C:\Users\Zé\AppData\Local\Temp") && Cleaner.IsTemporary(@"C:\Users\a\AppData\Local\Temp\2") && Cleaner.IsTemporary(@"D:\WinTmp"), "refused");
    Expect(!Cleaner.IsTemporary(@"D:\Ana\Documents\Downloads") && !Cleaner.IsTemporary(@"D:\Ana\Templates\x"), "accepted");
    await Task.CompletedTask;
});
await Check("C5", "Roblox: logs velhos, instaladores e imagens; as configurações ficam; espera o jogo fechar", async () =>
{
    var pc = Pc();
    string log = Put(Path.Combine(local, "Roblox", "logs", "old.log"), 5, 2), today = Put(Path.Combine(local, "Roblox", "logs", "today.log"), 5, 0.2);
    Put(Path.Combine(local, "Roblox", "logs", "cacert.pem"), 5, 90); Put(Path.Combine(local, "Roblox", "logs", "crashes", "a.log"), 5, 90);
    Same(Cleaner.Find(Group("roblox"), now).Count(f => f.Path.Contains("logs")), 2, "logs");
    string settings = Put(Path.Combine(local, "Roblox", "GlobalBasicSettings_13.xml"), 5, 90), saved = Put(Path.Combine(local, "Roblox", "LocalStorage", "x"), 5, 90);
    var found = Cleaner.Find(Group("roblox"), now).Select(f => f.Path).ToList();
    Expect(found.Contains(log) && !found.Contains(today) && !found.Contains(settings) && !found.Contains(saved), string.Join(", ", found));
    Same(Cleaner.Busy(Group("roblox")), null, "busy");
    pc.Start("RobloxPlayerBeta", now);
    Same(Cleaner.Busy(Group("roblox")), "RobloxPlayerBeta", "busy");
    pc.Running.Clear();
    pc.Start("RobloxPlayerInstaller", now);   // It is reading the installers now.
    Same(Cleaner.Busy(Group("roblox")), "RobloxPlayerInstaller", "busy");
    await Task.CompletedTask;
});
await Check("C6", "navegadores: só o cache, nunca senha, histórico ou cookies", async () =>
{
    Pc();
    string profile = Path.Combine(local, @"Google\Chrome\User Data\Default");
    string cache = Put(Path.Combine(profile, @"Cache\Cache_Data\f_01"), 5, 1);
    foreach (string keep in new[] { "Login Data", "History", @"Network\Cookies", "Bookmarks", @"Local Storage\leveldb\1.ldb" })
        Put(Path.Combine(profile, keep), 5, 90);
    string fox = Put(Path.Combine(local, @"Mozilla\Firefox\Profiles\a.default\cache2\entries\AB"), 5, 1);
    var found = Cleaner.Find(Group("browsers"), now).Select(f => f.Path).ToHashSet();
    Expect(found.SetEquals(new[] { cache, fox }), string.Join(", ", found));
    Expect(!Group("browsers").Ticked && !Group("shaders").Ticked, "ticked by default");
    // With one open, only its own pages wait, even when it opens after the list was made.
    var files = Cleaner.Find(Group("browsers"), now);
    Pc().Start("chrome", now);
    var open = Cleaner.Open(Group("browsers"));
    Same(string.Join(",", files.Where(f => Cleaner.Waits(Group("browsers"), f, open)).Select(f => f.Path)), cache, "waiting");
    Same(Cleaner.Delete(Group("browsers"), files), new CleanResult(5, 1, 1), "result");
    Expect(File.Exists(cache) && !File.Exists(fox), "wrong ones");
    await Task.CompletedTask;
});
await Check("C7", "nunca aceita uma pasta importante como lugar de limpeza", async () =>
{
    foreach (string bad in new[] { @"C:\", @"C:\Windows", @"C:\Users", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))!, "", "temp", @"C:\a\b\..\.." })
        Expect(!Cleaner.IsSafe(bad), "accepted " + bad);
    Expect(Cleaner.IsSafe(temp) && Cleaner.IsSafe(Path.GetTempPath()), "refused the temp folder");
    await Task.CompletedTask;
});

// ---- Windows' settings ----
await Check("W1", "cada ajuste liga, desliga e volta exatamente a como era", async () =>
{
    foreach (Guid? mode in new Guid?[] { null, Guid.Empty })
    {
        var pc = Pc();
        pc.Mode = mode;
        if (mode is not null)
            pc.Plans.RemoveAll(p => p.IsHighPerformance);
        // Windows comes with this one off: here somebody turned it on.
        using (var dvr = Turbo.User.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\GameDVR"))
            dvr.SetValue("HistoricalCaptureEnabled", 1);
        foreach (var tweak in Tweak.All.Where(t => t.Key != "gamemode"))
        {
            Expect(tweak.IsAvailable && !tweak.IsOn, tweak.Key + " already on");
            Expect(tweak.Set(true) && tweak.IsOn && tweak.IsChanged, tweak.Key + " didn't turn on");
            Expect(tweak.Set(false) && !tweak.IsOn && !tweak.IsChanged, tweak.Key + " didn't go back");
            tweak.Set(true);
        }
        Tweak.UndoAll();
        Same(Turbo.Data.Originals.Count, 0, "left");
        Expect(pc.Active == FakePc.Balanced && pc.Mode == mode && Tweak.All.Where(t => t.Key != "gamemode").All(t => !t.IsOn), "not undone");
    }
    using var mode2 = Turbo.User.OpenSubKey(@"Software\Microsoft\GameBar");
    Tweak.All.First(t => t.Key == "gamemode").Set(false);
    Tweak.UndoAll();
    Expect(mode2?.GetValue("AutoGameModeEnabled") is null, "it left a value that wasn't there");
    using (var dvr = Turbo.User.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\GameDVR"))
        dvr.DeleteValue("HistoricalCaptureEnabled");
    await Task.CompletedTask;
});
await Check("W2", "se a pessoa mudou por fora, desfazer respeita a escolha dela", async () =>
{
    Pc();
    var tweak = Tweak.All.First(t => t.Key == "transparency");
    using var key = Turbo.User.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
    key.SetValue("EnableTransparency", 1);
    tweak.Set(true);
    Same((int)key.GetValue("EnableTransparency")!, 0, "on");
    key.SetValue("EnableTransparency", 1);   // In Windows' settings...
    key.SetValue("EnableTransparency", 5);   // ...or something else altogether.
    tweak.Undo();
    Same((int)key.GetValue("EnableTransparency")!, 5, "undone over the person's");
    Same(tweak.IsChanged, false, "changed");
    key.DeleteValue("EnableTransparency");
    await Task.CompletedTask;
});
await Check("W3", "o que era antes sobrevive a fechar o programa no meio", async () =>
{
    var pc = Pc();
    pc.BeforeChange = () => Expect(File.ReadAllText(Path.Combine(Paths.StateDir, "Turbo.json")).Contains(FakePc.Balanced.ToString()), "changed before writing down");
    Expect(Tweak.All.First(t => t.Key == "power").Set(true), "refused");
    pc.BeforeChange = null;
    Turbo.Load();
    Tweak.UndoAll();
    Same(pc.Active, FakePc.Balanced, "plan");
    await Task.CompletedTask;
});
await Check("W4", "ajuste que o Windows recusa volta e não fica anotado", async () =>
{
    var pc = Pc();
    Turbo.Pc = new ReadOnlyOptimizerSystem(pc);
    var power = Tweak.All.First(t => t.Key == "power");
    Expect(!power.Set(true) && !power.IsOn && !power.IsChanged, "said it worked");
    await Task.CompletedTask;
});
await Check("W5", "energia: mexer no ajuste enquanto joga vale para depois, e desfazer volta ao de verdade", async () =>
{
    var pc = Pc();
    var power = Tweak.All.First(t => t.Key == "power");
    await PlayMode.StartAsync(Array.Empty<OpenProgram>());
    Expect(pc.Active == FakePc.Fast && !power.IsOn, "the play mode's power looked like the person's choice");
    Expect(power.Set(true) && power.IsOn && power.Set(false) && !power.IsOn && !power.IsChanged, "going back");
    Expect(power.Set(true) && pc.Active == FakePc.Fast, "on");
    PlayMode.Stop();
    Expect(pc.Active == FakePc.Fast && power.IsOn && power.IsChanged, "not kept after playing");
    Tweak.UndoAll();
    Same(pc.Active, FakePc.Balanced, "undone");
});
await Check("W6", "notebook: o modo da tomada e o da bateria voltam cada um ao seu, mesmo trocando no meio", async () =>
{
    Guid best = new("ded574b5-45a0-4f42-8737-46345c09c238"), saving = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    (FakePc, FakeModes) Laptop()
    {
        var pc = Pc();
        pc.Plans.RemoveAll(p => p.IsHighPerformance);
        pc.Mode = Guid.Empty;
        var modes = new FakeModes(pc) { Battery = saving };
        Turbo.Modes = modes;
        return (pc, modes);
    }
    var (pc, modes) = Laptop();
    var power = Tweak.All.First(t => t.Key == "power");
    Expect(power.Set(true) && modes.Plug == best && modes.Battery == best, "on");
    pc.OnBattery = true;
    Expect(power.IsOn, "looks off on battery");
    Turbo.Load();
    Tweak.UndoAll();
    Expect(modes.Plug == Guid.Empty && modes.Battery == saving && !power.IsChanged, "not undone");
    // The person changes one of them meanwhile, and turns it on again: the other's still goes back.
    pc.OnBattery = false;
    power.Set(true);
    modes.Battery = Guid.Empty;
    Expect(!power.IsOn && power.Set(true), "again");
    power.Undo();
    Expect(modes.Plug == Guid.Empty && modes.Battery == Guid.Empty, "forgot how it was");
    // Playing: only the plug's, which goes back on battery too.
    (pc, modes) = Laptop();
    Same(Did(await PlayMode.StartAsync(Array.Empty<OpenProgram>())), (0, 0, true), "did");
    Expect(modes.Plug == best && modes.Battery == saving, "playing");
    pc.OnBattery = true;
    PlayMode.Tick(now);
    PlayMode.Stop();
    Expect(modes.Plug == Guid.Empty && modes.Battery == saving, "not given back");
    // What version 1.0.0 wrote down.
    (pc, modes) = Laptop();
    modes.Plug = best;
    Turbo.Data.Originals["power"] = new Original { Before = $"mode:{Guid.Empty}", Ours = $"mode:{best}" };
    Turbo.Save();
    Turbo.Load();
    Tweak.UndoAll();
    Expect(modes.Plug == Guid.Empty && modes.Battery == saving && Turbo.Data.Originals.Count == 0, "the old version's wasn't undone");
});
await Check("W7", "notebook com Windows 10: o modo que não dá para ver agora volta quando a tomada muda", async () =>
{
    Guid best = new("ded574b5-45a0-4f42-8737-46345c09c238"), saving = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    FakePc Laptop()
    {
        var pc = Pc();
        pc.Plans.RemoveAll(p => p.IsHighPerformance);
        (pc.Mode, pc.BatteryMode) = (Guid.Empty, saving);
        return pc;
    }
    // The game ends on battery: the plug's goes back with the plug, even if the app was closed meanwhile.
    var pc = Laptop();
    Same(Did(await PlayMode.StartAsync(Array.Empty<OpenProgram>())), (0, 0, true), "did");
    pc.OnBattery = true;
    PlayMode.Tick(now);
    PlayMode.Stop();
    Expect(pc.Mode == best && pc.BatteryMode == saving && Turbo.Data.PowerLater is not null, "it can't have changed yet");
    Power.Settle();
    Turbo.Load();
    pc.OnBattery = false;
    Power.Settle();
    Expect(pc.Mode == Guid.Empty && pc.BatteryMode == saving && Turbo.Data.PowerLater is null, "the plug's wasn't given back");
    // Started on battery: it waits for the plug.
    pc.OnBattery = true;
    await PlayMode.StartAsync(Array.Empty<OpenProgram>());
    Expect(pc.BatteryMode == saving && Turbo.Data.Playing!.PowerWaits, "changed on battery");
    pc.OnBattery = false; PlayMode.Tick(now); Same(pc.Mode, best, "plugged");
    PlayMode.Stop(); Same(pc.Mode, Guid.Empty, "end");
    // The setting: turned on with each, undone on battery.
    var power = Tweak.All.First(t => t.Key == "power");
    Expect(power.Set(true), "plug");
    pc.OnBattery = true;
    Expect(!power.IsOn && power.Set(true) && pc.BatteryMode == best, "battery");
    Tweak.UndoAll();
    Expect(pc.BatteryMode == saving && !power.IsChanged, "the battery's wasn't undone");
    pc.OnBattery = false;
    Power.Settle();
    Same(pc.Mode, Guid.Empty, "the plug's wasn't undone");
    // Chosen by the person meanwhile: it stays.
    power.Set(true); pc.OnBattery = true; Tweak.UndoAll(); pc.Mode = saving; pc.OnBattery = false; Power.Settle();
    Expect(pc.Mode == saving && Turbo.Data.PowerLater is null, "over the person's");
    // What version 1.0.1 wrote down there.
    pc = Laptop();
    pc.Mode = best;
    Turbo.Data.Originals["power"] = new Original { Before = $"mode:{Guid.Empty}", Ours = $"mode:{best}" };
    Turbo.Save();
    pc.OnBattery = true;
    Turbo.Load(); Tweak.UndoAll();
    pc.OnBattery = false; Power.Settle();
    Expect(pc.Mode == Guid.Empty && pc.BatteryMode == saving, "the old version's");
});
await Check("W8", "uma recusa no meio não faz esquecer como era", async () =>
{
    var pc = Pc();
    var power = Tweak.All.First(t => t.Key == "power");
    power.Set(true);
    Turbo.Pc = new ReadOnlyOptimizerSystem(pc);
    Expect(!power.Set(false) && power.IsOn && power.IsChanged, "forgot at the refusal");
    Turbo.Pc = pc;
    Tweak.UndoAll();
    Same(pc.Active, FakePc.Balanced, "plan");
    // The disk refuses: nothing changes, and nothing more is written down.
    string file = Path.Combine(Paths.StateDir, "Turbo.json");
    const string path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    using var state = Turbo.User.CreateSubKey(path);
    var item = new StartupItem("Chat8", "x", path, "Chat8", true);
    Expect(Startup.Set(item, false), "off");
    byte[] off = (byte[])state.GetValue("Chat8")!;
    using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        Expect(!Startup.Set(item, true) && !power.Set(true) && !power.IsChanged && ((byte[])state.GetValue("Chat8")!).SequenceEqual(off), "changed without writing down");
    Expect(!Turbo.Saved, "it would blame Windows");
    Startup.UndoAll();
    Expect(state.GetValue("Chat8") is null && Turbo.Data.Originals.Count == 0, "how it was before the first change was lost");
    await Task.CompletedTask;
});
await Check("W9", "um valor de outro tipo, deixado por outro programa, volta igual", async () =>
{
    Pc();
    var tweak = Tweak.All.First(t => t.Key == "transparency");
    using var key = Turbo.User.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
    foreach (var (value, kind) in new (object, Microsoft.Win32.RegistryValueKind)[] { ("1", Microsoft.Win32.RegistryValueKind.String), ("%x%", Microsoft.Win32.RegistryValueKind.ExpandString), (new byte[] { 1, 0 }, Microsoft.Win32.RegistryValueKind.Binary), (1L, Microsoft.Win32.RegistryValueKind.QWord), (new[] { "a", "b" }, Microsoft.Win32.RegistryValueKind.MultiString), (-1, Microsoft.Win32.RegistryValueKind.DWord) })
    {
        key.SetValue("EnableTransparency", value, kind);
        Expect(tweak.Set(true) && key.GetValue("EnableTransparency") is 0, "on over " + kind);
        Turbo.Load();
        tweak.Undo();
        object? back = key.GetValue("EnableTransparency", null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames);
        Expect(key.GetValueKind("EnableTransparency") == kind && System.Text.Json.JsonSerializer.Serialize(back) == System.Text.Json.JsonSerializer.Serialize(value), $"{kind} came back as {key.GetValueKind("EnableTransparency")} {back}");
    }
    key.DeleteValue("EnableTransparency");
    await Task.CompletedTask;
});
await Check("T1", "arquivo de estado preso por outro programa: nada muda, e o que era antes não se perde", async () =>
{
    var pc = Pc();
    var power = Tweak.All.First(t => t.Key == "power");
    power.Set(true);
    string file = Path.Combine(Paths.StateDir, "Turbo.json");
    using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        Turbo.Load();
    var tweak = Tweak.All.First(t => t.Key == "recording");
    Expect(!tweak.Set(!tweak.IsOn) && !Turbo.Save(), "wrote over it");
    Turbo.Load();
    Expect(power.IsChanged && Turbo.Save(), "forgot");
    Tweak.UndoAll();
    Same(pc.Active, FakePc.Balanced, "plan");
    await Task.CompletedTask;
});
await Check("T3", "arquivo de estado perdido ou estragado: a cópia ainda sabe como o Windows era", async () =>
{
    string file = Path.Combine(Paths.StateDir, "Turbo.json");
    foreach (string? text in new[] { null, "", "\0\0\0\0", "{\"Originals\":{" })
    {
        var pc = Pc();
        Expect(Tweak.All.First(t => t.Key == "power").Set(true), "refused");
        if (text is null) File.Delete(file); else File.WriteAllText(file, text);
        Turbo.Load();
        Tweak.UndoAll();
        Same(pc.Active, FakePc.Balanced, $"plan after \"{text ?? "nothing"}\"");
        // The same for what the play mode changed.
        await PlayMode.StartAsync(Array.Empty<OpenProgram>());
        if (text is null) File.Delete(file); else File.WriteAllText(file, text);
        Turbo.Load();
        PlayMode.Stop(reopen: false);
        Same(pc.Active, FakePc.Balanced, $"plan after playing and \"{text ?? "nothing"}\"");
    }
    // Held the whole time, as when the app is being removed: it still undoes, and writes nothing over it.
    var held = Pc();
    Tweak.All.First(t => t.Key == "power").Set(true);
    PlayMode.SetRole(@"C:\x\a.exe", PlayRole.Close);
    using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        typeof(Turbo).GetProperty("Data")!.SetValue(null, new TurboData());   // As in an app that has just opened.
        Turbo.Load();
        Tweak.UndoAll();
        Same(held.Active, FakePc.Balanced, "plan while held");
        Expect(!Turbo.Save(), "it said it was written");
    }
    Turbo.Load();
    Expect(Turbo.Save(), "still held");
    Tweak.UndoAll();
    Expect(held.Active == FakePc.Balanced && Turbo.Data.Originals.Count == 0, "undone again");
});
await Check("W10", "o Windows não respondeu qual é a energia: desfazer espera, em vez de esquecer", async () =>
{
    var pc = Pc();
    var plans = pc.Plans;
    void Silent(bool on) => (pc.Plans, pc.Active) = on ? (new(), pc.Active) : (plans, pc.Active);
    var power = Tweak.All.First(t => t.Key == "power");
    power.Set(true);
    Silent(true);
    Tweak.UndoAll();
    Silent(false);
    Expect(power.IsChanged, "the setting was forgotten");
    Tweak.UndoAll();
    Expect(pc.Active == FakePc.Balanced && !power.IsChanged, "the setting didn't go back");
    await PlayMode.StartAsync(Array.Empty<OpenProgram>());
    Silent(true);
    PlayMode.Stop();
    Power.Settle();
    Silent(false);
    Turbo.Load();
    Power.Settle();
    Expect(pc.Active == FakePc.Balanced && Turbo.Data.PowerLater is null, "the play mode's was forgotten");
});
await Check("W11", "um plano rápido que apareceu depois não prende o modo de energia no máximo", async () =>
{
    Guid best = new("ded574b5-45a0-4f42-8737-46345c09c238"), saving = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    var power = Tweak.All.First(t => t.Key == "power");
    (FakePc, FakeModes) Laptop()
    {
        var pc = Pc();
        pc.Plans.RemoveAll(p => p.IsHighPerformance);
        pc.Mode = Guid.Empty;
        var modes = new FakeModes(pc) { Battery = saving };
        Turbo.Modes = modes;
        return (pc, modes);
    }
    var (pc, modes) = Laptop();
    power.Set(true);
    pc.Plans.Add(new(FakePc.Fast, true, false));
    Tweak.UndoAll();
    Expect(modes.Plug == Guid.Empty && modes.Battery == saving && !power.IsChanged, "undone");
    (pc, modes) = Laptop();
    await PlayMode.StartAsync(Array.Empty<OpenProgram>());
    pc.Plans.Add(new(FakePc.Fast, true, false));
    PlayMode.Stop();
    Expect(modes.Plug == Guid.Empty && modes.Battery == saving, "after playing");
    // Turned on again with the new plan: both go back.
    (pc, modes) = Laptop();
    power.Set(true);
    pc.Plans.Add(new(FakePc.Fast, true, false));
    Expect(!power.IsOn && power.Set(true) && pc.Active == FakePc.Fast, "on again");
    Tweak.UndoAll();
    Expect(pc.Active == FakePc.Balanced && modes.Plug == Guid.Empty && modes.Battery == saving && !power.IsChanged, "both");
});
await Check("W12", "sugestões do Windows: cada valor volta ao seu, e o que a pessoa mudou no meio fica", async () =>
{
    Pc();
    var tweak = Tweak.All.First(t => t.Key == "suggestions");
    var (path, name) = SuggestionsTweak.Values[0];
    var (path2, name2) = SuggestionsTweak.Values[3];
    using var key = Turbo.User.CreateSubKey(path);
    key.SetValue(name, 1);
    key.SetValue(name2, 0);   // This one was off already.
    Expect(tweak.Set(true) && tweak.IsOn, "didn't turn on");
    foreach (var (p, n) in SuggestionsTweak.Values)
        using (var folder = Turbo.User.OpenSubKey(p))
            Same((int)folder!.GetValue(n)!, 0, n);
    var (path5, name5) = SuggestionsTweak.Values[5];
    using (var folder = Turbo.User.CreateSubKey(path5))
        folder.SetValue(name5, 1);   // In Windows' settings.
    Expect(!tweak.IsOn, "one back on still counts as on");
    Turbo.Load();
    Tweak.UndoAll();
    Same((int)key.GetValue(name)!, 1, name);
    Same((int)key.GetValue(name2)!, 0, name2);
    Same((int)key.GetValue(name5)!, 1, name5);
    foreach (var (p, n) in SuggestionsTweak.Values.Where(v => v.Name != name && v.Name != name2 && v.Name != name5))
        using (var folder = Turbo.User.OpenSubKey(p))
            Expect(folder?.GetValue(n) is null, n + " stayed");
    Same(tweak.IsChanged, false, "changed");
    foreach (var n in new[] { name, name2, name5 })
        key.DeleteValue(n);
    await Task.CompletedTask;
});
await Check("W13", "Teclas de Aderência: só o atalho muda; quem usa o recurso continua com ele", async () =>
{
    Same(StickyKeysTweak.With(510, shortcut: false), 506, "off");
    Same(StickyKeysTweak.With(506, shortcut: true), 510, "on");
    Same(StickyKeysTweak.With(511, shortcut: false) & 1, 1, "Sticky Keys itself");
    await Task.CompletedTask;
});
await Check("M1", "liberar memória: um programa parado devolve a dele, continua aberto e não perde nada", async () =>
{
    // A program of ours: 200 MB that it wrote and isn't using.
    var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
    foreach (string part in new[] { "-NoProfile", "-Command", "$b = New-Object byte[] 200MB; for ($i = 0; $i -lt $b.Length; $i += 4096) { $b[$i] = 7 }; 'ready'; [void][Console]::In.ReadLine(); $s = 0; for ($i = 0; $i -lt $b.Length; $i += 4096) { $s += $b[$i] }; $s" })
        start.ArgumentList.Add(part);
    using var program = Process.Start(start)!;
    try
    {
        Same(await program.StandardOutput.ReadLineAsync(), "ready", "start");
        program.Refresh();
        long before = program.WorkingSet64;
        Expect(before > 200L << 20, "it isn't using it");
        var entry = new ProcessEntry(program.Id, program.ProcessName, program.StartTime.ToUniversalTime());
        var memory = new WindowsMemory();
        Expect(!memory.Trim(entry with { StartedAt = entry.StartedAt!.Value.AddMinutes(-5) }), "touched another program that took the number");
        Expect(memory.Trim(entry), "refused");
        program.Refresh();
        Expect(program.WorkingSet64 < before / 4, $"kept {program.WorkingSet64 >> 20} of {before >> 20} MB");
        await program.StandardInput.WriteLineAsync();
        Same(await program.StandardOutput.ReadLineAsync(), (7L * (200 << 20) / 4096).ToString(), "what it kept");
        Expect(memory.Free() is > 0, "free");
    }
    finally { if (!program.HasExited) program.Kill(); }
});
await Check("M2", "Vou jogar: só quem dá passagem devolve memória, uma vez, e dá para desligar", async () =>
{
    var pc = Pc();
    var memory = new FakeMemory();
    (Memory.Pc, Memory.Settling) = (memory, TimeSpan.Zero);
    try
    {
        OpenProgram Open(string name) { var p = pc.Start(name, DateTime.UtcNow.AddHours(-1), window: true); return new(name, p.Path!, 1, 0, new[] { p.Entry }, true); }
        var programs = new[] { Open("browser"), Open("discord"), Open("editor") };
        PlayMode.SetRole(programs[2].Path, PlayRole.Leave);
        var did = await PlayMode.StartAsync(programs);
        Same(string.Join(",", memory.Trimmed), "browser", "trimmed");
        Same(did.Freed, 300L << 20, "told");
        PlayMode.Tick(DateTime.UtcNow);
        Same(memory.Trimmed.Count, 1, "again and again");
        PlayMode.Stop();
        Turbo.Data.PlayMemory = false;
        Same((await PlayMode.StartAsync(programs)).Freed, 0, "switched off");
        Same(memory.Trimmed.Count, 1, "switched off");
        PlayMode.Stop();
        PlayMode.SetRole(programs[2].Path, PlayRole.StepBack);
        memory.Gives = 10L << 20;
        Same(await Memory.GiveBackAsync(Memory.From(programs)), 0, "ten megabytes aren't worth telling");
        Same(string.Join(",", memory.Trimmed.Skip(1)), "browser,editor", "from the button");
    }
    finally { (Memory.Pc, Turbo.Data.PlayMemory) = (null, true); }
});
await Check("O1", "créditos: cada projeto aparece com o autor, o link e a licença inteira", async () =>
{
    string text = Credits.Licenses();
    foreach (var credit in Credits.All)
        Expect(text.Contains($"{credit.Name}, by {credit.Author}") && text.Contains(credit.Link), credit.Name);
    Expect(text.Contains("The above copyright notice and this permission notice shall be included") && text.Contains("WITHOUT WARRANTY OF ANY KIND"), "license");
    Same(System.Text.RegularExpressions.Regex.Matches(text, @"^Copyright \(c\)", System.Text.RegularExpressions.RegexOptions.Multiline).Count, Credits.All.Count, "copyrights");
    await Task.CompletedTask;
});
await Check("T4", "arquivo escrito por uma versão mais nova: o que ela inventou não faz perder o resto", async () =>
{
    var pc = Pc();
    string file = Path.Combine(Paths.StateDir, "Turbo.json");
    Tweak.All.First(t => t.Key == "power").Set(true);
    PlayMode.SetRole(@"C:\x\a.exe", PlayRole.Close);
    PlayMode.SetRole(@"C:\x\b.exe", PlayRole.Leave);
    foreach (string f in new[] { file, file + ".bak" })
        File.WriteAllText(f, File.ReadAllText(f).Replace("\"Leave\"", "\"Mute\"").Replace("\"Reopen\"", "\"NewOne\": {\"a\": [1]}, \"Reopen\""));
    Turbo.Load();
    Same(PlayMode.RoleOf(@"C:\x\a.exe"), PlayRole.Close, "the choice it knows");
    Same(PlayMode.RoleOf(@"C:\x\b.exe"), PlayRole.StepBack, "the one it doesn't");
    Tweak.UndoAll();
    Same(pc.Active, FakePc.Balanced, "plan");
    // The same for the look and the language.
    File.WriteAllText(Path.Combine(sandbox, "look.json"), "{\"Style\":\"Another\",\"Theme\":2,\"Language\":\"Portuguese\"}");
    Expect(Store.TryRead<Settings>(Path.Combine(sandbox, "look.json")) is ({ Style: AppStyle.Manual, Theme: AppTheme.Dark, Language: AppLanguage.Portuguese }, Reading.Fine), "settings");
    await Task.CompletedTask;
});
await Check("T2", "salvar enquanto outra parte muda não derruba", async () =>
{
    Pc();
    var end = DateTime.UtcNow.AddSeconds(1.5);
    await Task.WhenAll(
        Task.Run(() => { while (DateTime.UtcNow < end) Expect(Turbo.Save(), "not saved"); }),
        Task.Run(() => { for (int i = 0; DateTime.UtcNow < end; i++) PlayMode.SetRole($@"C:\x\{(char)('a' + i % 26)}{i % 50}.exe", i % 100 < 50 ? PlayRole.Close : PlayRole.StepBack); }));
});
await Check("S2", "abrir com o Windows: um registro estranho não impede de desfazer os outros", async () =>
{
    Pc();
    const string path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    using var state = Turbo.User.CreateSubKey(path);
    state.SetValue("Empty", Array.Empty<byte>());
    var item = new StartupItem("Empty", "x", path, "Empty", true);
    Expect(Startup.Set(item, false) && Startup.Set(item, true) && state.GetValue("Empty") is byte[] { Length: 0 }, "empty value");
    state.SetValue("Good", new byte[] { 3 });
    Turbo.Data.Originals[$"startup:{path}|Bad"] = new Original { Before = "xyz", Ours = null };
    Turbo.Data.Originals[$"startup:{path}|Good"] = new Original { Before = null, Ours = "03" };
    Startup.UndoAll();
    Expect(state.GetValue("Good") is null && Turbo.Data.Originals.Keys.Single().EndsWith("Bad"), "the good one stayed");
    Turbo.Data.Originals.Clear();
    state.DeleteValue("Empty");
    await Task.CompletedTask;
});
await Check("S1", "abrir com o Windows: desliga, liga e desfaz igual ao Gerenciador de Tarefas", async () =>
{
    Pc();
    using (var run = Turbo.User.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
    {
        run.SetValue("Chat", "\"C:\\Apps\\Chat\\chat.exe\" --min");
        run.SetValue("Music", @"C:\Apps\Music\music.exe -silent");
    }
    using var state = Turbo.User.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
    byte[] off = { 3, 0, 0, 0, 9, 9, 9, 9, 9, 9, 9, 9 };
    state.SetValue("Music", off);
    var items = Startup.List();
    Expect(items.Count == 2 && items[0] is { Name: "Chat", IsOn: true } && items[1] is { Name: "Music", IsOn: false }, string.Join(", ", items));
    Same(Startup.FileOf(items[0].Command), @"C:\Apps\Chat\chat.exe", "file");
    Same(Startup.FileOf(items[1].Command), @"C:\Apps\Music\music.exe", "file");
    Expect(Startup.Set(items[0], false) && !Startup.List()[0].IsOn, "still on");
    Expect(state.GetValue("Chat") is byte[] { Length: 12 } b && b[0] == 3 && b.Skip(4).Any(x => x != 0), "not what Task Manager writes");
    Expect(Startup.Set(items[1], true) && Startup.List()[1].IsOn, "still off");
    Same(Turbo.Data.Originals.Count, 2, "changes");
    Turbo.Load();
    Startup.UndoAll();
    Expect(state.GetValue("Chat") is null && ((byte[])state.GetValue("Music")!).SequenceEqual(off) && Turbo.Data.Originals.Count == 0, "not undone");
    Startup.Set(items[0], false); Startup.Set(Startup.List()[0], true);
    Expect(state.GetValue("Chat") is null && Turbo.Data.Originals.Count == 0, "going back by hand");
    await Task.CompletedTask;
});

// ---- Playing ----
await Check("P1", "vou jogar: muda, anota antes e devolve tudo quando o Roblox fecha", async () =>
{
    var pc = Pc();
    var chrome = pc.Start("chrome", now, window: true); var child = pc.Start("chrome", now); var music = pc.Start("spotify", now, window: true);
    pc.BeforeChange = () => Expect(Turbo.Data.Playing is not null && File.ReadAllText(Path.Combine(Paths.StateDir, "Turbo.json")).Contains("Playing\": {"), "changed before writing down");
    var did = await PlayMode.StartAsync(new[] { Open(chrome, child), Open(music) });
    Same(Did(did), (1, 0, true), "did");
    Expect(pc.Active == FakePc.Fast && chrome.Tuning.Priority == ProcessTuning.BelowNormal && child.Tuning.Priority == ProcessTuning.BelowNormal, "nothing changed");
    Same(music.Tuning.Priority, ProcessTuning.Normal, "music");
    Expect(!PlayMode.Tick(now) && PlayMode.IsOn, "ended before the game opened");
    var game = pc.Start("RobloxPlayerBeta", now, window: true); var tray = pc.Start("RobloxPlayerBeta", now.AddHours(-1));
    PlayMode.Tick(now);
    Same(game.Tuning.Priority, ProcessTuning.AboveNormal, "game");
    Same(tray.Tuning.Priority, ProcessTuning.Normal, "tray");
    pc.Running.Remove(game);
    Expect(!PlayMode.Tick(now.AddSeconds(3)) && !PlayMode.Tick(now.AddSeconds(10)), "too soon: it may be changing games");
    Expect(PlayMode.Tick(now.AddSeconds(20)) && !PlayMode.IsOn, "didn't end");
    Expect(pc.Active == FakePc.Balanced && chrome.Tuning == new ProcessTuning(ProcessTuning.Normal, 5, 0, 0) && child.Tuning == chrome.Tuning, "not given back");
});
await Check("P2", "depois de uma queda, a próxima abertura devolve, sem mexer em outro programa com o mesmo número", async () =>
{
    var pc = Pc();
    var chrome = pc.Start("chrome", now, window: true); var other = pc.Start("notes", now, window: true);
    await PlayMode.StartAsync(new[] { Open(chrome), Open(other) });
    pc.Running.Remove(other);
    pc.Running.Add(new FakePc.Proc { Entry = other.Entry with { StartedAt = now.AddMinutes(5) }, Tuning = new(ProcessTuning.High, 5, 0, 0), Path = other.Path });
    Turbo.Load();
    PlayMode.Stop(reopen: false);
    Expect(pc.Active == FakePc.Balanced && chrome.Tuning.Priority == ProcessTuning.Normal, "not given back");
    Same(pc.Running[^1].Tuning.Priority, ProcessTuning.High, "a stranger was changed");
});
await Check("P12", "queda de luz jogando: o pedido ao Windows existe antes de a energia mudar e some quando ela volta", async () =>
{
    var pc = Pc();
    string? Asked() { using var key = Turbo.User.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\RunOnce"); return key?.GetValue(AppInfo.Id) as string; }
    Same(Asked(), null, "from nowhere");
    pc.BeforeChange = () => Expect(Turbo.Data.Playing?.PowerOurs is null || Asked() is not null, "the power changed before asking");
    await PlayMode.StartAsync(Array.Empty<OpenProgram>());
    Same(Asked(), $"\"{Paths.Process}\" {Comeback.Argument}", "command");
    Expect(Asked()!.Length < 260, "Windows doesn't run one this long");
    // The power went out: Windows takes the request away, and starts the app with it.
    using (var key = Turbo.User.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\RunOnce", writable: true)) key!.DeleteValue(AppInfo.Id);
    pc.BeforeChange = null;
    Turbo.Load();
    PlayMode.Stop(reopen: false); Power.Settle();
    Expect(pc.Active == FakePc.Balanced && Asked() is null, "after the comeback");
    // Without power to give back there is nothing to ask for: chosen off, or on battery.
    Turbo.Data.PlayPower = false;
    await PlayMode.StartAsync(Array.Empty<OpenProgram>());
    Same(Asked(), null, "power off");
    PlayMode.Stop();
    (Turbo.Data.PlayPower, pc.OnBattery) = (true, true);
    await PlayMode.StartAsync(Array.Empty<OpenProgram>());
    Same(Asked(), null, "on battery");
    pc.OnBattery = false; PlayMode.Tick(now);
    Expect(Asked() is not null, "plugged in");
    PlayMode.Stop();
    Same(Asked(), null, "end");
    // What waits for the plug is asked for again at each sign-in, until it goes back.
    Turbo.Data.PowerLater = new Original { Before = "modes:a/?", Ours = "modes:b/?" }; Turbo.Save();
    Expect(Asked() is not null, "waiting for the plug");
    Turbo.Data.PowerLater = null; Turbo.Save();
    Same(Asked(), null, "settled");
});
await Check("P3", "fechar: só com janela e sem forçar; na bateria não acelera; energia trocada por fora fica", async () =>
{
    var pc = Pc();
    pc.OnBattery = true;
    var editor = pc.Start("editor", now, window: true); editor.IgnoresClose = true;
    PlayMode.SetRole(editor.Path!, PlayRole.Close);
    var did = await PlayMode.StartAsync(new[] { Open(editor) });
    Same(Did(did), (0, 0, false), "did");
    Same(string.Join(",", did.StillOpen), "editor", "still open");
    Expect(editor.Ended == 0 && pc.Running.Contains(editor) && Turbo.Data.Playing!.Closed.Count == 0, "forced it");
    PlayMode.Stop();
    pc.OnBattery = false;
    var chat = pc.Start("chat", now, window: true); PlayMode.SetRole(chat.Path!, PlayRole.Close);
    Same(Did(await PlayMode.StartAsync(new[] { Open(chat) })), (0, 1, true), "did");
    pc.Active = FakePc.Saver;
    PlayMode.Stop();
    Same(pc.Active, FakePc.Saver, "power");
});
await Check("P4", "nunca mexe no Windows, no antivírus, no Roblox nem em nós", async () =>
{
    foreach (string bad in new[] { @"C:\Windows\System32\notepad.exe", @"C:\Program Files\Windows Defender\x.exe", @"C:\Program Files\Avast Software\Avast\AvastUI.exe", @"D:\Tools\BloxTurbo.exe", @"C:\x\BloxCode.exe", @"C:\x\RobloxPlayerBeta.exe", @"C:\x\explorer.exe", "", null!,
        @"C:\Program Files\WindowsApps\ROBLOXCORPORATION.ROBLOX_2.660.0.0_x64__55nm5eh3cm0pr\Windows10Universal.exe", @"C:\Program Files\WindowsApps\Microsoft.SecHealthUI_1.0_x64__8wekyb3d8bbwe\SecHealthUI.exe", @"C:\Program Files\Diebold\Warsaw\core.exe" })
        Expect(!Programs.IsAllowed(bad), "allowed " + bad);
    foreach (string maker in new[] { "G DATA", "Emsisoft Anti-Malware", "DrWeb", "K7 Computing", "Quick Heal", "CheckPoint", "Fortinet", "SentinelOne", "CrowdStrike" })
        Expect(!Programs.IsAllowed($@"C:\Program Files\{maker}\x\tray.exe"), "allowed " + maker);
    Expect(Programs.IsAllowed(@"C:\Program Files\Google\Chrome\Application\chrome.exe"), "refused chrome");
    // What changes the voice, or records, would stutter if it stepped back.
    Expect(new[] { "Voicemod", "voicemeeter8x64", "NVIDIA Overlay", "Discord", "obs64" }.All(n => PlayMode.DefaultRole($@"C:\x\{n}.exe") == PlayRole.Leave) && PlayMode.DefaultRole(@"C:\x\chrome.exe") == PlayRole.StepBack, "what people hear");
    await Task.CompletedTask;
});
await Check("P6", "tirou da tomada jogando: o plano volta; pôs de novo: acelera; e no fim devolve", async () =>
{
    var pc = Pc();
    pc.OnBattery = true;
    Same(Did(await PlayMode.StartAsync(Array.Empty<OpenProgram>())), (0, 0, false), "on battery");
    PlayMode.Tick(now); Same(pc.Active, FakePc.Balanced, "battery");
    pc.OnBattery = false; PlayMode.Tick(now); Same(pc.Active, FakePc.Fast, "plugged");
    pc.OnBattery = true; PlayMode.Tick(now); Same(pc.Active, FakePc.Balanced, "unplugged");
    pc.OnBattery = false; Turbo.Load(); PlayMode.Tick(now); Same(pc.Active, FakePc.Fast, "plugged again");
    PlayMode.Stop(); Same(pc.Active, FakePc.Balanced, "end");
    // Chosen by hand while playing: left alone.
    await PlayMode.StartAsync(Array.Empty<OpenProgram>());
    pc.Active = FakePc.Saver; pc.OnBattery = true; PlayMode.Tick(now); pc.OnBattery = false; PlayMode.Tick(now); PlayMode.Stop();
    Same(pc.Active, FakePc.Saver, "by hand");
});
await Check("P7", "fechar um programa que continua perto do relógio: conta como fechado, dá passagem lá e abre de novo", async () =>
{
    var pc = Pc();
    var chat = pc.Start("chat", now, window: true); chat.IgnoresClose = true;
    PlayMode.SetRole(chat.Path!, PlayRole.Close);
    var starting = PlayMode.StartAsync(new[] { Open(chat) });
    chat.Window = false;   // Its X only hides it.
    Expect(Turbo.Data.Playing!.Closed.SequenceEqual(new[] { chat.Path! }), "not written down before closing");
    Same(Did(await starting), (0, 1, true), "did");
    Expect(Turbo.Data.Playing!.Closed.Count == 1 && chat.Tuning.Priority == ProcessTuning.BelowNormal, "left as it was");
    PlayMode.Stop(reopen: false);
    Same(chat.Tuning.Priority, ProcessTuning.Normal, "priority");
    Expect(!Programs.HasWindowNow(chat.Path!), "window");
    chat.Window = true;
    Expect(Programs.HasWindowNow(chat.Path!), "opened by hand: not to be opened again");
});
await Check("P8", "Roblox aberto por um programa que deu passagem não herda o atraso, nem fica com ele no fim", async () =>
{
    var pc = Pc();
    var held = new ProcessTuning(ProcessTuning.BelowNormal, 2, 0, 0);   // How Windows starts what a held back program opens.
    var chrome = pc.Start("chrome", now, window: true);
    await PlayMode.StartAsync(new[] { Open(chrome) });
    var game = pc.Start("RobloxPlayerBeta", DateTime.UtcNow, window: true); game.Tuning = held;
    var tab = pc.Start("chrome", DateTime.UtcNow); tab.Tuning = held;
    var other = pc.Start("chrome", DateTime.UtcNow, path: @"C:\Other\chrome.exe"); other.Tuning = held;
    PlayMode.Tick(now);
    Expect(game.Tuning is { Priority: ProcessTuning.AboveNormal, MemoryPriority: 5 }, "playing: " + game.Tuning);
    PlayMode.Stop();
    Expect(game.Tuning is { Priority: ProcessTuning.Normal, MemoryPriority: 5 }, "after: " + game.Tuning);
    Expect(tab.Tuning is { Priority: ProcessTuning.Normal, MemoryPriority: 5 } && other.Tuning == held, "what the browser opened meanwhile");
});
await Check("P9", "parar, ou fechar o app, no meio da preparação: nada mais muda depois", async () =>
{
    var pc = Pc();
    var editor = pc.Start("editor", now, window: true); editor.IgnoresClose = true;
    PlayMode.SetRole(editor.Path!, PlayRole.Close);
    var starting = Task.Run(() => PlayMode.StartAsync(new[] { Open(editor) }));
    await Task.Delay(600);
    Expect(PlayMode.IsOn, "not on");
    PlayMode.Stop(reopen: false);
    editor.Window = false;
    await starting;
    Expect(!PlayMode.IsOn && pc.Active == FakePc.Balanced && editor.Tuning.Priority == ProcessTuning.Normal, "it went on by itself");
});
await Check("P10", "trocar de jogo demora: um Roblox que ainda abre conta; um que recusa não é perguntado de novo", async () =>
{
    var pc = Pc();
    await PlayMode.StartAsync(Array.Empty<OpenProgram>());
    var game = pc.Start("RobloxPlayerBeta", now, window: true); game.Refuses = true;
    PlayMode.Tick(now);
    game.Refuses = false;
    pc.Running.Remove(game);
    PlayMode.Tick(now.AddSeconds(100));
    var next = pc.Start("RobloxPlayerBeta", now.AddSeconds(105));
    Expect(!PlayMode.Tick(now.AddSeconds(120)) && !PlayMode.Tick(now.AddSeconds(150)), "ended while the next game opened");
    next.Window = true;
    PlayMode.Tick(now.AddSeconds(153));
    Same(next.Tuning.Priority, ProcessTuning.AboveNormal, "next game");
    pc.Running.Clear();
    Expect(!PlayMode.Tick(now.AddSeconds(200)) && PlayMode.Tick(now.AddSeconds(216)), "didn't end");
});
await Check("P11", "a escolha de cada programa vale para a versão seguinte dele", async () =>
{
    Pc();
    PlayMode.SetRole(@"C:\u\Chat\app-1.0.9168\Chat.exe", PlayRole.Close);
    Same(PlayMode.RoleOf(@"C:\u\Chat\app-1.0.9200\Chat.exe"), PlayRole.Close, "next version");
    Same(PlayMode.RoleOf(@"C:\u\Other\app-1.0.9200\Chat.exe"), PlayRole.StepBack, "another program");
    Turbo.Data.Roles.Clear();
    Turbo.Data.Roles[@"C:\u\Chat\app-1.0.1\Chat.exe"] = PlayRole.Leave;   // As version 1.0.0 kept it.
    Turbo.Save(); Turbo.Load();
    Same(PlayMode.RoleOf(@"C:\u\Chat\app-1.0.2\Chat.exe"), PlayRole.Leave, "from the old file");
    await Task.CompletedTask;
});
await Check("P13", "o que o próprio programa mudou enquanto dava passagem não é desfeito", async () =>
{
    var pc = Pc();
    // A browser holds back the tabs nobody sees and hurries the one in front, by itself.
    var seen = pc.Start("chrome", now, window: true); var hidden = pc.Start("chrome", now); hidden.Tuning = new(ProcessTuning.Idle, 5, 1, 1);
    await PlayMode.StartAsync(new[] { Open(seen, hidden) });
    Expect(hidden.Tuning is { Priority: ProcessTuning.Idle, MemoryPriority: 2 } && seen.Tuning.Priority == ProcessTuning.BelowNormal, "start");
    (seen.Tuning, hidden.Tuning) = (seen.Tuning with { Priority = ProcessTuning.Idle }, new(ProcessTuning.Normal, 2, 1, 0));
    // Opened meanwhile, held back from birth, and sent to the background by the browser since.
    var tab = pc.Start("chrome", DateTime.UtcNow); tab.Tuning = new(ProcessTuning.Idle, 2, 1, 1);
    Turbo.Load();
    PlayMode.Stop();
    Same(hidden.Tuning, new ProcessTuning(ProcessTuning.Normal, 5, 1, 0), "the tab in front now");
    Same(seen.Tuning, new ProcessTuning(ProcessTuning.Idle, 5, 0, 0), "the one that went to the background");
    Same(tab.Tuning, new ProcessTuning(ProcessTuning.Idle, 5, 1, 1), "the new one");
});
await Check("P14", "fechar: quem perguntou se salva e fechou depois também abre de novo no fim", async () =>
{
    var pc = Pc();
    var editor = pc.Start("editor", now, window: true); editor.IgnoresClose = true;
    var stays = pc.Start("stays", now, window: true); stays.IgnoresClose = true;
    foreach (var p in new[] { editor, stays }) PlayMode.SetRole(p.Path!, PlayRole.Close);
    Same((await PlayMode.StartAsync(new[] { Open(editor), Open(stays) })).StillOpen.Count, 2, "still open");
    Same(Turbo.Data.Playing!.Closed.Count, 0, "closed");
    pc.Running.Remove(editor);   // The person answered its question.
    PlayMode.Tick(DateTime.UtcNow);
    Same(string.Join(",", Turbo.Data.Playing!.Closed), editor.Path, "to open again");
    PlayMode.Tick(DateTime.UtcNow.AddMinutes(10));
    pc.Running.Remove(stays);   // Long after: it was the person who closed it.
    PlayMode.Tick(DateTime.UtcNow.AddMinutes(11));
    Same(Turbo.Data.Playing!.Closed.Count, 1, "closed by hand");
    PlayMode.Stop(reopen: false);
});
await Check("P15", "disco cheio: sem conseguir anotar, nenhum programa é fechado e o modo não liga", async () =>
{
    var pc = Pc();
    var chat = pc.Start("chat", now, window: true); var notes = pc.Start("notes", now, window: true);
    PlayMode.SetRole(chat.Path!, PlayRole.Close);
    using (File.Open(Path.Combine(Paths.StateDir, "Turbo.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        Same(Did(await PlayMode.StartAsync(new[] { Open(chat), Open(notes) })), (0, 0, false), "did");
    Expect(chat.AskedToClose == 0 && notes.Tuning.Priority == ProcessTuning.Normal && pc.Active == FakePc.Balanced, "changed without writing down");
    Expect(!PlayMode.IsOn && !Turbo.Saved, "it says it is ready");
    Turbo.Save();
});
await Check("P16", "o Windows não respondeu quais janelas há: o Roblox perto do relógio não vira jogo", async () =>
{
    var pc = Pc();
    await PlayMode.StartAsync(Array.Empty<OpenProgram>());
    var tray = pc.Start("RobloxPlayerBeta", now.AddHours(-1));
    pc.WindowsUnknown = true;
    PlayMode.Tick(now);
    pc.WindowsUnknown = false;
    Same(tray.Tuning.Priority, ProcessTuning.Normal, "tray");
    Expect(!PlayMode.Tick(now.AddSeconds(3)) && !PlayMode.Tick(now.AddSeconds(30)) && PlayMode.IsOn, "ended before any game opened");
    PlayMode.Stop();
});
await Check("C10", "arquivo solto que um programa tem aberto fica, mesmo que ele deixe apagar", async () =>
{
    Pc();
    string dump = Put(Path.Combine(local, "CrashDumps", "c10.dmp"), 9, 9), loose = Put(Path.Combine(temp, "c10"), 5, 9), free = Put(Path.Combine(temp, "c10free"), 3, 9);
    foreach (string key in new[] { "reports", "temp" })
    {
        var files = Cleaner.Find(Group(key), now).Where(f => f.Path.Contains("c10")).ToList();
        using (File.Open(key == "temp" ? loose : dump, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            Same(Cleaner.Delete(Group(key), files), key == "temp" ? new CleanResult(3, 1, 1) : new CleanResult(0, 0, 1), key);
    }
    Expect(File.Exists(dump) && File.Exists(loose) && !File.Exists(free), "wrong ones");
    // A piece of a program that is running: nobody has the file open, and it is in use.
    string part = Path.Combine(temp, "c10lib", "part.dll"), beside = Put(Path.Combine(temp, "c10lib", "beside"), 5, 9);
    File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), part);
    File.SetAttributes(part, FileAttributes.Normal); File.SetCreationTimeUtc(part, now.AddDays(-9)); File.SetLastWriteTimeUtc(part, now.AddDays(-9));
    var lib = System.Runtime.InteropServices.NativeLibrary.Load(part);
    var both = Cleaner.Find(Group("temp"), now).Where(f => f.Path.Contains("c10lib")).ToList();
    Same(Cleaner.Delete(Group("temp"), both).Deleted, 0, "running");
    Expect(File.Exists(beside) && File.Exists(part), "half of a program went");
    System.Runtime.InteropServices.NativeLibrary.Free(lib);
    Same(Cleaner.Delete(Group("temp"), both).Deleted, 2, "after it ended");
    await Task.CompletedTask;
});
await Check("C11", "limpar milhares de arquivos não demora: o antivírus não lê cada um de novo", async () =>
{
    Pc();
    var bytes = new byte[20000];
    for (int i = 0; i < 400; i++) { string f = Put(Path.Combine(temp, "c11", "f" + i), 1, 9); Random.Shared.NextBytes(bytes); File.WriteAllBytes(f, bytes); File.SetLastWriteTimeUtc(f, now.AddDays(-9)); }
    var files = Cleaner.Find(Group("temp"), now).Where(f => f.Path.Contains("c11")).ToList();
    var clock = Stopwatch.StartNew();
    Same(Cleaner.Delete(Group("temp"), files).Deleted, 400, "deleted");
    Console.WriteLine($"      400 arquivos em {clock.ElapsedMilliseconds} ms");
    Expect(clock.ElapsedMilliseconds < 4000, $"{clock.ElapsedMilliseconds} ms");
    await Task.CompletedTask;
});
await Check("E2", "espaço: disco que saiu, ou que não deixa ver, diz isso em vez de \"0 arquivos\"", async () =>
{
    try { var space = Space.Scan(Path.Combine(sandbox, "pendrive"), null, default); Expect(false, $"{space.Files} files"); }
    catch (IOException ex) { Expect(ex.Message.Length > 5, "no reason"); }
    // Taken out in the middle.
    string root = Path.Combine(sandbox, "stick");
    for (int i = 0; i < 3; i++) Put(Path.Combine(root, "d" + i, "x"), 10, 0);
    for (int i = 0; i < 2000; i++) Put(Path.Combine(root, "f" + i), 1, 0);
    try { Space.Scan(root, new Now(() => Directory.Delete(root, true)), default); Expect(false, "said it was all"); }
    catch (IOException) { }
    await Task.CompletedTask;
});
await Check("D3", "diagnóstico: só aponta um programa quando ele é mesmo o que pesa", async () =>
{
    L.Use(AppLanguage.English);
    string Advice(double busy, double cpu) => Checkup.Judge(new PcFacts { CpuBusy = busy, Busiest = ("Chat", cpu) }).Single().Advice;
    Expect(Advice(0.9, 0.6).Contains("Chat"), "the one behind it");
    Expect(!Advice(0.9, 0.12).Contains("Chat"), "blamed the wrong one: " + Advice(0.9, 0.12));
    await Task.CompletedTask;
});
await Check("P5", "arquivo de estado estragado ou pela metade não derruba", async () =>
{
    string file = Path.Combine(Paths.StateDir, "Turbo.json");
    foreach (string text in new[] { "", "{", "null", "{\"Originals\":null,\"Roles\":null,\"Readings\":null,\"Playing\":{\"Tuned\":[null,{\"Before\":null}],\"Closed\":[null]}}" })
    {
        File.WriteAllText(file, text);
        Turbo.Load();
        PlayMode.Stop();
        Tweak.UndoAll();
    }
    await Task.CompletedTask;
});

// ---- Looking ----
await Check("E1", "espaço: soma certo, ordena, pula atalhos e pode parar", async () =>
{
    string root = Path.Combine(sandbox, "disk");
    void Big(string path, long size) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); using var f = File.Create(path); f.SetLength(size); }
    Big(Path.Combine(root, "a", "one.bin"), 30L << 20); Big(Path.Combine(root, "a", "in", "two.bin"), 40L << 20); Big(Path.Combine(root, "b", "three.bin"), 25L << 20); Big(Path.Combine(root, "small", "x"), 100);
    Junction(Path.Combine(root, "loop"), root);
    var space = Space.Scan(root, null, default);
    Same(space.Root.Size, (95L << 20) + 100, "size");
    Same(string.Join(",", space.Root.Folders.Select(f => f.Name)), "a,b", "folders");
    Same(string.Join(",", space.Biggest.Select(f => Path.GetFileName(f.Path))), "two.bin,one.bin,three.bin", "files");
    Same(space.Root.Folders[0].Folders[0].Path, Path.Combine(root, "a", "in"), "path");
    try { Space.Scan(root, null, new CancellationToken(true)); Expect(false, "didn't stop"); } catch (OperationCanceledException) { }
    // Two names for one file, as Windows does with its own: its space counts once.
    Expect(CreateHardLink(Path.Combine(root, "b", "again.bin"), Path.Combine(root, "a", "one.bin"), 0), "no hard link");
    Same(Space.Scan(root, null, default).Root.Size, (95L << 20) + 100, "size with a file of two names");
    // More than fits in one answer of Windows, a long path and an accent.
    string deep = Path.Combine(root, "many", new string('x', 120), new string('y', 120), "ação");
    for (int i = 0; i < 700; i++) Put(Path.Combine(deep, $"arquivo número {i}.txt"), 10, 0);
    var again = Space.Scan(root, null, default);
    Expect(again.Root.Size == (95L << 20) + 7100 && again.Files == 704 && again.Skipped == 0, $"{again.Root.Size} in {again.Files}, {again.Skipped} skipped");
    Expect(Space.Explain(@"C:\hiberfil.sys") is not null && Space.Explain(@"C:\x\hiberfil.sys") is null && Space.Explain(@"C:\Windows") is not null, "explain");
    await Task.CompletedTask;
});
await Check("H1", "saúde: entende disco, bateria e temperatura, e o que não faz sentido some", async () =>
{
    Same(Health.Disk(new[] { "Patriot ", "4", "0", "240057409536" }), new DiskHealth("Patriot", true, true, 240057409536), "ssd");
    Same(Health.Disk(new[] { "Old", "3", "2", null }), new DiskHealth("Old", false, false, 0), "old");
    Same(Health.Disk(new[] { null, "0", "5", "1" }), new DiskHealth("?", null, null, 1), "says nothing");
    Same(Health.Heat(new[] { "3331", "0" }), 60, "heat");
    Expect(Health.Heat(Array.Empty<string>()) is null && Health.Heat(new[] { "2731", null, "x" }) is null, "bad heat");
    Expect(Health.Judge(38000, 12106, 638) is { Percent: 32, Cycles: 638 }, "battery");
    Expect(Health.Judge(38000, 39000, 0) is { Percent: 100, Cycles: null }, "new battery");
    Expect(Health.Judge(0, 0, 0) is null && Health.Judge(0xFFFFFFFF, 0xFFFFFFFF, 5) is null && Health.Judge(1000, 9000, 5) is null, "bad battery");
    await Task.CompletedTask;
});
await Check("D1", "diagnóstico: PC bom não inventa problema; PC ruim aponta o certo", async () =>
{
    L.Use(AppLanguage.English);
    var good = new PcFacts { MemoryTotal = 16L << 30, MemoryFree = 9L << 30, CpuBusy = 0.05, DiskFree = 200L << 30, DiskTotal = 480L << 30, HardDisk = false, StartupPrograms = 3, Uptime = TimeSpan.FromHours(3), CpuLimit = 1 };
    Same(Checkup.Judge(good).Count, 0, "good");
    Same(Checkup.Judge(new PcFacts()).Count, 0, "unknown");
    Same(Checkup.Judge(new PcFacts { DiskFree = 60L << 30, DiskTotal = 1900L << 30 }).Count, 0, "60 GB free on a big drive isn't short");
    Same(string.Join(",", new[] { 45L, 15L }.SelectMany(gb => Checkup.Judge(new PcFacts { DiskFree = gb << 30, DiskTotal = 1900L << 30 })).Select(f => f.Important)), "False,True", "a big drive getting full");
    Same(string.Join(",", Checkup.Judge(new PcFacts { CpuLimit = 0.5, PowerSaverPlan = true }).Select(f => f.Id)), "plan", "one cause said twice");
    var bad = Checkup.Judge(new PcFacts { MemoryTotal = 8L << 30, MemoryFree = 500L << 20, Biggest = ("Chrome", 3L << 30), CpuBusy = 0.9, Busiest = ("Chrome", 0.6), DiskFree = 3L << 30, DiskTotal = 240L << 30, HardDisk = true, StartupPrograms = 9, Uptime = TimeSpan.FromDays(12), OnBattery = true, BatterySaver = true, PowerSaverPlan = true, CpuLimit = 0.5, RecordsInBackground = true });
    Same(string.Join(",", bad.Select(f => f.Id)), "saver,plan,disk,memory,cpu,hdd,startup,uptime,recording", "bad");
    Expect(bad.First(f => f.Id == "memory").Advice.Contains("Chrome") && bad.All(f => f.Page is null || BloxCode.UI.AppPages.All.Any(p => p.Key == f.Page)), "advice or page");
    await Task.CompletedTask;
});
await Check("D2", "FPS: compara a última medida com o PC preparado e a última sem", async () =>
{
    FrameReading Read(double fps, string setup) => new() { Fps = fps, Setup = setup };
    Same(Checkup.Gain(new[] { Read(60, "play"), Read(50, ""), Read(20, "play"), Read(10, "") }), 10.0, "gain");
    Same(Checkup.Gain(new[] { Read(60, "play") }), null, "only one");
    await Task.CompletedTask;
});
await Check("L1", "os textos das duas partes, em português", async () =>
{
    L.Use(AppLanguage.Portuguese);
    Same(L.T("Settings"), "Configurações", "kit");
    Same(L.T("Recycle Bin"), "Lixeira", "app");
    foreach (var page in BloxCode.UI.AppPages.All)
        Expect(page.Title == "Windows" || L.T(page.Title) != page.Title, page.Title);
    await Task.CompletedTask;
});
await Check("R2", "com um programa de verdade: dá passagem, volta ao normal, fecha e abre de novo", async () =>
{
    // A name of its own: other runs of these tests, and dummies one left open, aren't taken for it.
    string exe = Path.Combine(AppContext.BaseDirectory, $"TurboDummy-{Guid.NewGuid().ToString("N")[..8]}.exe");
    File.Copy(Environment.ProcessPath!, exe);
    Pc();
    Turbo.Data.PlayPower = false;   // The real PC's power stays as it is.
    Turbo.Pc = new WindowsOptimizerSystem();
    Environment.SetEnvironmentVariable("TURBO_DUMMY", "1");
    using var dummy = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!;
    try
    {
        OpenProgram? mine = null;
        for (int i = 0; i < 20 && mine is null; i++)
            mine = (await Programs.OpenAsync(TimeSpan.FromMilliseconds(300))).FirstOrDefault(p => p.HasWindow && p.Processes.Any(x => x.Pid == dummy.Id));
        Expect(mine is not null, "not on the list");
        var usual = dummy.PriorityClass;   // Not always Normal: it is born like these tests, which GitHub runs below normal.
        await PlayMode.StartAsync(new[] { mine! });
        dummy.Refresh();
        Same(dummy.PriorityClass, ProcessPriorityClass.BelowNormal, "priority");
        PlayMode.Stop();
        dummy.Refresh();
        Same(dummy.PriorityClass, usual, "priority after");
        PlayMode.SetRole(mine!.Path, PlayRole.Close);
        Same((await PlayMode.StartAsync(new[] { mine })).Closed, 1, "closed");
        Expect(dummy.WaitForExit(3000), "still running");
        PlayMode.Stop();
        await Task.Delay(1500);
        var again = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).ToList();
        again.ForEach(p => { p.Kill(); p.WaitForExit(3000); });
        Same(again.Count, 1, "opened again");
    }
    finally
    {
        Environment.SetEnvironmentVariable("TURBO_DUMMY", null);
        if (!dummy.HasExited) { dummy.Kill(); dummy.WaitForExit(3000); }
        File.Delete(exe);
    }
});
await Check("R3", "de verdade: o que um programa atrasado abre nasce atrasado, e volta ao normal", async () =>
{
    // Two runs of these tests at once would take each other's dummies for their own.
    using var turn = new Semaphore(1, 1, "BloxTurbo-testes-dummy");
    turn.WaitOne();
    using var leave = new Leave(() => turn.Release());
    Pc();
    Turbo.Data.PlayPower = false;
    var real = new WindowsOptimizerSystem();
    Turbo.Pc = real;
    using var self = Process.GetCurrentProcess();
    var me = new ProcessEntry(self.Id, self.ProcessName, self.StartTime.ToUniversalTime());
    var normal = real.ReadTuning(me, out _)!;
    Environment.SetEnvironmentVariable("TURBO_DUMMY", "1");
    Process? child = null;
    try
    {
        await PlayMode.StartAsync(new[] { new OpenProgram("me", real.PathOf(me)!, 1, 0, new[] { me }, true) });
        child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false })!;
        var entry = new ProcessEntry(child.Id, child.ProcessName, child.StartTime.ToUniversalTime());
        Expect(real.ReadTuning(entry, out _) is { Priority: ProcessTuning.BelowNormal, MemoryPriority: 2 }, "born " + real.ReadTuning(entry, out _));
        PlayMode.Stop();
        Expect(real.ReadTuning(entry, out _) is { Priority: ProcessTuning.Normal, MemoryPriority: 5 }, "after " + real.ReadTuning(entry, out _));
        Same(real.ReadTuning(me, out _), normal, "this test itself");
    }
    finally
    {
        Environment.SetEnvironmentVariable("TURBO_DUMMY", null);
        PlayMode.Stop();
        if (child is { HasExited: false }) child.Kill();
        child?.Dispose();
    }
});
await Check("R4", "de verdade: também volta ao normal outro programa, aberto por um que dava passagem", async () =>
{
    using var turn = new Semaphore(1, 1, "BloxTurbo-testes-dummy");
    turn.WaitOne();
    using var leave = new Leave(() => turn.Release());
    Pc();
    Turbo.Data.PlayPower = false;
    var real = new WindowsOptimizerSystem();
    Turbo.Pc = real;
    string exe = Path.Combine(AppContext.BaseDirectory, $"TurboOther-{Guid.NewGuid().ToString("N")[..8]}.exe");
    File.Copy(Environment.ProcessPath!, exe);
    using var self = Process.GetCurrentProcess();
    var me = new ProcessEntry(self.Id, self.ProcessName, self.StartTime.ToUniversalTime());
    Environment.SetEnvironmentVariable("TURBO_DUMMY", "1");
    Process? child = null;
    try
    {
        await PlayMode.StartAsync(new[] { new OpenProgram("me", real.PathOf(me)!, 1, 0, new[] { me }, true) });
        child = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!;
        var entry = new ProcessEntry(child.Id, child.ProcessName, child.StartTime.ToUniversalTime());
        Expect(real.ReadTuning(entry, out _) is { Priority: ProcessTuning.BelowNormal, MemoryPriority: 2 }, "born " + real.ReadTuning(entry, out _));
        // After the PC restarts another program may have that number: what it started isn't touched.
        Expect(Programs.StartedBy(new[] { (me.Pid, me.StartedAt!.Value) }).Contains(entry) && Programs.StartedBy(new[] { (me.Pid, me.StartedAt.Value.AddHours(-1)) }).Count == 0, "whose child");
        Turbo.Load();   // Also after a crash.
        PlayMode.Stop();
        Expect(real.ReadTuning(entry, out _) is { Priority: ProcessTuning.Normal, MemoryPriority: 5 }, "after " + real.ReadTuning(entry, out _));
    }
    finally
    {
        Environment.SetEnvironmentVariable("TURBO_DUMMY", null);
        PlayMode.Stop();
        if (child is { HasExited: false }) { child.Kill(); child.WaitForExit(3000); }
        child?.Dispose();
        File.Delete(exe);
    }
});
await Check("R1", "neste PC, só olhando: o diagnóstico, os programas e a saúde respondem", async () =>
{
    Turbo.Pc = new ReadOnlyOptimizerSystem(new WindowsOptimizerSystem());
    var clock = Stopwatch.StartNew();
    var programs = await Programs.OpenAsync(TimeSpan.FromMilliseconds(300));
    long listed = clock.ElapsedMilliseconds;
    Console.WriteLine("      da Loja: " + string.Join(", ", programs.Select(p => (p, Programs.StoreName(p))).Where(p => p.Item2 is not null).Select(p => $"{p.p.Name} = {p.Item2} ({File.Exists(p.p.Path)})")));
    Expect(programs.Count > 0 && programs.All(p => Programs.IsAllowed(p.Path) && p.Memory >= 0 && p.Cpu is >= 0 and <= 1), "programs");
    var facts = await Checkup.LookAsync();
    Expect(facts.MemoryTotal > 1L << 30 && facts.DiskFree > 0 && (facts.HardDisk is not null || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is not null), facts.ToString());
    clock.Restart();
    for (int i = 0; i < 20; i++) { Turbo.Pc.Processes(PlayMode.Player); Turbo.Pc.WindowOwners(); }
    double look = clock.Elapsed.TotalMilliseconds / 20;
    clock.Restart();
    int born = Programs.StartedBy(Turbo.Pc.Processes("explorer").Select(p => (p.Pid, p.StartedAt ?? now))).Count;
    Console.WriteLine($"      cada olhada no jogo {look:0.0} ms; abertos pelo Explorer {born}, em {clock.ElapsedMilliseconds} ms");
    clock.Restart();
    var health = await Health.ReadAsync();
    Expect(health.Disks.Count > 0, "no disk");
    Console.WriteLine($"      lista {listed} ms, saúde {clock.ElapsedMilliseconds} ms; {programs.Count} programas; disco {(health.Disks[0].IsWell == true ? "bem" : "?")}, bateria {health.Battery?.Percent}%, {health.Celsius} C; achados: {string.Join(",", Checkup.Judge(facts).Select(f => f.Id))}");
});

[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "CreateHardLinkW")]
static extern bool CreateHardLink(string link, string file, nint security);

Console.WriteLine($"\n{ok} ok, {bugs} bugs");
for (int i = 0; i < 5; i++)
    try { foreach (string link in Directory.EnumerateDirectories(sandbox, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, MaxRecursionDepth = 8 }).Where(d => new DirectoryInfo(d).LinkTarget is not null).ToList()) Directory.Delete(link); break; }
    catch (IOException) { }
return bugs;
