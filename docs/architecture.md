# 工程划分与可拆性宪章

包场(CVideo)单产品仓。本仓原为三产品同仓(相纸/包场/卡带共养一套平台),2026-12 按下文拆分手册独立成仓:共享五层随本仓分发,三仓互不引用。本文仍是工程边界的**契约**:
哪些层允许依赖什么、产品接缝在哪里、什么行为算越界(Checks 自动断言,越界即红)。

> **UI 框架迁移(2026-12)**:UI 层已从 Avalonia 12 + TKCode.Arc 整体迁移到 **AwAUI 0.1.5**
> (纯 C# 自绘引擎:.awaui 声明式组件 + shadcn/ui 组件栈 + Tailwind 样式 + 内建 Media 子系统)。
> 视图以 `.awaui`(+`.awaui.cs` code-behind)编写,VM 层不变;播放双内核保留
> (AwAUI.Media 默认后端=Media Foundation 直读,`VlcMediaBackend` 兜底 libvlc)。
> 移动端支持面(net11.0-android/-ios TFM 与 `CVIDEO_MOBILE` 开关)随迁移移除,桌面(net11.0)为唯一目标。

## 分层与依赖矩阵

```
产品薄壳   CVideo.App                                 (product.json + 入口类,零业务逻辑)
功能层     CVideo.Modules.Video                        (影视领域功能)
共享UI层   CVideo.Shell                                 (壳架/AI助手/本地模型/MCP/播放器窗口/i18n引导)
平台服务   CVideo.Infrastructure                        (AI工具目录/各库Database/扫描/备份/硬件探测;含全部产品的领域服务,运行时按产品过滤)
解析层     CVideo.Content                               (M3U/CMS/网页目录/字幕等外部格式解析)
媒体内核   CVideo.Playback                              (libvlc/ffmpeg 封装,唯一允许碰内核的层)
领域层     CVideo.Core                                  (成像/匹配/媒体记录,纯计算零依赖)
测试       CVideo.Architecture.Tests / CVideo.Checks / CVideo.Snaps   (集成点,允许引用一切;Architecture.Tests 是标准 xunit,只读仓库文件)
```

依赖只准向下,**矩阵以 `tests/CVideo.Architecture.Tests/Dependencies/DependencyMatrixTests.cs` 为唯一事实源**(标准 xunit 用例,`dotnet test` 的一部分,越界即红):

- Core:无项目引用;禁 UI 框架(AwAUI)与 LibVLCSharp 任何包
- Playback:→ Core;允许 LibVLCSharp(媒体内核边界)与 AwAUI.Media(无头播放控制器,不引任何可视控件)
- Content:→ Core, Playback;禁 UI 包
- Infrastructure:→ Core, Playback, Content;禁 UI 包
- Shell:→ 四个共享层;**永不**引用任何 Module
- Modules.*:→ 共享五层;**模块互引零容忍**(横向协作只经 Shell)
- 宿主:→ Shell + **仅自家** Module

额外红线:`Core/Content/Infrastructure/Shell` 的 .cs/.awaui 源码(注释除外)不得出现
`CVideo` 字样——产品身份只经 `ShellProduct` 配置对象进入共享层。

## 模块内部分层

模块内部按 DDD 四层分目录,命名空间跟目录走,一类型一文件:
Domain(子域端口 + 值对象 + 领域服务,纯 C#)→ Application(用例,只依赖 Domain)→
Infrastructure(端口的适配器:SQLite 持久化 / 文件扫描 / HTTP 探测,只依赖 Domain)→
ViewModels(展示层:页面 VM + 行/卡片 + 事件 + 契约 + 组合根)。
依赖只朝一个方向,页面之间只经进程内事件总线(CodeWF.Toolkit.EventBus)协作,
对象图由模块组合根建(Microsoft.Extensions.DependencyInjection,`ValidateOnBuild`)。
此模式的完整样板(含架构守门单测)见卡带仓 `CVideo.Modules.Music`。

## 产品接缝点(拆分时的切割线)

所有"因产品而异"的东西都必须落在以下接缝,禁止在共享层写产品分支:

| 接缝 | 载体 |
|---|---|
| 产品身份 | `brand/<id>/product.json`(中文名/slogan/主题色/默认外观/模块集/MCP 端口/向导标签),`ShellProductFileLoader` 加载,用户数据目录可覆盖 |
| 主题 | AwAUI 0.1.5(shadcn/ui 组件栈 + Tailwind):`ShellProgram.ConfigureHost(host, accentHex, productId)` 注册 shadcn 级联层并注入品牌种子色(product.json 的紫荷 #6A48E8);亮暗切换走 `ShadcnTheme.SetDark` |
| 外观偏好 | `AppSettings.Appearance`(light / dark,空 = 产品默认外观);`AppearancePreference` 启动经 `BindApply` 套到宿主主题、切换即落盘——下次启动还是用户选的那套 |
| 设置文件 | `settings.<id>.json`(旧 settings.json 首启回落迁移) |
| MCP 端口/审计 | 17910,审计文件随产品 |
| AI 工具面 | `AiToolSpec.Module` 登记 + 宿主 `ProductToolModules()` 声明边界,助手候选与 MCP ListTools 按此过滤 |
| 模块开关 | `ShellProduct.AlwaysModules / OptionalModules` + `AppSettings.EnabledModules` |
| 数据库门控 | `LibrarySession` 按产品建库(只跳过创建,绝不删已有库) |
| i18n | 双库各自 `Localization/ + I18n/`(Shell 与 Video),宿主输出按 `I18n/<项目名>/` 子目录防覆盖 |
| 品牌/图标 | `brand/<id>/`(logo.svg/png/ico 由 tools/make-product-icons 生成) |

## 模块键注册表

`gallery` `tv` `cinema` `resources` `netcinema` `ai` `music`——模块键是**数据**不是逻辑:
导航项、模块开关、AI 工具面、数据库门控都以字符串键对齐;新增模块先在此注册,
再加进 `AppSettings.AllModules` 默认集,禁止在共享层按模块键写 if/switch 业务分支
(键路由表除外,如 `SetEnableOf`)。

## 拆分手册(2026-12 已按此拆分)

**触发器**:产品要独立运营(issue 区/发布节奏分家)/ 外部协作者只参与单一产品 /
某产品需要独占重依赖 / 共享层冻结且产品间速度分化。

**实际执行(2026-12-08)**:
1. 整仓复制到各产品仓(不带 git 历史),各自删除别家产品工程、模块、品牌与文档
2. 共享五层原样保留在各仓(不做领域瘦身,运行时按产品过滤),三仓互不引用、各自演进
3. `tests/CVideo.Architecture.Tests` 各仓自留一份,矩阵/纯净度/解决方案组织按本仓工程集裁剪
4. 接缝点全部外置为数据(product.json/设置文件/工具面声明),没有藏在代码里的产品分支要理
