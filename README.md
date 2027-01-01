<div align="center">

# Yomi 录屏

**为 Apex Legends 做的轻量录屏工具** · Lightweight screen recorder for Apex Legends

![platform](https://img.shields.io/badge/platform-Windows%2010%202004%2B%20%7C%2011-0078D6?style=flat-square)
![runtime](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square)
![license](https://img.shields.io/badge/license-PolyForm%20Noncommercial%201.0.0-orange?style=flat-square)
![version](https://img.shields.io/badge/version-0.3.8-da292a?style=flat-square)
![safe](https://img.shields.io/badge/%E4%B8%8D%E6%B3%A8%E5%85%A5%20%2F%20%E4%B8%8D%E6%8C%82%E9%92%A9%E5%AD%90%20%2F%20%E4%B8%8D%E8%AF%BB%E5%86%85%E5%AD%98-2ea44f?style=flat-square)

[简体中文](#简体中文) · [English](#english) · [下载](#下载哪个) · [常见问题](#常见问题)

</div>

![Yomi 主界面](docs/screenshot-app.png)

---

## 简体中文

### 这是什么

一个给 Apex Legends 用的手动录屏小工具。打开就能录,录完就是一个正常的 MP4 文件,可以直接拖进剪辑软件或上传。

它和"大而全"的录屏软件的区别只有三点:

- **不掉帧**:画面走 Windows 官方的 `Windows.Graphics.Capture`,由系统合成器把像素交给你,不抢游戏的主渲染管线;编码在显卡里做,CPU 基本不参与。
- **不音画不同步**:音频设备在计时开始前完成预热,之后视频时钟和音频时间线从同一时刻从 0 开始;所有帧时间对齐到固定帧网格,音频按采样计数计时并补偿采集延迟。不会出现开头差几百毫秒、越录越偏或最后口型对不上。
- **不碰游戏进程**:不注入 DLL、不挂钩子、不装驱动、不读游戏内存、不模拟输入。这是硬约束,不是"我们没发现"。

另外,它不会在你关掉之后继续吃显卡:停止录制就释放 D3D 设备和编码器会话,笔记本独显会立刻回到低功耗。

### 下载哪个

到 [Releases](../../releases) 页面下载,两个包功能完全一样,只是安装方式不同:

| 文件 | 是什么 | 大小 | 适合谁 |
|---|---|---|---|
| **Yomi-Setup-0.3.8.exe** | 安装版 | 约 55 MB | 想"装完就像普通软件"的人:有开始菜单图标、有卸载项、能选装到哪 |
| **Yomi-0.3.8-win-x64.zip** | 绿色版 | 约 55 MB | 不想往系统里装东西的人:解压即用,不写注册表,可放 U 盘 |
| SHA256SUMS.txt | 校验值 | 1 KB | 想确认下载没被篡改/没下载坏的人 |

两个包都是**自包含**的:里面已经带了 .NET 运行时,对方**不需要装任何东西**。

### 安装

#### 方式一:安装版(推荐)

1. 双击 `Yomi-Setup-0.3.8.exe`。
2. 安装位置默认是 `C:\Users\你的用户名\AppData\Local\Programs\Yomi`,想放 D 盘就点「浏览...
   」改。
   > 默认位置**不需要管理员权限**,也不会弹 UAC。请别装到 `C:\Program Files`(那里需要管理员权限,程序自己也会拒绝写入)。
3. 两个勾选项:要不要创建桌面快捷方式、安装完要不要直接启动。默认都勾上。
4. 点「安装」,几秒钟完成。之后从桌面图标或开始菜单打开。

**安装到任意文件夹**:除磁盘根目录外,任何可写文件夹都可以(不要求空目录)。安装时会记录文件清单;
卸载时只删除 Yomi 自己安装的文件,目录里原有的其他文件不会被碰。

**一键卸载**:程序窗口右下角有「卸载」按钮(已安装版会直接打开卸载确认框;绿色版会说明要删除的文件夹,
并可勾选清除用户数据)。卸载确认框里可以勾选:
- 同时删除用户设置和日志(`%LOCALAPPDATA%\Yomi`)
- 同时删除录像文件(只删保存目录里 `Yomi_*.mp4` 这种由本程序生成的录像,不碰其他文件)

两项默认都不勾选(保留数据);勾上后即可把软件相关的东西彻底清掉。主窗口的「卸载」按钮在录制/回放期间会锁定。

卸载:Windows 设置 → 应用 → 已安装的应用 → **Yomi 录屏** → 卸载。卸载程序会结束正在运行的 Yomi、按清单
删掉它安装的全部文件、桌面和「开始」菜单快捷方式以及「应用和功能」条目;如果目录里还有你自己的文件会保留
目录和它们;你的录像、设置和日志**不会**被删除。
录像文件和设置不会被删,需要的话自己手动清理(见下文"文件都在哪")。

![安装界面](docs/screenshot-setup.png)

#### 方式二:绿色版

1. **先解压**(不要在压缩包里直接双击),建议解压到 `D:\Yomi` 这类目录。
2. 双击 `启动 Yomi.cmd`。第一次运行会自动在桌面创建「Yomi 录屏」快捷方式。
3. 也可以直接双击 `app\Yomi.exe`,效果一样。

> `app` 文件夹里是程序和它依赖的所有 DLL,**不要单独把 `Yomi.exe` 拖出来**,少一个文件都启动不了。要移动就整个文件夹一起移动;换位置后重新跑一次 `创建桌面快捷方式.cmd` 即可。

#### 第一次运行的两个提示

1. **"已保护你的电脑 / 未知发布者"**:这是个人维护的源码公开项目没有购买商业代码签名证书导致的,点「更多信息」→「仍要运行」。源码就在这里,可以自己核对。
2. **杀毒软件提示"录屏/截屏"**:录屏工具本来就要读屏幕画面。选择允许/信任即可。它没有注入游戏、没有读游戏内存、没有装驱动。

### 三分钟上手

1. 游戏设置里把显示模式改成**「无边框窗口」**(Apex 现在只有 DX12 模式,无边框窗口下能正常录;独占全屏不行)。
2. 打开 Yomi,「采集」下拉里找到游戏窗口,点「刷新」可以重新扫描。Apex 的窗口通常排在前面。
3. 帧率 / 码率 / 编码格式保持默认就能用:**60 FPS · 20 Mbps · 自动**。
4. 按 `F9` 或点红色「开始录制」,再按 `F9` 停止。文件自动存到 `视频\Yomi`。
5. 想要"刚刚那波"的片段:先在界面勾上「回放缓冲」,时长可以选 15 / 30 / 60 / 120 秒(默认 30 秒),打完按 `F8` 立刻存成文件。

### 快捷键

| 键 | 作用 | 说明 |
|---|---|---|
| `F9` | 开始 / 停止录制 | 在界面点一下热键输入框,可以直接改成别的组合键 |
| `F8` | 保存回放片段 | 需要先勾选「回放缓冲」;同样是可改的 |

热键用的是 Windows 的 `RegisterHotKey`,不是全局键盘钩子——这也是反作弊会盯的形态之一,本项目不碰。

### 设置项说明

| 设置 | 默认 | 说明 |
|---|---|---|
| 帧率 | 60 FPS | 30/60/72/80/120/144 可选。游戏只有 60 帧时选 60 就够;80 FPS 适合 120/144/165 Hz 屏幕;选高了文件和 GPU 占用都会涨,也不建议超过显示器刷新率 |
| 码率 | 20 Mbps | 10/20/25/30/40/60/80 可选;界面会按当前分辨率 + 帧率显示「建议 N Mbps」。1080p60 20 Mbps 够用,1440p 或 80/144 FPS 建议 30–60 Mbps,动作场面想更清楚可以直接选 80 Mbps |
| 编码格式 | 自动 | 自动 = 在你的显卡上能编、本机播放器能解、封装器能装的里面挑最好的(优先 AV1 > HEVC > H.264) |
| 采集光标 | 开 | 是否把鼠标指针录进画面 |
| 游戏声音 | 开 | 通过 WASAPI 环回录系统播放的声音 |
| 麦克风 | 关 | 需要在 Windows 隐私设置里允许桌面应用访问麦克风 |
| 音频分轨 | 关 | 游戏声和麦克风各存一条独立音轨(剪辑时可以单独调音量) |
| 回放缓冲 | 关 | 后台常驻最近 15 / 30 / 60 / 120 秒(可选,默认 30),`F8` 立刻保存,不占磁盘 |
| 保存目录 | `视频\Yomi` | 可以改成任何本地目录;不要用 `# % ?` 这类字符,也不要放网络盘 |

界面上改任何一项都会**立刻写盘**,关窗口不会丢。

### 常见问题

| 现象 | 原因 | 怎么办 |
|---|---|---|
| 录出来是黑屏 | 游戏开了"防截屏"(`WDA_EXCLUDEFROMCAPTURE`),或用了独占全屏 | 切成无边框窗口;或重启游戏后立刻开始录。程序开始前会检测并提示,不会让你录一段黑屏 |
| 画面卡顿 / 重影 / 音画不同步 | 旧版采集池积压旧帧、初始化占用了时间线、音频 100 ms 缓冲块造成 | 0.3.7 已修复:首帧与音频共用同一时间起点、采集只取最新帧、按显示器刷新率节流、音频缓冲缩短到 20 ms。仍卡的话请录到本地 SSD、码率不要超出显卡能力,并检查丢帧数 |
| 拖动进度条后卡住很久才动 | 旧版写的是分段 MP4(fMP4):Media Foundation 的 FMPEG4 封装器没有生成可用的视频随机访问索引(`mfra` 里只有一条音频记录),文件被切成几千个碎片,播放器只能从头扫描 | 0.3.8 改为标准 MP4,写入完整 `stss` 关键帧索引,任意拖动即时响应;同时移除了 `fragmentMp4` 配置项。旧版录出来的分段 MP4 仍会慢,重新录一段即可 |
| 画面模糊/糊成一团 | 码率低于当前分辨率/帧率所需 | 看界面码率下方的「建议 N Mbps」,1440p 或 80 FPS 以上选 30–60 Mbps,动作多的画面可选 80 Mbps;编码选自动/HEVC 也更省码率 |
| 游戏变卡了 | 硬件编码器不可用,退回了 CPU 编码 | 看状态栏:显示"软件编码"就是在用 CPU。更新显卡驱动通常能恢复 |
| 没有声音 | 没勾"游戏声音",或系统没有正在使用的播放设备 | 勾上选项;确认系统默认播放设备在工作。状态栏会显示识别到几路音频 |
| 录制中拔了耳机 / 切了蓝牙后没声音 | 默认音频设备变了 | 0.3.6 起会自动重新打开当前默认设备并继续录,日志里能看到 "audio capture reopened";自动重连期间可能短暂无声 |
| 怎么知道有没有新版本 | — | 托盘图标右键 → 「检查更新」。只有你手动点时才会联网查询,平时完全不联网 |
| 画面外围有黄色边框 | Windows 采集窗口时的系统提示 | 0.3.7 起在 Windows 11 22H2+ 自动关闭;Windows 10 上仍是系统行为 |
| 找不到游戏窗口 | 游戏是全屏独占,或窗口列表还没刷新 | 切成无边框窗口,点「刷新」 |
| 文件太大 | 码率或分辨率偏高 | 按界面「建议 N Mbps」选低一档,或把码率从 20 降到 10~15;或者编码格式选 HEVC(同画质约省 30-40%) |
| 提示"未知发布者" / 杀软报毒 | 未签名 exe + 屏幕捕获的组合容易被启发式引擎误报 | 见上面"第一次运行的两个提示";介意的话可以自己从源码构建 |
| 装完找不到图标 | 安装时没勾桌面快捷方式 | 从开始菜单打开,或重新跑一次安装(会覆盖升级,设置不丢) |

### 安全:为什么它不会影响反作弊

反作弊真正针对的是:DLL 注入、API 钩子、内存读写、输入自动化、调试器。**Yomi 这五件事一件都不做。**

| Yomi 做的事 | Yomi 绝不做的事 |
|---|---|
| 用 Windows 官方的 `Windows.Graphics.Capture` 让系统把窗口像素交给我们 | 打开游戏进程句柄、读游戏内存、注入 DLL |
| 用 `RegisterHotKey` 注册热键 | 装全局键盘钩子(`WH_KEYBOARD_LL`)、模拟输入(`SendInput`) |
| 只读窗口自身的属性(标题、矩形、是否被排除采集) | 在游戏里画覆盖层(in-game overlay) |
| 用 Media Foundation / WASAPI 编解码 | 装驱动、装服务、请求管理员权限 |

- Apex 在 2026 年 9 月底已从 Easy Anti-Cheat 迁到 **EA Javelin**。EA 官方给出的可用录制方式都是"不注入游戏"的采集(Game Bar、NVIDIA app、OBS 的窗口/显示器采集),Yomi 走的是同一条路,并且更克制:没有驱动、没有提权、没有输入模拟。
- EA 用户协议里的 "Unauthorized Third-Party Program" 指的是绕过/修改游戏保护、或从中不当提取信息的程序。纯录屏不修改游戏、不读取游戏内部状态。
- **任何第三方程序都无法 100% 保证不被误判。** 社区确实出现过误封(EA 也公开说明撤销过约 1000 个误封),风险最高的是注入式覆盖层,Yomi 刻意避开了这个形态。
- 程序启动时会检测是否被提权;如果是以管理员身份运行,会提示你换回普通权限(提权反而采集不到普通权限的游戏窗口)。

**运行时代码复查清单(0.3.8 重新核对过源码):**

- 主程序 `Yomi.exe` 里**没有任何进程 API**:没有 `OpenProcess`、`ReadProcessMemory`、`WriteProcessMemory`、
  `CreateRemoteThread`、`SetWindowsHookEx`、`SendInput` / `keybd_event` / `mouse_event`。
  窗口列表只用 `EnumWindows` 读窗口标题和矩形,不查进程名、不打开进程句柄。
- 主程序的 P/Invoke 只有:user32(窗口枚举、`RegisterHotKey`、`SetThreadExecutionState`、取窗口属性、读取当前显示模式刷新率),
  d3d11 / DXGI / combase(官方 `Windows.Graphics.Capture`),avrt(MMCSS 采集线程优先级),winmm(定时器精度)。
  不加载任何自编译的原生 DLL,不装驱动、不装服务、不写开机启动项。
- **唯一的网络代码**在 `UpdateChecker`,只有你点托盘菜单「检查更新」时才向 `api.github.com` 发一次普通 GET;
  录制和正常使用时完全不联网。
- `Process.GetProcessesByName("Yomi")` 只存在于安装器和卸载器里,用于结束 **Yomi 自己** 的进程,
  不碰任何其他进程;玩游戏时安装器/卸载器并不在运行。
- 程序不请求管理员权限、不写 `Program Files`、不写 `System32`,只写自己的安装目录、
  `%LOCALAPPDATA%\Yomi`(设置与日志)和用户选择的录像目录。

### 已知限制

- 窗口采集时 Windows 会在被采集窗口外围画一圈**黄色边框**;0.3.7 起在 Windows 11 22H2+ 自动关闭,Windows 10 上仍是系统行为。
- **独占全屏(fullscreen exclusive)** 无法被采集,请用无边框窗口。
- 游戏若开启防截屏,任何外部录制工具都只能得到黑屏——程序会提前检测并提示。
- **HDR 显示目前按 SDR 录制**,画面会按 SDR 色彩保存。
- 0.3.8 起写出的是**标准 MP4**(为的是拖动进度条即时响应),索引在按停止录制时写入;如果录制中途强制结束进程或电脑断电,正在录的那个文件可能无法播放。正常按 `F9` 停止不受影响。

### 系统要求

- Windows 10 **2004**(内部版本 19041)或更高,或 Windows 11,x64
- 显卡有硬件编码器(NVIDIA / AMD / Intel 任一)体验最佳;**没有也能录**,会自动退回 CPU 编码,只是更吃性能
- 不需要 .NET 运行时,不需要管理员权限

### 从源码构建

需要 **.NET 10 SDK**。一条命令同时产出安装版、绿色版和校验文件:

```
powershell -ExecutionPolicy Bypass -File tools\pack.ps1
```

| 产物 | 说明 |
|---|---|
| `Yomi-Setup-0.3.8.exe` | 安装版(用 .NET Framework 4.8 写的原生安装器,所以体积只有软件本身) |
| `Yomi-0.3.8-win-x64.zip` | 绿色版 |
| `SHA256SUMS.txt` | 两个包的 SHA256 |

只编译不打包:

```
dotnet build src/Yomi/Yomi.csproj -c Release
```

自检(检查 D3D 设备、NV12 转换、编码器枚举、MP4 封装、音频写入、WGC 是否可用,结果写到 `%TEMP%\yomi-selftest.log`,应显示 `ALL PASSED`):

```
Yomi.exe --selftest
```

静默安装(脚本化用):

```
Yomi-Setup-0.3.8.exe /S /D=D:\Yomi /DESKTOP=0 /RUN=0
```

静默卸载默认保留用户数据;要一并清除可加参数(脚本化用,仅删除 Yomi 自己的文件):

```
uninst.exe /S /DELUSER=1 /DELREC=1
```

界面里卸载时(系统设置或主窗口右下角「卸载」按钮)会出现勾选框,可选择是否删除设置日志与录像。

自动发布:推送 `v*` 标签后,GitHub Actions 会运行 `tools/pack.ps1`、自检并自动创建 Release
(上传安装版、绿色版、校验值;正文取自 [`docs/release-notes.md`](docs/release-notes.md))。
工作流文件:`.github/workflows/build.yml`。

### 目录结构

```
src/Yomi/            录屏程序本体(net10.0-windows,自包含发布)
  Core/              配置、日志、Win32、环境自检、录制编排、主窗口
  Graphics/          WGC 采集、D3D11 设备、BGRA→NV12 着色器
  Media/             NVENC / 硬件 MFT / MP4 封装、回放环形缓冲
  Audio/             WASAPI 环回 + 麦克风混音
  Controls/          自绘控件与主题
src/Yomi.Setup/      安装器(net48:选目录 / 桌面快捷方式 / 安装后启动)
src/Yomi.Uninstall/  卸载器(net48,随安装目录分发;按安装清单逐项删除,只删自己装的文件)
tools/pack.ps1       发布 → 卸载器 → 安装器 → 绿色版 → 校验和
tools/dist/          绿色版顶层模板(启动 / 快捷方式 / 使用说明)
docs/                截图、Release 说明
.github/workflows/   推送 / 标签触发的自动构建与发布
```

### 技术管线

```
Windows.Graphics.Capture (GPU 纹理,零拷贝)
        │
        ▼
D3D11 像素着色器: BGRA → NV12 (BT.709 有限范围)
        │
        ▼
硬件 H.264/HEVC/AV1 编码器 (NVENC / 硬件 MFT,异步事件驱动)
        │
        ▼
Media Foundation SinkWriter → 标准 MP4 (H.264 + AAC 128 kbps, 完整 stss 关键帧索引)

音频: WASAPI 环回(游戏声) + 麦克风 → 混音 → 48 kHz 立体声 PCM → AAC
```

三个目标的取舍是明确定下来的:游戏不掉帧 > 播放不卡 > 体积小。所以采集线程只在有新帧时被唤醒,
每次把帧池排空、只处理最新一帧,不会让旧帧排队造成延迟和重影;WGC 的产出间隔按显示器刷新率计算并
节流到略高于录制帧率(0.3.7 起支持 `MinUpdateInterval` 的 Windows 11 24H2+ 生效,更老的系统由采集
线程丢弃多余帧)。音频设备先在计时开始前预热并清空缓冲,然后视频时钟与音频时间线一起从 0 开始,
音频采集块从 NAudio 默认 100 ms 缩短到 20 ms。编码器跟不上时**丢录制帧而不是拖慢游戏**;磁盘变慢时
用 3 秒的封包队列吸收抖动,绝不阻塞采集线程。

**为什么主程序用 C# 而不是用 C++ 重写?** 最吃性能的部分本来就已经是原生代码:采集是 Windows
自带的 WGC,颜色转换是 GPU 上的 D3D11 着色器,编码是 NVENC 原生接口和 Media Foundation 硬件 MFT,
音频是 WASAPI——C# 只负责把这些原生接口串起来(每帧几十微秒的调度开销)。用 C++ 重写只能省下
这几十微秒,却会让每帧都得跨进自己编译的原生模块,反而更像反作弊重点盯防的"未签名原生 DLL";
现在这种"纯托管 exe + 只调用系统官方 API"的形态更干净、更安全。真正值得抠的热路径(音频混音缓冲)
已经换成无分配环形缓冲、WASAPI 回调批量拷贝,并用音画同步回归测试验证过。

### 文件都在哪

| 内容 | 位置 |
|---|---|
| 录像 | 你设置的保存目录,默认 `视频\Yomi` |
| 设置 | `%LOCALAPPDATA%\Yomi\config.json` |
| 日志 | `%LOCALAPPDATA%\Yomi\logs\app.log` |

**联网与隐私**:程序平时**完全不联网**,不收集任何数据、不发送遥测。只有你在托盘菜单里点「检查更新」时,
才会向 GitHub Releases API 发一次普通的 HTTPS GET 请求(仅用于获取最新版本号),不会上传任何本机信息。

### 许可:个人免费玩,禁止商用

本项目采用 **[PolyForm Noncommercial 1.0.0](LICENSE)**:源码公开,个人非商业使用免费,**禁止任何形式的商业使用**。

| 可以 | 不可以(未经作者书面授权) |
|---|---|
| 免费下载、安装,录自己的游戏画面(个人娱乐、学习、研究、爱好项目) | 出售本软件,或把它打包进任何收费的产品 / 服务 / 课程 / 会员 / 代录服务 |
| 查看、修改源码,制作自己的改版 | 以营利为目的使用(公司、工作室用它制作商业内容或降低商业成本) |
| 把原版或改版免费分享给朋友(须附带本许可证和版权声明) | 删掉版权声明 / 许可证,或宣称是你自己的原创 |
| 慈善、教育、公共科研、公共安全 / 卫生、环保、政府机构使用(不论资金来源) | 用 "Yomi" 的名称或图标做商业宣传、暗示作者或本项目为你背书 |

- 这**不是** OSI 认可的开源许可证(OSI 开源许可证必须允许商业使用),而是"源码公开、禁止商用"的许可证;正式条款见 [LICENSE](LICENSE)。
- 需要商业授权,请在 GitHub [开 Issue](https://github.com/huyadodoudou/Yomi-LuPing/issues) 联系作者。
- 第三方组件(Vortice、NAudio、Lennox.NvEncSharp、.NET 运行时)仍遵循各自的 MIT 许可证,清单见 [LICENSE](LICENSE)。
- `Apex Legends` 是 Electronic Arts 的商标,本项目与 EA / Respawn 没有任何关系。

---

## English

### What it is

A small, manual screen recorder for Apex Legends. Press record, play, press stop — you get a normal
MP4 you can drop into an editor or upload.

Three things separate it from "everything and the kitchen sink" recorders:

- **No game stutter.** Frames come from the official `Windows.Graphics.Capture` API: the compositor
  hands the pixels over, so the game's render pipeline is never touched. Encoding runs on the GPU,
  the CPU is barely involved.
- **No audio drift.** Audio devices are primed before timing starts, then the video clock and the
  audio timeline start from zero together. Every frame timestamp is snapped to a fixed frame grid,
  audio is timed by sample count and compensated for capture latency. No opening offset, no creeping
  lip-sync drift.
- **It never touches the game process.** No DLL injection, no API hooks, no drivers, no reading game
  memory, no input simulation. That is a hard constraint, not "we didn't notice".

It also gives the GPU back: stopping a recording releases the D3D device and encoder session, so a
laptop's discrete GPU returns to idle instead of staying warm in the background.

### Which file to download

From the [Releases](../../releases) page. Both packages contain the same program:

| File | What it is | Size | Who it is for |
|---|---|---|---|
| **Yomi-Setup-0.3.8.exe** | Installer | ~55 MB | People who want it to behave like normal software: Start-menu entry, uninstall entry, choice of location |
| **Yomi-0.3.8-win-x64.zip** | Portable | ~55 MB | People who do not want to install anything: unzip and run, nothing written to the registry |
| SHA256SUMS.txt | Checksums | 1 KB | Verify a download |

Both are **self-contained**: the .NET runtime is inside, nothing needs to be installed first.

### Install

#### Option A: installer (recommended)

1. Run `Yomi-Setup-0.3.8.exe`.
2. The default location is `%LOCALAPPDATA%\Programs\Yomi`; click **浏览… (Browse)** to pick another
   drive. Keep it somewhere you can write to — `C:\Program Files` needs administrator rights and the
   installer will refuse it. Any writable folder works (drive roots are refused); a manifest records
   exactly which files Yomi installed, so uninstall removes only those and leaves any other files in
   that folder untouched.
3. Two checkboxes: create a desktop shortcut, and start Yomi when the install finishes. Both are on
   by default.
4. Click **安装 (Install)**. It takes a few seconds.

Uninstall: Settings → Apps → Installed apps → **Yomi 录屏** → Uninstall, or the **卸载** button at
the bottom-right of the app window. It stops a running Yomi, removes every file Yomi installed (from
the manifest written at install time), the desktop / Start-menu shortcuts and the Apps & Features
entry. The confirmation dialog has opt-in checkboxes to also delete user settings/logs
(`%LOCALAPPDATA%\Yomi`) and Yomi-generated recordings (`Yomi_*.mp4` in the output folder); both are
unchecked by default so recordings, settings and logs are kept unless you tick them.

![Installer](docs/screenshot-setup.png)

#### Option B: portable

1. **Extract the zip first** (do not run from inside the archive). `D:\Yomi` is a fine place.
2. Run `启动 Yomi.cmd`. On first launch it also puts a shortcut on your desktop.
3. Running `app\Yomi.exe` directly does the same thing.

> `app\` holds the executable and every DLL it needs. **Never move `Yomi.exe` out of it** — one
> missing DLL and it will not start. Move the whole folder instead, then re-run
> `创建桌面快捷方式.cmd`.

#### Two prompts you may see on first run

1. **"Windows protected your PC / Unknown publisher"** — this is an unsigned, source-available project
   without a commercial code-signing certificate. Click *More info → Run anyway*.
2. **Antivirus warning about screen capture** — a recorder obviously has to read the screen. Allow
   it. No injection, no game memory access, no drivers.

### Quick start

1. Set the game to **borderless windowed** (Apex is DX12-only; exclusive fullscreen cannot be
   captured).
2. Open Yomi, pick the game window in the **Capture** dropdown (use 刷新 to rescan).
3. Leave the defaults: **60 FPS · 20 Mbps · Auto**.
4. Press `F9` (or the red button) to start, `F9` again to stop. Files land in `Videos\Yomi`.
5. For "that last fight": enable **Replay buffer** (15 / 30 / 60 / 120 seconds, default 30), and
   `F8` writes the recent moments to a file instantly.

### Hotkeys

| Key | Action | Notes |
|---|---|---|
| `F9` | Start / stop recording | Click the hotkey box in the UI to rebind |
| `F8` | Save the replay buffer | Requires the replay buffer to be enabled |

Hotkeys use `RegisterHotKey`, not a global keyboard hook — the latter is one of the shapes anti-cheat
looks for, and this project does not use it.

### Settings

| Setting | Default | Meaning |
|---|---|---|
| FPS | 60 | 30/60/72/80/120/144. Match your game's frame rate; 80 suits 120/144/165 Hz displays; higher values mean bigger files and should not exceed the display refresh rate |
| Bitrate | 20 Mbps | 10/20/25/30/40/60/80; the UI shows a "建议 N Mbps" (recommended) hint for the current resolution + FPS. 20 is plenty for 1080p60, 1440p or 80/144 FPS wants 30–60, busy scenes can use 80 |
| Codec | Auto | Picks the best codec your GPU can encode, your player can decode and the muxer accepts (AV1 > HEVC > H.264) |
| Capture cursor | On | Include the mouse pointer |
| Game audio | On | WASAPI loopback of the playback device |
| Microphone | Off | Windows privacy settings must allow desktop apps to use the microphone |
| Separate audio tracks | Off | Store game and mic as two tracks, so you can balance them in an editor |
| Replay buffer | Off | Keeps the last 15 / 30 / 60 / 120 seconds in memory (selectable, default 30), `F8` saves them |
| Output folder | `Videos\Yomi` | Any local folder. Avoid `# % ?` in the path, avoid network drives |

Every change is written to disk immediately; closing the window never loses settings.

### FAQ

| Symptom | Cause | Fix |
|---|---|---|
| Black video | The game marks its window `WDA_EXCLUDEFROMCAPTURE`, or is running exclusive fullscreen | Use borderless windowed; or restart the game and start recording immediately. Yomi detects this before recording and tells you |
| Stutter / ghosting / out-of-sync audio | Older versions let the capture pool pile up stale frames, spent startup time on the timeline, and received audio in 100 ms blocks | Fixed in 0.3.7: first frame and audio share one clock origin, capture keeps only the newest frame, WGC is throttled from the display refresh rate, and audio blocks are 20 ms. If it still stutters, record to a local SSD, keep bitrate within the encoder's capability and check the dropped-frame count |
| Seeking hangs for a long time after dragging the bar | Older builds wrote fragmented MP4 (fMP4): Media Foundation's FMPEG4 muxer produced thousands of fragments and no usable video random-access index (`mfra` contained only one audio entry), so players had to scan from the start | Fixed in 0.3.8: standard MP4 with a complete `stss` keyframe index; seeking is instant. The `fragmentMp4` config option was removed. Old recordings made by earlier versions remain fragmented and slow to seek - record a new clip |
| Blurry / smeared picture | Bitrate too low for the chosen resolution/FPS | Use the "建议 N Mbps" hint under the bitrate box; pick 30–60 Mbps for 1440p or 80+ FPS, 80 Mbps for busy scenes, or Auto/HEVC for better quality per bit |
| The game got slower | No hardware encoder, so encoding fell back to the CPU | Check the status line: "软件编码" means CPU encoding. Updating the GPU driver usually fixes it |
| No audio | "Game audio" unchecked, or no active playback device | Enable it; check the default playback device. The status line shows how many audio endpoints were found |
| Unplugged headphones / switched to Bluetooth and lost sound | The default audio device changed | Since 0.3.6 the capture reopens on the current default device automatically (log: "audio capture reopened"); there can be a brief silent gap while it reconnects |
| How to check for updates | — | Tray icon → "检查更新" (Check for updates). Only runs when you click it; the app never goes online by itself |
| Yellow border around the capture | A Windows capture indicator | Turned off automatically on Windows 11 22H2+ since 0.3.7; still system behaviour on Windows 10 |
| Game window not listed | Exclusive fullscreen, or the list is stale | Switch to borderless, press 刷新 |
| Huge files | Bitrate/resolution too high | Pick one tier below the "建议 N Mbps" hint, drop from 20 to 10–15 Mbps, or pick HEVC (30–40 % smaller at the same quality) |
| `--selftest` reports a HEVC warning | This Windows build's MP4 muxer has no HEVC support | Harmless: the Auto codec never selects HEVC when it cannot be muxed there |

### Safety and anti-cheat

Anti-cheat targets DLL injection, API hooks, memory reads, input automation and debuggers. Yomi does
none of them.

| Yomi does | Yomi never does |
|---|---|
| Capture through `Windows.Graphics.Capture` (the compositor hands over the pixels) | Open a handle to the game process, read its memory, inject DLLs |
| Register hotkeys with `RegisterHotKey` | Install a low-level keyboard hook or simulate input |
| Read only window properties (title, rect, capture exclusion) | Draw an in-game overlay |
| Encode with Media Foundation / NVENC, record with WASAPI | Install drivers or services, request administrator rights |

Apex moved from Easy Anti-Cheat to **EA Javelin** (kernel level) in late September 2026. Every
capture method EA documents is non-injecting (Game Bar, NVIDIA app, OBS window/display capture);
Yomi walks the same path with fewer moving parts. No third-party program can guarantee it will never
be mis-flagged — the highest-risk shape is an injected overlay, which this project deliberately
avoids.

### Known limitations

- Windows draws a **yellow capture border** around the captured window. Since 0.3.7 Yomi turns it off on Windows 11 22H2+; on Windows 10 it is not controllable.
- **Exclusive fullscreen** cannot be captured; use borderless windowed.
- If the game enables capture protection, every external recorder gets a black frame. Yomi detects
  this up front and says so.
- **HDR is recorded as SDR** for now.
- Since 0.3.8 Yomi writes a **standard MP4** so seeking is instant, and the index is written when
  you stop recording. If the process is force-killed or the PC loses power mid-recording, that
  in-progress file may be unplayable. Stopping normally with `F9` is unaffected.

### Requirements

Windows 10 **2004** (build 19041) or newer, or Windows 11, x64. A GPU with a hardware encoder
(NVIDIA / AMD / Intel) is recommended but not required — without one it falls back to CPU encoding.

### Build from source

Requires the **.NET 10 SDK**. One command produces the installer, the portable zip and the checksums:

```
powershell -ExecutionPolicy Bypass -File tools\pack.ps1
```

Just the app:

```
dotnet build src/Yomi/Yomi.csproj -c Release
```

Environment self-test (D3D device, NV12 conversion, encoder enumeration, MP4 muxing, audio, WGC;
writes `%TEMP%\yomi-selftest.log` and should print `ALL PASSED`):

```
Yomi.exe --selftest
```

Pushing a `v*` tag makes GitHub Actions run `tools/pack.ps1`, self-test, and publish a release with
the installer, portable zip and checksums (`.github/workflows/build.yml`, release body from
[`docs/release-notes.md`](docs/release-notes.md)).

Unattended install:

```
Yomi-Setup-0.3.8.exe /S /D=D:\Yomi /DESKTOP=0 /RUN=0
```

### Where files live

| What | Where |
|---|---|
| Recordings | The folder you chose, default `Videos\Yomi` |
| Settings | `%LOCALAPPDATA%\Yomi\config.json` |
| Logs | `%LOCALAPPDATA%\Yomi\logs\app.log` |

**Network & privacy**: the app makes **no network connections by default** and collects no data or
telemetry. Only clicking "检查更新" in the tray menu sends a single plain HTTPS GET to the GitHub
Releases API (to read the latest version number); nothing about your machine is uploaded.

### License — free for players, no commercial use

Yomi is released under the **[PolyForm Noncommercial 1.0.0](LICENSE)**: source-available, free for
personal, non-commercial use, **commercial use is not permitted**.

| You may | You may not (without written permission from the author) |
|---|---|
| Download, install and record your own gameplay for free (personal entertainment, study, research, hobby projects) | Sell the software, or bundle it into any paid product, service, course, membership or paid recording service |
| Read and modify the source code, make your own fork | Use it for commercial purposes (companies, studios using it to produce commercial content or cut costs) |
| Share the original or your modified version for free (with this license and the copyright notice) | Remove the copyright / license notices, or claim the work as your own |
| Use it in charities, educational institutions, public research, public safety / health, environmental and government bodies | Use the "Yomi" name or icon for promotion, or imply endorsement |

- This is **not** an OSI-approved open-source license (OSI licenses must allow commercial use); it is a
  "source-available, non-commercial" license. The binding terms are in [LICENSE](LICENSE).
- For a commercial license, [open an issue](https://github.com/huyadodoudou/Yomi-LuPing/issues) on GitHub.
- Third-party components (Vortice, NAudio, Lennox.NvEncSharp, the .NET runtime) remain MIT-licensed;
  see [LICENSE](LICENSE) for the list.
- `Apex Legends` is a trademark of Electronic Arts; this project is not affiliated with EA or Respawn.
