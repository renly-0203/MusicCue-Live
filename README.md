# MusicCue Live

启动 `MusicCueLive.exe`。两个 NAudio DLL 须和 EXE 在同一目录。关闭窗口会隐藏到托盘；右击托盘图标可停止或退出。

使用 `MusicCueLive-Setup.exe` 可以为当前用户安装、覆盖升级和创建快捷方式。右上角「开机自动启动」与安装器使用同一设置。也可以手动运行 `MusicCueLive.exe --tray` 静默启动，再点击托盘图标打开窗口。

静默安装可使用 `MusicCueLive-Setup.exe --silent --dir "D:\App" --startup --tray`。桌面和开始菜单快捷方式默认创建，已有安装会沿用已保存的选项。`--launch` 可在静默安装完成后启动应用，`--close-running` 允许安装器关闭目标目录中正在运行的程序。卸载默认保留 `data\`，静默卸载时指定 `--remove-data` 才删除它。

## 播放与混音

- 连按重播：每次按下，重新从该片段起点播放。
- 切换播停：第一次从起点播放，第二次停。旧绑定默认使用此模式。
- 按住播放：按住整个组合键，松开主键或任一必要修饰键就进入停止流程。启用淡出时同步开始淡出；想立即切断可设为 `0`。
- 本地支持 MP3、WAV、M4A、FLAC、AAC 和 WMA。部分格式需要 Windows 提供相应解码器。音量可设为 `0%–150%`。
- 淡入、淡出默认各 `80 ms`，可设为 `50–300 ms`，或输入 `0` 关闭。短片段会自动缩短淡化，保留片段长度。
- 本地互斥播放会停止其他 MusicCue 音频，并暂停 Windows 当前支持暂停的播放器。叠加保留正在播放的声音。重复触发同一绑定只替换该绑定的播放实例。
- 波形左右手柄分别调整起点和终点。焦点在波形时按空格试听/停止。方向键以 `100 ms` 调整起点，按住 Shift 调整终点。
- 外部播放器联动只使用其 Windows 媒体会话。它的音量、淡化、混音和设备路由仍由播放器自己管理。“跟随播放器”不支持连按回到指定时间。
- “跟随播放器”配合“切换播停”可以暂停同一播放器中已经切换的歌曲。要用该绑定开始播放，请在播放器中打开原来绑定的歌曲。

## 推流设备与本地监听

1. 在主窗口右上角打开 **设置 → 音频输出**。两个选择都留空时使用 Windows 默认输出。设置变更会停止当前播放再应用。
2. 如使用 VB-CABLE，将 **推流输出** 指向播放设备 `CABLE Input`，将 **本地监听** 指向耳机，也可关闭监听。重复选择同一个物理端点不会输出两次。
3. 在 OBS 或直播伴侣的音频输入源中选 `CABLE Output`。直播前确认该源电平和实际推流音轨。若同时使用桌面音频或 OBS 监听，避免把 MusicCue 重复收音。
4. OBS 的直播、录像音轨分配由 OBS 控制。MusicCue 不会自动改动推流软件配置。

## 技术栈与配置

C#、WinForms、.NET Framework、Win32 全局热键，及 Windows 媒体会话控制。新版通过 NAudio 2.2.1、Windows Media Foundation 和 WASAPI 进行本地解码、混音与输出。

绑定、输出设备、禁用热键和窗口偏好统一保存在程序目录的 `data\` 子目录中。首次保存或迁移旧配置时会自动创建该目录。

- `data\MusicCue.bindings.xml` 保存音频绑定。
- `data\MusicCue.audio-routing.xml` 保存推流和监听设备选择。
- `data\MusicCue.disabled-shortcuts.txt` 保存禁用的快捷键。
- `data\MusicCue.preferences.xml` 保存窗口位置、大小、置顶状态和全局急停热键。

如果 `data\` 中还没有配置，程序启动时会将根目录中的旧配置移入 `data\`。`MusicCue.settings.xml` 和 `MusicCue.xml` 旧绑定格式也可以继续读取。已存在的 `data\` 配置优先使用。

## 检查更新

在主窗口右上角选择 **设置 → 检查更新**。发现新版时可阅读更新说明，再选择 **下载并更新**。程序会核对安装包字节数、SHA-256 与程序集版本，之后在当前目录覆盖更新并重启。`data\`、快捷方式和开机自启设置都会保留。便携版继续按便携方式运行。

发布者可直接双击 `发布新版.bat`（或运行 `.\publish-release.ps1`），按提示输入新版本号与更新说明，即可自动完成修改版本号、编译打包到 `output\`、提交推送代码与标签，并发布到 GitHub Latest Release（自动上传 `MusicCueLive-Setup.exe` 与 `update.json`）。若仅需本地修改后编译测试，可双击 `一键编译.bat` 或运行 `.\build-installer.ps1`，产物统一输出至 `output\`（便携版位于 `output\portable\`，安装包和更新清单位于 `output\`）。若对安装包签名或重新编译，请以最终上传的字节重新计算 SHA-256 和大小。

手动静默覆盖可运行 `MusicCueLive-Setup.exe --update-dir "D:\App\MusicCueLive" --launch`。目标必须是现有的程序目录，`--launch` 用于更新后启动。若 Windows 拒绝写入当前安装的卸载登记，程序文件仍会更新，Windows 应用列表可能继续显示旧版本号。
