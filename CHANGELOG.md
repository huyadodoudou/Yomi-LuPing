# 更新记录 · Changelog

版本号遵循 `主.次.修`。只记录用户能感知的变化。

---

## 0.3.8 — 2027-01-02

### 中文

**修复拖动进度条卡住很久**
- 根因:此前默认写的是分段 MP4(`MFTranscodeContainerType_FMPEG4` + SinkWriter LowLatency)。
  实际录制文件检查发现 Media Foundation 的 FMPEG4 封装器把 30 分钟录像切成了 **5577 个 moof 碎片**,
  而 `mfra` 随机访问索引里**只有一条音频记录、没有任何视频关键帧索引**;播放器拖动进度条后只能从头
  顺序扫描碎片找目标时间,所以会卡住很久才恢复。
- 现在始终写**标准 MP4**:完整 `stss` 同步样本表 + `stco`/`stsz` 索引,基于是 H.264 关键帧(每 2 秒一个 IDR);
  同时在 NVENC/回放样本上显式设置 `MFSampleExtension_CleanPoint`,确保封装器正确生成关键帧索引。
- 移除了 `MF_SINK_WRITER_LOW_LATENCY`,让封装器按正常块写盘;移除了 `fragmentMp4` 配置项和文档里
  “分段 MP4 崩溃安全”的说法(这个设计正是拖动卡顿的根源,旧配置里的键会被忽略)。
- 自检新增回归断言:输出文件必须是标准 MP4(有 `moov`/`stss`,没有 `moof`)。

**说明**
- 旧版本已经录好的分段 MP4 仍然会有拖动慢的问题,重新录一段即可;正常停止的新录像都是标准 MP4。
- 标准 MP4 的索引在停止录制时写入;录制中途强杀进程或断电可能导致当前文件不可播,正常按 F9 停止无影响。
- 反作弊约束不变:仍然不注入、不挂钩子、不读游戏内存、不装驱动。

### English

**Fixed long freeze after seeking**
- Root cause: recordings defaulted to fragmented MP4 (`MFTranscodeContainerType_FMPEG4` plus
  SinkWriter LowLatency). Inspecting a real 30-minute recording showed Media Foundation's
  FMPEG4 muxer split it into **5577 moof fragments**, and its `mfra` random-access index held
  **only one audio entry and no video keyframe entries**. After dragging the progress bar,
  players had to scan fragments from the start to find the target time, freezing for a long time.
- Yomi now always writes a **standard MP4** with a complete `stss` sync-sample table and
  `stco`/`stsz` index, based on H.264 IDR keyframes every 2 seconds. NVENC/replay samples set
  `MFSampleExtension_CleanPoint` explicitly so the muxer builds a correct keyframe index.
- Removed `MF_SINK_WRITER_LOW_LATENCY` (normal chunked writes) and removed the `fragmentMp4`
  config option plus the old "fragmented MP4 crash-safe" claim from the docs - that design was
  the cause of the seek freeze. Old config keys are ignored.
- Self-test now asserts standard MP4 output (`moov`/`stss` present, no `moof`).

**Notes**
- Recordings created by older versions remain fragmented and slow to seek; record a new clip.
- A standard MP4 writes its index when recording stops; force-killing the process or losing power
  mid-recording can leave that in-progress file unplayable. Stopping normally with F9 is fine.
- Anti-cheat constraints unchanged: no injection, no hooks, no game memory reads, no drivers.

---

## 0.3.7 — 2027-01-02

### 中文

**音画同步**
- 修复录制开头视频整体落后音频数百毫秒:旧版第一帧触发编码器/音频初始化,初始化耗时被后续帧的合成器时间戳算进了视频时间轴。
  现在先预热并清空音频设备,再重启共享时钟并启动混音;触发初始化的那一帧只作为第 0 帧(保持时间戳 0),
  下一帧新鲜画面才把合成器时间锚定到共享时钟。
- 音频采集回调缓冲从 NAudio 默认 100 ms 缩短到 20 ms(延迟和块状抖动降到 1/5),混音队列目标降到 40 ms,
  时间戳严格单调且不重叠;仅开麦克风时也按麦克风队列深度补偿采集延迟。

**采集节奏与画面**
- WGC 采集循环改为事件驱动唤醒,每次排空帧池只保留最新一帧再处理,不再让旧帧积压造成重影、卡顿和延迟。
- 根据显示器刷新率与录制帧率计算 WGC `MinUpdateInterval`(Windows 11 24H2+),把合成器交付节流到略高于目标帧率
  (例如 165 Hz 录 60 → 约 82 fps、录 80 → 约 82 fps),显著减少挂着录制打游戏时 DWM 的额外拷贝;旧系统退回半帧间隔节流,
  帧率限制器继续负责精确输出帧。
