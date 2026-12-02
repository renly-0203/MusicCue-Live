using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

internal sealed class InstallerIntegration : IDisposable
{
    private const string UninstallRoot = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallKey = UninstallRoot + @"\MusicCueLive";
    private readonly string target, app, uninstaller, icon;
    private readonly string desktop, programs, programLink, uninstallLink;
    private readonly object shell;
    private readonly Dictionary<string, byte[]> previousLinks = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RegistryItem> previousRegistry = new Dictionary<string, RegistryItem>();
    private RegistryItem previousStartup;
    private bool changed, registeredBefore;

    private sealed class RegistryItem
    {
        internal object Value;
        internal RegistryValueKind Kind;
        internal static RegistryItem Read(RegistryKey key, string name)
        {
            if (key == null) return null;
            object value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return value == null ? null : new RegistryItem { Value = value, Kind = key.GetValueKind(name) };
        }
    }

    internal InstallerIntegration(string target)
    {
        this.target = target;
        app = Path.Combine(target, InstallerEngine.AppExe);
        uninstaller = Path.Combine(target, InstallerEngine.Uninstaller);
        icon = Path.Combine(target, "MusicCue.ico");
        desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "MusicCue Live.lnk");
        programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "MusicCue Live");
        programLink = Path.Combine(programs, "MusicCue Live.lnk");
        uninstallLink = Path.Combine(programs, "卸载 MusicCue Live.lnk");
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) throw new IOException("Windows 快捷方式组件不可用。");
        shell = Activator.CreateInstance(shellType);
    }

    internal static string ExistingDirectory()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
        {
            string path = key == null ? null : key.GetValue("InstallLocation") as string;
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return null;
            try { InstallerEngine.ValidateTarget(path.TrimEnd('\\')); return path.TrimEnd('\\'); }
            catch (IOException) { return null; }
            catch (ArgumentException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }

    internal static bool RefreshVersion(string target)
    {
        try
        {
            // Portable copies require no registry entry. Only refresh the existing owner.
            using (var existing = Registry.CurrentUser.OpenSubKey(UninstallKey))
                if (!OwnsRegistration(existing, target)) return true;
            using (var writable = Registry.CurrentUser.OpenSubKey(UninstallKey, true))
                if (OwnsRegistration(writable, target)) writable.SetValue("DisplayVersion", AppVersion.Display, RegistryValueKind.String);
            return true;
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (System.Security.SecurityException) { return false; }
    }

    private static bool OwnsRegistration(RegistryKey key, string target)
    {
        var location = key == null ? null : key.GetValue("InstallLocation") as string;
        return location != null && InstallerEngine.SamePath(location.TrimEnd('\\', '/'), target);
    }

    internal InstallOptions Detect(bool existing)
    {
        string startup = StartupRegistration.Current();
        bool enabled = StartupRegistration.Targets(startup, app);
        return new InstallOptions {
            Desktop = !existing || PointsTo(desktop, app),
            StartMenu = !existing || PointsTo(programLink, app) || PointsTo(uninstallLink, uninstaller),
            Startup = enabled,
            Tray = !enabled || startup.IndexOf("--tray", StringComparison.OrdinalIgnoreCase) >= 0 || startup.IndexOf("--minimized", StringComparison.OrdinalIgnoreCase) >= 0,
            Launch = true
        };
    }

    internal void Install(InstallOptions options, long sizeKb)
    {
        foreach (var link in new[] { desktop, programLink, uninstallLink })
            previousLinks.Add(link, File.Exists(link) ? File.ReadAllBytes(link) : null);
        using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
        {
            registeredBefore = key != null;
            if (key != null)
                foreach (string name in key.GetValueNames()) previousRegistry.Add(name, RegistryItem.Read(key, name));
        }
        using (var run = Registry.CurrentUser.OpenSubKey(StartupRegistration.RunPath)) previousStartup = RegistryItem.Read(run, StartupRegistration.Name);
        changed = true;
        SetLink(desktop, app, "", options.Desktop);
        SetLink(programLink, app, "", options.StartMenu);
        SetLink(uninstallLink, uninstaller, "--uninstall", options.StartMenu);
        if (!options.StartMenu) InstallerEngine.RemoveIfEmpty(programs);
        if (options.Startup) StartupRegistration.Set(app, true, options.Tray);
        else StartupRegistration.RemoveIfOwned(app);
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "MusicCue Live");
            key.SetValue("DisplayVersion", AppVersion.Display);
            key.SetValue("DisplayIcon", "\"" + app + "\",0");
            key.SetValue("UninstallString", "\"" + uninstaller + "\" --uninstall");
            key.SetValue("QuietUninstallString", "\"" + uninstaller + "\" --uninstall --silent --close-running");
            key.SetValue("InstallLocation", target);
            key.SetValue("Publisher", "MusicCue Live");
            key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, sizeKb), RegistryValueKind.DWord);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    internal void RollBack()
    {
        if (!changed) return;
        foreach (var pair in previousLinks)
        {
            try
            {
                if (pair.Value == null) File.Delete(pair.Key);
                else File.WriteAllBytes(pair.Key, pair.Value);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        InstallerEngine.RemoveIfEmpty(programs);
        try
        {
            using (var run = Registry.CurrentUser.CreateSubKey(StartupRegistration.RunPath))
            {
                if (previousStartup == null) run.DeleteValue(StartupRegistration.Name, false);
                else run.SetValue(StartupRegistration.Name, previousStartup.Value, previousStartup.Kind);
            }
        }
        catch (System.Security.SecurityException) { }
        catch (UnauthorizedAccessException) { }
        try
        {
            if (!registeredBefore) Registry.CurrentUser.DeleteSubKey(UninstallKey, false);
            else using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                foreach (string name in key.GetValueNames()) if (!previousRegistry.ContainsKey(name)) key.DeleteValue(name, false);
                foreach (var pair in previousRegistry) key.SetValue(pair.Key, pair.Value.Value, pair.Value.Kind);
            }
        }
        catch (System.Security.SecurityException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal void Uninstall()
    {
        SetLink(desktop, app, "", false);
        SetLink(programLink, app, "", false);
        SetLink(uninstallLink, uninstaller, "", false);
        InstallerEngine.RemoveIfEmpty(programs);
        StartupRegistration.RemoveIfOwned(app);
        if (InstallerEngine.SamePath(ExistingDirectory(), target)) Registry.CurrentUser.DeleteSubKey(UninstallKey, false);
    }

    private void SetLink(string path, string executable, string arguments, bool enabled)
    {
        if (!enabled)
        {
            if (PointsTo(path, executable)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        object link = Member(shell, "CreateShortcut", BindingFlags.InvokeMethod, path);
        try
        {
            Member(link, "TargetPath", BindingFlags.SetProperty, executable);
            Member(link, "Arguments", BindingFlags.SetProperty, arguments);
            Member(link, "WorkingDirectory", BindingFlags.SetProperty, target);
            Member(link, "IconLocation", BindingFlags.SetProperty, icon + ",0");
            Member(link, "Description", BindingFlags.SetProperty, arguments.Length == 0 ? "MusicCue Live" : "卸载 MusicCue Live");
            Member(link, "Save", BindingFlags.InvokeMethod);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    private bool PointsTo(string path, string executable)
    {
        if (!File.Exists(path)) return false;
        object link = Member(shell, "CreateShortcut", BindingFlags.InvokeMethod, path);
        try { return InstallerEngine.SamePath(Member(link, "TargetPath", BindingFlags.GetProperty) as string, executable); }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    private static object Member(object target, string name, BindingFlags flag, params object[] args)
    { return target.GetType().InvokeMember(name, flag, null, target, args); }

    public void Dispose() { Marshal.FinalReleaseComObject(shell); }
}
