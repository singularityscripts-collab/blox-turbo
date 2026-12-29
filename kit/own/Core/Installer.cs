using System.Diagnostics;
using Microsoft.Win32;

namespace BloxCode.Core;

/// <summary>Installs the app for this user, without an administrator: a copy in its own folder, a Start menu shortcut and an entry in Windows' list of apps.</summary>
public static class Installer
{
    private static string UninstallKey => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppInfo.Id;
    public static string StartMenuShortcut => Path.Combine(Paths.StartMenu, AppInfo.Name + ".lnk");
    public static string DesktopShortcut => Path.Combine(Paths.Desktop, AppInfo.Name + ".lnk");

    /// <summary>What the app has to undo before it goes away.</summary>
    public static Action? BeforeUninstall { get; set; }

    public static bool IsInstalled => !Paths.IsXdg && File.Exists(Paths.Application);

    public static void Install(bool desktopShortcut)
    {
        Directory.CreateDirectory(Paths.Base);
        if (!Paths.IsRunningInstalled)
            Paths.InstallExecutable(Paths.Process, Paths.Application);
        if (Paths.IsXdg)
            return;   // A test folder: the registry and the Start menu are the real PC's.
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", AppInfo.Name);
            key.SetValue("DisplayIcon", $"{Paths.Application},0");
            key.SetValue("DisplayVersion", Updater.Current.ToString());
            key.SetValue("Publisher", "Blox Code");
            key.SetValue("InstallLocation", Paths.Base);
            key.SetValue("UninstallString", $"\"{Paths.Application}\" -uninstall");
            key.SetValue("QuietUninstallString", $"\"{Paths.Application}\" -uninstall -quiet");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        foreach (string link in desktopShortcut ? new[] { StartMenuShortcut, DesktopShortcut } : new[] { StartMenuShortcut })
        {
            try { ShellLink.Create(link, Paths.Application, "", AppInfo.Name, null); }
            catch (Exception ex) { Logger.Warn("Installer::Install", $"{link}: {ex.Message}"); }   // The app works without it.
        }
        Logger.Info("Installer::Install", $"Installed {Updater.Current}");
    }

    public static void RefreshAfterUpgrade()
    {
        if (Paths.IsXdg)
            return;
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey, writable: true);
        key?.SetValue("DisplayVersion", Updater.Current.ToString());
    }

    /// <summary>Another window of it, open while Windows' list of apps removes it: it would keep the folder, and write its files again.</summary>
    private static void CloseOthers()
    {
        foreach (var other in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(AppInfo.Exe)))
            using (other)
            {
                try
                {
                    if (other.Id == Environment.ProcessId || !string.Equals(other.MainModule?.FileName, Paths.Process, StringComparison.OrdinalIgnoreCase))
                        continue;
                    other.CloseMainWindow();
                    if (!other.WaitForExit(5000))
                        other.Kill();
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
    }

    /// <summary>Takes the app and its folder away, once this process has closed.</summary>
    public static void Uninstall()
    {
        CloseOthers();
        try { BeforeUninstall?.Invoke(); } catch (Exception ex) { Logger.Error("Installer::Uninstall", ex); }
        if (Paths.IsXdg)
            return;
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        foreach (string link in new[] { StartMenuShortcut, DesktopShortcut })
            try { File.Delete(link); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        // Without a console `timeout` won't wait; ping does. A second go for a file still held at the first.
        string wait = "ping -n 6 127.0.0.1 >nul", remove = $"rmdir /S /Q \"{Paths.Base}\"";
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c {wait} & {remove} & {wait} & if exist \"{Paths.Base}\" {remove}")
        {
            CreateNoWindow = true, UseShellExecute = false,
            WorkingDirectory = Environment.SystemDirectory,   // Not its own folder, which couldn't be removed then.
        })?.Dispose();
    }
}