- Windows 11 22H2+ 关闭黄色采集边框(`IsBorderRequired=false`),少一层合成开销。
- 目标框架投影升级到 Windows SDK 10.0.26100(运行时下限仍为 Windows 10 2004,新 API 均有异常保护)。

**界面与清晰度**
- 帧率新增 **72 FPS**、**80 FPS**,共 30/60/72/80/120/144。
- 码率新增 **30 Mbps**、**80 Mbps**,共 10/20/25/30/40/60/80;码率下方按当前分辨率与帧率显示「建议 N Mbps」。
- 画面模糊时按建议提高码率即可;1080p60 约 20 Mbps、1440p 或 80 FPS 建议 30–60 Mbps。

### English

**A/V sync**
- Fixed video trailing audio by hundreds of ms at the start: the first frame triggered encoder/audio init, and the
  initialization time leaked into the video timeline through later compositor timestamps. Audio devices are now
  primed and cleared first, then the shared clock and mixer start together; the trigger frame is only grid frame 0
  (timestamp 0) and the next fresh frame anchors compositor time to the shared clock.
- Audio capture callback buffer shortened from NAudio's default 100 ms to 20 ms (5x less latency and chunk jitter);
  mixer queue target lowered to 40 ms, timestamps are strictly monotonic and non-overlapping, and mic-only
  recordings also subtract their queue depth.

**Capture pacing and picture**
- WGC capture loop is event-driven and drains the frame pool, keeping only the newest frame - no stale-frame backlog
  causing ghosting, stutter or lag.
- WGC `MinUpdateInterval` (Windows 11 24H2+) is derived from display refresh rate and target FPS, throttling
  compositor delivery to just above the target (e.g. 165 Hz at 60 → ~82 fps, at 80 → ~82 fps), cutting DWM copy
  overhead while gaming; older Windows falls back to half-interval throttling plus the frame limiter.
- Yellow capture border disabled on Windows 11 22H2+ (`IsBorderRequired=false`).
- Windows SDK projection raised to 10.0.26100 (runtime floor stays Windows 10 2004; new APIs are guarded).

**UI and clarity**
- New **72 FPS** and **80 FPS** options (30/60/72/80/120/144).
- New **30 Mbps** and **80 Mbps** tiers (10/20/25/30/40/60/80), plus a "建议 N Mbps" recommendation under the
  bitrate box for the current resolution and FPS.
- If video looks soft, pick the recommended bitrate: ~20 Mbps for 1080p60, 30–60 Mbps for 1440p or 80 FPS.

---

## 0.3.6 — 2026-12-27

### 中文

**卸载按钮与用户数据清理**
- 主窗口右下角新增「卸载」按钮:已安装版直接打开卸载确认框;录制/回放期间自动锁定。
- 卸载确认框改为自绘对话框,带两个**默认不勾选**的选项:
  - 「同时删除用户设置和日志」(`%LOCALAPPDATA%\Yomi`)
  - 「同时删除录像文件」(只删除保存目录里符合 `Yomi_yyyyMMdd_HHmmss.mp4` / `Yomi_Replay_*.mp4` 命名规则的文件,
    不会动目录里的其他文件;目录空了才删目录)
- 绿色版点「卸载」会说明要删除的文件夹,并提供同样的勾选项,清理后退出。
- 静默卸载支持 `/DELUSER=1`、`/DELREC=1`(不传则保持原行为:保留用户数据)。
- 卸载完成提示会告知数据是已删除还是已保留。

**反作弊复查**
- 重新核对源码:主程序没有任何进程 API(无 `OpenProcess`/读写内存/远程线程/键盘钩子/输入模拟),
  只调用官方 WGC/D3D11/Media Foundation/NVENC/WASAPI 与窗口枚举、`RegisterHotKey`、电源和定时器 API;
  唯一联网是用户手动点击「检查更新」;安装器/卸载器只结束 Yomi 自己的进程。详见 README 复查清单。

### English

**Uninstall button and user-data cleanup**
- New **卸载** button at the bottom-right of the app window: installed builds open the uninstall
  confirmation dialog; the button is locked while recording/replaying.
- The uninstall dialog is now a custom form with two opt-in checkboxes (both unchecked by default):
  delete user settings/logs (`%LOCALAPPDATA%\Yomi`), and delete Yomi-generated recordings only
  (files matching `Yomi_yyyyMMdd_HHmmss.mp4` / `Yomi_Replay_*.mp4`; other files in the folder are
  untouched and the folder is removed only when empty).
