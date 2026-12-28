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
FakePc Pc() { var pc = new FakePc(); Turbo.Pc = pc; Turbo.Data.Originals.Clear(); Turbo.Data.Roles.Clear(); Turbo.Data.Playing = null; Turbo.Data.PlayPower = Turbo.Data.Reopen = true; Turbo.Save(); return pc; }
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
    string ours = Put(Path.Combine(temp, "BloxCode", "x"), 5, 40), roblox = Put(Path.Combine(temp, "Roblox", "x"), 5, 40);
    var found = Cleaner.Find(Group("temp"), now).Select(f => f.Path).ToHashSet();
    Expect(found.SetEquals(new[] { old, deep, loose }), "found " + string.Join(", ", found));
    Cleaner.Delete(Group("temp"), Cleaner.Find(Group("temp"), now));
    Expect(!Directory.Exists(Path.Combine(temp, "old")) && !File.Exists(loose), "still there");
    Expect(File.Exists(mixed) && File.Exists(fresh) && File.Exists(ours) && File.Exists(roblox) && Directory.Exists(temp), "deleted too much");
    await Task.CompletedTask;
});
await Check("C2", "temp: nada criado desde que a pessoa entrou no Windows", async () =>
{
    var pc = Pc();
    pc.Start("explorer", now.AddDays(-20));
    string since = Put(Path.Combine(temp, "since", "a"), 5, 10), before = Put(Path.Combine(temp, "before", "a"), 5, 25);
    var found = Cleaner.Find(Group("temp"), now).Select(f => f.Path).ToList();
    Expect(found.Contains(before) && !found.Contains(since), string.Join(", ", found));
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
    string changed = Put(Path.Combine(temp, "c4", "changed"), 5, 9), busy = Put(Path.Combine(temp, "c4", "busy"), 7, 9), locked = Put(Path.Combine(temp, "c4", "readonly"), 11, 9);
    File.SetAttributes(locked, FileAttributes.ReadOnly);
    var files = Cleaner.Find(Group("temp"), now).Where(f => f.Path.Contains("c4")).ToList();
    Same(files.Count, 3, "files");
    File.WriteAllText(changed, "still in use");
    using (File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.Read))
        Same(Cleaner.Delete(Group("temp"), files), new CleanResult(11, 1, 1), "result");
    Expect(File.Exists(changed) && File.Exists(busy) && !File.Exists(locked), "wrong ones");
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
    Same(did, (1, 0, true), "did");
    Expect(pc.Active == FakePc.Fast && chrome.Tuning.Priority == ProcessTuning.BelowNormal && child.Tuning.Priority == ProcessTuning.BelowNormal, "nothing changed");
    Same(music.Tuning.Priority, ProcessTuning.Normal, "music");
    Expect(!PlayMode.Tick(now) && PlayMode.IsOn, "ended before the game opened");
    var game = pc.Start("RobloxPlayerBeta", now, window: true); var tray = pc.Start("RobloxPlayerBeta", now);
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
await Check("P3", "fechar: só com janela e sem forçar; na bateria não acelera; energia trocada por fora fica", async () =>
{
    var pc = Pc();
    pc.OnBattery = true;
    var editor = pc.Start("editor", now, window: true); editor.IgnoresClose = true;
    PlayMode.SetRole(editor.Path!, PlayRole.Close);
    Same(await PlayMode.StartAsync(new[] { Open(editor) }), (0, 0, false), "did");
    Expect(editor.Ended == 0 && pc.Running.Contains(editor) && Turbo.Data.Playing!.Closed.Count == 0, "forced it");
    PlayMode.Stop();
    pc.OnBattery = false;
    var chat = pc.Start("chat", now, window: true); PlayMode.SetRole(chat.Path!, PlayRole.Close);
    Same(await PlayMode.StartAsync(new[] { Open(chat) }), (0, 1, true), "did");
    pc.Active = FakePc.Saver;
    PlayMode.Stop();
    Same(pc.Active, FakePc.Saver, "power");
});
await Check("P4", "nunca mexe no Windows, no antivírus, no Roblox nem em nós", async () =>
{
    foreach (string bad in new[] { @"C:\Windows\System32\notepad.exe", @"C:\Program Files\Windows Defender\x.exe", @"C:\Program Files\Avast Software\Avast\AvastUI.exe", @"D:\Tools\BloxTurbo.exe", @"C:\x\BloxCode.exe", @"C:\x\RobloxPlayerBeta.exe", @"C:\x\explorer.exe", "", null! })
        Expect(!Programs.IsAllowed(bad), "allowed " + bad);
    Expect(Programs.IsAllowed(@"C:\Program Files\Google\Chrome\Application\chrome.exe"), "refused chrome");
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
    Expect(Space.Explain(@"C:\hiberfil.sys") is not null && Space.Explain(@"C:\x\hiberfil.sys") is null && Space.Explain(@"C:\Windows") is not null, "explain");
    await Task.CompletedTask;
});
await Check("H1", "saúde: entende disco, bateria e temperatura, e o que não faz sentido some", async () =>
{
    var (disks, heat) = Health.ParseHardware("""{"disks":[{"FriendlyName":"Patriot","MediaType":4,"HealthStatus":0,"Size":240057409536},{"FriendlyName":"Old","MediaType":3,"HealthStatus":2,"Size":null}],"heat":[3331,0]}""");
    Expect(disks[0] is { IsSsd: true, IsWell: true } && disks[1] is { IsSsd: false, IsWell: false, Size: 0 }, "disks");
    Same(heat, 60, "heat");
    Same(Health.ParseHardware("""{"disks":{"FriendlyName":"One","MediaType":0,"HealthStatus":5,"Size":1},"heat":3331}""").Disks.Single(), new DiskHealth("One", null, null, 1), "single");
    foreach (string bad in new[] { "", "[]", "{}", "{\"disks\":null,\"heat\":null}", "{\"heat\":[2731]}" })
        Expect(Health.ParseHardware(bad) is { Disks.Count: 0, Celsius: null }, "bad " + bad);
    var battery = Health.ParseBattery("<BatteryReport xmlns=\"x\"><Batteries><Battery><DesignCapacity>38000</DesignCapacity><FullChargeCapacity>12106</FullChargeCapacity><CycleCount>638</CycleCount></Battery></Batteries></BatteryReport>");
    Expect(battery is { Percent: 32, Cycles: 638 }, battery?.ToString() ?? "null");
    Expect(Health.ParseBattery("<x/>") is null && Health.ParseBattery("nope") is null, "bad battery");
    await Task.CompletedTask;
});
await Check("D1", "diagnóstico: PC bom não inventa problema; PC ruim aponta o certo", async () =>
{
    L.Use(AppLanguage.English);
    var good = new PcFacts { MemoryTotal = 16L << 30, MemoryFree = 9L << 30, CpuBusy = 0.05, DiskFree = 200L << 30, DiskTotal = 480L << 30, HardDisk = false, StartupPrograms = 3, Uptime = TimeSpan.FromHours(3), CpuLimit = 1 };
    Same(Checkup.Judge(good).Count, 0, "good");
    Same(Checkup.Judge(new PcFacts()).Count, 0, "unknown");
    var bad = Checkup.Judge(new PcFacts { MemoryTotal = 8L << 30, MemoryFree = 500L << 20, Biggest = ("Chrome", 3L << 30), CpuBusy = 0.9, Busiest = ("Chrome", 0.6), DiskFree = 3L << 30, DiskTotal = 240L << 30, HardDisk = true, StartupPrograms = 9, Uptime = TimeSpan.FromDays(12), OnBattery = true, BatterySaver = true, PowerSaverPlan = true, CpuLimit = 0.5, RecordsInBackground = true });
    Same(string.Join(",", bad.Select(f => f.Id)), "saver,plan,disk,memory,cpu,hdd,startup,uptime,recording", "bad");
    Expect(bad.First(f => f.Id == "memory").Advice.Contains("Chrome") && bad.All(f => f.Page is null || BloxCode.UI.AppPages.All.Any(p => p.Key == f.Page)), "advice or page");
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
    Pc();
    Turbo.Data.PlayPower = false;   // The real PC's power stays as it is.
    Turbo.Pc = new WindowsOptimizerSystem();
    Environment.SetEnvironmentVariable("TURBO_DUMMY", "1");
    using var dummy = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false })!;
    try
    {
        OpenProgram? mine = null;
        for (int i = 0; i < 20 && mine is null; i++)
            mine = (await Programs.OpenAsync(TimeSpan.FromMilliseconds(300))).FirstOrDefault(p => p.HasWindow && p.Processes.Any(x => x.Pid == dummy.Id));
        Expect(mine is not null, "not on the list");
        mine = mine! with { Processes = mine!.Processes.Where(p => p.Pid == dummy.Id).ToList() };   // Not this test itself.
        await PlayMode.StartAsync(new[] { mine });
        dummy.Refresh();
        Same(dummy.PriorityClass, ProcessPriorityClass.BelowNormal, "priority");
        PlayMode.Stop();
        dummy.Refresh();
        Same(dummy.PriorityClass, ProcessPriorityClass.Normal, "priority after");
        PlayMode.SetRole(mine.Path, PlayRole.Close);
        Same((await PlayMode.StartAsync(new[] { mine })).Closed, 1, "closed");
        Expect(dummy.WaitForExit(3000), "still running");
        PlayMode.Stop();
        await Task.Delay(1500);
        var again = Process.GetProcessesByName("TurboTests").Where(p => p.StartTime > dummy.StartTime && p.Id != Environment.ProcessId).ToList();
        Same(again.Count, 1, "opened again");
        again.ForEach(p => p.Kill());
    }
    finally
    {
        Environment.SetEnvironmentVariable("TURBO_DUMMY", null);
        if (!dummy.HasExited) dummy.Kill();
    }
});
await Check("R1", "neste PC, só olhando: o diagnóstico, os programas e a saúde respondem", async () =>
{
    Turbo.Pc = new ReadOnlyOptimizerSystem(new WindowsOptimizerSystem());
    var clock = Stopwatch.StartNew();
    var programs = await Programs.OpenAsync(TimeSpan.FromMilliseconds(300));
    long listed = clock.ElapsedMilliseconds;
    Expect(programs.Count > 0 && programs.All(p => Programs.IsAllowed(p.Path) && p.Memory >= 0 && p.Cpu is >= 0 and <= 1), "programs");
    var facts = await Checkup.LookAsync();
    Expect(facts.MemoryTotal > 1L << 30 && facts.DiskFree > 0 && facts.HardDisk is not null, facts.ToString());
    clock.Restart();
    var health = await Health.ReadAsync();
    Expect(health.Disks.Count > 0, "no disk");
    Console.WriteLine($"      lista {listed} ms, saúde {clock.ElapsedMilliseconds} ms; {programs.Count} programas; disco {(health.Disks[0].IsWell == true ? "bem" : "?")}, bateria {health.Battery?.Percent}%, {health.Celsius} C; achados: {string.Join(",", Checkup.Judge(facts).Select(f => f.Id))}");
});

Console.WriteLine($"\n{ok} ok, {bugs} bugs");
for (int i = 0; i < 5; i++)
    try { foreach (string link in Directory.EnumerateDirectories(sandbox, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, MaxRecursionDepth = 8 }).Where(d => new DirectoryInfo(d).LinkTarget is not null).ToList()) Directory.Delete(link); break; }
    catch (IOException) { }
return bugs;
