# JRoom · Windows 播放器（PlayerWin）

开源的家庭音乐与 K 歌 Windows 客户端（.NET 8 WPF + LibVLC + NAudio）。支持连接家庭 NAS（`karaoked` `/api/v1`）或纯本地文件夹离线点歌，内置原唱/伴奏双轨零空隙切换、逐字/逐行歌词、桌面歌词、舞台内嵌 MV 及实时麦克风混响。

- 预编译单文件下载：见 GitHub Releases（`oldjiang12/jroom-release`）
- 开源协议：MIT（见 `LICENSE`）

## v1.2.1 更新 · 2026-12-23

- **MV 严格内嵌于 K 歌舞台**：修复播放带 MV 歌曲时弹出独立 `VLC (Direct3D11 output)` 窗口的问题；普通听歌视图零弹窗、零后台视频解码，仅在进入「K 歌舞台」(`F11`) 且 `VideoView` 句柄就绪时内嵌渲染。
- **外网 HTTPS 全路径打通**：统一 `HasNasConfig` 与 `ConnectAndLoadNasAsync`，单填外网、主框直填外网或设置保存后均自动完成路由探测与 Basic Auth 重试；设置页新增独立「测试外网」按钮。
- **LibVLC 3.0.20 HTTPS 流媒体认证**：改用 RFC 3986 URI userinfo + `LibVLC.SetDialogHandlers` 登录回调替代 3.0 中不存在的 `:http-user`/`:http-pw` 选项，解决外网音视频流 `401` 无响应。

## 架构与目录

- `Core/AppCore.cs`、`Core/PersonalStore.cs`：配置管理、日志、本地个人曲库（收藏/歌单/播放历史）与延迟合并写盘
- `Models/Models.cs`：歌曲、队列、歌单与同步数据模型
- `Playback/AudioEngines.cs`：LibVLC 双轨同步播放、舞台内嵌 MV 控制、试听播放器与 NAudio 实时麦克风混响
- `Services/`：`NasService.cs`（路由与认证）、`SearchAndLyrics.cs`（64-bit 拼音位图 + 2-gram 位集索引与零正则 LRC 解析）、`CloudMusic.cs`、`MediaAndUi.cs`、`UpdateCheck.cs`
- `MainWindow.xaml(.cs)`、`MainWindow.Verify.cs`、`SettingsWindow.xaml(.cs)`：WPF 主界面、桌面歌词与 `--verify` 静音回归测试
- `Assets/winrt/`：随仓库附带的 WinRT 运行时引用，支持在 Windows/macOS/Linux 上直接 `dotnet build`

---

## 品质优化 · 2026-10-24

- 曲库支持默认/歌名/歌手/时长排序及全部/可唱/带 MV 筛选；歌单默认保留手工顺序。首页从真实收藏与近期歌曲中选取最多12首，全曲库使用有限高度虚拟列表。
- 顶部「音效」提供原声、人声清晰、流行、摇滚、古典，正式播放双音轨与线上试听使用相同预设。EQ有前级余量，不等同于响度归一。
- 桌面歌词主按钮点击显示/隐藏，右键可解锁拖动、锁定穿透、调字号与复位；位置、字号及锁定状态记忆在本机。
- 启动只恢复一次队列、当前歌曲和断点，由用户点击继续播放；快速切歌不会使用上一首的延迟跳转。试听自然结束/失败后归还播放控制，历史只统计真实起播。
- 旧版 `KaraokeRoom/PlayerWin` 资料在新目录无用户内容时一次性迁入 JRoom；旧目录及备份保留，已有新内容不覆盖，主动清空后不会重复导回。

本轮规格、审查与实际验证见 `docs/windows-quality-20261024/`。真实麦克风、蓝牙/电视输出听感须按实际硬件另验。

## v3 原生界面 · 2026-10-23

Windows 界面沿用 `docs/ui-preview-v3/index.html#windows/library` 的炭黑/珊瑚橙风格，按后续确认方案使用约80px文字页头：“把日子调成喜欢的频率。”。首页直接展示真实专辑封面和歌曲列表，保留独立听歌与演唱页面、常驻播放条。