- The portable build explains the folder to delete and offers the same cleanup options before exiting.
- Silent uninstall accepts `/DELUSER=1` and `/DELREC=1` (defaults keep user data as before).
- Completion message reports whether user data was deleted or kept.

**Anti-cheat re-audit**
- Re-checked the source: the main app contains no process APIs (no `OpenProcess`, memory read/write,
  remote threads, keyboard hooks or input simulation); it only uses official WGC/D3D11/Media
  Foundation/NVENC/WASAPI plus window enumeration, `RegisterHotKey`, power and timer APIs. The only
  network call is the manual update check. Installer/uninstaller only terminate Yomi's own process.
  See the checklist in the README.

---

## 0.3.5 — 2026-12-27

### 中文

**安装 / 卸载**
- 安装位置不再要求空文件夹:任意磁盘的任意可写文件夹都可以(磁盘根目录仍被拒绝),
  装进已有其他文件的目录时卸载只删除 Yomi 自己安装的文件,目录里原有文件原样保留。
- 卸载器内置一份安装文件列表作为兜底:即使安装目录里的 `.yomi-manifest.txt` 被删掉,
  仍然只删 Yomi 的文件,不会误删同目录的用户文件。
- 卸载完成提示会区分「整个目录已删除」和「Yomi 的文件已删除,目录里的其他文件已保留」;
  升级安装照旧会清理上一版残留的旧文件。

**性能**
- 音频混音热路径:`Queue<float>` 换成无分配环形缓冲(FloatRing),WASAPI 回调路径改为整段
  `Array.Copy` 批量写入、丢弃超额样本改为 O(1) 指针移动,减少逐样本入队/出队开销,
  降低音频线程 CPU 占用;音画同步回归测试(两次录制)保持通过。

**说明**
- 主程序不改为 C++ 重写:热路径(WGC 采集、D3D11 着色器、NVENC、Media Foundation、WASAPI)
  已经是原生代码,C# 只做调度;自定义原生 DLL 反而更接近反作弊重点关注的形态。详见 README「技术管线」。

### English

**Installer / uninstaller**
- Any writable folder can be used (drive roots are still refused). Installing into a folder that
  already contains other files is allowed; uninstall removes only the files Yomi installed and leaves
  everything else in that folder untouched.
- The uninstaller embeds a fallback file list, so even if `.yomi-manifest.txt` is deleted it still
  removes only Yomi's files and never user files in the same folder.
- The completion message distinguishes "folder removed" from "Yomi's files removed, your other files
  were kept". Upgrades still clean up stale files from the previous version.

**Performance**
- Audio mixing hot path: replaced `Queue<float>` with an allocation-free ring buffer (FloatRing);
  WASAPI callbacks now bulk-copy with `Array.Copy` and trimming excess samples is an O(1) pointer
  move, reducing per-sample overhead and audio-thread CPU. A/V sync regression tests still pass.

**Note**
- No C++ rewrite of the main app: the hot paths (WGC capture, D3D11 shader, NVENC, Media Foundation,
  WASAPI) are already native; C# only orchestrates them. A custom native DLL would look much more
  like what anti-cheat heuristics watch for. See the README.

---

## 0.3.4 — 2026-12-27

### 中文

**安装器 / 卸载器加固(重点)**
- 安装时写入安装清单 `.yomi-manifest.txt`;卸载时先结束正在运行的 Yomi,再按清单逐项删除安装的文件,
  最后清理空目录和安装文件夹本身。只删 Yomi 自己装的文件,用户手动放进目录里的东西不会误删。
- 拒绝把软件装进已有其他文件的文件夹(只允许空文件夹或已有 Yomi 安装,用于覆盖升级),避免卸载时
  误删别的文件;静默安装同样会校验并给出明确错误。
- 卸载前校验目标目录确实是 Yomi 安装目录,`uninst.exe --purge` 不能拿来删任意文件夹。
- 兼容旧版安装目录(没有清单时仍可正确卸载);升级安装时会自动清掉上一版有、这一版已不再需要的旧文件。
- 卸载完成后清理 %TEMP% 里的临时卸载程序副本,不再留下文件等到重启。
- 交互式卸载完成后会给出明确提示;「应用和功能」条目增加项目网址。
- 修复静默安装 `/RUN` 参数被忽略的问题;修复结束进程时按目录前缀匹配不够严谨的问题。

### English

