Apex 轻量录屏:低延迟、低占用、完全不接触游戏进程。

**许可证:PolyForm Noncommercial 1.0.0 —— 源码公开,个人非商业使用免费,禁止商用。**

## 下载哪个 / Which file

| 文件 / File | 说明 / What |
|---|---|
| **Yomi-Setup-0.3.3.exe** | 安装版:可选安装目录、桌面快捷方式、安装后启动;自带卸载项。全程当前用户范围,不需要管理员权限。<br>Installer: choose the folder, optional desktop shortcut, optional launch after install, proper uninstall entry. Per-user, no admin rights. |
| **Yomi-0.3.3-win-x64.zip** | 绿色版:解压后双击「启动 Yomi.cmd」,不写注册表。<br>Portable: unzip, run `启动 Yomi.cmd`, nothing written to the registry. |
| **SHA256SUMS.txt** | 两个包的 SHA256 校验值。<br>Checksums for both packages. |

Source code: 下面的 Source code (zip / tar.gz) 由 GitHub 自动生成。

## 这一版 / What's in 0.3.3

**新增**
- 回放缓冲时长可选:15 / 30 / 60 / 120 秒(之前固定 30 秒)。
- 录制结束托盘提示显示摘要:时长 · 文件大小 · 平均码率 · 丢帧数。
- 音频设备热插拔自恢复:录制中拔掉耳机、切换默认播放/麦克风设备,自动重新打开新设备,
  声音不会永久丢失(切到蓝牙等短暂没有设备时会持续重试)。
- 托盘菜单新增「检查更新」:**只有你手动点击时**才访问 GitHub Releases 查询最新版本,平时完全不联网。
- 推送 `v*` 标签后由 GitHub Actions 自动构建、计算校验和并发布 Release。

**修复**
- 录制中「音频分轨」复选框仍可点击(之前造成误解,现在录制/回放期间正确锁定)。
- NVENC 编码器实际格式的记录修正(影响回放缓冲的关键帧识别)。

**English**
- **Added**: selectable replay buffer duration (15/30/60/120 s); recording summary in the tray
  notification (duration · size · average bitrate · dropped frames); automatic recovery when audio
  devices are unplugged or the default device changes mid-recording; manual "Check for updates" in the
  tray menu (the only network request, never runs on its own); GitHub Actions builds and publishes
  releases on `v*` tags.
- **Fixed**: the split-audio checkbox could still be toggled while recording; NVENC actual codec
  tracking (replay keyframe detection).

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