- 左侧「现在就听 / 我的曲库 / 喜欢的音乐 / 正在播放 / K 歌舞台 / 发现更多音乐」。曲库支持歌名、歌手和拼音首字母，`Ctrl+K` 聚焦搜索。
- 歌曲封面单击播放/暂停，双击歌曲立即播放；爱心收藏、歌单图标管理歌单、＋加入队列。右键或菜单键可选择立即播放、下一首播放、加入末尾，同一歌曲不重复入队。
- 「属于你的歌单」旁＋创建歌单；右键歌单重命名/删除；删除只移除关联，原曲保留。
- 收藏与歌单保存在 `%APPDATA%\JRoom\PlayerWin\personal-library.json`；连接同一 NAS 后同步 NAS 歌曲，本地文件仍留在本机。真实修改产生待办，离线保留、重连重试，远端删除墓碑不会被旧内容复活；文件损坏时保留原文件并提示错误。
- 底部上一首/播放暂停/下一首、进度、伴奏/原唱与队列跨页面可用；随机一轮不重复，上一首回到实际播放历史；循环按钮依次切换顺序、列表循环、单曲循环。模式会保存。
- 队列、完整歌词与麦克风在同一浮层；歌词页可点行跳转、提前/延后0.2秒。真实逐字时间可擦色，无时间或异常时间降级为逐行。Esc关闭浮层。
- F11进入真正全屏演唱并覆盖任务栏，隐藏标题/导航/底栏；舞台浮动操作和Esc可退出。小窗口折叠右侧在播栏，保留静音及弹出音量，主要播放按钮仍可用。
- 「发现更多音乐」输入关键词后按 Enter 搜索，支持线上试听；下载入库需要连接 NAS。
- 设置中选择NAS/本地文件夹、默认轨道、麦克风；无录音设备时明确提示，不以零电平代表麦克风已可用。

构建仍保留 LibVLC 单文件全量解压修复。真实MV画面与人声听感依赖对应资产和硬件，界面、构建或静音自测不能代替声学验收。

验证工具与证据见 `tools/windows-verification/` 和 `docs/windows-v3-20261023/`。`--verify` 为显式静音功能回归：不启麦、不写收藏/歌单、不改变持久化音量；结果写 `VERIFY_PASS/VERIFY_FAIL/VERIFY_DONE`。原 `--autotest` 仍保留用于播放排障。

家庭音乐与 K 歌的 Windows 版：选歌、收藏歌单、已点队列、伴奏/原唱一键切换、MV与逐字/逐行歌词、麦克风混响人声。
支持两种用法，**没有 NAS 也能独立用**：

| 模式 | 需要什么 | 得到什么 |
|---|---|---|
| NAS 服务器 | 家里跑 karaoked（群晖等） | 全家共享曲库 + 全网云搜歌、一键入库下载、多人同时点歌 |
| 本地文件夹 | 一个装歌的文件夹/移动硬盘 | 完全离线点歌、唱歌 |

---

## 一、直接用（分享给朋友）

把 `JRoom.exe`（约 180MB，单文件）发给对方，Windows 10/11 双击即用，**不需要装任何运行库**。

- 首次启动要自解压几秒，属于正常现象。
- 建议把 exe 拷到电脑本地再运行（如 `C:\JRoom\`）；从网络共享/UNC 路径直接双击也能跑，但首次解压和启动会明显更慢。
- SmartScreen 蓝色提示（未签名 exe）：点「更多信息」→「仍要运行」。
- 防病毒软件偶尔误报，加白名单即可。

### 没有 NAS 的朋友怎么装歌

用**本地文件夹模式**：设置 → 选择曲库根目录。目录格式与 NAS 曲库完全一致——每首歌一个文件夹，里面有 `meta.json` + 音频文件：

```
任意目录/
  ├─ 01HXXXXXX.../           # 每首歌一个文件夹（名字随意，别重复）
  │   ├─ meta.json           # 歌曲信息
  │   ├─ original.mp3        # 原唱（必需，二选一）
  │   ├─ accompaniment.wav   # 伴奏（有它才能"唱"，没有就只能听原唱）
  │   ├─ lyrics.lrc          # 歌词（可选，LRC 格式）
  │   ├─ mv.mp4              # MV 视频（可选）
  │   └─ cover.jpg           # 封面（可选）
  └─ 01HYYYYYY.../