**Installer / uninstaller hardening (main focus)**
- The installer writes a manifest (`.yomi-manifest.txt`). Uninstall stops a running Yomi, deletes the
  listed files one by one, then prunes empty folders and removes the install directory. Files the
  user put into that folder themselves are never touched.
- Installing into a folder that already contains unrelated files is rejected (only an empty folder or
  an existing Yomi install is accepted); silent installs report the same error.
- Uninstall verifies the target really is a Yomi install directory, so `uninst.exe --purge` cannot be
  pointed at an arbitrary folder.
- Older installs without a manifest still uninstall correctly; upgrades remove stale files that the
  previous version installed and the new one no longer ships.
- The temporary uninstaller copy in %TEMP% now deletes itself right away instead of waiting for a
  reboot; interactive uninstall shows a clear completion message; the Apps & Features entry gains the
  project URL.
- Fixed silent `/RUN` being ignored and tightened process path matching (directory prefix check).

---

## 0.3.3 — 2026-12-27

### 中文

**新增**
- 回放缓冲时长可选:15 / 30 / 60 / 120 秒(之前固定 30 秒);回放开启期间时长下拉自动锁定。
- 录制结束托盘提示显示摘要:时长 · 文件大小 · 平均码率 · 丢帧数;日志同时记录实际大小与码率。
- 音频设备热插拔自恢复:录制中拔掉耳机、切换默认播放 / 麦克风设备或蓝牙短暂断开时,自动重新打开当前
  默认设备继续录(设备暂不可用时持续重试,不丢整段声音)。
- 托盘菜单新增「检查更新」:只有手动点击时才向 GitHub Releases API 查询最新版本,平时完全不联网。
- 推送 `v*` 标签后 GitHub Actions 自动构建、自检并发布 Release(`.github/workflows/build.yml`)。

**修复**
- 录制 / 回放期间「音频分轨」复选框仍可点击的问题(现在和其余选项一起锁定)。
- 修正 NVENC 实际编码格式的记录(影响回放缓冲的关键帧识别,同时重置每次录制的软件编码标记)。

### English

**Added**
- Selectable replay buffer duration: 15 / 30 / 60 / 120 seconds (was fixed at 30); the selector locks
  while the replay buffer is running.
- Recording summary in the tray notification: duration · size · average bitrate · dropped frames;
  the log now also records the actual file size and bitrate.
- Automatic recovery from audio device changes: unplugging headphones, switching the default playback /
  microphone device or a brief Bluetooth disconnect reopens capture on the current default device and
  keeps recording (retries while no device is available).
- "检查更新" (Check for updates) in the tray menu: the only network request, and only when clicked.
- GitHub Actions builds, self-tests and publishes a release on `v*` tags.

**Fixed**
- The split-audio checkbox could still be toggled during recording/replay; now locked like the others.
- NVENC actual codec tracking (replay keyframe detection) and resetting the software-encoder flag per
  recording.

---

## 0.3.2 — 2026-12-27

### 中文

**许可变更**
- 许可证由 MIT 改为 **PolyForm Noncommercial 1.0.0**:源码公开,个人非商业使用免费,**禁止任何形式的商业使用**
  (出售、打包进收费产品/服务、公司或工作室以营利为目的使用等)。需要商业授权请开 Issue 联系作者。
- 说明:0.3.1 及之前已按 MIT 发布的副本,对当时获得副本的人仍然有效;0.3.2 起的新版本按新许可证发布。
- 安装器「查看许可协议」按钮文字同步更新;安装包与绿色版内嵌的 LICENSE 文件同步替换。
- README 增补中英文「可以 / 不可以」对照说明;使用说明.txt 新增许可一节。

### English

**License change**
- The license changed from MIT to **PolyForm Noncommercial 1.0.0**: source-available, free for personal
  non-commercial use, **no commercial use** (reselling, bundling into paid products/services, commercial
  use by companies or studios, etc.). For a commercial license, open an issue.
- Copies of 0.3.1 and earlier that were already obtained under MIT remain MIT for their recipients; new
  releases starting with 0.3.2 ship under the new license.
- The installer's "View license" button and the bundled LICENSE in both packages were updated.
- README now spells out "you may / you may not" in Chinese and English; the portable readme gained a
  license section.

---

## 0.3.1 — 2026-12-24

### 中文

**新增**
- **安装版**:可选安装目录(默认 `%LOCALAPPDATA%\Programs\Yomi`)、可选桌面快捷方式、可选安装后启动;
  在「应用和功能」里登记卸载项,卸载走安装目录里的 `uninst.exe`。全部在当前用户范围内,不需要管理员权限。
