Apex 轻量录屏:低延迟、低占用、完全不接触游戏进程。

**许可证:PolyForm Noncommercial 1.0.0 —— 源码公开,个人非商业使用免费,禁止商用。**

## 下载哪个 / Which file

| 文件 / File | 说明 / What |
|---|---|
| **Yomi-Setup-0.3.4.exe** | 安装版:可选安装目录、桌面快捷方式、安装后启动;自带卸载项。全程当前用户范围,不需要管理员权限。<br>Installer: choose the folder, optional desktop shortcut, optional launch after install, proper uninstall entry. Per-user, no admin rights. |
| **Yomi-0.3.4-win-x64.zip** | 绿色版:解压后双击「启动 Yomi.cmd」,不写注册表。<br>Portable: unzip, run `启动 Yomi.cmd`, nothing written to the registry. |
| **SHA256SUMS.txt** | 两个包的 SHA256 校验值。<br>Checksums for both packages. |

Source code: 下面的 Source code (zip / tar.gz) 由 GitHub 自动生成。

## 这一版 / What's in 0.3.4

安装器与卸载器的一次彻底加固:

- 安装时写入文件清单;卸载时结束正在运行的 Yomi,按清单逐项删除安装的文件,再清理空目录和安装文件夹。
  往安装目录里自己放的东西不会被误删。
- 不再允许装进已有其他文件的文件夹(只接受空文件夹或已有 Yomi 安装,用于覆盖升级),避免误删。
- 卸载前校验目标确实是 Yomi 安装目录,`uninst.exe --purge` 无法被用来删任意路径。
- 升级安装会顺手清掉旧版残余文件;没有清单的旧版安装也能正常卸载。
- 卸载后临时卸载程序立即自删,不再残留到重启;交互式卸载完成后有明确提示。
- 修复静默安装 `/RUN=` 被忽略、进程路径前缀判断不严谨的问题。

**English**
- The installer writes a manifest; uninstall stops a running Yomi, removes the listed files, prunes
  empty folders and removes the install folder. User files in that folder are never touched.
- Installing into a folder with unrelated files is rejected (empty folder or existing Yomi install
  only); the uninstaller verifies the target really is a Yomi install directory.
- Upgrades clean up stale files from the previous version; older installs without a manifest still
  uninstall correctly. The temporary uninstaller copy deletes itself immediately.
- Fixed silent `/RUN=` being ignored and tightened process-path matching.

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
