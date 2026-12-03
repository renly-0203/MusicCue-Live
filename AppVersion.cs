using System.Reflection;

[assembly: AssemblyVersion(AppVersion.AssemblyNumber)]
[assembly: AssemblyFileVersion(AppVersion.AssemblyNumber)]
[assembly: AssemblyInformationalVersion(AppVersion.Display)]

internal static class AppVersion
{
    internal const string Display = "1.0.1";
    internal const string AssemblyNumber = Display + ".0";
    internal const string SetupName = "MusicCueLive-Setup.exe";
    internal const string ReleaseRoot = "https://github.com/renly-0203/MusicCue-Live/releases/latest/download/";
    internal const string ManifestUrl = ReleaseRoot + "update.json";
    internal const string AssetUrl = ReleaseRoot + SetupName;
    internal const string DefaultNotes = "MusicCue Live v1.0.1 更新与体验优化。";
}
