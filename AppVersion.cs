using System.Reflection;

[assembly: AssemblyVersion(AppVersion.AssemblyNumber)]
[assembly: AssemblyFileVersion(AppVersion.AssemblyNumber)]
[assembly: AssemblyInformationalVersion(AppVersion.Display)]

internal static class AppVersion
{
    internal const string Display = "1.1.0";
    internal const string AssemblyNumber = Display + ".0";
    internal const string SetupName = "MusicCueLive-Setup.exe";
    internal const string ReleaseRoot = "https://github.com/renly-0203/MusicCue-Live/releases/latest/download/";
    internal const string ManifestUrl = ReleaseRoot + "update.json";
    internal const string AssetUrl = ReleaseRoot + SetupName;
    internal const string DefaultNotes = "1. 新增左侧分组边栏（新建/重命名/删除/拖动排序）与音频平滑拖动排序、跨分组拖放动画\n2. 新增人声自动避让（暂停播放 / 压低音量二选一，按需监听麦克风 + 实时灵敏度电平条）\n3. 新增公开音频直链导入与波形裁剪\n4. 统一设置弹窗与外部播放器自动暂停/恢复联动";
}
