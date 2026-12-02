using System;
using System.IO;
using Microsoft.Win32;

internal static class StartupRegistration
{
    internal const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string Name = "MusicCueLive";
    internal static string Command(string executable, bool tray) { return "\"" + executable + "\"" + (tray ? " --tray" : ""); }

    internal static string Current()
    {
        using (var run = Registry.CurrentUser.OpenSubKey(RunPath))
            return run == null ? null : run.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    internal static bool Targets(string command, string executable)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;
        string text = command.Trim();
        int end = text.StartsWith("\"", StringComparison.Ordinal) ? text.IndexOf('"', 1) : text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) + 4;
        if (end <= 3) return false;
        string target = text.Substring(0, end).Trim('"');
        return string.Equals(Environment.ExpandEnvironmentVariables(target), executable, StringComparison.OrdinalIgnoreCase);
    }

    internal static void Set(string executable, bool enabled, bool tray)
    {
        if (enabled)
        {
            using (var run = Registry.CurrentUser.CreateSubKey(RunPath))
                run.SetValue(Name, Command(Path.GetFullPath(executable), tray), RegistryValueKind.String);
        }
        else
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunPath, true))
                if (run != null) run.DeleteValue(Name, false);
        }
    }

    internal static void RemoveIfOwned(string executable)
    {
        if (Targets(Current(), executable)) Set(executable, false, false);
    }
}
