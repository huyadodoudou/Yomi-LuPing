Apex 轻量录屏:低延迟、低占用、完全不接触游戏进程。

**许可证:PolyForm Noncommercial 1.0.0 —— 源码公开,个人非商业使用免费,禁止商用。**

## 下载哪个 / Which file

| 文件 / File | 说明 / What |
|---|---|
| **Yomi-Setup-0.3.5.exe** | 安装版:可选安装目录(任意可写文件夹)、桌面快捷方式、安装后启动;自带卸载项。全程当前用户范围,不需要管理员权限。<br>Installer: any writable folder, optional desktop shortcut, optional launch after install, proper uninstall entry. Per-user, no admin rights. |
| **Yomi-0.3.5-win-x64.zip** | 绿色版:解压后双击「启动 Yomi.cmd」,不写注册表。<br>Portable: unzip, run `启动 Yomi.cmd`, nothing written to the registry. |
| **SHA256SUMS.txt** | 两个包的 SHA256 校验值。<br>Checksums for both packages. |

Source code: 下面的 Source code (zip / tar.gz) 由 GitHub 自动生成。

## 这一版 / What's in 0.3.5

- **任意文件夹都能装**:除磁盘根目录外,任意可写文件夹都可以(不要求空目录)。装进已有其他文件的目录时,
  卸载只删除 Yomi 自己安装的文件,原有文件原样保留。
- **卸载更稳**:卸载器内置安装文件列表作兜底,安装清单 `.yomi-manifest.txt` 被删掉也能精准卸载;
  目录空了就整删目录,还有用户文件就只删 Yomi 的文件并保留目录;完成提示会说明是哪种情况。
- **音频热路径优化**:无分配环形缓冲替换 `Queue<float>`,WASAPI 回调批量拷贝,降低音频线程 CPU 占用,
  音画同步回归测试保持通过。
- 其余功能与 0.3.4 相同。

**English**
- **Install into any folder** (except drive roots): an existing folder with other files is fine;
  uninstall removes only Yomi's own files and leaves the rest untouched.
- **More robust uninstall**: the uninstaller embeds a fallback file list, so it stays precise even if
  the manifest is deleted; removes the folder when empty, keeps it (and user files) otherwise.
- **Audio hot path optimization**: allocation-free ring buffer instead of `Queue<float>`, bulk copies
  in WASAPI callbacks, lower audio-thread CPU; A/V sync regression tests still pass.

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
