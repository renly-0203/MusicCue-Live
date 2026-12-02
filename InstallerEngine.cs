using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Reflection;

internal sealed class InstallOptions
{
    internal bool Desktop, StartMenu, Startup, Tray, Launch, DeleteData, CloseRunning;
}

internal static class InstallerEngine
{
    internal const string FolderName = "MusicCueLive";
    internal const string AppExe = "MusicCueLive.exe";
    internal const string Uninstaller = "Uninstall.exe";
    internal static readonly string[] Files = { AppExe, "NAudio.Core.dll", "NAudio.Wasapi.dll", "NAudio-LICENSE.txt", "MusicCue.ico", "MusicCue-Cue-Key.svg", "README.md" };
    internal static string DefaultDirectory { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", FolderName); } }

    private static string FullLocalPath(string text, bool expand = true)
    {
        text = (text ?? "").Trim();
        if (expand) text = Environment.ExpandEnvironmentVariables(text);
        if (text.Length < 3 || !char.IsLetter(text[0]) || text[1] != ':' || (text[2] != '\\' && text[2] != '/') ||
            text.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || text.IndexOfAny(new[] { '*', '?', '<', '>', '|' }) >= 0 || text.IndexOf(':', 2) >= 0)
            throw new IOException("请输入有效的本地文件夹路径，例如 D:\\App。");
        return Path.GetFullPath(text);
    }

    internal static string Target(string text)
    {
        var path = FullLocalPath(text).TrimEnd('\\');
        if (!string.Equals(Path.GetFileName(path), FolderName, StringComparison.OrdinalIgnoreCase)) path = Path.Combine(path + (path.EndsWith(":") ? "\\" : ""), FolderName);
        ValidateTarget(path);
        return path;
    }

    internal static void ValidateTarget(string path)
    {
        if (!SamePath(FullLocalPath(path).TrimEnd('\\'), path) || !SamePath(Path.GetFileName(path), FolderName) || path.Length > 210)
            throw new IOException("安装目录无效或过长，请选择一个较短的 MusicCueLive 目录。");
        CheckPath(path);
    }

    internal static string UpdateTarget(string text)
    {
        // Update mode uses the existing directory, including portable folder names.
        if (string.IsNullOrEmpty(text) || text != text.Trim()) throw new IOException("请指定现有的 MusicCue Live 目录。");
        string target = FullLocalPath(text, false).TrimEnd((char)92);
        if (target.Length < 4 || target.Length > 210 || !Directory.Exists(target))
            throw new IOException("找不到指定的 MusicCue Live 更新目录，或目录路径过长。");
        string app = Path.Combine(target, AppExe);
        CheckPath(app);
        if (!File.Exists(app)) throw new IOException("指定目录没有 MusicCueLive.exe。");
        AssemblyName identity;
        try { identity = AssemblyName.GetAssemblyName(app); }
        catch (BadImageFormatException error) { throw new IOException("指定目录没有有效的 MusicCue Live 程序。", error); }
        if (!SamePath(identity.Name, FolderName)) throw new IOException("指定目录没有有效的 MusicCue Live 程序。");
        if (identity.Version > new Version(AppVersion.AssemblyNumber)) throw new IOException("此安装包版本较旧，无法覆盖现有版本。");
        return target;
    }

    internal static void Update(string target, string setup, Action<int, string> progress)
    {
        target = UpdateTarget(target);
        ReplaceFiles(target, setup, null, progress);
    }

    internal static void CheckPath(string path)
    {
        for (string current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("安装路径包含链接或重定向，请选择常规文件夹。");
        }
    }

    internal static long PayloadBytes()
    {
        using (var stream = OpenPayload())
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read)) return zip.Entries.Sum(entry => entry.Length);
    }

    private static Stream OpenPayload()
    {
        var stream = typeof(InstallerEngine).Assembly.GetManifestResourceStream("payload.zip");
        if (stream == null) throw new IOException("安装包缺少程序资源。");
        return stream;
    }

    internal static void ExtractPayload(Stream input, string target)
    {
        var names = new HashSet<string>(Files, StringComparer.Ordinal);
        string root = Path.GetFullPath(target).TrimEnd('\\') + "\\";
        using (var zip = new ZipArchive(input, ZipArchiveMode.Read, true))
        {
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName;
                if (!names.Remove(name)) throw new IOException("安装包包含不允许的文件或重复条目。");
                string path = Path.GetFullPath(Path.Combine(root, name));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("安装包条目超出安装目录。");
                using (var from = entry.Open())
                using (var to = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) from.CopyTo(to);
            }
        }
        if (names.Count != 0) throw new IOException("安装包的程序文件不完整。");
    }

    internal static void Install(string target, string setup, InstallOptions options, Action<int, string> progress)
    {
        ValidateTarget(target);
        ReplaceFiles(target, setup, options, progress);
    }

    private static void ReplaceFiles(string target, string setup, InstallOptions options, Action<int, string> progress)
    {
        bool updating = options == null;
        progress(8, "检查安装目录及正在运行的程序…");
        bool wasPresent = Directory.Exists(target);
        string stage = Path.Combine(target, ".setup-" + Guid.NewGuid().ToString("N"));
        bool hasUninstaller = !updating || File.Exists(Path.Combine(target, Uninstaller));
        string[] entries = hasUninstaller ? Files.Concat(new[] { Uninstaller }).ToArray() : Files;
        var replaced = new List<string>();
        bool preserveBackup = false;
        try
        {
            Directory.CreateDirectory(stage);
            foreach (string name in entries) CheckPath(Path.Combine(target, name));
            progress(26, "释放内嵌程序文件…");
            using (var input = OpenPayload()) ExtractPayload(input, stage);
            if (hasUninstaller) File.Copy(setup, Path.Combine(stage, Uninstaller));
            InstalledProcess.Close(target, updating || options.CloseRunning);
            using (var shell = updating ? null : new InstallerIntegration(target))
            {
                try
                {
                    foreach (string name in entries)
                    {
                        string to = Path.Combine(target, name), from = Path.Combine(stage, name);
                        if (File.Exists(to)) File.Replace(from, to, from + ".previous");
                        else File.Move(from, to);
                        replaced.Add(name);
                    }
                    if (updating)
                    {
                        bool registered = InstallerIntegration.RefreshVersion(target);
                        progress(100, registered ? "MusicCue Live 已更新。" : "程序文件已更新。Windows 安装记录因权限限制未更新。");
                    }
                    else
                    {
                        progress(72, "更新快捷方式和系统安装记录…");
                        shell.Install(options, (PayloadBytes() + new FileInfo(setup).Length + 1023) / 1024);
                        progress(100, "MusicCue Live 已安装。");
                    }
                }
                catch
                {
                    for (int i = replaced.Count - 1; i >= 0; i--)
                    {
                        string to = Path.Combine(target, replaced[i]);
                        string backup = Path.Combine(stage, replaced[i] + ".previous");
                        try { if (File.Exists(backup)) File.Replace(backup, to, null); else File.Delete(to); }
                        catch (IOException) { preserveBackup = true; }
                        catch (UnauthorizedAccessException) { preserveBackup = true; }
                    }
                    if (shell != null) shell.RollBack();
                    if (preserveBackup) throw new IOException("无法恢复部分程序文件。旧版文件已保存在 " + stage);
                    throw;
                }
            }
        }
        finally
        {
            if (!preserveBackup && Directory.Exists(stage))
            {
                foreach (string name in entries) { TryDelete(Path.Combine(stage, name)); TryDelete(Path.Combine(stage, name + ".previous")); }
                RemoveIfEmpty(stage);
            }
            if (!wasPresent) RemoveIfEmpty(target);
        }
    }

    internal static bool Uninstall(string target, string setup, InstallOptions options, Action<int, string> progress)
    {
        ValidateTarget(target);
        if (!Directory.Exists(target)) return false;
        string uninstall = Path.Combine(target, Uninstaller);
        if (!File.Exists(uninstall) && !File.Exists(Path.Combine(target, AppExe))) throw new IOException("该目录没有可卸载的 MusicCue Live。");
        foreach (string name in Files.Concat(new[] { Uninstaller })) CheckPath(Path.Combine(target, name));
        string data = Path.Combine(target, "data");
        if (options.DeleteData && Directory.Exists(data)) CheckDataTree(data);
        progress(12, "检查正在运行的 MusicCue Live…");
        InstalledProcess.Close(target, options.CloseRunning);
        progress(42, "清理程序文件和快捷方式…");
        foreach (string name in Files) File.Delete(Path.Combine(target, name));
        using (var shell = new InstallerIntegration(target)) shell.Uninstall();
        if (options.DeleteData && Directory.Exists(data)) DeleteDataTree(data);
        bool self = SamePath(setup, uninstall);
        if (!self) { File.Delete(uninstall); RemoveIfEmpty(target); }
        progress(100, options.DeleteData ? "MusicCue Live 已卸载。" : "MusicCue Live 已卸载。声音配置已保留。");
        return self;
    }

    // A fixed command operates only on the validated executable and removes an empty directory.
    internal static void ScheduleSelfDelete(string target)
    {
        ValidateTarget(target);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            "/d /v:off /c for /L %i in (1,1,30) do @if exist \"%MUSICCUE_REMOVE_EXE%\" (del /f /q \"%MUSICCUE_REMOVE_EXE%\" >nul 2>&1 & if exist \"%MUSICCUE_REMOVE_EXE%\" \"%MUSICCUE_WAIT%\" -n 2 127.0.0.1 >nul) else (rd \"%MUSICCUE_REMOVE_DIR%\" 2>nul & exit /b 0)");
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.WorkingDirectory = Environment.SystemDirectory;
        start.EnvironmentVariables["MUSICCUE_WAIT"] = Path.Combine(Environment.SystemDirectory, "ping.exe");
        start.EnvironmentVariables["MUSICCUE_REMOVE_EXE"] = Path.Combine(target, Uninstaller);
        start.EnvironmentVariables["MUSICCUE_REMOVE_DIR"] = target;
        using (Process.Start(start)) { }
    }

    private static void CheckDataTree(string path)
    {
        CheckPath(path);
        foreach (string entry in Directory.EnumerateFileSystemEntries(path))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("data 内含链接，无法安全删除。请保留 data 后卸载。");
            if ((attributes & FileAttributes.Directory) != 0) CheckDataTree(entry);
        }
    }

    private static void DeleteDataTree(string path)
    {
        CheckPath(path);
        foreach (string entry in Directory.EnumerateFileSystemEntries(path))
        {
            CheckPath(entry);
            if (Directory.Exists(entry)) DeleteDataTree(entry);
            else { File.SetAttributes(entry, FileAttributes.Normal); File.Delete(entry); }
        }
        Directory.Delete(path, false);
    }

    internal static bool SamePath(string left, string right) { return string.Equals(left, right, StringComparison.OrdinalIgnoreCase); }

    internal static void RemoveIfEmpty(string path)
    {
        try { Directory.Delete(path, false); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal static class InstalledProcess
{
    private delegate bool WindowCallback(IntPtr hwnd, IntPtr ignored);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr hwnd, string key);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr hwnd,
        uint message, IntPtr wparam, IntPtr lparam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);

    private static bool IsTarget(Process process, string exe)
    {
        try { return !process.HasExited && InstallerEngine.SamePath(process.MainModule.FileName, exe); }
        catch (System.ComponentModel.Win32Exception) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    internal static bool IsRunning(string target)
    {
        bool found = false;
        foreach (var process in Process.GetProcessesByName(InstallerEngine.FolderName))
            using (process) if (IsTarget(process, Path.Combine(target, InstallerEngine.AppExe))) found = true;
        return found;
    }

    internal static void Close(string target, bool allowed)
    {
        string exe = Path.Combine(target, InstallerEngine.AppExe);
        foreach (var process in Process.GetProcessesByName(InstallerEngine.FolderName))
        using (process)
        {
            if (!IsTarget(process, exe)) continue;
            if (!allowed) throw new IOException("MusicCue Live 正在运行。请退出托盘程序后重试。");
            uint message = RegisterWindowMessage(AppWindowMessages.Shutdown);
            EnumWindows((hwnd, ignored) => {
                uint owner;
                GetWindowThreadProcessId(hwnd, out owner);
                if (owner != (uint)process.Id || GetProp(hwnd, AppWindowMessages.WindowProperty) == IntPtr.Zero) return true;
                IntPtr result;
                bool acknowledged = message != 0 && SendMessageTimeout(hwnd, message, IntPtr.Zero, IntPtr.Zero, 2, 700, out result) != IntPtr.Zero && result == new IntPtr(1);
                if (!acknowledged) PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
                return false;
            }, IntPtr.Zero);
            if (process.WaitForExit(4500)) continue;
            if (IsTarget(process, exe)) process.Kill();
            if (!process.WaitForExit(4000)) throw new IOException("仍无法关闭 MusicCue Live。请退出托盘程序后重试。");
        }
    }
}
