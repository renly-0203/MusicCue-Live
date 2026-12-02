using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class InstallerProgram
{
    [DllImport("shcore.dll")] private static extern int SetProcessDpiAwareness(int awareness);
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();

    [STAThread] private static int Main(string[] args)
    {
        bool silent = Has(args, "--silent") || Has(args, "--update-dir");
        try
        {
            using (var gate = new Mutex(false, @"Local\MusicCueLive.Setup-v1"))
            {
                bool owns;
                try { owns = gate.WaitOne(0); }
                catch (AbandonedMutexException) { owns = true; }
                if (!owns) throw new IOException("已有 MusicCue Live 安装或卸载正在运行。");
                try { Run(args, silent); }
                finally { gate.ReleaseMutex(); }
            }
            return 0;
        }
        catch (Exception error)
        {
            string message = ErrorMessage(error);
            if (silent && !Has(args, "--show-errors")) Console.Error.WriteLine(message);
            else
            {
                EnableDpi();
                SetupPrompt.Show(null, "无法继续", message, false);
            }
            return 1;
        }
    }

    private static void Run(string[] args, bool silent)
    {
        string setup = Application.ExecutablePath;
        bool installedCopy = InstallerEngine.SamePath(Path.GetFileName(setup), InstallerEngine.Uninstaller);
        bool remove = installedCopy || Has(args, "--uninstall");
        if (Has(args, "--update-dir"))
        {
            if (remove || Has(args, "--dir")) throw new IOException("不能将 --update-dir 与安装路径或卸载参数同时使用。");
            string updatePath = InstallerEngine.UpdateTarget(DirectoryArgument(args, "--update-dir"));
            bool launch = Has(args, "--launch");
            bool wasRunning = launch && InstalledProcess.IsRunning(updatePath);
            try { InstallerEngine.Update(updatePath, setup, (value, text) => Console.WriteLine(text)); }
            catch
            {
                if (wasRunning && !InstalledProcess.IsRunning(updatePath))
                {
                    try { Launch(updatePath); }
                    catch (Exception) { /* Preserve the original update failure. */ }
                }
                throw;
            }
            if (launch) Launch(updatePath);
            return;
        }
        string registered = InstallerIntegration.ExistingDirectory();
        string requested = DirectoryArgument(args, "--dir");
        if (installedCopy && requested != null) throw new IOException("请从要卸载的目录运行对应的 Uninstall.exe。");
        string location = installedCopy ? Path.GetDirectoryName(setup) : requested != null ? InstallerEngine.Target(requested) : registered;
        if (remove && (location == null || !Directory.Exists(location))) throw new IOException("未找到 MusicCue Live 的安装目录。");
        if (location == null) location = InstallerEngine.DefaultDirectory;
        if (remove) InstallerEngine.ValidateTarget(location);
        if (silent)
        {
            InstallOptions options;
            using (var shell = new InstallerIntegration(location)) options = shell.Detect(InstallerEngine.SamePath(registered, location));
            if (Has(args, "--desktop")) options.Desktop = true;
            if (Has(args, "--no-desktop")) options.Desktop = false;
            if (Has(args, "--start-menu")) options.StartMenu = true;
            if (Has(args, "--no-start-menu")) options.StartMenu = false;
            if (Has(args, "--startup")) options.Startup = true;
            if (Has(args, "--no-startup")) options.Startup = false;
            if (Has(args, "--tray")) options.Tray = true;
            if (Has(args, "--no-tray")) options.Tray = false;
            options.Launch = Has(args, "--launch");
            options.CloseRunning = Has(args, "--close-running");
            options.DeleteData = Has(args, "--remove-data");
            Action<int, string> progress = (value, text) => Console.WriteLine(text);
            if (remove)
            {
                if (InstallerEngine.Uninstall(location, setup, options, progress)) InstallerEngine.ScheduleSelfDelete(location);
            }
            else
            {
                InstallerEngine.Install(location, setup, options, progress);
                if (options.Launch) Launch(location);
            }
            return;
        }

        EnableDpi();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var wizard = new SetupWindow(setup, location, registered, remove)) Application.Run(wizard);
    }

    private static void EnableDpi()
    {
        try { if (SetProcessDpiAwareness(1) == 0) return; }
        catch (EntryPointNotFoundException) { }
        catch (DllNotFoundException) { }
        SetProcessDPIAware();
    }

    internal static string ErrorMessage(Exception error)
    {
        if (error is UnauthorizedAccessException || error is System.Security.SecurityException)
            return "无法写入所选目录或系统设置。请选择当前用户可写的目录，例如默认安装位置。";
        return error.Message;
    }

    internal static void Launch(string path)
    { using (Process.Start(new ProcessStartInfo(Path.Combine(path, InstallerEngine.AppExe)) { WorkingDirectory = path, UseShellExecute = true })) { } }

    private static bool Has(string[] args, string option) { return args.Contains(option, StringComparer.OrdinalIgnoreCase); }

    private static string DirectoryArgument(string[] args, string option)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], option, StringComparison.OrdinalIgnoreCase)) continue;
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)) throw new IOException("请在 " + option + " 后指定目录。");
            return args[i + 1];
        }
        return null;
    }
}
