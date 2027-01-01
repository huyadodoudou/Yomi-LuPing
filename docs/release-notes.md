Apex 轻量录屏:低延迟、低占用、完全不接触游戏进程。

**许可证:PolyForm Noncommercial 1.0.0 —— 源码公开,个人非商业使用免费,禁止商用。**

## 下载哪个 / Which file

| 文件 / File | 说明 / What |
|---|---|
| **Yomi-Setup-0.3.8.exe** | 安装版:可选安装目录(任意可写文件夹)、桌面快捷方式、安装后启动;自带卸载项。全程当前用户范围,不需要管理员权限。<br>Installer: any writable folder, optional desktop shortcut, optional launch after install, proper uninstall entry. Per-user, no admin rights. |
| **Yomi-0.3.8-win-x64.zip** | 绿色版:解压后双击「启动 Yomi.cmd」,不写注册表。<br>Portable: unzip, run `启动 Yomi.cmd`, nothing written to the registry. |
| **SHA256SUMS.txt** | 两个包的 SHA256 校验值。<br>Checksums for both packages. |

Source code: 下面的 Source code (zip / tar.gz) 由 GitHub 自动生成。

## 这一版 / What's in 0.3.8

- **修复拖动进度条后卡住很久**:此前默认写分段 MP4(fMP4)。实际检查 30 分钟录像发现它被切成 5577 个碎片,`mfra` 索引里只有一条音频记录、没有视频关键帧索引,播放器拖动后只能从头扫描碎片。现在改为**标准 MP4**,写入完整 `stss` 关键帧索引,任意拖动即时响应;同时移除 `fragmentMp4` 配置项和 LowLatency 碎片化写入。
- **关键帧索引保障**:NVENC/回放样本显式标记 `MFSampleExtension_CleanPoint`,确保 `stss` 同步样本表正确写入(每 2 秒一个 IDR 关键帧)。
- **文档清理**:移除“分段 MP4 崩溃安全”的错误说法和 `fragmentMp4` 选项;说明标准 MP4 的索引在停止录制时写入(正常按 F9 停止无影响,录制中途强杀进程/断电可能损坏当前文件)。
- 0.3.7 的全部修复继续保留:音画共用同一时间起点、事件驱动只取最新帧、按刷新率节流 WGC、音频 20 ms 缓冲、72/80 FPS、30/80 Mbps 与建议码率、Windows 11 22H2+ 关闭黄色边框。
- 仍然不注入、不挂钩子、不读游戏内存、不装驱动。

**English**
- **Fixed long freeze after seeking**: recordings defaulted to fragmented MP4 (fMP4). A real 30-minute recording had 5577 fragments and an `mfra` index with only one audio entry and no video keyframe entries, so players scanned from the start after a seek. Yomi now writes a **standard MP4** with a full `stss` keyframe index - seeking is instant. The `fragmentMp4` option and LowLatency fragmentation were removed.
- **Reliable keyframe index**: NVENC/replay samples now set `MFSampleExtension_CleanPoint` explicitly so the `stss` sync-sample table is written correctly (IDR keyframe every 2 seconds).
- **Docs cleanup**: removed the misleading "fragmented MP4 crash-safe" claim and `fragmentMp4` option; documented that a standard MP4 writes its index on stop (normal F9 stop is fine; force-kill or power loss mid-recording can corrupt the in-progress file).
- All 0.3.7 fixes remain: shared A/V clock origin, event-driven newest-frame capture, refresh-aware WGC throttling, 20 ms audio blocks, 72/80 FPS, 30/80 Mbps and recommended bitrate hint, yellow border off on Windows 11 22H2+.
- Still no injection, hooks, game memory reads or drivers.

## 要求 / Requirements

- Windows 10 **2004**(内部版本 19041)或更高,或 Windows 11,x64
- 不需要 .NET 运行时:两个包都是自包含的
- Windows 10 2004+ / Windows 11, x64. No .NET runtime needed, both packages are self-contained.

## 说明 / Notes

- **未签名 / unsigned**:首次运行可能出现「未知发布者」或杀软提示,属正常现象;代码全部公开可自行核对。
- **不注入、不挂钩子、不读游戏内存**:画面来自 `Windows.Graphics.Capture`,热键用 `RegisterHotKey`,编码走 Media Foundation / NVENC。
- Apex 请使用**无边框窗口**模式;独占全屏无法采集,程序会在开始前提示而不是录一段黑屏。
- **旧录像**:0.3.7 及更早版本录出来的分段 MP4 仍然拖动慢,重新录一段即可。
- 许可证:个人非商业使用免费,**禁止商用**;详见仓库 [LICENSE](https://github.com/huyadodoudou/Yomi-LuPing/blob/main/LICENSE)。
- Anti-cheat: no DLL injection, no API hooks, no game memory reads, no drivers. Capture goes through the official Windows Graphics Capture API.
