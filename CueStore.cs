using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using System.Xml.Serialization;

internal sealed class CueStore
{
    private readonly string path;
    private readonly string legacy;
    private readonly string legacyXml;
    // Older XML can include external-player fields. XmlSerializer skips unknown elements.
    private readonly XmlSerializer serializer = new XmlSerializer(typeof(List<Cue>));

    internal CueStore(string directory)
    {
        path = Path.Combine(directory, "MusicCue.bindings.xml");
        legacy = Path.Combine(directory, "MusicCue.settings.xml");
        legacyXml = Path.Combine(directory, "MusicCue.xml");
    }

    internal List<Cue> Load()
    {
        var limits = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 1048576 };
        if (File.Exists(path))
            using (var reader = XmlReader.Create(path, limits))
                return (List<Cue>)serializer.Deserialize(reader);
        string oldPath = File.Exists(legacy) ? legacy : legacyXml;
        if (File.Exists(oldPath))
            using (var reader = XmlReader.Create(oldPath, limits))
            {
                reader.MoveToContent();
                if (reader.LocalName == "ArrayOfCue") return (List<Cue>)serializer.Deserialize(reader);
                return new List<Cue> { (Cue)new XmlSerializer(typeof(Cue)).Deserialize(reader) };
            }
        return new List<Cue>();
    }

    internal void Save(List<Cue> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Open(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None)) serializer.Serialize(stream, entries);
            if (File.Exists(path)) File.Replace(pending, path, null);
            else File.Move(pending, path);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }
}
