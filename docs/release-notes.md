Apex 轻量录屏:低延迟、低占用、完全不接触游戏进程。

**许可证:PolyForm Noncommercial 1.0.0 —— 源码公开,个人非商业使用免费,禁止商用。**

## 下载哪个 / Which file

| 文件 / File | 说明 / What |
|---|---|
| **Yomi-Setup-0.3.7.exe** | 安装版:可选安装目录(任意可写文件夹)、桌面快捷方式、安装后启动;自带卸载项。全程当前用户范围,不需要管理员权限。<br>Installer: any writable folder, optional desktop shortcut, optional launch after install, proper uninstall entry. Per-user, no admin rights. |
| **Yomi-0.3.7-win-x64.zip** | 绿色版:解压后双击「启动 Yomi.cmd」,不写注册表。<br>Portable: unzip, run `启动 Yomi.cmd`, nothing written to the registry. |
| **SHA256SUMS.txt** | 两个包的 SHA256 校验值。<br>Checksums for both packages. |

Source code: 下面的 Source code (zip / tar.gz) 由 GitHub 自动生成。

## 这一版 / What's in 0.3.7

- **修复音画不同步**:先预热并清空音频设备,再让视频时钟与音频时间线一起从 0 开始;旧版把编码器/音频初始化耗时算进了视频时间轴,导致画面整体落后声音数百毫秒。
- **修复重影 / 卡顿 / 模糊感**:采集改为事件驱动,每次排空帧池只处理最新一帧,不再积压旧帧;音频采集块从 100 ms 缩短到 20 ms,时间戳严格单调、不重叠。
- **减少挂录时的隐约卡顿**:按显示器刷新率与录制帧率计算 WGC 更新间隔(Windows 11 24H2+ 原生支持),让合成器只按略高于目标帧率交付画面(例如 165 Hz 录 60 → 约 82 fps),减少桌面合成器的额外拷贝;旧系统自动回退到帧率限制器。
- **画面更清楚**:码率新增 30 / 80 Mbps 档位;界面会根据当前分辨率 + 帧率显示「建议 N Mbps」。Windows 11 22H2+ 自动关闭黄色采集边框。
- **新增 72 / 80 FPS 选项**,适合 120 / 144 / 165 Hz 显示器。
- 仍然不注入、不挂钩子、不读游戏内存、不装驱动,运行时下限保持 Windows 10 2004。

**English**
- **Fixed A/V desync**: audio devices are primed and cleared before the shared clock starts, so video and audio timelines both start at zero. Older builds counted encoder/audio startup time on the video timeline, leaving video hundreds of ms behind audio.
- **Fixed ghosting / stutter / blurry feel**: capture is event-driven and drains the frame pool to keep only the newest frame instead of piling up stale ones; audio blocks are 20 ms instead of 100 ms with strictly monotonic, non-overlapping timestamps.
- **Less background game stutter**: the WGC update interval is derived from the display refresh rate and target FPS (native on Windows 11 24H2+), so the compositor delivers just above the target rate (e.g. 165 Hz recording 60 → ~82 fps) instead of every refresh; older Windows falls back to the frame limiter.
- **Clearer picture**: new 30 / 80 Mbps bitrate tiers and a resolution/FPS-based "建议 N Mbps" hint under the bitrate box. The yellow capture border is turned off automatically on Windows 11 22H2+.
- **New 72 / 80 FPS options**, suited to 120 / 144 / 165 Hz displays.
- Still no injection, hooks, game memory reads or drivers; runtime floor remains Windows 10 2004.

## 要求 / Requirements

- Windows 10 **2004**(内部版本 19041)或更高,或 Windows 11,x64
- 不需要 .NET 运行时:两个包都是自包含的
- Windows 10 2004+ / Windows 11, x64. No .NET runtime needed, both packages are self-contained.

## 说明 / Notes

- **未签名 / unsigned**:首次运行可能出现「未知发布者」或杀软提示,属正常现象;代码全部公开可自行核对。
- **不注入、不挂钩子、不读游戏内存**:画面来自 `Windows.Graphics.Capture`,热键用 `RegisterHotKey`,编码走 Media Foundation / NVENC。
- Apex 请使用**无边框窗口**模式;独占全屏无法采集,程序会在开始前提示而不是录一段黑屏。
- 许可证:个人非商业使用免费,**禁止商用**;详见仓库 [LICENSE](https://github.com/huyadodoudou/Yomi-LuPing/blob/main/LICENSE)。
- Anti-cheat: no DLL injection, no API hooks, no game memory reads, no drivers. Capture goes through the official Windows Graphics Capture API.
