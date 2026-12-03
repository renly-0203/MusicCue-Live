using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Serialization;

public sealed class AppPreferences
{
    internal const string FileName = "MusicCue.preferences.xml";
    private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(AppPreferences));
    public uint PanicModifiers { get; set; }
    public bool PauseExternalOnPlay { get; set; }
    public bool ResumeExternalAfterPlay { get; set; }
    public uint PanicKey { get; set; }
    public bool TopMost { get; set; }
    public int WindowX { get; set; }
    public int WindowY { get; set; }
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }

    public AppPreferences()
    {
        PauseExternalOnPlay = true;
        ResumeExternalAfterPlay = true;
    }

    internal AppPreferences Copy() { return (AppPreferences)MemberwiseClone(); }

    internal static AppPreferences Load(string directory)
    {
        try
        {
            var file = Path.Combine(directory, FileName);
            if (File.Exists(file))
                using (var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 65536 }))
                    return (AppPreferences)Serializer.Deserialize(reader) ?? new AppPreferences();
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is InvalidOperationException || error is UnauthorizedAccessException || error is XmlException)) throw;
        }
        return new AppPreferences();
    }

    internal void Save(string directory)
    {
        string file = Path.Combine(directory, FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
        string pending = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Open(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None)) Serializer.Serialize(stream, this);
            if (File.Exists(file)) File.Replace(pending, file, null);
            else File.Move(pending, file);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    internal Rectangle? VisibleWindowBounds(Size minimum)
    {
        if (WindowWidth <= 0 || WindowHeight <= 0) return null;
        Rectangle? best = null;
        long bestOverlap = 0;
        foreach (var screen in Screen.AllScreens)
        {
            Rectangle work = screen.WorkingArea;
            int width = Math.Max(minimum.Width, Math.Min(WindowWidth, work.Width));
            int height = Math.Max(minimum.Height, Math.Min(WindowHeight, work.Height));
            long overlapWidth = Math.Min((long)WindowX + width, work.Right) - Math.Max(WindowX, work.Left);
            long overlapHeight = Math.Min((long)WindowY + height, work.Bottom) - Math.Max(WindowY, work.Top);
            if (overlapWidth < Math.Min(width, StudioTheme.S(120)) || overlapHeight < Math.Min(height, StudioTheme.S(70))) continue;
            long overlap = overlapWidth * overlapHeight;
            if (overlap <= bestOverlap) continue;
            bestOverlap = overlap;
            int x = Math.Max(work.Left, Math.Min(WindowX, work.Right - width));
            int y = Math.Max(work.Top, Math.Min(WindowY, work.Bottom - height));
            best = new Rectangle(x, y, width, height);
        }
        return best;
    }
}
