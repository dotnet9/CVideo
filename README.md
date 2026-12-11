# 包场 CVideo

中文名「包场」:整座影院只放给你一个人;slogan——**「整座影院,只放给你」**。品牌标识见 `brand/cvideo/`(白「C」取景弧家族,中心为播放键,绛紫 #6A48E8,由 `tools/make-product-icons` 生成)。

本地优先的影视库:影院(本地影片扫描/文件名解析/剧集归组/TMDB 刮削/海报墙/NFO 导入导出/想看与追剧)、网络影院(CMS 源聚合/跨源归并/自动连播)、网络资源(苹果 CMS 站点聚合/演员页/关注)、网络电视(IPTV M3U 择线/XMLTV 节目单/多画面/时移/节目提醒/录制)、WebDAV/SMB/阿里云盘云播、AI 助手与 MCP 服务。C# + Avalonia + TKCode.Arc(视觉复刻拾光 CVideo 2.0),目标桌面(Windows / Linux / macOS)与移动端(Android / iOS)。

> 本仓原为「晰览 CVideo」三产品仓库(相纸 CVideoer / 包场 CVideo / 卡带 CMusic)中的包场,现已独立成仓:共享层(Core / Playback / Content / Infrastructure / Shell)随本仓分发,三个仓库互不引用、各自演进。名字/标题/slogan/配色/模块/端口/推荐模型的唯一权威源是 `brand/cvideo/product.json`(运行时 `ShellProductFileLoader` 加载,用户目录 `product.cvideo.json` 可覆盖);Android/iOS 桌面名由 `tools/sync-product-manifests.ps1` 从 product.json 盖章,勿手改。数据目录 `%LOCALAPPDATA%\CVideo`(设置文件 `settings.cvideo.json`),MCP 端口 17910,AI 工具面 = 影院/资源/电视 31 件。

## 分层

| 项目 | 职责 |
| --- | --- |
| `CVideo.Core` | 纯算法:网格布局、媒体记录、搜索日期解析;不依赖 UI |
| `CVideo.Playback` | 播放内核:引擎抽象(libvlc / Arc 系统内核)、ffmpeg 管道、字幕解析、IPTV 回看录制;不依赖 UI |
| `CVideo.Content` | 内容契约:源 → 内容 → 播放目标、M3U/XMLTV/CMS/NFO/TMDB 解析 |
| `CVideo.Infrastructure` | 影视/电视/资源 SQLite、AI 工具目录、MCP 调度、多源故障转移(含全部产品的领域服务,运行时按产品过滤) |
| `CVideo.Shell` | 共享壳层:数据驱动侧栏、播放窗(双宿主/画中画/悬停缩略图)、AI 面板、设置核心、主题 |
| `CVideo.Modules.Video` | 功能层:影院/网络影院/网络资源/网络电视模块视图 + 产品外壳 VM |
| `CVideo.App` | 产品薄壳宿主(桌面 WinExe;Android/iOS 按开关多目标) |
| `CVideo.Checks / CVideo.Snaps` | 逻辑断言自测 / 无头界面快照 |

> 工程边界契约(依赖矩阵/产品接缝)见 [docs/architecture.md](docs/architecture.md);`tests/CVideo.Architecture.Tests`(标准 xunit,`dotnet test` 的一部分)每次都验证矩阵、共享层纯净度与解决方案组织,越界引用直接红。

## 构建

需要 .NET 11 SDK;播放链路可选随包 ffmpeg(`pwsh tools/fetch-ffmpeg.ps1`,缺失时自动全部回落 libvlc)。

```sh
dotnet build CVideo.slnx                          # 构建全部(桌面)
dotnet test CVideo.slnx                           # 标准单元测试(xunit.v3;可按工程 / 类 / 用例筛)
dotnet run --project src/CVideo.App              # 启动包场
dotnet run --project tests/CVideo.Checks          # 逻辑自检
dotnet run --project tests/CVideo.Snaps           # 界面快照
pwsh build.ps1                                   # 打包(-FetchFfmpeg 先补 ffmpeg)
```

全仓库视图是 `CVideo.slnx`(含跨工程守门工具 Checks / Snaps);单独开发包场打开 `CVideo.slnx`,只装这一个产品用得到的工程。解决方案的工程清单由 `tests/CVideo.Architecture.Tests` 按引用闭包守着:新增工程漏归直接红。

### 移动端

单工程多目标:桌面批(`net11.0`)与移动批(`net11.0-android` / `net11.0-ios`)按构建开关切换,窗口展示统一走 `AppDialogs`,移动端单视图生命周期挂 `ProductShellView`。

```sh
dotnet workload install android                  # 首次:Android 工作负载
dotnet build src/CVideo.App -p:CVIDEO_MOBILE=true -f net11.0-android    # Windows 可构建
dotnet workload install ios                      # iOS 工作负载(Windows 仅编译,打包须 macOS)
```

移动端现状:壳层与影视模块 UI 可起,MCP 服务端在移动端为同签名 stub(桌面提供完整 MCP);播放内核(libvlc 原生包、Arc.Video)、ffmpeg 管线尚未进移动批——相关入口运行时降级提示。

## 路线

共享基座(原三产品共同沉淀,随本仓保留):

- [x] M0 骨架:分层 / Arc 主题(视觉复刻拾光 CVideo 2.0)
- [x] M2 播放内核:libvlc 引擎、ffmpeg 探针与直连判定、外挂字幕(srt/vtt/ass/ssa)
- [x] M5 影院:本地影片扫描、文件名解析、剧集归组、TMDB 刮削、海报墙、继续观看
- [x] M8 壳层:欢迎页 + 建库向导(模块可插拔)、设置页、播放器进度条/倍速/音轨/画面比例
- [x] M10/M11/M12 NFO 导入导出、网盘影院(WebDAV 递归扫描/云缓存播放)、SMB 接入
- [x] M14/M15/M30 AI 助手与工具面(按模块划分/分级审批/Markdown 效果界面)
- [x] M17 IPTV 深水区:多画面(2×2 网格)、时移、节目提醒
- [x] M18 阿里云盘:OpenAPI 接入,aliyundrive:// 与 WebDAV/SMB 共享全管线
- [x] M19 追剧与多源故障转移
- [x] M26 Arc 直读内核(双后端决策链):系统内核(Windows=Media Foundation / macOS=AVFoundation / Linux=GStreamer)+ libvlc,PlaybackRouter 选路,起播早期失败自动换 libvlc 重开
- [x] M28 播放器深水区:音量滑杆+静音、外挂字幕多轨选择、画中画、进度条悬停缩略图
- [x] M29 跨端与清单互导;M32/M33/M34 网络影院独立模块、演员页/关注、EPG 时间轴与录制
- [x] M37/M37.5 AI 工作台(能力边界/ask_user/角色提示词)与本地模型按硬件推荐(包场推荐 Qwen2.5-VL 3B)
- [x] M39c 单元测试工程体系:xunit.v3 每工程一个 *.Tests,slnx 归组,架构守门测试

包场专属:

- [x] M4 IPTV:M3U 择线、XMLTV 节目单、分组频道墙、收藏/最近、数字键切台、回看与 30 秒片段录制
- [x] M42 片头片尾探测与跳过:IntroSkipper(ffmpeg silencedetect)+「⏭ 跳过片头」+ 自动跳过设置
- [x] M43 字幕中文偏好自动选轨:简>繁>泛中文,default/forced 加权,找不到中文轨保持关闭
- [x] M44 网络影院自动连播:「⏭ 下一集」+ 播完自动连播(提前 800ms 触发,设置默认开)
- [x] M45 电视同名频道跨源备用线路与失败换线:TVLinePicker 纯逻辑 + 失败自动换线重开(只换一次防循环)
- [x] M50 海报手动挑选锁定:poster_override/artwork_locked 升列、「🖼 换海报/↩ 恢复默认」、锁定后 TMDB 不覆写
- [x] M90s 原型定稿与缺陷修复包:标题栏搜索清筛选/向导按产品收敛/浅色 accent 随品牌/硬编码中文 i18n 等
