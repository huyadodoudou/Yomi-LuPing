Apex 轻量录屏:低延迟、低占用、完全不接触游戏进程。

**许可证:PolyForm Noncommercial 1.0.0 —— 源码公开,个人非商业使用免费,禁止商用。**

## 下载哪个 / Which file

| 文件 / File | 说明 / What |
|---|---|
| **Yomi-Setup-0.3.6.exe** | 安装版:可选安装目录(任意可写文件夹)、桌面快捷方式、安装后启动;自带卸载项。全程当前用户范围,不需要管理员权限。<br>Installer: any writable folder, optional desktop shortcut, optional launch after install, proper uninstall entry. Per-user, no admin rights. |
| **Yomi-0.3.6-win-x64.zip** | 绿色版:解压后双击「启动 Yomi.cmd」,不写注册表。<br>Portable: unzip, run `启动 Yomi.cmd`, nothing written to the registry. |
| **SHA256SUMS.txt** | 两个包的 SHA256 校验值。<br>Checksums for both packages. |

Source code: 下面的 Source code (zip / tar.gz) 由 GitHub 自动生成。

## 这一版 / What's in 0.3.6

- **主窗口右下角新增「卸载」按钮**:已安装版打开卸载确认框;绿色版说明要删的文件夹并可先清理用户数据。
  录制/回放期间按钮自动锁定。
- **卸载时可勾选删除用户数据**(默认不勾选):
  - 同时删除用户设置和日志 (`%LOCALAPPDATA%\Yomi`)
  - 同时删除录像文件(只删保存目录里 `Yomi_*.mp4` 这种本程序生成的录像,不碰其他文件)
  勾上后可把软件相关的文件彻底清掉;不勾则保持原来的保留行为。
- **静默卸载**新增 `/DELUSER=1`、`/DELREC=1` 参数(脚本化用)。
- **反作弊复查**:重新核对源码,主程序不调用任何进程/内存/注入/钩子/输入模拟 API,
  只走官方 WGC/D3D11/Media Foundation/NVENC/WASAPI 与 `RegisterHotKey`;唯一联网是用户手动点「检查更新」;
  安装器/卸载器只结束 Yomi 自己的进程。详细清单见 README「运行时代码复查清单」。

**English**
- New **卸载** button bottom-right of the app window; installed builds open the uninstall dialog, the
  portable build explains the folder to delete and offers user-data cleanup first.
- Uninstall dialog has opt-in checkboxes (unchecked by default) to also delete settings/logs
  (`%LOCALAPPDATA%\Yomi`) and Yomi-generated recordings only (`Yomi_*.mp4` in the output folder).
- Silent uninstall supports `/DELUSER=1` and `/DELREC=1`.
- Anti-cheat re-audit: no process/memory/injection/hook/input APIs in the main app; only official
  Windows capture/encoding APIs and `RegisterHotKey`; single manual update-check network call.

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