- **启动环境自检**:系统版本、远程桌面会话、Windows.Graphics.Capture 可用性不满足时直接说明原因并退出;
  没有硬件编码器 / 没有音频设备 / 保存路径含 `# % ?` / 目录在网络盘时给出提示。
- 状态栏显示这台机器实际走的编码路径(`NVENC` / 硬件 MFT 名称 / `软件编码` / `无可用编码器`)与音频路数。
- 打包新增 `SHA256SUMS.txt`。

**修复**
- 安装目录为磁盘根目录时,卸载可能误删整盘 —— 安装器与卸载器双向拦截。
- `config.json` 改为临时文件 + 原子替换写入,崩溃/磁盘满不再把设置写坏。
- 开录前 200 ms 的真实音频会被塞进"开头静音"导致声音起点偏移 —— 清空缓冲改到第一次混音前一刻。
- 没有可用音频设备时不再写入一条永远静音的 AAC 轨,直接录纯视频。

**优化**
- 录制期间把系统定时器精度提到 1 ms,停止时还原:音频节拍、采集轮询、封装写入不再扎堆触发。
- 界面字体改为按像素绘制,150 %/200 % 缩放下不会撑破布局。
- 音频回调不再每次分配缓冲区,混音线程零 GC 垃圾。

### English

**Added**
- **Installer**: choose the install directory (default `%LOCALAPPDATA%\Programs\Yomi`), optional desktop
  shortcut, optional launch after install, and a proper uninstall entry in Apps & features. Per-user,
  no administrator rights required.
- **Startup environment check**: refuses to start with a clear explanation when the OS build, the
  session type or `Windows.Graphics.Capture` make recording impossible; warns about a missing hardware
  encoder, missing audio endpoints, `# % ?` in the output path, or a network output drive.
- The status line now shows which encoder path this machine actually uses (`NVENC` / hardware MFT
  name / software / none) plus the number of audio endpoints.
- The release now ships `SHA256SUMS.txt`.

**Fixed**
- Installing onto a drive root could make uninstall delete the whole drive — blocked in both the
  installer and the uninstaller.
- `config.json` is written through a temp file and atomically replaced, so a crash or a full disk can
  no longer reset every setting.
- The first 200 ms of real audio was stamped into the opening silence, shifting the audio start —
  buffers are now cleared immediately before the first mix.
- With no usable audio device the file is now video-only instead of carrying a permanently silent
  AAC track.

**Improved**
- System timer resolution is raised to 1 ms while recording (restored afterwards), so audio pacing,
  capture polling and muxing stop bunching up.
- UI fonts are drawn in pixels, so 150 %/200 % display scaling can no longer break the layout.
- Audio callbacks no longer allocate a buffer each time: the mix thread produces no GC garbage.

---

## 0.3.0

### 中文

- 改名 **Yomi 录屏**,全新 Apex 风格图标与自绘界面。
- 设置即时持久化(含目标显示器),关窗口不丢。
- 采集线程改为事件驱动唤醒,不再空转轮询。
- 编码器:HEVC / AV1 自动优选,NVENC P4 + 1.5× VBR + 双 pass。
- 静态画面重复帧上限 3 帧,长帧自动拆片。
- 可选「音频分轨」:游戏声与麦克风各一条音轨。
- 录制期间阻止系统待机;收听结束立即释放 D3D 设备与编码器会话。
- 目录规整为 `src/` + `dist/`,Release 不含调试入口。

### English

- Renamed to **Yomi**, new Apex-style icon and fully owner-drawn UI.
- Settings persist immediately (including the target display).
- The capture thread is event-driven instead of polling.
- Encoder: HEVC / AV1 preference, NVENC P4 + 1.5× VBR + two-pass.
- Static scenes hold at most 3 duplicate frames; long frames are split.
- Optional split audio tracks (game and microphone separately).
- Blocks system sleep while recording; releases the D3D device and encoder session on stop.
- Repository reorganised into `src/` + `dist/`; release builds contain no debug entry points.

---

## 0.2.0

### 中文

- 首次可用版本:WGC 窗口采集、BGRA→NV12 着色器、NVENC 编码、MP4 封装、WASAPI 环回 + 麦克风混音。
- 音画同步:帧网格 + 采样计数计时 + 队列深度补偿。

### English

- First usable version: WGC window capture, BGRA→NV12 shader, NVENC encoding, MP4 muxing,
  WASAPI loopback plus microphone mixing.
- A/V sync: frame grid, sample-count timing and queue-depth compensation.
