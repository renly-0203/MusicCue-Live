using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

internal static class RuntimeData
{
    private static readonly string[] ConfigurationFiles = {
        "MusicCue.bindings.xml", "MusicCue.settings.xml", "MusicCue.xml", "MusicCue.audio-routing.xml",
        "MusicCue.disabled-shortcuts.txt", "MusicCue.preferences.xml"
    };

    internal static void MigrateLegacyFiles(string programDirectory, string dataDirectory)
    {
        if (ConfigurationFiles.Any(name => File.Exists(Path.Combine(dataDirectory, name)))) return;
        var pending = ConfigurationFiles.Where(name => File.Exists(Path.Combine(programDirectory, name))).ToArray();
        if (pending.Length == 0) return;

        var moved = new List<string>(pending.Length);
        try
        {
            Directory.CreateDirectory(dataDirectory);
            foreach (string name in pending)
            {
                File.Move(Path.Combine(programDirectory, name), Path.Combine(dataDirectory, name));
                moved.Add(name);
            }
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException)) throw;
            for (int i = moved.Count - 1; i >= 0; i--)
            {
                string name = moved[i];
                try { File.Move(Path.Combine(dataDirectory, name), Path.Combine(programDirectory, name)); }
                catch (IOException rollbackError) { Trace.TraceWarning("MusicCue configuration relocation: {0}", rollbackError.Message); }
                catch (UnauthorizedAccessException rollbackError) { Trace.TraceWarning("MusicCue configuration relocation: {0}", rollbackError.Message); }
            }
            Trace.TraceWarning("MusicCue configuration migration: {0}", error.Message);
        }
    }
}
