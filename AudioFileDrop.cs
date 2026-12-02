using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

internal static class AudioFileDrop
{
    internal const string Unsupported = "请选择 MP3、WAV、M4A、FLAC、AAC 或 WMA 音频文件。";

    internal static string FirstSupported(IDataObject data)
    {
        var files = data == null ? null : data.GetData(DataFormats.FileDrop, false) as string[];
        if (files == null) return null;
        foreach (string file in files)
            if (File.Exists(file) && LocalPlayer.Supports(file)) return file;
        return null;
    }

    internal static string[] AllSupported(IDataObject data)
    {
        var files = data == null ? null : data.GetData(DataFormats.FileDrop, false) as string[];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var accepted = new List<string>();
        if (files != null)
            foreach (string file in files)
                if (File.Exists(file) && LocalPlayer.Supports(file))
                {
                    string path = Path.GetFullPath(file);
                    if (seen.Add(path)) accepted.Add(path);
                }
        return accepted.ToArray();
    }

    internal static void Enable(Control root, DragEventHandler enter, DragEventHandler drop, EventHandler leave = null)
    {
        root.AllowDrop = true;
        root.DragEnter += enter;
        root.DragDrop += drop;
        if (leave != null) root.DragLeave += leave;
        foreach (Control child in root.Controls) Enable(child, enter, drop, leave);
    }

    internal static DragDropEffects CopyEffect(DragEventArgs e, bool allowed)
    {
        return allowed && (e.AllowedEffect & DragDropEffects.Copy) != 0 && FirstSupported(e.Data) != null
            ? DragDropEffects.Copy : DragDropEffects.None;
    }
}