```

`meta.json` 最小示例：

```json
{
  "songId": "song-001",
  "artist": "邓丽君",
  "title": "甜蜜蜜",
  "assets": {
    "original": {"file": "original.mp3"},
    "accompaniment": {"file": "accompaniment.wav"},
    "lyricsSrc": "lyrics.lrc"
  }
}
```

> 伴奏怎么来？用 [Demucs](https://github.com/adefossez/demucs) 之类的歌声分离工具从原唱分离；
> 或者有 NAS 的朋友把自己 NAS 曲库整个文件夹拷进 U 盘给你，即插即用。

### 唱歌（麦克风）

右侧「麦克风」面板 → 打开麦克风。人声会经增益+混响从音箱/耳机出，和音乐自动混音。
麦克风设备在「声音与设置」里选；实际监听延迟取决于采集、驱动、软件缓冲与输出设备，有线设备更适合实时跟唱。

## 二、有 NAS 的朋友（karaoked 安装）

这台 Windows 机器只需要在设置里填服务器地址，例如 `http://192.168.3.4:8180`（装 karaoked 的机器 IP:端口）。

karaoked 的安装与配置见仓库 `server/`（Docker 镜像 + compose 说明）。要点：

1. NAS 上以 Docker 跑 `karaoked`，环境变量 `KARAOKE_ROOT` 指向曲库目录、`KARAOKE_LISTEN=:8180`。
2. Windows 端与 NAS 在同一局域网即可点歌、云搜、下载入库（局域网免令牌）。
3. 伴奏分离需要 kworker（GPU 算力），没有的话新下载的歌先以原唱模式可听，不影响其它功能。

### 云搜索（NAS 模式专属）

左侧进入「发现更多音乐」：输入关键词并按 Enter，全网找歌 → 试听 → 「入库」自动下载进 NAS 曲库并刷新列表。已有曲和在线结果分别分页。
入库后如果伴奏还没分离好，会标注「原唱」，分离完成后自动变「可唱」。

## 三、快捷键

| 键 | 功能 |
|---|---|
| 空格 | 播放 / 暂停 |
| ← / → | 快退 / 快进 5 秒 |
| N / P；Ctrl + → / ← | 下一首 / 上一首 |
| M | 静音 / 恢复音量 |
| Ctrl + ↑ / ↓ | 调节音乐音量 |
| Ctrl + K / L | 搜索 / 定位当前歌曲 |
| Enter / Ctrl + Enter | 播放所选歌曲 / 加入队列 |
| Ctrl + / | 打开快捷键说明 |
| F11 | 演唱模式（全屏大歌词/MV），Esc 退出 |

## 四、常见问题

- **出问题了怎么看日志**：设置 → 打开日志（`%APPDATA%\JRoom\PlayerWin\logs`）。
- **伴奏/原唱切换没反应**：这首歌可能只有单轨（列表里标「原唱」），或伴奏还在分离中。
- **麦克风开了没声音/电平为 0**：先确认电脑真的插了麦克风且是系统默认录音设备（很多台式机没插麦）；「麦克风」面板电平表不动=没有输入信号。
- **MV 和声音对不上**：播放器会自动音画同步；差太多时点一下进度条重定位。
- **歌词快了/慢了**：完整歌词面板的「提前 / 延后」按钮，每次 0.2 秒。

## 五、从源码构建

需要 .NET 8 SDK（Windows 上直接装；macOS/Linux 也能交叉构建，项目已开 `EnableWindowsTargeting`）：

```bash
# 编译验证
dotnet build Apps/PlayerWin/PlayerWin.csproj -c Release

# 出分享用的单文件 exe（在仓库根目录）
make win-publish          # 产物: build/win/PlayerWin/JRoom.exe
```

技术栈：.NET 8 WPF + LibVLC（音视频/流播）+ NAudio（麦克风）。
架构对齐 Mac 端（PlayerMac）：伴奏/原唱双播放器常驻同步、切换零空隙；MV 静音从属+音画同步（死区 70ms/变速消化/250ms 硬纠正）；曲库 API 走 karaoked `/api/v1`（HTTP Range 流播，不落盘）。
