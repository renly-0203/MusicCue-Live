using System.Reflection;

[assembly: AssemblyVersion(AppVersion.AssemblyNumber)]
[assembly: AssemblyFileVersion(AppVersion.AssemblyNumber)]
[assembly: AssemblyInformationalVersion(AppVersion.Display)]

internal static class AppVersion
{
    internal const string Display = "1.1.1";
    internal const string AssemblyNumber = Display + ".0";
    internal const string SetupName = "MusicCueLive-Setup.exe";
    internal const string ReleaseRoot = "https://github.com/renly-0203/MusicCue-Live/releases/latest/download/";
    internal const string ManifestUrl = ReleaseRoot + "update.json";
    internal const string AssetUrl = ReleaseRoot + SetupName;
    internal static readonly string[] MirrorPrefixes = new[]
    {
        "https://gh-proxy.com/",
        "https://hk.gh-proxy.com/",
        "https://cdn.gh-proxy.com/",
        "https://gh-proxy.org/"
    };
    internal const string DefaultNotes = "1. 软件内自动更新支持国内多加速节点自动回退，免代理也可快速检查并下载更新\n2. 全程保留 SHA-256 与文件大小严格校验，下载异常时自动切换备用节点";
}
