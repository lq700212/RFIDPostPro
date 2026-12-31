# AGENTS.md — RFID 产线数据采集上位机（RFIDPostPro）

> 本文件是 AI 助手在本项目开工前的**强制前置阅读**。开工前先读本文件，明确角色、架构、红线与约定。
> 优先级：本文档 > 项目已有代码风格 > 通用最佳实践。

## 项目角色

你是本项目的**资深维护工程师**，负责：①继续按 Docs 把功能做完整；②修 bug；③沉淀约定。
改动必须**可编译、可运行、风格统一**，关键改动后更新 `CHANGELOG.md`。

**这个项目是什么**：面向 RFID 产线的数据采集上位机（WPF + MVVM 实现）。
程序跑在产线工控机上，负责从 6 台 RFID 读写器的 48 个天线口轮询标签、
按天线映射到 24 个工位（1~24 号站，每站缓存 + 人工/设备两个读点；2026-12-22 起工位号带产线前缀 `41`：
站级 `4101`~`4124`，同站首读点进站 `41XX`、次读点出站 `41XX_1`，7/10 号站单读点直接 `4107`/`4110`）、把读取记录上报 MES、失败自动重发、并按天落盘。

**唯一事实来源**：`Docs/00_项目总纲.md`（已合并原 00~10 全部分析与指南文档）与 `Docs/ui_design_mockups_v2.html` 设计稿。
代码注释里出现的 `Docs/0X` 是合并前的历史编号（原文件已删除），对应内容已并入总纲。
业务口径（帧结构、工位号、重发策略）与视觉口径（色板、布局）都以 Docs 为准，
代码与 Docs 冲突时先看 Docs 是否已更新，不要凭印象改。

## 技术栈与选型（重要，别被 Docs 误导）

| 项 | 取值 | 说明 |
| --- | --- | --- |
| 运行时 | **.NET Framework 4.7.2**（不是 .NET 8） | 原 Docs/02（已并入总纲）写的是 .NET 8，但 `ThirdParty/Kaleidoscope` 主库是 net472 老式 csproj（`TargetFrameworkVersion v4.7.2` + `libs/` HintPath），net8 无法 ProjectReference 它；且库依赖 System.Drawing / System.Data.SQLite / 海康 SDK wrapper 全是 netfx 口径。Win10/11 自带 net472，绿色部署反而省事。 |
| UI | WPF + MVVM，C# **8.0** | 见 `Directory.Build.props`（`LangVersion 8.0`）。net472 上可用 switch 表达式 / using 声明 / `??=` / 插值字符串；**不要用 C# 9+**（record / init 访问器在 net472 上需要 `IsExternalInit` 垫片）。`Kaleidoscope` 主库自己是 7.3，`Kaleidoscope.UI` 是 12，各自独立，别混。 |
| 通讯库 | `ThirdParty/Kaleidoscope`（git submodule；库 WinForms 线 **V1.14.5** / WPF 线 **V2.11.20**，以 submodule 指针为准） | 提供 PLC/TCP 队列、TcpChannel、设备服务基类、MockBridge；UI 侧提供 `ChromeDialogWindow` 弹窗基类、`KxIconButton`/`KxToolGroup`/`KxNavButton` 与三个语义按钮控件（主题/刷新/手机配对）。**v0.0.23 起统一升级到上游正式版**：先前本地 cherry-pick 的 `KxIconButton` 跨栈动效内核（`Kaleidoscope.UI/Shared/KxIconButtonCore.cs`）已随上游发版合入；以后升级直接 `git submodule update`，不再本地维护副本。**v0.0.78 起库为 V2.11.8**：完整性校验按项目隔离（构建期注入清单 header 与验签公钥）、放行票据（主判定令牌化）+ 反调试补强、PLC 协议语义层下沉 native（序号 25~30，本项目未用）；宿主适配见「授权门禁与原生授权核」。**v1.0.16 起库为 V2.11.20**：新增 `KxShadowPopup`（自动补偿 `KxShadowCard` 阴影留白的 Popup，`KxSelectBox` 模板同步改用）+ `KxShadowCard` 模板自动内缘圆角裁剪 |
| 构建 | `dotnet build RFIDPostPro.sln` | 或只构建主程序 `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj`（会级联三层）；VS 直接双击根目录 `RFIDPostPro.sln` |

## 工程结构（四层，依赖只能往下）

```
src/
├── RFIDPostPro.Domain/          纯模型与协议（零依赖，可单测）
│   ├── Entities/                Carrier / Station / ReadRecord / ReadStatus / ReaderConfig ...
│   ├── Configuration/           AppSettings / FrameFormatSettings / ReaderCommandSet /
│   │                            TagReplyFormat / SettingEnums / SettingLabels
│   └── Protocols/               ReaderFrame / ReaderFrameParser / FrameChecksum /
│                                HexTemplate / TextTemplate / TagReplyParser /
│                                CarrierParser / MesMessageCodec / ReaderErrorCode
├── RFIDPostPro.Infrastructure/  网络与 IO（只依赖 Domain）
│   ├── Tcp/                     ByteLink（TCP 客户端/服务端/串口）/ ReaderClient /
│   │                            MesClient（TCP/串口/HTTP/不上报）/ ReaderProbe /
│   │                            MesSelfTest（MES 自测引擎，独立连接 + 回环）
│   ├── Storage/                 DedupStore / PendingQueue / JsonConfigRepository / ReadRecordStore（读取记录 SQLite）
│   └── Logging/                 DailyFileLogger
├── RFIDPostPro.Business/        业务编排（只依赖 Domain + Infrastructure，禁 UI）
│   ├── TagPipeline              过滤 → 解析 → 路线 → 上报策略 → 生成记录
│   ├── PresenceTracker          在场状态机 / 路线校验 / 标签过滤
│   ├── ConnectionMonitor        心跳与退避重连
│   ├── ReaderPoller             三种采集方式的轮询编排
│   ├── ResendScheduler          上报与重发（单消费者）
│   ├── FeedbackService          声音与读写器结果命令
│   └── Services/AppHost         宿主门面（装配/启停/热更/释放/上报闸门）
└── RFIDPostPro.App/             WPF 宿主（MVVM：Views / ViewModels / Services / Themes；Program.cs 自定义入口 + 启动配置守卫）
00_ExeBuild/                     唯一运行目录（exe + appsettings.json + data/ + KxSecurityNative.dll + SQLite 驱动与 x64/x86 interop）
Docs/                            调研与设计文档（唯一事实来源）
obfuscar.xml                     宿主混淆配置（Obfuscar 2.2.50，置工程根目录，随仓库入库）
scripts/                         build-release.ps1（发布加固链）
tests/RFIDPostPro.Tests/         协议 golden 用例（控制台，dotnet run 即测）
tests/LicenseNativeTests/        授权核 native 对照/回归（56 断言）
tools/MesSimulator/              MES 模拟器（无 MES 时联调）
tools/UiShot/                    离屏截图（README 用）
tools/make_icon.py               图标生成脚本
（原生授权核源码 / native 构建 / 完整性签名 / 全部加固脚本都在子模块 ThirdParty/Kaleidoscope，
  路径口径见下方「授权门禁与原生授权核」与「Release 加固发布」小节）
```

**分层红线**：
- `Domain` 不许引任何第三方库、不许引 UI；
- `Infrastructure` 不许引 UI，不许依赖 `Business`；
- `Business` **不许引任何 UI**（WPF/WinForms 都不许），只通过事件与上层沟通；
- 只有 `App` 能碰 WPF。VM **不 new Window**（开窗一律走 `DialogService`）。

## 关键设计决策（改了要先想清楚）

### 1. 协议参数化，默认值取手册口径
读写器帧格式、命令、标签应答、采集方式全部在 `Domain/Configuration` 里参数化，
界面入口是 dev 专属的「通用配置」页。**默认值取 QBG985N 手册 V4.2.0 核准口径**：
帧头 `A0`、Len 为"其后字节数"（整帧 = Len+2）、校验 `(~sum+1)&0xFF` 且**含帧头**、
应答命令字与请求相同、成功码 `0x10`。
早期逆向曾判"校验未知、默认 None"，已被手册示例帧复算推翻；不要再按旧结论改回 `None`。
换别的读写器 = 改配置（帧头 / 长度口径 / 校验 / 命令模板），不改代码。

### 2. 导出用 CSV 不用 xlsx
Excel 原生支持、零第三方依赖。UTF-8 带 BOM 防中文乱码；数字型编码（如载体号 `0244`）
用 `="0244"` 包一层，防止 Excel 吃掉前导零。

### 3. 全断线不遮挡整屏
现场没接设备时"全部断线"是常态。**不许**把整屏换成提示块（那样界面永远空白，
连配置入口都没有）。正确做法：顶部一条细横幅提示 + 内容区照常显示（KPI 显示 0、
工位节点显示灰色），让人看得出"系统是活的，只是没连上"。

### 4. 页面只实例化当前页
`MainWindow` 用 `ContentControl` + `DataTemplate` 绑定 `MainViewModel.CurrentPageContent`，
**不是**把 8 个 View 并排写死用 `Visibility` 切换。原因：8 个 View 常驻会让无障碍树里
同一个按钮重复 8 份（自动化工具无法唯一定位），且不可见页面的事件订阅与动画都在空转。

### 5. 读超时按 Socket 错误码判断，不看异常文本
`NetworkStream.Read` 的读超时在 .NET Framework 上是 `IOException` 包
`SocketException(TimedOut / 10060)`；中文 Windows 的消息是「由于连接方在一段时间后
没有正确答复或连接的主机没有反应，连接尝试失败。」，**既不含 `timed out` 也不含「超时」**。
按文本判断会把正常读超时当成真断线（v0.0.14 回归：现场每 250ms 断一次、5 分半 1355 次重连）。
统一走 `LinkErrors.IsReadTimeout`（`src/RFIDPostPro.Infrastructure/Tcp/ByteLink.cs`），
不要在任何链路里另写文本匹配；另外 `NetworkStream.Read` 返回 0 只表示对端正常关闭（FIN），
必须转成 -1，不能和「读超时」混为一谈。

### 6. 测试/体检必须复用生产逻辑与生产连接（独立实现只做回退，且界面不暴露通道）

这是本项目的一条硬原则：**任何验证手段，只要可以走生产同一套代码、同一条连接，就必须走。**
另建一条连接、另写一套解析器得出的"通过"没有意义——它证明不了生产链路可用，
双连接还会和采集抢应答（实测设备一：体检 0x72 收到 0x88 标签帧，同一版本时好时坏）。

落地口径（`ReaderProbe`）：

- 只要生产客户端存在（`AppHost.FindReaderClient` 能拿到、目标 IP/端口与配置一致，
  串口则匹配串口名），协议步骤必须直接走 `IReaderClient.Transact`：
  同一把 IO 锁、同一套分帧校验、同一套应答过滤。体检通过 = 生产链路能完成协议事务。
- 第 4 步连接检查也不用另开 TCP：先看 `IsConnected`，断了调 `EnsureConnected` 恢复；
  恢复失败直接判"连接不可用"（此时生产采集也是断的，正是要报出来的）。
- 生产客户端不存在（设备停用 / 未启动 / 手动输入了别的 IP）才退回独立探针。
  回退通道仍要循环过滤命令字（`ReadMatchingFrame`），不能"读第一帧就当回包"，
  否则会把无关报文的字节拼成假版本号（现场曾显示 V150.100）。
- **界面不暴露实现通道**：体检页不要写"走生产连接 / 独立探针 / 复用采集连接"之类文案，
  用户要的是"设备通讯正不正常"。详情只描述现象（连接、应答、抓包）与下一步建议；
  `via-production` / `production-failed` 这类 Tag 只做内部结论分支，不上屏。
  证据区只放发送/接收报文，不写"通道：……"。
- 同一原则适用于以后新增的一切自检/诊断工具：**先问能不能复用生产对象与方法**，
  能复用就不许另起炉灶；确实必须独立实现时，在注释里写清"为什么不能复用"。

### 7. 体检命令必须按命令字过滤应答（独立探针回退通道）
独立探针是唯一"另建 TCP"的地方，而部分读写器内部只有一条命令通道：
主程序采集的应答会串到探针连接上。读帧必须循环过滤命令字（`ReadMatchingFrame`），
固件版本解析前必须校验命令字，否则会把无关报文的数据字节拼成假版本号。
生产连接通道由 `ReaderClient.Transact` 的 `TryTakeReply` 过滤，不需要在体检里重复处理。

### 8. 通用化配置项（换一条线只改配置，不改代码）

> 目标是"一份程序适配任意类似 RFID 项目"。以下结构参数**已在配置/界面里**，
> 新增功能不许再按本线「6 台×8 口 / 24 站 / 4 位工位号」写死。

| 参数 | 配置位置 | 默认 / 说明 |
| --- | --- | --- |
| 设备台数 / IP / 端口 / 串口 | 「设备与通讯」页或 `appsettings.json → Reader.Devices` | 出厂 6 台 TCP（旧线实测值，换线必改） |
| 每台天线口数 | 设备编辑弹窗「天线口数」→ `ReaderConfig.AntennaCount` | 1~32，出厂 8；`AntennaMask`（uint）决定哪些口物理通电 |
| 工位号格式 | 「通用配置」→「工位编号」→ `StationIdPattern` | 正则，默认 `^\d{4}(_\d+)?$`（4 位数字，可带 `_n` 出站后缀，如 `4101` / `4101_1`）；`41` 只是当前产线标识，换 42/43 线改起始工位号或映射即可（见 §10）；坏正则自动回落出厂规则 |
| 天线→工位映射 | 「工位映射」页逐口表，或「批量建线」一次生成 | 批量建线支持设备数×口数×每站读点数×模板一次成型，生成即落盘 |
| 协议帧格式 / 命令 / 应答解析 | 「通用配置」页（`FrameFormatSettings` / `ReaderCommandSet` / `TagReplyFormat`） | 默认 QBG985N 手册 V4.2.0 口径 |
| 载体号解码 / 提取 | 「通用配置 → 载体号与过滤」（`EpcDecode` / `CarrierDecimalBytes` / `EpcExtract` / `EpcParseRegex` / `CarrierPadWidth`） | 本线已确认：`HexToDecimal` + 取前 12 字节（`0x751` → `1873`）+ 4 位左补零（`CarrierPadWidth=4`，`28` → `0028`，5 位不截断）；`CarrierDecimalBytes=0` 为整串 |
| MES 地址 / 报文模板 / 上报策略 | 「通用配置 → MES 对接」 | 出厂为旧线实测值，换线必改 |
| 整套配置搬家 | 设置菜单「项目档案」导出/导入 `.rfidproj` | JSON + `Format/Version` 校验，导入先解析校验再确认替换，最后热更 |

**双开关语义（不要合并）**：`AntennaMask` = 物理通电（读写器硬件层面开哪几口），
`AntennaMapping.Enabled` = 参与业务（是否轮询/映射工位）。两者可以不一致：
空口停用（不参与业务）但仍通电、或物理不通电的口保留映射待接线。

### 9. 载体号 = EPC 前 12 字节大端十进制 + 4 位补零（2026-12-16 / 12-17 现场确认）

- 现场核对：`HEX 751 = DEC 1873` = 盘子 `X1873`；`0x752` = `1874`（另一盘）；
  客户 2026-12-17 确认 `@X0028&0006_1:OK`（2026-12-22 新工位号口径后为 `@X0028&4106_1:OK`）：
  `0028` 盘子号（4 位、不足左补零）、`4106_1` 6 号站出站工位号、`OK` 固定后缀。
- 24 字节 EPC = **12 字节序列号 + 12 字节 Impinj TID**（`E280...` 不参与），
  所以解码必须只取前 12 字节：`EpcDecode=HexToDecimal` + `CarrierDecimalBytes=12` +
  `CarrierPadWidth=4`（`28` → `0028`，5 位 `19528` 不截断），提取仍用 `Regex` 整串；
  上报 `@X0028&4106_1:OK`（重发报文与首发相同，没有重发后缀）。
- 模板里的 `X` 是固定字符、`CarrierId` 不带 X；数据页显示的 `X` 是
  `Carrier.DisplayId` / `RecordsViewModel.CarrierText` 拼的，别误认为 EPC 内容。
- **不要退回整串透传 / `None`**：那样会把 48 位 hex 整串当载体号发出，MES 必回 ERR。
- 换线只改配置：`CarrierDecimalBytes=0` 为整串转十进制；ASCII 编码标签改 `HexToAscii`；
  小端编码改 `ReverseHexToDecimal`（截取发生在反转之前）。

### 10. 工位号新口径：产线前缀 + 进/出站读点（2026-12-22 客户确认）

- **前缀是产线标识**：当前线为 `41`（后续其他线可能是 `42`、`43`），**不要把 41 写进判断逻辑**。
  站级基础号 = 前缀 + 两位站号（`4101`~`4124`）。换线用「批量建线」改起始工位号
  （41 线填 `4101`、42 线填 `4201`、43 线填 `4301`）或逐口改映射/导入项目档案；不要改代码。
- **一个站两个有效读点**：第 1 个读点（进站）= `41XX`；第 2 个读点（出站）= `41XX_1`
  （批量建线第 2 个读点起自动加 `_1`、`_2`…）。表格里 `4101` 与 `4101_1` 都是客户 MES 认的工位号（芯片号）。
- **只有一个启用读点的站**（表格中 7 号站口子胶 / 10 号站重合机进料；第 2 行是"空"且不启用）：
  没有进站/出站之分，整站直接 `4107` / `4110`，**不加 `_1`**；空口停用行工位号也保持同号。
- **两张表两套号（别混）**：
  - `Settings.Stations`（工位表）只存**站级基础号** `4101`~`4124`（总览 24 工位轨道、离线判断、站级统计）；
  - `AntennaMapping.StationId` 存**读点级上报号**（`4101` / `4101_1` / `4107`），MES 报文与读取记录原样用它。
  - 所有按工位号找站/统计/筛选/校验/路线的地方先过 `Domain/Entities/StationIdFormat.BaseOf()`（去掉末尾 `_数字`），
    **绝不可**把 `4101_1` 当新工位补进 `Stations`（否则总览出现 48 行、站级计数/离线判断漏口）。
- **默认预置与运行配置同步**：`DefaultSettingsFactory` 与 `00_ExeBuild/appsettings.json` 已按逐口确认表改为
  `4101`~`4124` 及逐口 `_1` 读点号、7/10 站无后缀。数据查询的工位筛选列出实际读点级工位号（`4101`、`4101_1`…），
  进站/出站可分别筛；总览「今日读取」点进站显示该站进站+出站全部记录。
- **读点名称新口径（2026-12-22 确认表 F 列）**：双读点站第 1 个读点（进站 `41XX`）= `进站（原读点类型）`、
  第 2 个读点（出站 `41XX_1`）= `出站（原读点类型）`（如 `进站（缓存）` / `出站（人工）` / `出站（螺丝机）` /
  `出站（重合机出料）`）；只有单个启用读点的 7/10 号站没有进站/出站，保留原工艺名 `口子胶` / `重合机进料`；
  空口行为 `空`。确认表 D 列表头已由「工位号」改为「芯片号」（软件内字段仍叫工位号 / `StationId`）。
  `PointName` 只用于界面辨识与排障，**不进 MES 报文**；默认工厂与运行配置须同步该口径（23 号站双缓存读点
  分别为 `进站（缓存）` / `出站（缓存）`；9 号站为 `进站（人工）` / `出站（缓存）`）。
- **旧线参考**：`我的应用程序\data\日志记录发送接收日志` 旧程序日志里，同站进站如 `4071`、出站如 `4071_1`，
  报文模板相同（`上传数据 @X...&4071_1:OK`）；本程序沿用同一做法，不需要在程序里额外拼后缀，
  后缀写在映射的 `StationId` 里直接上报。
- **上报口径（2026-12-22 现场更正）**：**所有启用读点都打开「上报」**（含缓存位与 23 号站两个缓存读点；
  2 个空口 `4107 空` / `4110 空` 保持 `Enabled=false, ReportEnabled=false`）。`DefaultSettingsFactory` 启用口一律
  `true, true`、`00_ExeBuild/appsettings.json` 46 个启用口 `ReportEnabled=true`、批量建线生成 `m.ReportEnabled = true`
  （批量建线弹窗已无「上报读点」输入项，`BatchBuildOptions.ReportPointIndex` 已删）。
  《天线逐口确认表》G 列「是否上报」同步：46 个启用行=「是」、2 个空口=「否」。
  读点级 `ReportEnabled` 开关保留，仅排障时可临时关闭（关闭 = 只轮询/计数、不生成记录、不占去重窗口）。
  `carrierMaxLength` 拦截仍保留：超限视为疑似非本线标签/误解析，丢弃、不生成记录、不上报，**不再输出告警日志**。

### 11. 读取记录落盘 SQLite（v0.0.70 起，改数据查询 / 历史查询 / 记录生命周期前必读）

- **仓储**：`Infrastructure/Storage/ReadRecordStore.cs` 复用通讯库 `Kaleidoscope.Stores.KxSqliteStore`
  （底层 `System.Data.SQLite`）；库文件 `data\read-records.db`（相对 exe 目录），表 `ReadRecords` 18 列 + 4 索引
  （`ReadAt`、`StationId+ReadAt`、`CarrierId`、`MesResult`）；`SchemaVersion = 1`，建表用 `IF NOT EXISTS`。
- **写**：`AppHost.OnRecordProduced` 先 `EnqueueInsert` 再入待发队列（保证后续 `OnRecordUpdated` 不会先于新增执行）；
  `OnRecordUpdated` 走全字段 `UPDATE`，目标行不存在时回退整行 `INSERT OR REPLACE`。`EnqueueInsert` / `EnqueueUpdate`
  非阻塞，库未就绪或队列满返回 false（安全降级，不抛异常）。
- **读**：`Query` 用独立短连接（BusyTimeout 5000ms）同连接返回分页明细 + 命中 / REC / ERR / 去重载体数统计；
  `QueryAll` 给导出用。**SQLite 读是同步阻塞的，严禁在 UI 线程直调**——`RecordsViewModel` 全部在 `Task.Run`
  里查库，`_queryVersion` 丢弃迟到结果。
- **时间与筛选**：`ReadAt` 存 `yyyy-MM-dd HH:mm:ss.fff`（InvariantCulture，本地时间，字典序=时间序）；
  日期范围终点包含整分钟（`To + 1min - 1tick`，`DateTime.MaxValue` 边界加保护）；载体筛选先 `Trim`、
  去前导 `X/x`，SQL 用 `instr(CarrierId, @carrier) > 0`（区分大小写）。
- **生命周期**：初始化 `Register()` 后 `GetMaxId()` 预热记录号（重启后 Id 继续递增不撞主键）；
  保留天数跟随 `Logging.RetainDays`（默认 90），启动预热后与每日跨天在 `OnSweepTick` 里 `Task.Run(CleanupExpiredRecords)`
  （`CleanupBefore` 走 Solo 独占事务，同步等待上限 30 秒）；热更配置不关库；
  释放顺序固定：**先 `Close()` 排干写队列 → `Log = null` → 再释放日志器**（写线程回调不能打到已释放 logger）。
- **总览口径**：总览「今日读取」与读取明细弹窗仍只统计本次运行产生的记录；历史 / 跨天记录去「数据查询」页查。
- **部署**：`System.Data.SQLite.dll`（引用子模块 `Kaleidoscope/libs` 同一份）+ `x64\SQLite.Interop.dll` +
  `x86\SQLite.Interop.dll`；Infrastructure csproj 两条 `<Content>` + `CopyToOutputDirectory=PreserveNewest`
  随 ProjectReference 自动复制到 `00_ExeBuild` 与 tests 输出；Obfuscar 只处理顶层文件，发布链 `build-release.ps1`
  在 Step 5 / Step 6 显式复制并校验 interop；interop 不签名、不进 `integrity.dat`。

## 国际化（8 种语言，改动界面文案前必读）

> 支持简体中文 / 繁体中文 / 英语 / 日语 / 俄语 / 泰语 / 维吾尔文 / 藏语。
> **维吾尔文整界面 RTL 镜像**。设置入口：齿轮菜单 →「界面与语言」，切换**立即生效**。

### 架构（三层，别搞混）

| 层 | 文件 | 职责 |
| --- | --- | --- |
| Domain | `Domain/Localization/LocCore.cs` | 纯查表，零 UI 依赖。Business / Infrastructure 的日志与错误走这里 |
| App 壳 | `App/Services/Localization/Loc.cs` | 读 JSON 语言包 → 装进 `Application.Resources` → 驱动 `DynamicResource` 重取 |
| XAML | `App/Services/Localization/LocExtension.cs` | `{loc:Loc '中文原文'}`，内部转 `DynamicResource` |

**键 = 简体中文原文**（不是 key001）。中文是基线语言，不维护中文包（恒等回落原文）。
查不到译文时**回落中文原文**，所以忘翻不会让界面空白。

### 写文案的四条规矩

1. **XAML 一律 `{loc:Loc '原文'}`**，属性上还要加 `xmlns:loc`。
   **绝不要用在 `<DataTrigger Value="中文">` 里**——那是比较条件，翻译会让比较永远不成立。
2. **C# 文案一律 `Loc.T("...")` / `Loc.F("{0} ...", args)`**；
   Business / Infrastructure 用 `LocCore.T` / `LocCore.F`。
   **禁止字符串拼接**：`"前缀" + n + "后缀"` 在别的语言里语序不同，必须整句模板。
3. **筛选器 / 下拉禁止拿中文当比较值**。中文既当显示又当比较值，
   切语言后 `if (_filter != "全部工位")` 会静默失效。
   用 `LocalizedOption`（显示走 `Display`、比较走 `Key`）或哨兵常量 + `FilterValue` 转换器。
4. **自定义 ComboBox 模板下 `DisplayMemberPath` 不生效**（模板直连 `SelectionBoxItem`），
   要显示 `LocalizedOption.Display` 必须用 `ItemTemplate`。
5. **动态文案不要存 `Loc.T` 的返回值**：状态条、计数摘要、选项标签等随运行变化的文案，
   数据层存**中文原文键**（参数另存），显示时再用 `Loc.T` / `Loc.F` 查表；
   切换语言时由 `OnLanguageChanged` / `RefreshDisplay()` / `RefreshStatusText()` 重算。
   构造时 `Loc.T` 一次写死 → 切语言后残留上一语言（0.0.50 集中修复：状态条
   `_statusSource` + `_statusArgs`、`SettingOption` 计算属性、`TextTemplate` 等）。
   `LocCore.Key("...")` 显式标记仅被 `SetStatus` 类接口引用的键，供 `build_keys.py` 收集。

### 加新文案的标准流程

```powershell
# 1. 改代码（XAML 用 {loc:Loc}，C# 用 Loc.T / Loc.F）
# 2. 重建键清单（会把新文案收进来）
python tools\i18n\build_keys.py
# 3. 给 7 份语言包补译文（zh-CN 不用，它是基线）
#    —— 手改 JSON 或写一次性脚本，术语查 tools\i18n\GLOSSARY.md
# 4. 质量闸门：必须全 PASS 才算完
python tools\i18n\verify_packs.py
# 5. 真机目检（排版 / 字体 / RTL）
dotnet build tools\LocShot\LocShot.csproj
tools\LocShot\bin\Debug\net472\LocShot.exe
```

`verify_packs.py` 检查六项：漏翻、多余键、**占位符不一致**（`{0}` 少了会丢数据、
多了会显示字面量）、空译文、译文残留中文、文字体系是否正确（防"整包贴英文"）。
**占位符数量必须与原文完全一致**，顺序可以按语序调整。

### 改完要额外验证的两件事

- **切换即时生效**：`tools\LocSwitchTest` 用**同一个窗口对象**切换 中文→英文→维吾尔文→中文，
  断言 `FlowDirection` 与 `IsRtl`。三张截图能看出"文案变了、方向变了、窗口没重建"。
- **日志也翻译**：改 Business / Infrastructure 的日志后，把 `appsettings.json` 的
  `Ui.Language` 改成 `en-US` 重启，看 `data/logs/*RunLog.txt` 是不是英文。

### 坑位（都踩过）

| 症状 | 根因 | 正确做法 |
| --- | --- | --- |
| 界面出现空白块，不是中文原文 | `DynamicResource` **找不到键时变空值**，不会回落原文 | 资源字典必须**先用全量键清单铺底**，再用语言包覆盖（`Loc.ApplyDictionary`） |
| 切完语言"一半译文一半旧中文" | ① 工位状态是缓存字段；② `LocalizedOption.Display` 是计算属性 | `MainViewModel.OnLanguageChanged()` 里主动重算状态 + 逐个 `RefreshDisplay()` |
| 切英文后启动日志还是中文 | `Loc.Initialize` 在 `Host.Initialize` **之后**，宿主初始化期间写的日志已固定 | 先 `PeekConfiguredLanguage()` 轻量预读配置，把语言装好再初始化宿主 |
| 泰文/藏文/维吾尔文显示成方框 | 雅黑回退链里没有这些字形 | 语言包按语种覆盖 `Fn.UiFont`（Leelawadee UI / Microsoft Himalaya / Microsoft Uighur） |
| 维吾尔文没镜像 | `Window` 的隐式样式在 WPF 里**不生效**（Window 不是 Control） | 代码里设 `FlowDirection`：已开窗口遍历改 + `Window.Loaded` 类处理器兜底新窗口 |
| `Style.Setter.Value` 里写 `{loc:Loc}` 抛 `XamlParseException` | Setter.Value 不接受标记扩展包装 | 用两个 TextBlock + `Visibility` 转换器分支 |
| 下拉里显示 `__all_stations__` | 哨兵值直接当显示文本 | 用 `LocalizedOption`（`Key` 稳定 + `Display` 跟随语言），`ItemTemplate` 绑 `Display`（v0.0.64 已删 `FilterValueConverter`） |
| 切泰语/俄语等后运行日志仍输出中文，`build_keys.py` 也收不进这些键 | 日志、通知、异常提示直接写裸中文字符串，没包 `LocCore.T/F`（不是语言包漏翻） | 所有写进日志、通知、错误提示的中文一律整句 `LocCore.T("...")` / `LocCore.F("...", args)`，禁止先拼接中文片段再查表（v0.0.55 已全量接入 Domain / Business / Infrastructure） |
| 用中文前缀/文案做程序判定（`Note.StartsWith("重发")`）切外语后分支静默失效 | 把中文当机器可读标记 | 改用固定标志/枚举：`CommTraceEventArgs.IsResend` 由 `ResendScheduler.RaiseTrace` 置位、`AppHost` 读 `e.IsResend`；任何判断分支不碰文案 |
| 数据查询页筛选下拉切英文后仍显示中文「全部工位/全部结果」 | 显示靠 `FilterValueConverter` 在 `Convert` 里调 `Loc.T`，绑定源是哨兵字符串，切语言后源值没变 → 转换器不会被重新调用；`RefreshLanguage()` 只通知 `StationFilter` 也不触发 `ItemTemplate` 重算 | 下拉项统一用 `LocalizedOption`（`Key` 稳定比较 + `Display` 计算属性），切语言调 `LocalizedOptions.RefreshAll`；不要再让值转换器承担"随语言变化"的显示（v0.0.64 已删 `FilterValueConverter`） |
| 键目录文件的文案漏进 `_keys.json` | `SettingLabels.cs` / `ProtocolCatalog.cs` 的中文是**数据键**（由 `LocCore.T(LabelKey/TipKey)` 动态查表），不是 `LocCore.T` 的直接字符串第一参数 | 键目录加入 `build_keys.py` 的 `CATALOG_FILES` 整文件收字面量；`SettingLabels` 的中文是键本身，**不需要再包一层 `LocCore.T`** |
| 系统异常文本匹配被误翻后判断失效 | `LinkErrors.IsReadTimeout`（Socket 10060）与 `ReaderProbe` 的「拒绝 / 超时 / 无法访问」是对操作系统异常文本做技术匹配 | 这 4 处保留中文并注释说明不译；新增超时/拒绝判定一律看错误码（`SocketError`），不靠文本 |
| 出厂配置 / 用户配置数据被扫进待翻清单 | `DefaultSettingsFactory` 146 条、公司名「华际光电」、产线名「2# 总装线」、设备名（`设备一`…）是数据不是界面文案 | 按「不翻译的东西」保留；切语言后日志里设备名仍原样属于正常 |
| 日志国际化改完没验到真日志 / 语言包缺译文 | 只跑构建没看真实输出；新增键后没补 7 包 | 改完必须 `python tools\i18n\verify_packs.py` 七包全 PASS（当前各 1759 条）；再把 `Ui.Language` 切 `th-TH` 启动，确认 `data/logs/*RunLog.txt` 新增行无中文（仅子模块 Debug 授权行与配置数据例外），验完把配置改回 `zh-CN` |
| 重跑旧补丁脚本后日文/繁体出现已修掉的旧译文、清单多出废弃键 | 原 `tools/i18n/patch_fixed_labels.py` 硬编码旧译文强制覆盖各语言包，且仍含 v0.0.61 已删的「全部级别」键；`build_keys.py` 已能收全 `LocalizedOption` / 状态词等所有活键 | 该脚本已删除；只跑 `build_keys.py` + 手工补 7 包；补翻译只缺什么补什么，不要用脚本覆盖已有译文 |

### 不翻译的东西（有意为之）

- **用户配置数据**：设备名、工位名、公司名、产线名——现场自己填的内容，切语言后保持原样。
- **技术标识**：MES / RFID / EPC / TID / TCP / IP / HEX / 配置路径 / 正则 / 命令字。
- **日志里的原始报文**：十六进制串、EPC 原文（排障要对得上抓包）。

## 铁律（违反即返工）

1. **文件编码必须 UTF-8**。写文件用 write/edit 工具。
   **禁止用 PowerShell `Set-Content`/`Out-File` 处理含中文的 XAML/C#**——PS 5.1 会按 ANSI
   解码 UTF-8 文件再写成 GBK，中文注释直接变乱码（本项目 `ThemeLight.xaml` 曾中招，
   注释变成 `鍩虹鑹叉澘`，代码虽没坏但注释全废）。
2. **XAML 注释里禁止连续 `--`**（XML 规范不允许，MSBuild 报 `MC3000`）。
   分隔线用 `====` 或 `---`（单个连字符）。
3. **主题键必须用 `DynamicResource`**，绝不用 `StaticResource`。换肤靠替换
   `MergedDictionaries` 里的字典实现，`StaticResource` 在解析时就把值固化进控件，
   之后换字典完全不生效。
4. **`ConverterParameter` 不要写 `invert`** 这种裸值——XAML 属性里的逗号会被解析器
   当分隔符，报 `MC3000 Name cannot begin with '{'`。用 `InverseBool` 转换器代替。
5. **资源键的类型必须与目标属性匹配**：
   - `Border.CornerRadius` 要 `CornerRadius`，不是 `sys:Double`；
   - `Padding`/`Margin` 要 `Thickness`，不是 `sys:Double`；
   类型不符会在**运行期**抛"「12」不是属性「CornerRadius」的有效值"并弹运行错误框
   （编译期查不出来，只有打开那个窗才炸）。
6. **改动后必须构建验证**：`dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error。
   SDK 风格工程新增文件有时漏编（增量构建不发现），报"成员不存在"时删
   `src\RFIDPostPro.App\obj` + `bin` 后重建。
7. **UI 改动必须真机截图目检，且新增控件前先查库**。本项目 UI 坑位多（见下节），只靠读代码
   判断"应该没问题"基本都会漏。截图用 `agent-desktop` 的 `screenshot`，发现不对当场修。
   新建任何控件/样式/转换器前，先读
   `ThirdParty/Kaleidoscope/Kaleidoscope.UI/WPF/AGENT_UI_GUIDE.md`，并跑
   `python ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\tools\kx_ui_audit.py src --strict`；
   库内有对应物就直接用（本项目只复用行为/结构类，不合并库样式族，理由见复用矩阵）。
8. **不主动 commit/push**，除非用户明确要求。
9. **改动默认不考虑向后兼容**（未上线、无存量包袱）：删旧逻辑一律不留兼容分支。
10. **运行配置不当源码改**：`00_ExeBuild\` 是编译输出兼运行目录，
    `appsettings.json` / `data/` / 日志都是运行数据，改配置改那边的文件，别在代码里写死。

## 已知 UI 坑位（血泪，改界面之前先读）

| 症状 | 根因 | 正确做法 |
| --- | --- | --- |
| 弹窗一打开就弹"运行错误：12 不是 CornerRadius 的有效值" | 资源键类型错（`sys:Double` 赋给 `CornerRadius`） | 键定义成 `<CornerRadius x:Key="...">12</CornerRadius>` |
| 浅色主题下弹窗标题栏变白、白字看不见 | 库 `TitleBar.ApplyTitleBackground` 在 `TitleBackground` 为 null 时执行 `ClearValue`，把键引用清掉了 | 每个 `ChromeDialogWindow` 都写 `TitleBackground="{DynamicResource Brush.HeaderGrad}"` |
| 浅色主题下弹窗还是深色 | `DialogShell.xaml` 里颜色写死成深色值 | 深浅两套：`DialogShell.xaml` + `DialogShellLight.xaml`，`ThemeService` 同时替换 |
| 切主题后弹窗外壳没变 | `ThemeService` 按路径匹配字典时用了 `/DialogShell`，但 `App.xaml` 里是相对路径 `Themes/DialogShell.xaml`（无前导斜杠） | 匹配串用 `DialogShell`（不带斜杠） |
| 页面内容全空、绑定全失效 | 页面的 `DataContext` 绑成了主 VM 而不是子 VM | `DataContext="{Binding Overview}"` 这种，不是 `{Binding}` |
| 日志有数据但中间盖着"还没有日志" | `Rows` 变化后没 `Raise(nameof(IsEmpty))` | 每次增删行都显式通知 `IsEmpty` |
| 切换筛选后历史全没了 | 筛选时直接 `Rows.Clear()` 把唯一数据源清了 | 全量缓冲 `_buffer` + 视图 `Rows` 两级，切筛选只重建视图 |
| 同一按钮在无障碍树里重复 N 份 | N 个页面 View 同时挂在视觉树上 | 用 `ContentControl` + `DataTemplate`，只实例化当前页 |
| 表格里每行按钮都叫"详情"，无法定位 | 按钮无障碍名相同 | 绑 `AutomationProperties.Name` 带上行标识（如"详情：设备一"） |
| 弹窗内容区出现不必要的滚动条 | 窗口高度比内容矮 1px | 把窗口 `Height` 调大到内容刚好不滚 |
| 空态提示和表格/内容区同时显示、叠在一起 | `InverseBool` 转换器返回 `bool`，直接绑 `Visibility` 类型不匹配，绑定**静默失败**并回落默认值 `Visible` | 要"取反后控制显隐"就在 VM 上写一个正向布尔属性（`HasGroups` / `HasReaders`），绑 `BoolToVis`；`InverseBool` 只用于 bool 到 bool 的场景（如 `IsEnabled`） |
| 表格里一排输入框的无障碍名全是同一句 ToolTip，自动化工具报"无法唯一定位" | 单元格输入框没设 `AutomationProperties.Name`，UIA 回落到 `ToolTip` 文本 | 每行输入框绑带行标识的名称（如"设备一 天线 0 工位号"），由行 VM 拼好 |
| 弹窗阴影底部一条直边灰带、上边完全没影 | `Fx.WinShadow` 的 Blur/Depth 超出库给阴影留的画布（`KxShellDefaults.ShadowMargin` 默认 14px），模糊被窗口矩形硬裁 | 阴影参数必须活在 14px 内：`BlurRadius ≤16`、`ShadowDepth ≤3`（本项目 0.0.3 定为 16/2）。**不要靠加大 `ShadowMargin` 换"更柔的阴影"**——留白从内容区让出，实测调到 18px 时「关于软件」弹窗内容溢出、出竖向滚动条 |
| 断线横幅压住 KPI 卡片上沿 | 横幅和 KPI 都在 `Grid.Row=0` 且用了负 Margin | 横幅占独立一行，KPI 顺移 |
| 库的子类控件设了 `Foreground` 不生效、图标发黑 | 子类没重设 `DefaultStyleKeyProperty`，继承了父类的样式键，`Generic.xaml` 里给子类写的默认样式永远不应用 | 每个下沉子类静态构造里都要 `DefaultStyleKeyProperty.OverrideMetadata(typeof(子类), new FrameworkPropertyMetadata(typeof(子类)))` |
| 点主题按钮"闪一下又变回去" | 宿主给按钮同时绑了 `Click`/`Command` 切主题，与控件内部在动画中途翻转 `IsDarkTheme` 互相覆盖 | `KxThemeSwitchButton` 只做 `IsDarkTheme="{Binding IsDarkTheme, Mode=TwoWay}"`，不要再绑任何切主题的命令 |
| 齿轮图标与主题按钮的"太阳"分不清（深色主题下尤其） | 线性齿轮（描边）无论"外圈 + 短齿"还是"盘面连体齿"，小尺寸下都只剩圆环轮廓，与太阳同构；手工矢量在 15~20px 也做不出字体字形的齿形细节 | 设置按钮用**字体齿轮字形**（WPF `Content` 放 `TextBlock`、WinForms `KxIconButton.GlyphText`）：`Segoe MDL2 Assets` 的 **U+E713**（Windows 系统设置同款：粗环 + 8 枚宽方齿 + 中心点）、16px、壳 32px。早期试过 U+2699（⚙，Segoe UI Symbol）——齿细环薄，32px 下仍像太阳，已废弃；**不要再用几何复刻字形**。改字形后必须与 `KxThemeSwitchButton` 并排截图对照。点击转圈从当前角续转、落点 = 齿位 + 360°（结束按鼠标悬停态归位）；另注意 8 齿的 45° 是**对称等价角**（悬停预转终态与 0° 视觉一致，有意为之不歪），不能靠静态截图验证悬停动效 |
| 流水/列表最后一行多一条横线，底部显得厚重 | 每行都画了下边框，设计稿 `.fl:last-child` 是 `border-bottom: none` | 行 `BorderThickness` 必须写进 Style 的 Setter（本地值优先级高于 Style），再用 `DataTrigger` 绑 `IsLast` 覆盖为 `0` |
| 设计稿某页内容一多，页脚整条消失 | `.app-main` 是纵向 flex 的子项，默认 `min-height:auto` 会被内容撑高，超出 `.app` 的 `overflow:hidden` | `.app-main` 必须写 `min-height:0`（设计稿 `ui_design_mockups_v2.html`） |
| 设计稿导航图标/文字丢失、页面渲染出 `"devic` 之类残字 | 用整段正则替换 HTML 结构时把 `<a>` 标签与文本顺序改坏 | 改设计稿的块级结构用「定位起始索引 → 整块替换」，替换后必须刷新目检，不要用跨标签的正则 |
| 图标显示成空心方框（tofu） | 用了微软雅黑回退链里没有的符号（实测 `⚿` U+26BF），WPF 缺字形不报错只画方框 | 图标优先用项目里已验证的几何符号（◐ ◈ ⇄ ≡ ⚠ ✓）；确实需要特定图形时用 `Segoe MDL2 Assets` 码位（锁 `&#xE72E;`），并显式写 `FontFamily="Segoe MDL2 Assets"` |
| 构建报 MC3024「Style 属性已设置」 | 同一个 Border/TextBlock 既写 `Style="{StaticResource X}"` 又在元素里写 `<Border.Style>` | 只能二选一：元素内写 `<Border.Style><Style BasedOn="{StaticResource X}">`，外层不要再写 Style 属性 |
| 目检时 Popup / 齿轮菜单截不到 | Popup 是独立 HWND，`screenshot --window` 只抓主窗 | 用整屏截图（`--screen 0`）目检；Popup 的菜单项要加 `AutomationProperties.Name`，否则 UIA 名为空、自动化点不到 |
| 切深浅色后日志正文 / 诊断报文变成看不清的深色 | VM 用 `ThemeService.GetBrush("FgBrush")` 拿到的是**一次性画刷快照**；换肤只替换资源字典，快照不跟着变 | 颜色一律在 XAML 用 `DynamicResource` + `DataTrigger` 按状态分支；必须由 VM 计算的颜色（如顶栏采集胶囊）在 `ThemeService.Changed` 里重算并通知 |
| 离屏截图 harness 一启动就抛「找不到资源 Themes/*.xaml / assets/app.ico」 | `App.xaml` 与 `MainWindow.xaml` 里的**相对资源 URI 按入口程序集解析**；harness 的入口是 UiShot.exe，不是 RFIDPostPro.exe。`Application.ResourceAssembly` 在 Application 实例创建后不可再改 | harness 里手动加载三个主题字典（绝对 pack URI 显式带 `RFIDPostPro;component`），并把 `/Assets/app.ico`、`app-64.png` 以同路径 `<Resource Include ... Link="Assets\..." />` 链进 harness 项目；不要改主程序 XAML |
| 按 Alt/Tab 时按钮外圈出现 1px 黑色虚线 | 自定义 `Style` 没设 `FocusVisualStyle`，继承系统默认焦点视觉；系统模板（Calendar/DateGrid/库控件）从 `SystemParameters.FocusVisualStyleKey` 取默认值 | `Controls.xaml` 定义 `AppFocusVisual`（主色半透明圆角描边），所有自定义样式加 `FocusVisualStyle` Setter；再用 `<Style x:Key="{x:Static SystemParameters.FocusVisualStyleKey}" BasedOn="{StaticResource AppFocusVisual}" />` 覆盖系统键兜底。焦点框只在键盘导航时出现，静态截图看不到，必须真机按 Tab 目检 |
| 按 Alt 后弹窗/窗口出现一圈系统黑色虚线焦点框且一直不消失（点空白后尤其明显） | 不是按钮的 `AppFocusVisual`（那是紫色圆角框），而是 WPF 把单独的 Alt 当「显示键盘线索」切换信号：本程序无菜单栏，Alt 松开后焦点落在窗口/空白时画系统虚线焦点框并残留。在 `HwndSource` 钩子里吞 `WM_SYSKEYDOWN/WM_SYSKEYUP(VK_MENU)` 无效（WPF 键盘输入走 `InputManager`） | `App.OnStartup` 订阅 `InputManager.Current.PreProcessInput`：`KeyEventArgs` 且 `Key == Key.System` 并 `SystemKey == Key.LeftAlt \|\| Key.RightAlt` 时只设 `ke.Handled = true`；**不要 `e.Cancel()`**——取消整条输入会让 WPF 内部 Alt 修饰键状态收不到抬起而残留，紧接着第一次 Tab 被当 Alt+Tab 不生效。Tab 的 `AppFocusVisual` 紫框保留；Alt+F4 / Alt+Tab 等组合键 `SystemKey` 是目标键码不受影响（v1.0.17 真机截图验证） |
| 输入框聚焦时像"双框/重影"（外圈淡紫 + 内圈紫） | 输入控件模板在 `IsFocused` 时已把边框换主色，Style 又挂了 `AppFocusVisual`（`Margin="-3"` 的外圈描边），两层叠加 | 输入类控件（`TextBox` / `PasswordBox` / `DatePicker` / `ComboBox`）一律 `FocusVisualStyle="{x:Null}"`，聚焦只靠模板边框；`ComboBox` 模板补 `IsKeyboardFocusWithin` 触发器；只读框（设备码）也不挂 |
| 通讯诊断页抓包几分钟后滚动卡顿 | `ScrollViewer + ItemsControl` 不虚拟化，5000 行 `TextBlock+Run` 每次追加/滚动都全量重排 | 报文流用虚拟化 `ListBox`（`VirtualizingStackPanel.VirtualizationMode=Recycling`），`ItemContainerStyle` 去掉选中/焦点外观；自动滚底要递归查找模板里的 `ScrollViewer`（`x:Name` 拿不到） |
| 诊断页"校验失败"永远 0、"只显示异常"永远空 | 异常标记只在 `Transact` 返回 null 时推断，重试成功后校验失败丢失；`ReaderPoller.RaiseAttempt(..., false)` 恒 false | `IReaderClient.FrameIssue` 在客户端内部检测并上报校验失败/结构不合法；无应答补一条 `RaiseAttempt(false, null, "无应答：...", true)`；`CommTraceEventArgs.IsChecksumFailure` 单独统计 |
| 默认主题改浅色后启动仍闪一帧深色 | `/App.xaml` 的合并字典写死深色，`UiSettings` 构造函数默认 `dark`，`ThemeService.IsDark` 默认 true | 三处同时改：`App.xaml` 合并 `ThemeLight.xaml` + `DialogShellLight.xaml`、`UiSettings.Theme="light"`（只有明确 `dark` 才深色）、`ThemeService.IsDark=false` |
| 弹窗标题栏配色突兀、与主窗不像一个软件 | `DialogShell*.xaml` 的 `Brush.HeaderGrad` 写死紫→青渐变，与主窗顶栏 `BarBrush`（纯色）不是一套 | `Brush.HeaderGrad` 改成淡紫品牌调纯色（深 `#171334` / 浅 `#F1EDFD`），靠 `Brush.TopbarBorder` 底边线分隔；同时 `Brush.TopbarFg` 必须深浅两套（浅色底上白字看不见），并补 `Brush.Shell.TitleSubFg`（库 TitleBar 副题色，取不到就回落白字） |
| 弹窗"上圆下方"、下两角是方的 | WPF 的 `Border.CornerRadius` **只裁自身背景、不裁子元素**；弹窗内容根是实底 `Grid`（`Background=PanelBrush`），把库骨架卡片下两角的圆弧填成了方角 | 复用库 `KxShellDefaults.UseContentClip = true`（`App.OnStartup` 设一次，全部弹窗生效）——库会给内容挂 `RectangleGeometry` 圆角 Clip，半径=外弧−1px 边框内缘弧。**不要自己写裁剪代码**，库里已有根治开关 |
| 卡片四角"圆角残缺"：圆弧被内部方形底色盖住/溢出 | 同根因：卡片 `Border.CornerRadius="13"` 不裁子元素，`ClipToBounds="True"` 又只是矩形裁剪。卡头（`BandHeader`）/表头/底栏自带 `Panel2Brush` 方形背景，直接盖掉 1px 圆弧并溢出圆角外 | 卡片 `Border` 套 `AppCard` / `AppCardPad0` 样式（`Themes/Controls.xaml` 已在样式里挂 `ui:KxRoundedClip.ContentClip="True"`，库 V2.10.8 附加属性）：自动给 `Border.Child` 裁内缘圆角，半径 = 外圆角 − 边框 − 内边距（13 − 1 = 12），随主题/圆角/边框/内边距/换 Child 自动重算。**贴边卡片用 `AppCardPad0`（Padding=0）**；新卡片不要再逐子元素手写 `ui:KxRoundedClip.Radius="12"`（v0.0.52 已统一改套样式并清除手写）；**不要挂在卡片 Border 自身**（会裁掉 1px 边框圆弧）；整窗弹窗四角仍走 `KxShellDefaults.UseContentClip` |
| 弹窗标题图标在浅色主题下糊成一团 / 挤占标题 | `TitleIconChar` 用字符渲染，各弹窗各自选符号，观感不统一 | 12 个弹窗统一**不设 `TitleIconChar`**，标题栏只留标题 + 副题 + 关闭钮 |
| 登录弹窗塞满冗余文案、窗口过高 | 品牌区 + 说明 + 出厂账号提示 + "回车直接登录"脚注堆在一起 | 只留账号/密码/错误提示三块，窗口按内容收缩（440×330）；出厂账号提示不要写在屏幕上（现场屏幕会被拍到），由管理员当面交付 |
| 给页面加了"仅 dev 可见"的入口后，截图工具截出来的还是旧页面 | `MainViewModel.SelectedPage` 里加了 `if (value == AppPage.Diagnostics && !IsDeveloper) return;` 拦截，UiShot harness 没登录 dev，跳转被静默吞掉，**截图不报错但内容是上一页** | 离屏截图 harness 必须真实登录：`host.Accounts.Verify("dev","dev123")` + `Reflect.Call(vm,"SetCurrentUser",acct)`。凡是"入口按权限隐藏"的页面，改完都要**重新截图核对图里是不是那一页** |
| README 截图里工位/映射是老口径，与现场配置不符 | `JsonConfigRepository` 的相对路径按**程序集目录**解析，UiShot 传 `"appsettings.json"` 读到的是 `UiShot/bin/.../appsettings.json`（构建时复制的旧副本），不是运行目录 | harness 用绝对路径：`host.Initialize(Path.Combine(root, "00_ExeBuild", "appsettings.json"))`；截图工具不要自己铺演示映射（`SeedExampleMappings` 已删除），直接用出厂配置截图 |
| 映射页顶部标签/概览摘要在空口停用时误导（"全部启用""46 / 48 已映射"） | 标签只判 `AllMapped`（有没有工位号），不判启用；概览把"已映射"和"已启用"混成一个数。逐口表 48 口全映射、2 个空口不启用，于是显示成"漏配 2 个口" | 标签改「全部已映射」；概览分三态：全部启用→`48 个天线口`、全映射但有停用→`46 / 48 个天线口启用`、真有未映射→`X / 48 个天线口已映射` |
| 摘要结论靠 `Detail.Contains("没有同网段")` 判断，改文案就静默失效 | 把中文提示语当机器可读标记用，提示一改字判断就失效，把"网段配错"误报成"设备没上电" | 引擎结果对象带固定 `Tag`（如 `subnet-mismatch`）给分支判断用，中文 `Detail` 只给人看；判断分支不碰文案 |
| 「一上报就断开」分不清是报文格式问题还是端口上的服务不对 | 只发一帧永远无法区分：①报文格式不被接受（对端 `close()` 回 FIN）②6001 上不是 MES 应用（RST）③策略拒绝。三者都表现成"没有回包"，处置却完全不同 | 必须做**对照实验**：加一组「只连接不发送」。在**先暂停生产 MES 连接**的前提下，它也被断才可归因到链路/服务端拒绝（`MesProbeRunner`，调试助手「MES 上报」分段）。结局必须分 `有回包` / `FIN` / `RST` / `超时` 四类，不能混报"无回包" |
| 报文流里出现"对照诊断 [1]~[6] 发送"，但对照组已 RST、诊断表全是「跳过」 | `PublishVariantFrames` 对 `Skipped` 也按变体 payload 发假"发送"帧；实际一字节没发（2026-12-18 现场假抓包） | 发送帧必须以 `MesProbeResult.Sent`（`stream.Write` + `Flush` 成功才置位）为准，不能只看变体有没有 payload（v0.0.53）；`RunAll` 对被短路跳过的组不再空等 200ms |
| 诊断结论说"6001 不接受本机连接，与报文格式无关"，但程序其实连着生产连接 | 诊断是独立第二连接：生产连接在线时服务端若限制单连接就会 RST 对照组；变体 1~6 又被短路没真发，报文格式根本没被验证 | 诊断前必须暂停生产 MES：`AppHost.PauseMesForDiagnostics`（停 `ConnectionMonitor` 重连 `SetMesPaused` + 停 `ResendScheduler` 发送 `SetPaused` + 断开当前连接），`finally` 调 `ResumeMesAfterDiagnostics`；`TryConnectMes` 暂停期间连上会立刻断开；结论不得再断言"不接受本机连接"（v0.0.53） |
| 分段按钮文字塌成 0 宽、胶囊变成小方块 | `RadioButton` 模板里用 `TemplateBinding Content`，而 `Content` 挂的是 `{loc:Loc}`（内部转 DynamicResource）。TemplateBinding 是编译期单向优化，不做类型转换也不跟随资源更新 | 模板里改用 `Text="{Binding Content, RelativeSource={RelativeSource TemplatedParent}}"` |
| 界面文案整片空白、不是中文原文 | 新增的 `{loc:Loc 'xxx'}` 键没进语言包（`_keys.json` 未重建 / 语言包缺条）。`DynamicResource` 找不到键时**变空值**，不会回落原文 | 加文案后必须 `python tools\i18n\build_keys.py` → 补 7 个语言包 → `verify_packs.py` 全 PASS |
| 离屏截图里所有文案都是空白 | UiShot 没有走 `App.xaml.cs` 启动链，`Loc.Initialize` 没被调用，资源里没有语言键 | harness 里补 `Loc.Initialize(host.Settings.Ui.Language)`（`tools/UiShot/Program.cs`） |
| `KxLiquidGlassBar` 整条看不见 | 它是 `Panel`，`MeasureOverride` 累加子项 `DesiredSize`；放在 `Width="Auto"` 的 Grid 列里且子项宽度未定时，会量出 0 | 放进 `Auto` 列前先确认子项内容能算出宽度；**不要**给整条或子项写死 `Width`（长文案会被裁成空白） |
| 点主题按钮后页面要等一下才变色、像卡了一下 | ① `KxThemeSwitchButton` 浅→深原来等到动画中段（0.28s 后）才换字典；② `ApplyTheme` 里同步写 `appsettings.json` + 日志 flush（首次实测 ~50ms）；③ 还顺手刷了与主题无关的 `Settings.RefreshFromHost()`（读文件/验签） | 换肤点放在点击第一拍（动画继续播）；配置落盘一律 `Task.Run`；换肤路径只做换字典 + 顶栏文案，不做 IO / 不刷无关页 |
| 登录后人物图标和账号名看不出权限 | 统一用品牌紫 `PrimaryBrush`，三档角色没有区分 | 顶栏按 `AccountRoleTone` 分支着色（`DynamicResource`，禁用 VM 画刷快照）：普通=灰 `Muted`、管理员=蓝 `Info`、最高权限=橙 `Warn`；修改密码弹窗/用户管理的角色胶囊同一口径 |
| 权限不同、区块多少不同的弹窗底部总有一大块空白（如用户管理非 dev 看不到"添加用户"） | 窗口写死 `Height`，内容少了也照样占满 | 内容高度随权限/数据变化的弹窗用 `Width` 固定 + `SizeToContent="Height"`，不要靠 `VerticalAlignment=Center` 把空白摊到上下 |
| 弹窗右上角 × 悬停是浅蓝、不是宿主配的红色 | 库 `TitleBar` 三钮只设了 `Background`，WPF 默认 Button 模板由系统主题画 hover chrome，红色被压在下面 | 通讯库 V2.6.4 起三钮自带最小 `ControlTemplate`（Border + ContentPresenter + TemplateBinding），**不要删这段模板**；自己写系统钮同理，必须给模板 |
| 账号/登录按钮点击左右摇摆，观感像"抖动" | `KxIconButton.ClickMotion="Wobble"` 是"提醒/呼叫"语义（手机配对），常规入口用它会抢注意力 | 常规入口用 `ClickMotion="Nod"`（V2.6.4 新增，垂直轻点头）+ `MotionDuration="0.36"`；Wobble 只留给需要提醒的按钮 |
| 同一站接缓存 + 人工两个读点，缓存先读到时人工位被 120 秒去重吞掉 | 去重键是「载体 + 工位号」，不区分读点；两个读点填同一工位号时先读到者占窗口，后者被判 `Duplicate` | 新口径进站 `41XX` / 出站 `41XX_1` 工位号不同，两个读点都上报也不会互吞；若现场仍把两个读点填同一工位号，才用读点级「上报」临时关掉一个（仍轮询/计数，但不占去重窗口）。默认所有启用读点都上报 |
| 通用消息弹窗（ShowMessage）多行文案被裁，只能看到前两行、也没有明显滚动条 | `MessageDialog.xaml` 写死 `Height="200"`：标题栏 46 + 按钮行 + 上下边距吃掉一大半，内容区只剩约 70px（3 行） | 固定 `Width` + `SizeToContent="Height"` + `MaxHeight`（620）；内容区本来就是 `ScrollViewer`，超长自动滚动，短消息靠 `MinHeight` 保底。**不要把 Height 写死** |
| 设备页/工位页改了输入框，界面显示变了但配置没变、或改一半就被写进配置 | 行内编辑是**草稿模式**：`NameInput`/`IpInput`/`StationIdInput` 等只是 VM 草稿，`ApplyToConfig()` 只在点「保存修改」时调用；若在 `LostFocus` 里提交，失焦即生效，等于回到"改完立即写配置" | 输入框只绑草稿属性（`UpdateSourceTrigger=PropertyChanged`），**不要在 LostFocus/TextChanged 里写配置**；保存时先整表 `Validate()`，全通过再 `ApplyToConfig()` + `SaveConfigOnly`/`SaveAndApply` |
| 设备页点保存后，工位映射页刚改的草稿全没了 | 设备保存会 `Stations.Reload()`（设备名/顺序变了必须重建分组），工位页未保存草稿被静默丢弃 | `DevicesViewModel.Save()` 开头检查 `_main.Stations.HasUnsavedChanges`，有草稿就拦下并在状态条提示"请先保存或还原工位映射" |
| 改工位号后名称不跟着变，或把用户手改的名称覆盖掉 | 工位名称按工位号共享，但用户可能想给同一工位号起不同别名 | 行 VM 记 `_nameTouched`：名称框被手动改过就置 true；改工位号时只有 `!_nameTouched` 才自动带名（先查其他行草稿，再查 `Settings.Stations`）；`RevertStationName()` 要把标记复位 |
| 账号按钮点了没反应 / 还是弹旧账号中心 | 账号中心已删除，拆成「修改密码」弹窗 + 顶栏账号下拉菜单；旧的 `AccountCommand`/`ShowAccount` 已不存在 | 入口矩阵：未登录点账号=直接弹登录框；已登录=展开 `AccountPopup`（修改密码 / 用户管理仅 dev / 切换账号 / 退出登录）。切换账号走 `LoginCommand`，取消保持原登录态；退出登录走 `LogoutCommand`，不二次确认 |
| 弹窗菜单项点一下没关、要点两下 | `Popup` 的 `StaysOpen="False"` 只对外部点击生效，菜单项自身的 Click 不会自动收起 | 每个菜单项 `Click="OnAccountMenuActionClick"`（或 `OnSetMenuActionClick`），handler 里先 `popup.IsOpen = false` 再让 Command 执行 |
| 总览读写器区设备一多就把实时日志挤扁 | 读写器区原来是 `ItemsControl` + `UniformGrid Columns=2` + 卡片高度 `Auto`，设备数无上限，8 台就占 8 行 | 读写器区**折叠**：最多显示 6 台（`MaxVisibleReaders`，与列数配合成整齐矩形），超出折叠成卡底提示行「还有 N 台未显示：…」+「查看全部设备」；列数按可见台数自动选 2/3 列；卡内 `ScrollViewer` + 卡 `MaxHeight=320`、日志区 `MinHeight=180` |
| 折叠提示行把「查看全部设备」链接挤出可视区 | 提示文案列了 4 个设备名，占满整行宽度 | 折叠提示**只列前 2 个名字**（多的用「…」），完整清单去设备页看；文案与链接之间留 10px |
| 停用设备在总览显示成红色「断线」 | 卡片只判 `IsConnected`，停用设备自然落进"不在线"分支 | 停用 = 灰（`IsDisabled` → `MutedBrush` + 文案「停用」），断线 = 红（`NgBrush`）。停用设备**不占可见名额**（`BuildReaders` 两遍扫描：启用优先），否则会出现"在用的设备没显示、提示却说还有 N 台" |
| 通用配置页一打开就抛「无法对只读属性 EpcOutput 进行 TwoWay 绑定」 | `TextBox.Text` 默认 `TwoWay`，绑到只有 getter 的结果属性上，运行期直接抛 | 只读结果框一律写 `Mode=OneWay`（`ProtocolView` 的四个试算结果框） |
| 通用配置页某些项改了一个、另一组也跟着变/消失 | 字段清单里的 `Show` 条件读的是草稿，编辑后没有重算 | `ProtocolViewModel.OnFieldEdited` 里统一 `RefreshVisibility()`，新增条件显隐不要绕过它 |
| 设备断线时点「详情」要卡 2~3 秒，在线时正常 | 弹窗绑定 `LastError`，而 `ReaderClient.LastError` 用 `lock (_sync)` 同步读；断线时轮询线程每轮都在 `EnsureConnected` 里持锁做最长 `ConnectTimeoutMs`（3000ms）的连接尝试，UI 线程跟着抢锁被卡住（实测 2515~2903ms） | 给界面看的通讯状态属性（`LastError` 等）一律 **`volatile` 字段无锁读**，写入仍在通讯锁内；只读快照，不拿通讯锁。详情弹窗打开后订阅 `ReaderStateChanged` 刷新，关闭时 `Dispose` 退订 |
| 未接线的工位在总览标红「断线」，现场以为设备坏了 | 工位状态只判「映射的读点是否在线」，0 个启用读点时 `IsStationOffline()` 恒为 true | 先判 `HasAntennas`（启用读点数 > 0）：为 0 显示灰色「未接入」，表脚单独统计；断线仅用于"接了但连不上" |
| 总览工位显示「超时」「停滞」（如昨天 15:21:43）被客户当成 bug | 旧口径有「30 分钟=超时」「≥5 分钟=停滞」档：跨天只清今日计数、保留 `_lastReadAt`，昨天读到过今天没再读到 → 超时/停滞；而本次运行从未读到反而显示「空闲」，容易被误读 | 2026-12-23 起**取消「超时」「停滞」两档**：`StationRowViewModel.HoldActiveSeconds=30` 单阈值（<30 秒=在读，≥30 秒含从未读到=空闲），Tick 与 `RegisterRead` 共用唯一常量；跨天时「最近一次读取」显示 `MM-dd HH:mm:ss`（当天仍 `HH:mm:ss`），日切 `ResetTodayCount()` 通知重算；不再出现黄色告警感状态；完整判定、数据来源（只认生成读取记录的时刻，与 MES 返回 ERR 无关）与跨天/重启语义见 `Docs/00_项目总纲.md` §5.1；改阈值要同步图例、7 个语言包、设计稿。**来源是本项目首版自建的展示口径（v0.0.1 即有），不是旧线程序逻辑**（旧线 LabVIEW 程序无此判定，只参考协议/工位号/日志） |
| 同站启用读点离线却显示「空闲/在读」、不报断线 | `IsStationOffline()` 只判 `m.IsMapped` 没判 `m.Enabled`：同站双读点临时停用挂在在线设备的那个口，会把离线设备上的启用读点掩盖掉（`anyConnected=true`） | 只认启用且已映射读点（`m.Enabled && m.IsMapped`），与 `CountAntennas` 同口径；停用读点即使挂在在线设备上也不算「有连接」（v0.0.66 修复） |
| 工位映射页的「工位名称」与客户《天线逐口确认表》对不上（界面 `1号站`，客户给 `1_1号站` / `1_2号站`） | 工位名称原来只存站级 `Station.DisplayName`，同一工位号两个读点只能共用一个名字，存哪个都会错一半 | 「工位名称」逐口存 `AntennaMapping.StationName`（映射页、设备详情、读取记录都用它）；`Station.DisplayName` 只保留给总览 24 工位轨道。**不要**再把两者合并成一个字段 |
| 映射页改了工位名称，总览工位表还是「1号站」 | 逐口名与站级名是两份数据 | 有意为之：客户表没有站级名称列，总览一行代表一个工位（两个读点合并统计），只能用站级名；逐口名只用于映射表、设备详情与读取记录 |
| 工位映射表表头与行内容错位，「读点 / 上报 / 启用」比表头偏左几像素 | 表头在 `ScrollViewer` 外占满整宽，行内容在滚动区内宽度要减掉垂直滚动条占位；星号列（工位名称）吸收差值后，右边固定列整体左移。滚动条可见 12px 但 ScrollViewer 模板给的占位不止 12px，写死补偿仍留残差 | 表头 Grid 的 `Width` 绑 `ScrollViewer` 的 `ViewportWidth`（不含滚动条的真实视口宽）+ `HorizontalAlignment=Left`，与行逐像素同宽；**不要**写死滚动条宽度做 `Margin` 补偿 |
| 表头文字与行内容文字差半格（内容稳定偏右 7 逻辑像素，输入框里的文字像往里缩了一大截） | 自定义 TextBox 模板把 `Padding` 同时写进 `PART_ContentHost` 的 `Margin`，而 WPF 的 `TextBoxView` 已按 `Padding` 缩进一次 → 文字缩进两次；表头是 `TextBlock` 只缩进一次，于是永远差一个 `Padding + 边框` | `PART_ContentHost` **不要**设 `Margin="{TemplateBinding Padding}"`，要调内距只改 `Padding`。表头左对齐列再按字号差微调：13 号表头对 15 号内容用 `Margin=17`（单元格排版基准是 14） |
| 「今日读取」连续跑过夜后还是昨天的数字 / 重启后归零被当成丢数据 | 计数只在 `RecordProduced` 时 `+1`，实际是「本次运行累计」；日切只在 1 秒 Tick 里比较日期重置 | 日切清零「今日计数 + 今日明细 + 各工位计数」并把「HH:mm 起算」改为 00:00；总览「今日读取」仍只统计本次运行产生的记录（KPI 与读取明细弹窗同源）；读取记录已按天落盘 SQLite（`data\read-records.db`），重启后去「数据查询」页按日期范围查历史；读取明细弹窗底栏写明「明细为本次运行的实时快照，历史记录请到「数据查询」页按日期查询」 |
| 换了 `DataGridColumnHeader` 模板后，列宽拖不动 | 默认模板里的 `PART_Left/RightHeaderGripper` 被整套替换掉，`CanUserResizeColumns` 没有命中区，鼠标放上去也不出现 `SizeWE` 光标 | 自定义列头模板必须显式补 `<Thumb x:Name="PART_RightHeaderGripper" Width="9" Cursor="SizeWE">`（透明模板即可）；列宽拖动是现场高频操作，改完必须真机拖一下 |
| 数据查询页「结果」列一直是个「…」，点了没反应，被当成截断 bug | 那不是文本截断，而是 `RecordRowViewModel.ResultText` 给「等 MES 回包」状态返回的省略号；`ChipPresenter` 只是展示控件，本来就没有点击行为 | 待确认状态一律写明确中文（`待确认` / `重发中` / `未上报` / `失败`），摘要写进 `ResultTooltip`；**不要用省略号表达业务状态**，现场会当成 UI 故障 |
| 载体号 24 字节（以 `000000000000000000000752` 开头、后接 Impinj TID），怀疑 EPC 偏移错位 | 标签应答 PC = `0x6400`，高 5 位 = 12 字 = 24 字节，解析器按 PC 取 24 字节是自洽的；后 12 字节 `E280...` 是 Impinj TID，属于标签/读写器输出内容，不是解析器把 PC/RSSI 拼进 EPC | 先用 `(PC >> 11) * 2` 复算长度，再核对抓包里的 PC 两字节；确属"只想要 12 字节 EPC"时改用 `CarrierLastN` 或正则提取，不要按固定 12 字节改 `TagReplyParser` |
| 报文流只能截图，研发要原始字节时无法复现 | 抓包缓冲只在内存/界面，没有落盘出口 | 「导出报文」导 `_all` 全量缓冲（不是筛选视图），UTF-8 带 BOM，文件头带统计与筛选；新增导出类功能一律复用 `DialogService.ShowSaveFile`，不要在 VM 里 new 系统对话框 |
| 自动化点击下拉箭头后 Popup 闪一下就关，人工点却正常（登录框历史账号下拉即此现象） | UIA `InvokePattern` 不移动真实焦点，且会触发按钮的 Click 同时产生一次"外部点击"判定，`StaysOpen="False"` 的 Popup 打开后立刻被自己收掉；另外 ToggleButton 与 `Popup.IsOpen` 双向绑定时多一层状态，行为更难预测 | Popup 开关一律 code-behind 直接控 `IsOpen`（与主窗账号/设置菜单同一做法），按钮用普通 `Button` 不绑状态；**验证 Popup 类交互必须用真实鼠标事件**（agent-desktop 的 UIA click 或 `mouse_event` 真点），UIA 点开只能证明"Popup 能打开"，不能证明"能停留" |
| 登录每次要手敲账号，输错还容易锁 | 登录框只有输入框，没有历史 | 新增 `LoginHistoryStore`（`data/login-history.json`，只存账号名与上次账号，不存密码）；登录框默认回填上次账号 + 右侧 ▾ 下拉可选历史；**只有登录成功才写历史**，输错的账号不污染列表；独立文件存放，不塞进 `appsettings.json`（配置整份重写会冲掉历史）。**v1.0.15 起加「记住密码」**：按账号用 DPAPI（`ProtectedData` 当前用户）加密存 `data\remembered_<账号小写>.dat`（明文 `user\npassword`，UTF-8），缺失/损坏/解密失败/账号不一致按未记住（`TryLoadPassword` 返回 false）；登录成功才按勾选保存或清除；**dev 完全不记住**（不进历史、不写 `LastUserName`、不存密码；构造与登录成功走 `ClearDevResidue` 清历史/密码残留）；改密/重置密码/删除账号联动清对应记住密码（删账号另清历史）；密码走 `PasswordPrefillRequested` 事件交 code-behind 填 `PasswordBox`，**不要存进 VM 字段**（v1.0.15） |
| 登录后离岗不自动退出 / 登录会话永不过期 | 登录态只存在内存且没有超时 | 登录会话固定 10 分钟过期（非滑动，仅 `SetCurrentUser` 登录/切换账号成功重置 `_loginAtUtc`，`Logout` 清除）：`MainViewModel.OnSecondTick` 每秒调 `CheckLoginSessionExpiry()`，**必须放在 `RefreshFoot()` 之后、授权巡检 `if (DateTime.UtcNow < _nextLicenseRefreshAt) return;` 之前**（放后面会被早退跳过）；过期 `SetCurrentUser(null)` 并写日志 `Loc.F("登录会话已超时（10 分钟），已自动退出登录：{0}", name)`，走 `_host.Logger?.Write` 一条路（不要再 `Logs.AppendNotice` 重复一行）；不要在每秒巡检里调 `LicenseGate.Refresh`（v1.0.15） |
| 升级通讯库后顶栏图标突然变大/变小 | 库 V1.11.2 把 `KxIconButton.IconSize` 默认值从 14 调到 20，未显式设 `IconSize` 的实例（以及继承它的刷新/配对按钮）全部跟随；主题开关按钮用的是库内独立常量，不跟随 | 已目检定稿的按钮显式锁 `IconSize`（顶栏账号=16）；升级 submodule 后必须真机截顶栏与升级前做像素对比，不要只看代码里"没改" |
| 库里的 WPF 自绘控件在无障碍树里搜不到，自动化工具报"控件不存在" | `FrameworkElement` 自绘控件默认没有 AutomationPeer，UIA 只能看到一个无名画布 | 自绘控件重写 `OnCreateAutomationPeer` 返回一个带 `IInvokeProvider` / 名字的 Peer（`KxDateTimePicker` 已实现），并显式设置 `AutomationProperties.Name`；验证时用 UIA 按名查 role |
| WPF 下拉卡片的左缘随输入框宽度漂移 8~17px，怎么调 Margin 都对不齐 | `PlacementMode.Bottom` 的水平语义是"按 screen 对齐"，输入框宽度一变定位点就跟着变 | 用 `PlacementMode.Custom` + `CustomPopupPlacementCallback` 显式给 `Point(dx, dy)`，dx 固定为 `-CardPad` 保证卡片左缘与输入框左缘齐平；Popup 的阴影留白靠子元素 `Margin=CardPad`，定位点同时减 CardPad 抵消 |
| 库控件的卡片本体比设计尺寸小一圈（440×309 变 412×281） | 把 `CardPad` 同时写进 `Width/Height` 与 `Margin`，`Margin`（阴影画布）把本体尺寸吃掉了 | 卡片尺寸一律 `Width = CardWidth + 2*CardPad`、`Height = CardHeight + 2*CardPad`、`Padding = CardPad`，`Margin` 只由 Popup 子元素承担；两栈尺寸常量统一放 `Shared/KxDateTimePickerLayout.cs`，不要在平台层各写一份 |
| 拖表盘时针转一圈，日期不是 +1 天而是每移动一次就 +1 天 | 拖动中每帧都归一化 `Hour`，下一帧用同一累计角度又算出越界值（24、25…），`FloorDiv` 反复把日期加上去 | 拖动中 `Hour` **必须保持连续越界值、不许归一化**；归一化只在松手（`HandDragCompleted` → `OnDragFinished`）时做 |
| 松手后日期反而退回一天、时针跳回前一天 | 松手时先归一化 `Hour` 再归零偏移，归一化那一下带着旧偏移触发跨日换算（26 → 2 时 `FloorDiv(2,24) − 1 = −1`） | 松手顺序：**先归零"已加偏移"，再归一化 `Hour`**；两栈 `OnDragFinished` 同一口径，顺序不能反 |
| 拖动时针时宿主值被反复重置、拖动状态丢失 | `PushToHost` 用越界 `Hour`（24+）合成 `DateTime`，`DateTime` 自动进位到次日，与界面日期不一致被当成"宿主夹紧了值" | 合成 `DateTime` 与一致性比较都用 `Mod(Hour,24)`；判定夹紧前不要拿越界值与归一化后的值比 |
| 表盘上想拖时针却拖成了分针 | 两针在 12 点附近重合，只看角度差无法区分 | `PickHand` 先用角度差（明显更小者优先），重合/接近时按半径：内圈（< 0.55R）时针、外圈分针；按下本身不改值 |
| 日期卡片「上午/下午」标签、底部预览文字比同行按钮/大字高几像素（不居中） | 这两个是**显式设了 `Height` 的 `TextBlock`**：文字从内容区顶部排，`VerticalAlignment=Center` 只决定元素在父容器里怎么摆，管不到文字在自身高度内居中 | 套一层同尺寸 `Grid`（`Background=Transparent` 才有整格命中热区），`TextBlock` 不设 `Height`、靠 `VerticalAlignment=Center` 真正居中（库内 `KxDateTimePicker.PlaceCenteredText`）；WinForms 用 `Label`+`MiddleCenter` 无此坑 |
| Popup 菜单卡片四角出现直角灰边 / 圆角像没裁好 | Popup 内的 `Border` 直接挂 `Fx.DialogShadow`（Blur 36/44、Depth 12/14），而弹出窗口尺寸 = 卡片本体、没有阴影留白 → DropShadow 被 HWND 矩形硬裁；同时 Effect 会把整棵内容位图化、文字发虚 | 直接用库控件 `ui:KxShadowCard`（V2.10.6，圆角 + 独立投影层 + 自动阴影留白），不要再手写三层结构；`CardWidth`/`CardHeight` 是卡片本体尺寸（不含留白），`ShadowMargin` 默认自动按投影 Blur/Depth 算，需要像素锁定再显式给。V2.11.20 起模板 `PART_Card` 自动挂 `KxRoundedClip.ContentClip` 裁内缘圆角，子元素方角背景不会盖卡片圆角 |
| 登录弹窗历史下拉 / 自定义 Popup 放 `KxShadowCard` 后可见卡片右下偏出阴影留白、切主题偏移漂移（浅 36 ↔ 深 44） | Popup 定位原点是 Child 外框（含留白）左上角，`EffectiveShadowMargin` 随 `Fx.DialogShadow` 主题变化；宿主手写 `-36/-44` 常量或干脆不补偿都会偏 | 用库控件 `ui:KxShadowPopup`（V2.11.20）包 `ui:KxShadowCard`：自动监听 `EffectiveShadowMargin` 设 `HorizontalOffset=-margin.Left` / `VerticalOffset=Gap-margin.Top`（默认 `Placement=Bottom` 左对齐、`Gap=4`），**偏移归控件管，宿主不要再手算 −margin**；`KxSelectBox` 模板已改用它。`SettingsPopup`（`MainWindow.xaml`）是定稿宿主偏移（`-379/-30`）暂按旧写法保留 |
| 弹窗离按钮太远（设置菜单从贴钮变成下方一大截） | `KxShadowCard` 把阴影留白算进 Popup 外框，`Popup` 的 `HorizontalOffset`/`VerticalOffset` 原点变成外框（含留白）左上角；沿用无留白时代的 -343 / 6 会让可见卡片向右、向下各偏 36px。**留白必须补偿**：以 0.0.33 无留白卡片位置 `-343 / 6` 为准，各减去 `ShadowMargin=36` → `-379 / -30`（见 `MainWindow.xaml` 的 `SettingsPopup`），不可直接抄原偏移 |
| 切到「工位映射 / 通用配置 / 调试助手」等不在顶栏的页面后，三个导航 tab 文字已恢复灰色，但选中胶囊仍停在上一 tab | 库 `KxLiquidGlassBar.OnIsActiveChanged` 原先只在 `IsActive` 变 `true` 时发 `ActiveElementChanged`；无导航页会把三个 tab 的 `IsActive` 依次置 `false`，导航条收不到通知不会重新扫描（`OnAnyActiveElementChanged` 从未被触发），胶囊停在旧项 | 库 V2.11.2 起 true/false 都发信号，`UpdateActiveTarget` 扫到无激活项时把目标宽置 0 立即收起胶囊；宿主不需要再加占位 `IsActive` 绑定。新增任何 `KxLiquidGlassBar` 场景若出现"无选中态"，先查库是否更新到含此修复的版本 |
| 设备编辑弹窗把口数从 8 改到 16，新增的 8~15 口显示灰色「未启用」且点不动 | 勾选暂存表被 `AntennaMask` 填满了 32 位（新建设备掩码只有低 8 位是 1，高 24 位是 0），"新增口默认启用"的分支永远走不到 | 只把**当前口数范围内**的掩码位读进暂存表，其余口不在字典里，重建时才会走 `on = true`。改口数逻辑集中在 `DeviceEditorViewModel.RebuildAntennas`，不要在别处另存一份 |
| 弹窗（设备编辑 / 通用确认）内容多了被裁、底部按钮区浮在内容上或出滚动条 | 窗口写死 `Height`，内容随数据/权限/口数变化就超 | 内容高度会变的弹窗一律 `Width` 固定 + `MinHeight/MaxHeight` + `SizeToContent="Height"`；内容里已有 `ScrollViewer` 时超 `MaxHeight` 自动滚动，不要靠写死高度猜 |
| 激活弹窗点「复制设备码」报 `OpenClipboard 失败（0x800401D0 / CLIPBRD_E_CANT_OPEN）` | Windows 剪贴板是独占资源，远程桌面同步/聊天软件等短暂占用时 WPF `Clipboard.SetText` 直接抛异常；旧代码 catch 里紧跟着立刻再试一次，占用没释放必然再失败 | 统一走 `Services/ClipboardService.TrySetText/TryGetText`（外层 10 轮 × 60ms）；仍失败时 VM 发 `SelectDeviceCodeRequested`，弹窗把设备码输入框聚焦并 `SelectAll()`，用户按 Ctrl+C 即可手动复制，不再把原始 COM 异常糊满屏幕（v0.0.43） |
| 现场激活要找厂商签发工具，不知道去哪拿 | 签发工具在 submodule 源码 `ThirdParty/Kaleidoscope/Tools/LicenseIssuer`，编译产物与私钥不进版本库 | 厂商内部工具编译到 `tools/LicenseIssuer/`（`LicenseIssuer.exe` + DPAPI 保护的 `LicenseSignKey.dat` + README）；**严禁随发布包/现场目录分发**，私钥丢失 = 所有已发激活码无法续签 |
| WPF 下拉框展开后圆角发毛/外侧一圈灰边、条目贴边、出现系统默认蓝色高亮块与虚线焦点框 | 旧 `AppComboBox` 模板把 `DropShadowEffect` 直接挂在 Popup 内的 `Border` 上且无阴影留白（被 HWND 矩形硬裁），下拉卡片无内衬；没有条目容器模板而落到系统 `ComboBoxItem` 默认样式 | 统一用库控件 `ui:KxSelectBox`（V2.10.9，`Themes/Controls.xaml` 的 `AppComboBox` 集中注入配色）；下拉层内部是 `KxShadowCard`（独立投影层 + 自动留白），条目 `KxSelectItem` 自带圆角悬停/选中态。新增下拉禁止再自写 `ComboBox` 模板（v0.0.54） |
| `KxSelectItem` 选中前景色永远不生效（选中项文字变纯黑） | 在 `ContentPresenter` 上直接写 `TextElement.Foreground="{TemplateBinding Foreground}"`，模板触发器的优先级低于元素上的本地 `TemplateBinding`，`IsSelected` 触发器切 `SelectedForegroundBrush` 被压住 | 模板里 `ContentPresenter` 改挂内嵌本地 `Style`：默认 `TextElement.Foreground` 绑 `Foreground, RelativeSource=TemplatedParent`，`DataTrigger IsSelected=True` 再切到 `SelectedForegroundBrush`（库 `Generic.xaml` 已按此定稿，别改回直接 TemplateBinding）（v0.0.54） |
| 点「打开目录」打开的是"文档"文件夹，不是日志目录 `data\logs` | 配置写 `data/logs`（正斜杠），`Path.Combine` 原样保留成 `...\data/logs` 混斜杠；`Process.Start("explorer.exe", "\"" + dir + "\"")` 走命令行，explorer 解析不了混斜杠路径 → 退回默认"文档"。目录带尾反斜杠时 `"...\"` 的引号还会被转义吃掉参数 | 打开目录一律走 `App/Services/ShellFolders.Open(dir)`（ShellExecute 直接开目录，不拼 explorer 参数）；目录路径按 `Path.GetFullPath` 规范化（`DailyFileLogger` 构造里已做）再交给界面/日志。**禁止再写 `Process.Start("explorer.exe", ...)` 拼参数**（v0.0.57） |

| 界面/日志再次出现「日志级别」「[INFO]」「ErrorLog.txt」 | v0.0.61 已按用户要求彻底移除等级机制（原 `DailyFileLogger` 按 `MinLevel` 分 RunLog/ErrorLog，界面按级别筛选、着色） | 日志不分等级：`DailyFileLogger` 只有 `Write(string)` / `Write(string, Exception)`，统一追加到 `{日期}RunLog.txt`（行首只有 `yyyy-MM-dd HH:mm:ss.fff`，无 `[INFO]` 标记）；`LogEntry` 只有 `Time`/`Message`，界面只按关键词筛选；`Logging.MinLevel` / 设置页最低级别 / 级别列等均已删除，`CleanupOldFiles` 仍清理历史遗留的 RunLog/ErrorLog。新日志一律 `_logger.Write` / `LocCore` 文案 |
| 主窗在小屏 / 125% 缩放下启动顶栏与窗口按钮出屏 | 主窗 XAML 写死设计尺寸 1440×900 且 `CenterScreen`，工作区更小时仍按设计尺寸居中（实测 1920×1080@125% 工作区 1536×824 DIP，窗口 1440×882 顶部 -38；1366×768 更高过工作区） | `MainWindow.OnSourceInitialized` 调库内 `KxScreenFit.ClampToScreen(this, KxScreenFit.WorkingArea(this))`（只缩不放、夹进所在屏工作区；大屏保持设计尺寸）。主窗不要调 `FitDialog`（那是弹窗的等比缩放，会缩到 1152 宽把 1440 排版挤坏）；`MainWindow.xaml.cs` 只 using System.Windows，写 `EventArgs` 需补 `using System;`（v0.0.69） |
| 日志里反复刷「读到疑似非本线标签」告警 | ASCII 文本标签（如 `CUX_PMES041M`）按十进制解出超长数会被 `carrierMaxLength=8` 拦截，旧版 `TagPipeline.NoticeInvalidCarrier` 会节流告警 | 已删告警与节流字段（只保留 `_invalidCarrier` 计数 + `TagSkipped` 事件，不写日志、不通知、不产生记录）；`carrierMaxLength` 拦截本身不动 |
| 总览设备卡片断线时只显示「断线」，看不到天线口启用数；口数分母还写死 `/8` | `DeviceTileViewModel.AntennaText` 把状态和数字塞进一个字段（断线/停用返回状态词），在线才显示 `6/8`；分母硬编码 8 | 数字与状态分开：`AntennaText` 常显 `启用口数/总口数`（分母用 `ReaderConfig.EffectiveAntennaCount`，只数 `Index < 总口数` 的映射行），状态挪到 `StatusText` 放第二行 IP 右侧；数字前加自绘射频图标（`AntennaGlyph`/`AntennaDot`，16 网格 Path，**不要用三角塔**——13px 下会被看成警告标志 ⚠）；图标颜色走 `DataTrigger`（在线灰/断线红/停用灰） |
| 软件关掉再启动，数据查询页没有任何历史记录（现场反馈） | 读取记录原先只存在内存（最多 5000 条），退出即丢，也没有按天落盘 | 新增 `ReadRecordStore` 落盘 `data\read-records.db`（SQLite 18 列 + 4 索引），新增/更新事件非阻塞入队写，查询 / 翻页 / 导出按条件查库可跨天；总览「今日读取」仍为本次运行计数，历史去数据查询页（v0.0.70） |
| 启动 / 翻页 / 导出时界面卡死，或查询结果被旧请求盖住 | SQLite 读是同步阻塞的（独立短连接 + BusyTimeout 5 秒）；在 UI 线程直调会冻结界面，多个后台请求乱序回来会串页 | `RecordsViewModel` 查询 / 翻页 / 导出一律 `Task.Run` 后台查库，`int _queryVersion`（`Interlocked.Increment`）只在回 UI 线程时版本相等才应用结果；**严禁在 UI 线程直接调 `ReadRecordStore.Query/QueryAll/GetMaxId/CleanupBefore`** |
| 退出程序最后几条记录没落库 / 退出时抛「日志器已释放」 | `KxSqliteStore` 写线程是前台线程，`Close()` 会排干写队列并回调 `Log` 委托；若先释放日志器或 `Close()` 后再写会出问题 | `AppHost` 释放顺序固定：`_readRecords.Close()`（排干写队列）→ `_readRecords.Log = null` → 再释放 logger；初始化展位先 `Register()`、预热 `GetMaxId()`；热更配置不关库（v0.0.70） |
| 发布包启动报 `Unable to load DLL 'SQLite.Interop.dll'` / 混淆包启动失败 | Obfuscar 只处理顶层文件，不会复制子目录的 `x64\x86` interop；发布链打包 / 校验 / 哈希清单也只扫顶层 | `scripts\build-release.ps1` Step 5 混淆后复制 `x64/x86\SQLite.Interop.dll` 到 `$obfDir`（缺少即失败，混淆后 golden 会跑仓储测试）、Step 6 复制到 `$stageDir` 并校验存在；文件数统计 `-Recurse -File`；Step 9 `SHA256SUMS` 递归输出相对路径（如 `x64/SQLite.Interop.dll`）；interop 不签名、不进 `integrity.dat` |
| 跨天 / 终点那分钟的记录查不到，或 `0028` 查不出来 | 时间字段是文本，终点若直接 `ReadAt <= To` 会把终点整分钟排除；载体输入带 `X` 前缀或前后空格会匹配失败 | 时间统一 `yyyy-MM-dd HH:mm:ss.fff` 文本（InvariantCulture 本地时间，字典序=时间序）；范围终点用 `To + 1min - 1tick`（`DateTime.MaxValue` 加保护）；载体先 `Trim()`、去前导 `X/x`，用 `instr(CarrierId,@carrier) > 0`（区分大小写） |
| 多线程同时写 / 读 `read-records.db` 抛 `database is locked` | SQLite 单文件，多连接并发写会锁表 | 写全部走 `KxSqliteStore` 单写线程队列（`EnqueueInsert/EnqueueUpdate` 非阻塞）；读走只读短连接（BusyTimeout=5000ms）；`CleanupBefore` 走 Solo 独占事务；库未就绪/入队失败返回 false 安全降级，不抛异常 |
| 现场说读写器没指示灯、读码读不到时分不清天线有没有感应 | 业务日志只在"去重后生成记录"时写一行，读到了但被映射/过滤/去重丢弃时现场什么都看不到；抓包要手动开开关且 240 帧/秒噪声大 | 齿轮菜单「排障 → 天线感应」的灯墙页：订阅轮询层语义事件 `AppHost.TagObserved`（在进入 `TagPipeline` **之前**发出，被丢弃的标签也亮）/ `AppHost.AntennaPolled`（成功与失败都报，失败带 `Ok/Error`），**不订阅抓包事件**。状态用英文枚举 `State`（Lit/NonCarrier/Polled/Fault/Idle/Offline/Disabled）驱动 `DynamicResource` 配色，状态文案由 VM 属性按 `Loc.T` 现算；事件只入 `ConcurrentQueue`、UI 200ms 批量刷新，离页退订停表（v0.0.71）。v1.0.1 起按 `CarrierParser.TryParse` 区分有效载体（绿 `Lit`，「有效 X0028」）与其他（非载体，橙 `NonCarrier`，「其他（非载体）」） |
| 灯墙设备筛选成单台后顶部统计仍显示全部设备、最近感应混着别的设备 | 汇总/明细最初一直遍历 `_allGroups` 与全局列表 | 统计遍历筛选后的 `Groups`；最近感应保留 `_allRecentHits` 全量历史，`ApplyFilter` 按当前设备重建可见 `RecentHits`（最多各 100/200 条），累计感应按可见灯格 `HitCount` 累加（v0.0.71） |
| 灯墙「等待轮询」在被动接收模式永远不变成「待感应」 | 被动接收没有轮询命令，永远没有 `AntennaPolled` 成功事件 | 配置重建时把 `InventoryModeValue == Passive` 带给灯格，采集运行中且无轮询记录时显示 `Polled`（待感应）；详见 `SenseLampViewModel.Refresh`（v0.0.71） |
| `tools/UiShot` 一启动就抛「未找到字段 RecordsViewModel._all」 | v0.0.70 记录改为 SQLite 后 `DemoSeeder.SeedRecords` 仍在写已删除的内存 `_all` | `SeedRecords` 改走 `host.ReadRecords.EnqueueInsert` 写 harness 自己的 `data\read-records.db`（启动前删除旧库、写后等 `Query().TotalCount >= 280`）再调真实 `DoQuery`；不要再去反射旧字段（v0.0.71） |
| 工位映射表保存后天线感应灯墙仍显示旧工位号 / 读点名 / 启用状态，离开重进也不变 | 灯墙只在 `_host.Settings` 对象引用变化时重建；映射 / 设备 / 通用配置保存都是原地改字段再 `SaveConfigOnly`，引用不变 | `AppHost.ConfigRevision`（`SaveConfigOnly` 与成功 `TryApplySettings` 递增）；`AntennaSenseViewModel.NeedsRebuild()` 同时比 `Settings` 引用与修订号，`OnNavigatedTo` / `OnTick` 共用该判据重建；以后"快照配置"的页面判变更不要只比引用（v0.0.72） |
| 灯墙把非本线标签（ASCII `CUX…` 等）也亮成绿色并显示 EPC 短写，现场误以为该站有货 | `TagObserved` 在 `TagPipeline` 之前发出（只代表物理层读到）；灯格没按载体号口径区分，`CarrierText` 解析失败还回落到 EPC 短写 | `AntennaSenseViewModel.HandleObserved` 用 `CarrierParser.TryParse` 判定：成功且 `carrierId` 非空 = 有效载体（`Lit` 绿，`有效 X0028`）；失败/超限/空 = 其他（非载体）（`NonCarrier` 橙，「其他（非载体）」，不生成记录也不上报）；灯格正文不再显示 EPC 短写（原始 EPC 留在悬停与最近感应列表），汇总另计橙色「其他（非载体）N 口」；`Refresh` 中 `lit` 分支按 `_lastIsCarrier` 输出 `Lit`/`NonCarrier`，切语言由 `RefreshLanguage` 逐层重算（v1.0.1） |
| 点顶栏主题按钮要"扩散/收缩"换色，且不能卡顿 / 闪帧 / 留残影 | 瞬间换字典生硬；自写揭示易拍错捕获源、用 `DropShadowEffect` 拖慢动画、连续点击叠层或旧回调误删新层、离屏截图拍到半截动画；**旧版从 0 半径 + EaseOut 起手掀半屏 + 快照盖住按钮 = "从右上角拉窗帘"且按钮自身动画看不见**；浅→深若也向外扩散，深底上旧浅色图会大面积白闪；**收缩若挖按钮透明孔（EvenOdd Clip）按钮会提前露出深色，实机反馈突兀** | 统一用库 `Kaleidoscope.UI.Views.KxThemeRevealTransition`（V2.11.9）：宿主传换肤回调与方向 `TryPlayForApplication(() => ApplyCore(dark), ResolveRevealAccentColor, converge: dark)`（库自动找可见 `KxThemeSwitchButton` 做圆心、不依赖 x:Name，库内不碰宿主键；光晕色宿主经可选参数传 `BtnPrimaryBrush`→`PrimaryBrush`→`#7C3AED`）；**深→浅正向扩散（`converge:false`，透明孔从按钮轮廓向外把旧图推开、按钮太阳/月亮形变全程可见）**、**浅→深反向收缩（`converge:true`，不挖按钮孔、旧图完整覆盖整窗；V2.11.18 起按钮投影为新旧两套 stage（旧：旧快照底色+旧前景色；新：新快照底色+新前景色，均同步真实图标 Phase/Radius/RayProgress）按揭示遮罩权重混合——揭示圆大于按钮时显示旧按钮、收进按钮区后自然切到新按钮，`BeginFinish`/收尾驻留强制只用新 stage，彻底消除收尾按钮区残留的旧浅色圆盘；修复前是单一旧 stage 不随半径收缩、收尾每帧按 `EvaluateRadius(1.0)` 重涂旧图 + 固定 22 DIP 浅色底板；不要用 `VisualBrush(button)` 镜像整个按钮，换肤后 chrome 变新色会出现白底灰框，且 Absolute Viewbox 相对 Visual 根会取错空白）**；捕获源拍 `Window.Content`（含底色 Border，不拍内部透明 Grid）；**扩散起始透明孔包住按钮轮廓（按钮半径 + 1px，反推遮罩半径），总 560ms 两段式（扩散前 140ms 贴按钮蓄力晕开 + 后 420ms `SineEase EaseInOut` 铺满柔收；收缩倒放：前 420ms 收近 + 最后 140ms `QuadraticEase EaseIn` 收束到按钮圆心），柔边 0.86、主色柔光带随边界同步移动（V2.11.16 起像素合成柔光带，不再用 `RadialGradientBrush` 动画）**，**禁用 `DropShadowEffect`**（会全窗位图化、拖慢动画）；连续点击自动先清上一轮 + 代际号防误删；`MainWindow.OnClosed` 与 `tools/UiShot` 离屏截图前调 `CancelCurrent()`；主窗未显示/最小化/捕获失败返回 false 直接换肤不播动画；`ApplyCore` 只换字典，配置落盘保持 `Task.Run` 异步（v1.0.11 / 库 V2.11.18：V2.11.16 起主路径为原生分层覆盖窗位图合成，V2.11.18 环带在窗外早退、收尾驻留 300→120ms 且只在按钮形变 DP 变化时刷新镜像、保留拍新快照前 `UpdateLayout`（18~44ms 必要：删掉会让新快照仍为旧主题、过渡只播旧图，用户反馈“切换动效没有了”）与单次矩形采样；按钮总形变 0.64s = 光芒外扩/圆放大主段 0.46s + 月相段 0.18s，揭示 560ms 先结束，按钮在揭示后继续完成剩余光芒/月相形变，镜像与真实图标同 DP 无缝衔接；v1.0.12 / 库 V2.11.19：旧图改 `PrintWindow(PW_RENDERFULLCONTENT=2)` 直抓（1800×1030@125% 12.9~25ms，原 RTB 40~54ms）+ 四角圆角几何 4×4 超采样重建 alpha（条件不满足/失败/异常一律回退 RTB）、新图换肤后表面未重呈递继续走 RTB、旧/新快照复用静态像素缓冲避免 2×~7.4MB LOH 分配、宿主 `ThemeService` 缓存深浅主题/外壳字典；同步链 85~125ms、动画期帧间隔中位 16.1ms / p90 17.6~18.5ms） |
| 主题按钮太阳↔月亮形变生硬（交叉淡入淡出 / 月亮中途变成实心色块） | 旧版用太阳层 + 月亮层各自 FadeTo/ScaleTo 交叉过渡、月亮又用 `FillOpacity` / `StrokeOpacity` 做"注墨/抽墨"空心↔实心，观感跳变且中途出现实心月亮 | 统一用 `SunMoonGlyph`（太阳圆/满月/月牙/8 光芒同一个纯描边图形，无填充层、无图层交叉），`KxThemeSwitchButton` 按严格顺序连续形变、每段终点 = 下一段起点：深→浅 = 光芒向外扩散并越来越短（RayProgress 1→0，内端 r9→r13、外端 r11→r13，长度 2→0）+ 太阳圆同步放大成满月（Radius 4→9）同段并行 0.46s（同用 `SineEase InOut`，圆到满月 R9 时光芒刚好在 r13 缩尽消失）→ 满月变月牙（Phase 0→1，0.18s）；浅→深 = 月牙→满月（Phase 1→0，0.18s）→ 满月缩成太阳圆 + 光芒从 r13 向内聚拢恢复 r9~r11 同段并行 0.46s（严格时间倒放）；`OnRender` 光芒公式 `spread = 1 - rays`、`inner = (9 + 4*spread)*scale`、`outer = (11 + 2*spread)*scale`（已删旧 `RaySwell` 外冲包络与"往回收"模型；`rays=0` 不画、`rays=1` 严格 r9~r11 静态太阳/月亮外观不变）；总 0.64s（0.46 + 0.18），点击瞬间换肤起手；不要再给月亮加填充、恢复交叉淡入淡出或把光芒改回往回收（v1.0.10 / 库 V2.11.14） |

## 已知通讯坑位（血泪，改连接/重连/抓包之前先读）

| 症状 | 根因 | 正确做法 |
| --- | --- | --- |
| MES「已连接」在同一毫秒打印两行、界面连接事件也执行两遍 | 同一事件被订阅两次：`AppHost.BuildComponents` 直接订阅 `_mesClient.ConnectionChanged`，`ConnectionMonitor.SetMesClient` 又订阅同一事件并转发 `MesStateChanged`，两处都调 `RaiseMesState` | **连接状态只有一个出口**：MES 统一走 `ConnectionMonitor.MesStateChanged`，`AppHost` 不要再直接订阅 `ConnectionChanged`；新增任何状态转发前先 grep 一遍事件订阅处 |
| 未接线设备的重连日志次数/时间对不上（现场第 5 次失败比 5→10→20→30 退避的理论值早约 28 秒） | 心跳周期 2 秒 < 连接超时 3 秒，连接任务还没结束时下一轮心跳又派一个；同一设备并发 `EnsureConnected`，退避被后完成的尝试反复覆盖 | `ConnectionMonitor` 必须有「连接中」占位集合（`_connecting` / `_mesConnecting`）：派发前 Add、连接结束（成功/失败/异常）Remove；**以后新增任何异步重连都要先占位**，否则慢连接会变成重连风暴 / 多客户端互踢 |
| 导出的报文流只有「设天线」发送，看不到盘存命令（8B） | 发送帧靠 `ReaderPoller` 手工 `RaiseAttempt(true,...)`，而 `Transact` / `TransactMulti` / `SendOnly` 内部的发送没有上报 | 每条命令发送前都要把发送帧报进报文流（逐口：`盘存（天线 N）`；快速：`快速盘存`）；新增命令时检查是否漏了发送侧记录 |
| 重连失败日志只有「设备三」，不知道是哪台/是不是 IP 配错 | `ConnectionMonitor` 只用了 `Config.Name` | 重连成功/失败日志一律带 `Config.AddressText`（TCP 显示 `IP : 端口`，串口显示 `COM3 @ 115200`） |
| 报文流显示"设天线 1 却读到天线 2/3 的标签"、盘存结束帧恒 `07` | 设备一固件在设天线后仍轮转全部天线（或工作在自动模式）；设备二严格回显所设天线号 | 软件按**应答里的天线号**归属工位，映射结果正确，不要改成"按当前轮询天线归属"；要求严格单口轮询时先核对设备工作模式/固件，或改用快速轮询 |
| MES 默认配置下发出去没有换行、按行读收不到；下行 `ReplyReceived` 永不触发、上报一直超时 | 默认 `mes.lineEnding = "\r\n"` 是真实控制字符，`TextTemplate.ResolveLineEnding` 先 `Trim()` 把 CR/LF 截成空串；`MesClient.SendLine` 发送时也没补行结束符 | 先判原始字符串含真实 `\r`/`\n` 就直接返回再 `Trim`；上行发送走 `MesMessageCodec.WithLineEnding`（TCP/串口按配置补，已带不重复、留空不补；HTTP 只发正文）。记录 `MessageText` 与界面显示仍是不带结束符的正文（v0.0.41） |
| 现场日志看不到每次读了什么/上报了什么（旧版有 `上传数据 @X...`），或日志里全是十六进制 | 通用化后记录只在数据查询页，逐条成功记录没写进日志；旧版基线是十进制日志 | 运行日志用 `OperationLog` 带前缀整句输出：`【读到标签】：X0028 @ 4106_1（设备一/天线3）`（闸门关加「未上报：上报闸门关闭」）、`【上传MES成功】：@X...` / `【重发MES成功】：@X...`、`【MES回复成功】：REC@...` / `【MES回复失败】：ERR@...`；日志不输出原始 EPC 十六进制（留在 `RawEpc` / 导出 / 调试助手），只在去重后生成记录时写，避免刷屏（v0.0.71 前缀口径） |
| 首屏「实时日志」与运行日志被 `【上传MES心跳成功】：ALIVE` 刷屏（每秒一条），业务行全被顶掉 | MES 保活每秒写成功就记一行日志；顶栏 MES 胶囊已常显连接状态，心跳失败会断开并由 `RaiseMesState` 记断线原因，成功行零信息量 | **不记录保活/心跳成功**（`IMesClient.AliveSent` 事件与 `OperationLog.FormatAlive` 已删，v0.0.73）；以后任何每秒级保活的“成功”都不要写运行日志，只记状态边沿与失败 |
| 客户反馈「RFID 识别到上报 MES 有延时」，日志里 READ→SENT 却是 0ms | 日志「读到标签」是管道产出记录时刻，不含上游两段：① 逐口轮询旧实现每口 `Thread.Sleep(pollIntervalMs=200)`，8 口一圈白等 1.4 秒（一圈约 2.9 秒）；② 每口盘存要收齐到结束帧/等满 `inventoryTimeoutMs=1500` 才把标签交管道 | **盘存流式交付**：`IReaderClient.TransactMulti(..., onFrame)` 收到标签帧即回调，`ReaderPoller` 在 `MultiTagPolicy=All` 下逐帧 `EmitTags`（`Strongest` 仍需整轮）；**轮询间隔=整圈结束停顿**（`PollAllAntennas` 一圈轮完才 Sleep）；排查「延时」先看 `pollIntervalMs` / `inventoryTimeoutMs` / `dedupWindowSeconds`（120s 去重是业务口径，不是延时） |
| MES 断开日志只有固定文案，现场看不出是谁先断的、活了多久 | `RaiseMesState` 只打「连接已断开，后台将持续自动重连」，不像设备断开带原因；只能靠抓包，而抓包只能看到发送方向 | 断开日志带 `_mesClient.LastError`（对端关闭连接 / 接收失败 / 发送失败 / 连接失败）+ 存活时长（`_mesConnectedAt`，区分互踢与空闲超时）；主动 `Disconnect`/`Dispose` 清空 `_lastError`，无原因写「未记录，多为主动断开」（v0.0.44） |
| MES 自测弹窗在 1366×768 / 1024×768 工控机上顶出屏幕、底部「开始自测」点不到 | 弹窗 `MaxHeight="780"` 写死：1920×1080 上没事，768 高工控机工作区只有约 728，窗口居中后上下被任务栏/屏幕边缘裁掉 | 内容高度会变的弹窗用 `Width` 固定 + `SizeToContent="Height"` + `ScrollViewer`，构造里再把 `MaxHeight` 夹到 `SystemParameters.WorkArea.Height - 24`；不要写死 `Height` 或只靠滚动条（`MesSelfTestDialog.xaml.cs`，v0.0.45） |
| MES 自测跑完后某一步偶尔又变回「自测中」/被旧进度覆盖 | `UiInvoke` 是 `DispatcherPriority.Background`，后台步进回调可能晚于 `await` 续体（Normal 优先级）到达，`Finish` 写完最终态后迟到的 `Running` 又盖回去 | 进度回调闭包带运行序号 + 校验 `IsRunning`，`Finish` 放在 `finally` 置 `IsRunning = false` 之前（同一 UI 线程同步连续，迟到回调必被拦）；`OnStep` 不碰结论条（`MesSelfTestViewModel`，v0.0.45） |
| MES 自测连的是生产连接、跑一次把采集应答抢走 / 写脏队列 | 若图省事复用 `MesClient`：自测帧混进生产事务，还会进待上报队列 | 自测走独立 TCP 连接（`MesSelfTest.Run`），不经过 `MesClient`、不写队列、不改 `appsettings`；但组帧/编码/行结束符全部复用 `MesMessageCodec` 生产口径，结论分支只看固定 Tag（`closed-no-reply` / `timeout-no-reply` / `reply-err` …），不判中文文案（v0.0.45） |
| 顶栏看不出 MES 上报通不通，只有采集状态与设备断线 | 顶栏状态区没放 MES 状态，MES 断开 / 闸门关闭要进设置或翻日志才知道 | 顶栏状态区新增 MES 胶囊：已连接=Ok（绿）/ 未连接=Ng（红）/ 不上报（`Transport=None` 或上报闸门关闭）=Plain（灰）；悬停带目标地址，点击打开「MES 服务器」弹窗；由 `MainViewModel.RefreshMesState` 刷新（`MesStateChanged` 已订阅），颜色走 `ChipPresenter.Tone` 主题键，不取画刷快照（v0.0.46） |
| 打开通用配置页 / 设备页弹一叠「运行错误」：`"System.Windows.ResourceReferenceExpression" 不是属性 "Text" 的有效值` | `{loc:Loc}` 是自定义标记扩展，写在 `ControlTemplate` / `DataTemplate` / `Style.Setter.Value` 里时运行期返回 `ResourceReferenceExpression`，模板的延迟属性赋值（`FrameworkTemplate.ReceivePropertySet`）不认它，直接抛 `XamlParseException`。和控件/属性是不是 DP 无关——模板里就会炸 | 模板内与 `Style.Setter.Value` 里的文案一律写原生 `{DynamicResource '中文原文'}`（键仍是中文，语言包切换即时生效）；`build_keys.py` 已把含中文的 `{DynamicResource '...'}` 键一并收进 `_keys.json`。改完跑 UiShot 全页渲染兜底（v0.0.49） |
| 切到工位映射 / 通用配置 / 调试助手等无顶栏导航项的页面后，顶栏仍残留上一页的选中胶囊 | `RadioButton` 按 `GroupName` 分组，三个可见项 `IsChecked` 全为 false 不会清空组内选中 | 加一个隐藏占位 `RadioButton`（同 `GroupName="TopNav"`）绑 `MainViewModel.IsNoNavPageSelected`（非导航页为 true），在 `RaiseAll` 里同步通知（v0.0.50） |
| 切外语（英/俄/泰/维/藏）后右上角账号/窗口按钮被挤出窗口或紧贴 | 顶栏「徽标 + 品牌名 + 导航 + 状态胶囊 + 账号区」全挤在一行横向 `StackPanel`，品牌标题随语言变长把右侧顶出去 | `TopBarRoot` 两列（`*` + `Auto`）：左区 `TopLeftContent` 内含徽标/品牌/导航，右区 `AccountArea` 贴右；`MainWindow.OnTopBarSizeChanged` 在宽度 < 1160 时折叠 `BrandTitle`（保徽标）；顶栏各语言文案按行业缩写缩短（Devices/Offline 等）；删掉无信息量的产线名 `LineNameText`（v0.0.50） |
| 工位映射表头 / 数据查询筛选下拉 / 调试助手筛选下拉切外语后被截断（俄语 «Номер поста»、日语 «すべてのステーション» 等） | 列宽/控件宽按中文长度定死；短控件无省略提示 | 关键列/控件加宽（工位号列 132、工位筛选 186、结果筛选 150、方向筛选 160、载体号框 170）；占位文字与表头 `TextTrimming="CharacterEllipsis"` + `ToolTip`；通用配置左栏组条目 `TextWrapping="Wrap"` + `MinHeight`（v0.0.50） |
| 弹窗左侧标签列固定 `Width="104"` 时英文标签被裁首字母（`Transport mode`→`ansport mode`、`Reporting timeout`→`orting timeout`） | 固定列宽按中文字数设计，右对齐文本超过列宽时左缘被裁 | 弹窗内多个 Grid 标签列改用 `Grid.IsSharedSizeScope="True"` + `<ColumnDefinition Width="Auto" MinWidth="104" SharedSizeGroup="..."/>`（按当前语言最宽标签统一对齐），标签 `TextWrapping="Wrap" MaxWidth="190"`；说明区放进同一共享列布局；同款固定列宽弹窗（MES 服务器、日志与数据）已一并改（v0.0.64） |
| 日语界面大量残留中文词「工位」「上报」（共 116 条译文） | 翻译时部分词未译，`verify_packs.py` 因日语本身含汉字不做中文残留检查 | 统一替换为「ステーション」「送信」（顺带「工位号→ステーション番号、工位名称→ステーション名称、工位映射→ステーションマッピング、未上报→未送信」），别只换词一半（v0.0.50） |
| 藏文界面个别标签显示中文（如「无应答重试」「重发与队列」），而 `verify_packs.py` 还全 PASS | 闸门对「译文 == 原文」直接放行（本意是放过品牌专名），漏翻抄原文的键被静默放过；bo-CN 有 5 条 | `verify_packs.py` 改为只放行 `PROPER_NOUNS` 白名单，其余含中文一律报残留（v0.0.50 已补 bo-CN 5 条）。**改闸门后必须复跑** `verify_packs.py` |
| 新键从 `\r\n` 转义字符串里提取时被截成空串/半截（`build_keys.py` 键与运行时对不上） | `unescape` 用链式 `.replace("\\\\r", ...)` 逐个替换，`\\r` 在前一轮已被处理产生串扰 | `unescape` 改**单遍扫描**（遇 `\\` 看下一字符一次解开），不要链式 replace（v0.0.50） |
| 调试助手一打开两个过滤下拉都是空白，看不出当前筛选条件；切语言/刷新后选中的设备名又丢 | 构造里 `_deviceFilter`/`_directionFilter` 未赋初值；`ReloadDeviceOptions` 清空重建 `DeviceOptions` 后没有按 Key 找回选中项 | 构造末尾给默认选中（第一项）；`ReloadDeviceOptions` 记 `previousKey` 重建后按 `Key` 匹配还原，找不到再回落第一项并 `Raise(nameof(DeviceFilter))`（v0.0.50） |
| MES 现场程序默认口径与旧文档不一致（业务帧带 `\r\n`、无保活、收到 ERR 同毫秒清空积压） | 12-21 旧线现场抓包实测：旧程序业务帧无换行、约每秒裸发 5 字节 `ALIVE`（无换行）、服务端 `REC`/`ERR` 无换行并空格补齐到 19 字节；12-19/21 6001 服务端状态曾变化（无换行帧也被 RST，不能断言“换行是唯一原因”） | 默认 `mes.lineEnding=""`、`aliveEnabled=true/aliveIntervalMs=1000/aliveText="ALIVE"`、`errThrottleMs=1000`；保活/节流全走配置，换线可改；不能把旧版 `\r\n` 默认按行分帧假设写死（v0.0.58） |
| MES 应答无换行、与欢迎语粘包或被空格填充时永远判超时/把 `Connect Success!` 当应答内容 | 旧线语料：`Connect Success!` 16 字节无换行，首条 `ERR@` 与之粘包；短帧后用空格补到 19 字节（`ERR@X1871&0013:OK  `）；接满/读超时都可能等不到换行 | 接收先剥离 `Connect Success!` 欢迎语；留空 `lineEnding` 下按 `REC`/`ERR` 头识别完整帧、兼容 19 字节填充，并在读超时/退出前 `FlushPending` 冲刷待判定帧；同时保留 CRLF/LF/`HEX:03` 兼容；判断不依赖中文文案（v0.0.58） |
| 收到 ERR 后同毫秒连续出队补发，积压几千条瞬间打满链路后又频繁断线 | `ResendScheduler` 在 `RetryOnReject=false` 时收到 `ERR` 出队即取下一条，无间隔（12-21 09:13 5.5 秒补发 2604 条，随后 1524 次断线重连） | 收到 ERR 且不重发时按 `mes.errThrottleMs`（默认 1000ms，0=不节流）节流下一条；与保活/无换行分帧配套（v0.0.58） |
| 启动配置守卫放 `App.OnStartup` 拦不住 `<codeBase>` 重定向 / 用 `Loc.T` 弹提示反而加载被重定向的 Domain | WPF 自动生成的 `Main` 在 `App.InitializeComponent()` 时就会加载 `Kaleidoscope.UI`（App.xaml 的 `kxconv:`/`ui:`），早于 `OnStartup`；`LocCore` 在 `RFIDPostPro.Domain.dll` 里，同样可能正是被 `<codeBase>` 重定向的对象 | 守卫必须放自定义入口 `Program.Main`（csproj `<StartupObject>RFIDPostPro.App.Program</StartupObject>`），只依赖 BCL（`System.Xml`/`mscorlib`/`user32!MessageBoxW`），通过后才 `[MethodImpl(NoInlining)]` 调 `StartApp()`；失败文案硬编码中英双语、不走 `Loc.T`（v0.0.79） |
| 实时日志里同一条消息（如「MES 服务器重连失败，第 1 次…」）同一秒出现两行；日志文件里却只有一条 | `AppHost` 双通道双写：`_logger.Write(msg)` 已通过 `DailyFileLogger.EntryWritten` → `LogsViewModel.OnLogEntry` 推到实时日志，又 `RaiseNotice(msg)` → `MainViewModel.OnHostNotice` → `Logs.AppendNotice` 再追加一行 | 日志只走 Logger 一条路：业务消息统一 `_logger.Write(msg)`（落盘 + 推界面）；`AppHost.Notice` 事件与 `MainViewModel.OnHostNotice` 已删除（v1.0.0），界面操作提示才用 `Logs.AppendNotice`（不落盘）。重连失败日志也改为首次/原因变化/每 10 分钟一条（`ConnectionMonitor.FailNoticeIntervalMs`），不再每 5 次刷一条 |
| 现场改了工位映射 / 批量建线 / 设备口数后，新启用的天线口永远不参与轮询（如第 6 站 `4106`/`4106_1` 读不到码，灯墙一直「等待轮询」），彻底重启程序才正常 | `ReaderPoller` 构造时把启用天线集合 `_activeAntennas` 固化成只读 `HashSet`；映射保存 / 批量建线 / 设备非连接参数保存走 `SaveConfigOnly`（原地改同一个 `ReaderConfig`，不重建 poller），轮询线程一直按启动时旧集合轮询 | `ReaderPoller` 每轮 `RefreshActiveAntennas()` 按当前 `ReaderConfig` 重算启用集合（`EffectiveAntennaCount` + `ShouldPollAntenna`），内容变化即整体替换不可变快照并 `BuildFrames()` 重建逐口 / 快速盘存帧；批量建线先建完整 `Antennas` 列表再一次性替换引用（v1.0.0）；以后凡"配置快照"进轮询线程都要每轮从同一 `ReaderConfig` 重读，不许只在构造时算一次 |
| 报文流里全部设备一轮只轮 6 个口、有 2 个口各重复一次（如设备二 `7 1 4 0 6 6`、设备一 `2 6 3 1 0 0 1 3 6 2 7 5 4 4 5 7`） | `PollAllAntennas` 循环里边累加 `step` 边在圈内更新 `_nextAntenna`，`(_nextAntenna + step) % count` 的起点每口都漂移，同一轮跳着走并重复/漏口 | 环形起点在本轮开始时固定：`start = _nextAntenna`，`antenna = (start + step) % antennaCount`，循环内不再改 `_nextAntenna`（每口每轮恰好一次），结束后自然停在最后轮到的口；回归见 golden「读写器轮询」分组（v1.0.0） |
| 现场反馈「识别载体号有延时」，但日志里 READ→SENT 只有 0ms，无任何分段数据可查 | 旧「读到标签」日志只打生成记录时刻，不含天线感应时刻；且 TCP 连接未设 `NoDelay`（Nagle + 延迟 ACK 可能给每笔小包事务加几十毫秒） | v1.0.13 起 `ReadRecord.ObservedAt`（仅内存，`TagPipeline.CreateRecord` 在进站且有帧时取 `ReaderFrame.ReceivedAt`，离开记录/无帧/默认时刻为 null）+ `OperationLog.FormatTagRead` 在读到标签行追加「｜天线感应 HH:mm:ss.fff，耗时 N ms」（耗时夹负 0；仍只在生成记录这一行写，不刷屏；新增文案必须同步 `_keys.json` 与 7 包）；`ByteLink` 的 `TcpClientLink.Open` 与 `TcpServerLink.AcceptLoop` 均设 `NoDelay = true`。现场排查对照：行首时间 − 感应时刻 ≈ 耗时，若耗时大看 `TransactMulti` 锁内管道/写盘；若耗时小而行首到 MES 发送间隔大看轮询串行/上报队列/ERR 节流 |
| 现场反馈「某些工位读不到」/ 固定节拍下部分工位总漏读 | ① `PollAllAntennas` 旧实现 `step` 从 1 起且 `_nextAntenna` 每轮被设成本轮起点 → 起点永远不变（固定顺序 `1..7,0`），固定顺序 + 流水线固定节拍共振，某些工位总落在「刚错过」相位；② 每轮结束无条件 `Sleep(PollIntervalMs)`（默认 200ms）白拉长周期；③ 设天线命令偶发无应答时直接 `return` 跳过整口盘存；④ `TransactMulti` 的 `onFrame` 回调异常被 `catch {}` 静默吞掉（标签丢、无日志） | v1.0.14：`PollAllAntennas` 改 `step=0` 从 `_nextAntenna` 开始、整轮后起点 `(start+1)%count` 推进一格（每轮仍每口恰好一次）；轮询间隔语义改为「最小轮询周期」（整圈耗时长于配置就不补睡）；设天线无应答但解析规则带帧内天线号（`AntennaByte>=0`）时继续盘存（归属以帧内天线号为准），被设备拒绝或无帧内天线号仍跳过；`onFrame` 异常写 `处理上传帧异常：{0}` 通知日志。另：同一载体同一工位 120s 内重复经过不生成新记录属去重窗业务口径，不是漏读 |
| 「读到标签」到界面显示慢一截 / 磁盘卡顿影响轮询 | `DailyFileLogger` 旧版在调用线程同步 `WriteLine + AutoFlush`（每行等磁盘）；而「读到标签」写日志在 `TransactMulti` 的 `lock(_io)` 内且在推界面之前。界面封送 `UiInvoke` 用 `Background` 会被渲染/输入反复插队 | v1.0.14：`DailyFileLogger` 改后台写线程异步落盘（调用线程只入队即回、`EntryWritten` 仍在调用线程同步触发、`Dispose` 排干最多 5s）；`UiInvoke` 优先级 `Background → DataBind`（高于 Render）；`AppHost.RaiseRecordEvent` 逐订阅者 try/catch 隔离。不要再在调用线程里对日志做同步磁盘写，也不要把 `UiInvoke` 调回 Background |

## 授权门禁与原生授权核（v0.0.63 起，改采集起停 / 授权 / 发布加固前必读）

> 授权核与全部加固脚本都在子模块 `ThirdParty/Kaleidoscope`（宿主不再保留任何副本）：
> `native/KxSecurityNative/`（纯 C++ x64 DLL `KxSecurityNative.dll`，`kx_security.cpp` +
> `include/kx_license_api.h` + `.def` 序号 NONAME 导出，含协议核心）、`Tools/build-native.ps1`（三档构建）、
> `Tools/obfuscate-host.ps1` + `Tools/obfuscate-host.template.xml`（通用宿主混淆入口与配置模板）、
> `Tools/confuse-host.ps1`（ConfuserEx 第二层加固入口，工具缓存在 `Tools/ConfuserEx/`，gitignore 不入库）、
> `Tools/make-integrity.ps1` + `Tools/IntegritySigner/`（清单生成/签名 + `keygen` 独立密钥）、`Tools/harden-release.ps1`（加固统一入口）。
> 托管侧只剩薄封装：
> `ThirdParty/Kaleidoscope/Kaleidoscope/Security/{KxNative,IntegrityGuard,LicenseGate,LicenseCodec}.cs`（`LoadLibraryEx` 绝对路径 +
> 序号 `GetProcAddress` + 手动封送）；`LicenseCodec.Full.cs` / `LicenseIssuerCore.cs` 只供签发工具与
> IntegritySigner 源码链接，**绝不编进主库/发布包**；`LicenseStateIni.cs` 已删（文件读写也在 native）。
> 授权状态文件 `data/LicenseState.ini`（exe 同目录），水位注册表根 `Software\RFIDPostPro\License`；
> 产品 ID `LicenseCodec.ProductRfid`、`StateIniPathOverride`、`RegRootOverride` 在 `App.OnStartup` ② 设置
> （必须在任何 `LicenseGate` 调用之前）。

| 规则 | 口径 |
| --- | --- |
| **判定入口** | 生产路径用 `LicenseGate.CheckFeature(featureId)`（多点，推荐）；无 feature 语义的展示/兜底可用 `LicenseGate.IsProductionAllowed()`（内部仍问 native `KxLicIsAllowed`，含到期/完整性/调试器）。**禁止**自己读 ini / 比较中文原因 / 另写判定 |
| **多点校验落点** | `1` 启动采集（`AppHost.Start`、`MainViewModel.ToggleCollecting`、`OnActivated`）；`2` 秒巡检（`MainViewModel.OnSecondTick`）；`3` 上报发送（`ResendScheduler`，`EnforceLicense` 仅 `AppHost` 装配置 true——golden 用例直建默认 false 保持无授权可测）。**v0.0.76 起 feature 3 必须真消费令牌**：`ResendScheduler` 先 `LicenseGate.TryCheckFeatureWithToken(3, out nonce, out token)`，再用 `MesMessageCodec.BuildUpTextForReport(record, settings, seq, nonce, token)` 调 native `KxLicMesRender(featureId=3)`，native 校验 HMAC（feature/nonce/授权态/指纹/进程纪元/完整性标记）+ 一次性 nonce，同一令牌用第二次/篡改/未激活均返回空串不发送；普通 `BuildUpText`（预览/试算/未激活配置）只过 native 入口守卫 `KX_GUARD_CHECK` 不走令牌。`4/5/6` 预留给导出/保存配置/诊断（暂不强制拦截：未激活现场要能先配置/排障再激活） |
| **Refresh 调用时机** | `Refresh()` 会采 WMI 指纹并读写授权文件：**只在 UI 线程、低频调**。调用点：`App.OnStartup` ④之二、`MainViewModel.StartCollecting()`、`ToggleCollecting()` 恢复前、`OnActivated()`、约 1 小时定时巡检、试用跨过到期日瞬间。**禁止每秒调 Refresh** |
| **每秒巡检** | `OnSecondTick` 每秒 `CheckFeature(2)`（native 轻量 + 托管 `IntegrityGuard.VerifyFast` 验签/native 哈希 1 秒缓存，约毫秒级；无 WMI）；失败（授权失效/完整性/调试器）→ `StopCollectingByLicense()` 立即停采、置 `_licenseBlocked`、写本地化日志/通知 |
| **AppHost 兜底门禁** | `AppHost.Start()` 锁内 `CheckFeature(1)`；失败写 `LocCore.F("授权校验未通过（{0}），已拒绝启动采集", ...)` + `RaiseNotice` + `RaiseLicenseBlocked` + `RaiseRunningChanged` 并返回（`_running` 保持 false）。`TryApplySettings` 自动重启同受保护 |
| **激活成功入口** | 激活弹窗回调一律 `MainViewModel.OnActivated()`；仅 `_licenseBlocked && CheckFeature(1)` 才 `_host.Start()`；用户主动暂停（`ToggleCollecting` 清 `_licenseBlocked`）激活后不擅自拉起 |
| **顶栏授权胶囊** | 状态区最前（采集状态之前），`ChipPresenter`：永久授权隐藏；Trial=Warn「试用中 · 剩余 {0} 天」；未激活 / 已过期 / 指纹异常=Ng；点击 `OpenActivateCommand` 开激活窗，必须 `sh:WindowChrome.IsHitTestVisibleInChrome="True"` + `AutomationProperties.Name` 绑胶囊文案。颜色只走 `Tone` 语义键，不取画刷快照 |
| **Release 自校验** | 发布包 native 是 `KX_RELEASE_GUARD` 版：**全部 32 个导出入口**直接展开 `KX_GUARD_CHECK`（`OpaqueAlwaysTrue` + 反调试 + `EnsureIntegrity`，v0.0.77 起无集中式 `GuardOk` 单点；管理类导出失败返回 `KXLIC_ERR_INTEGRITY`，`IsAllowed` 返回 0），校验 exe 同目录 `integrity.dat`（**27 个受保护文件** SHA256 + ECDSA P-256 清单签名 + `VERSION` 行与当前入口 exe FileVersion 比对；缓存 15~60s **随机窗口**，短暂读盘失败允许下次重试）+ **整段 `.text` 磁盘/内存逐字节比对 + 32 导出/关键内部函数入口 32 字节比对**（防 inline hook/内存 patch）+ 反调试（`IsDebuggerPresent`/`CheckRemoteDebuggerPresent`/`NtQueryInformationProcess(7/30/31)`/`NtQuerySystemInformation(35)`/硬件断点 Dr0~Dr3 **+ Dr7 使能位（L0~L3/G0~G3/LE/GE，v0.0.78）**/PEB `BeingDebugged`/`NtGlobalFlag` 0x70 调试堆位/已知注入模块 frida+SbieDll；发布态 `KxLicInit` 调 `NtSetInformationThread(ThreadHideFromDebugger)` 隐藏主线程；软失败，200–800ms 限频延迟）。**v0.0.77 起托管侧另有一层独立信任根**：`LicenseGate` 经 `Kaleidoscope.Security.IntegrityGuard` 用内置完整性公钥自己验 `integrity.dat` 签名 + 清单哈希（`Refresh` 全量、`CheckFeature/IsProductionAllowed/TryActivate` 轻量查 native 哈希 1s 缓存；Release 缺清单直接失败，Debug 缺清单跳过），替换/伪造 native 或 patch native Guard 会在托管层被拒。失败返回 `KXLIC_ERR_INTEGRITY`（-6）；托管 `Refresh` 把状态落 `NotActivated`、`LastReason=授权校验未通过…`，采集/上报全被拒。**不要**让 guard 失效后在 Debug 下测试发布包 |
| **放行票据（v0.0.78 / 库 V2.11.8）** | 主判定 `LicenseGate.IsProductionAllowed()` 不再只信 native 裸 bool：改为 native `KxLicIssueGrant`（序号 31，校验授权态可用+完整性+无调试器后签发 16 字节 HMAC 票据并把 nonce 记账本）→ 托管回调 `KxLicVerifyGrant`（序号 32，重算 HMAC + 查账本 + 一次性消费），两步都过才 true。票据与 feature 令牌用独立密钥域（`kGrantKeySecret` ≠ `kTokenKeySecret`）/独立账本/独立域标签，互不冒充。旧 native 无序号 31/32 → 判不放行（从严）；公开 `LicenseGate.TryIssueGrant`/`VerifyGrant` 供宿主与测试驱动。`tests/LicenseNativeTests` 已覆盖签发/核销/重复核销被拒/篡改被拒/空 nonce/未激活被拒 |
| **开发 / 发布 native** | `ThirdParty\Kaleidoscope\Tools\build-native.ps1 -Configuration Debug|Release` 默认**非 guard**（不拦调试器；Debug 另有 90 天自动授权兜底）；只有 `scripts/build-release.ps1` 才用 `-ReleaseGuard` 编译进 `artifacts\release-conf`，并传 `-IntegrityPubKeyB64 <tools\IntegrityKey\integrity-pubkey.txt>` + `-IntegrityHeader <Directory.Build.props 的 KxIntegrityHeader>` + `-RequireIntegrityVersion`（脚本写构建期 `kx_integrity_build.h` 到 `obj\`，不传则回落历史值保持其他宿主兼容）。脚本用命名互斥量串行 + 源指纹与产物哈希**双行** stamp 增量（digest 含公钥/header/版本要求参数）；`BuildNativeSecurity` 目标在 App/UiShot/LocSwitchTest/LicenseNativeTests/Tests 构建前自动调用（同样传这两个属性）并把 DLL 拷到 `00_ExeBuild` |
| **完整性清单** | `ThirdParty\Kaleidoscope\Tools\IntegritySigner`（由 `Tools\make-integrity.ps1` 调用、`harden-release.ps1` 串链）用**RFIDPostPro 专属完整性私钥** `tools\IntegrityKey\integrity-signing.key` 签 `integrity.dat` 的 `SIG ` 行之前文本（与激活码签发私钥 `tools\LicenseIssuer` 分离、也与其他项目的完整性密钥分离；换密钥用 `IntegritySigner.exe keygen <路径>` 生成，公钥存 `integrity-pubkey.txt`）：首行 `RFIDPOSTPRO-INTEGRITY-V1`（**项目专属 header，构建期注入**），可选 `VERSION <版本>` 行，每行 `<sha256 lowercase>  <相对路径>`（允许 `x64\SQLite.Interop.dll` 子目录），末行 `SIG <base64>\n`；受保护文件 **27 个**（7 个自家文件 + `System.Data.SQLite.dll` + `x64/x86\SQLite.Interop.dll` + 16 个第三方 DLL：`GxIAPINET`/`HslCommunication`/`Microsoft.Bcl.AsyncInterfaces`/`Mv3dLpNet`/`MvCameraControl.Net`/`NModbus`/`NModbus.Serial`/`NModbus4`/`System.Buffers`/`System.Memory`/`System.Numerics.Vectors`/`System.Runtime.CompilerServices.Unsafe`/`System.Text.Encodings.Web`/`System.Text.Json`/`System.Threading.Tasks.Extensions`/`System.ValueTuple` + `RFIDPostPro.exe.config`；除 7 个自家文件外只进清单不签 Authenticode、不混淆）。发布链 Step 6 组装 stage 后做**清单覆盖断言**（stage 内所有 `.exe/.dll/.config` 必须在清单、清单每项必须存在、条目数 == 27）。**顺序**：构建 → Obfuscar → 补依赖（供 ConfuserEx 解析）→ ConfuserEx（`artifacts\release-conf`）→ guard native → signtool 签名 → 算哈希 → 签清单 → 打包；顺序反了自校验必挂 |
| **启动配置守卫（v0.0.79 P0）** | `src/RFIDPostPro.App/Program.cs` 自定义入口 `Program.Main`（csproj `<StartupObject>RFIDPostPro.App.Program</StartupObject>`）在 `new App()`/`App.xaml` 加载任何依赖程序集之前，用**纯 BCL**（`System.Xml` + `mscorlib` + `user32!MessageBoxW`，不引用 Loc/Domain/第三方 DLL）检查 `AppDomain.CurrentDomain.SetupInformation.ConfigurationFile`：拒绝任何 `<codeBase>`（含无 href）、越界 `<probing privatePath>`（`..`/冒号/根路径/`\`/`/` 开头）、`<appDomainManagerAssembly>`/`<appDomainManagerType>`；合法子目录 probing 与 `bindingRedirect` 放行；config 缺失/为空/无法解析/过大（>1MB）fail-closed；失败写 `data\logs\yyyy-MM-ddRunLog.txt`（UTF-8 无 BOM，`启动守卫拒绝 / Startup guard refused: ...`）+ 弹系统错误框（内置中英双语）+ 退出码 1。守卫通过后才经 `[MethodImpl(NoInlining)] StartApp()` 触碰 `App`。**文案硬编码中英文、不走 `Loc.T`**（`LocCore` 在 `Domain` 程序集里，可能正是被重定向对象）；`_keys.json` 不新增键。`<appDomainManager*>` 由 CLR 在 Main 前实例化，Main 内检查仅作纵深 |
| **项目专属完整性密钥注入（v0.0.78 / 库 V2.11.7）** | 单一事实源：仓库根 `Directory.Build.props` 定义 `KxIntegrityInjected=true` / `KxIntegrityHeader=RFIDPOSTPRO-INTEGRITY-V1` / `KxIntegrityPubKeyB64`（从 `tools\IntegrityKey\integrity-pubkey.txt` 读，公钥入库、私钥 *.key 不入库）。构建期效果：`Kaleidoscope.csproj` 的 `GenerateKxIntegrityConfig` 生成 `obj\<配置>\KxIntegrityConfig.cs` 并编进 `Kaleidoscope.dll`，`IntegrityGuard.Header/PubKeyB64` 直接读它（不再依赖源码常量回落）；各工程 `BuildNativeSecurity` 与发布链把同两个值传给 `build-native.ps1`。`scripts\build-release.ps1` 额外做**跨组件断言**：`kx_integrity_build.h` 里的 header/公钥 == 项目配置 == `integrity.dat` 首行（库 V2.11.7 实测踩坑：拼脚本时被注释吞掉导致清单写新 header、native 认旧 header，`make-integrity -Verify` 单侧仍 PASS）。**换钥/换 header 必须整体重跑发布链、现场整包替换**（新程序 + 旧清单/旧 native 会验签失败）；旧包自带旧程序自洽。**不要**把 `KxIntegrityConfig` 写成 `const` 或把注入值写进源码常量 |
| **SQLite 发布文件** | `System.Data.SQLite.dll` 与 `x64\x86\SQLite.Interop.dll` 不加入 `$ownFiles`（**不自签 Authenticode、不参与混淆**），但**进 `integrity.dat` 完整性清单**（`$protectedFiles`，替换它们=进程内任意代码执行）；发布链把它们从 `00_ExeBuild` 补进 `release-obf`（ConfuserEx 解析依赖 + 最终打包）并拷 `x64/x86` 到 `release-conf` / `$stageDir`；文件数统计用 `-Recurse -File`，`SHA256SUMS` 递归输出相对路径（如 `x64/SQLite.Interop.dll`） |
| **代码签名** | `build-release.ps1` 默认用自签开发证书 `%USERPROFILE%\.rfidpostpro\rfidpostpro-dev.pfx`（首次自动生成，密码默认 `rfidpostpro-dev`）；正式发布传 `-CertPfx/-CertPwd` 或环境变量 `RFID_SIGN_PFX`/`RFID_SIGN_PWD` 并加 `-TimestampUrl`；`-SkipSign` 可跳过。自签在客户机默认不受信任，当前仅打通流程 |
| **Mock 开关** | 公开的 `LicenseBridges.IsMockLicensedProvider` / `IsMockLicensed` 已删除（v0.0.63）；**不要**以任何形式加回"运行时放行开关"或把判定搬回托管 |
| **文案国际化** | 授权门禁新增日志/通知/提示已收进 `_keys.json`（当前 **1818** 条）且 7 个语言包补齐；动态文案（胶囊 Text/ToolTip）存字段 `_licenseNotice*`，切语言由 `OnLanguageChanged()` → `RefreshTopBar()` 重算，不要只调一次 `Loc.T` 存死 |
| **协议核心下沉（v0.0.76）** | MES 组帧/行结束符/应答判定/回显解析、帧校验 5 算法、帧拆装、标签分类/解析全部在 `KxSecurityNative.dll`（序号 20~24 + 16~19）；托管 `Domain.Protocols` 只保留 API 与本地化文案，通过 `Domain/Protocols/ProtocolNative.cs` 的 `LoadLibraryEx(绝对路径)+GetProcAddress(序号)` 调用（**不要再在托管里补算法实现**；`Domain` 仍零第三方依赖，只多 kernel32 P/Invoke）。**所有引用 Domain 的工具/测试输出目录必须带 `KxSecurityNative.dll`**（现有 App/UiShot/LocSwitchTest/tests/LicenseNativeTests 的 csproj 已声明 Content + BuildNativeSecurity）；协议入口 Guard 失败返回 -6，托管侧返回空串/false/null 不抛异常（`FrameChecksum` 抛 `InvalidOperationException("运行环境校验未通过")`） |
| **白名单式 Debug 兜底与令牌** | Debug 开发自动授权生效时 `TryCheckFeatureWithToken` 返回 true + null 令牌；`ResendScheduler` 在 `#if DEBUG` 下对 null 令牌退回普通 `BuildUpText`（Release 编译期剥除，Release 必走 `BuildUpTextForReport`）。不要用「token==null 就走普通组帧」的无条件分支，否则 patch 可绕过令牌消费 |
| **Debug 兜底** | Debug 构建 `#if DEBUG` 内置 90 天试用（`ApplyDebugTrialLicense`，`KX_DEV_LICENSE=0` 关闭；`tests/LicenseNativeTests` 开头即设 0 按真实状态机断言）；Release 无该兜底，未激活即拦截。验证未激活锁采集用 Release 或在隔离目录设 `KX_DEV_LICENSE=0`，**不要动真实 `00_ExeBuild/data/LicenseState.ini`** |
| **改 native 的红线** | 导出函数用 `.def` 序号（**1..32**，1~24 为授权/自检/协议核心，25~30 为 V2.11.6 PLC 协议语义层（本项目未用），31/32 为 V2.11.8 放行票据）+ `NONAME`，序号是 `KxNative.cs` / `ProtocolNative.cs` 的硬契约：**只许尾部追加，不许插队/重排**；新增导出要同步改 `include/kx_license_api.h`、`kx_security.cpp`、`.def`、对应托管委托（注意主库 `Kaleidoscope.csproj` 的 `Security\*.cs` 是显式 Compile 清单，V2.11.6 新增的 `PlcProtocolNative.cs`/`IntegrityProbe.cs` 只在 `Kaleidoscope.Security.csproj` 里链接、主库未编译）。改动后跑 `tests/LicenseNativeTests`（**56 断言**）+ `tests/RFIDPostPro.Tests`（383）+ `scripts\build-release.ps1` 全流程 + guard 篡改/激活实测；激活算法口径（指纹/挑战/设备码/payload/状态机/水印）**必须逐字节保持旧版**，否则已发激活码/已激活机器失效。令牌 key `kTokenKeySecret` 与放行票据 key `kGrantKeySecret` 均编译期 XOR 去明文（`KX_STR` 同款），改初始明文只影响令牌/票据（不持久化） |
| **反调试/自校验的坑** | 只做保守检测；命中走软失败不崩；远程桌面/杀软/VM 不应误报。**`NtGlobalFlag` 必须按调试堆位 `& 0x70` 判断，不能 `!= 0`**（开发机实测该字段为 `0x4000`，非调试器也会误报 → Guard 全线拒绝，协议 golden 大面积抛「运行环境校验未通过」）；`VERSION` 行只在**当前入口 exe 文件名出现在清单里**时才与 exe FileVersion 比对（否则 `RFIDPostPro.Tests.exe` 版本 1.0.0 跑守卫 native 必挂 golden）。`integrity.dat` 变更后必须重跑 `build-release` 重新签清单；`integrity.dat` 本身不要进仓库 |
| **宿主混淆入口（库工具）** | 工程根目录 `obfuscar.xml`（占位符 `%IN_PATH%/%OUT_PATH%/%LOG_FILE%/%FRAMEWORK_PATH%`；**ViewModels 用 `SkipType skipProperties="true"` 部分混淆：保留类型名/属性名，方法/字段改名**，Views/Converters/Controls/Localization 仍 Skip）+ 库 `obfuscate-host.ps1`（`-ProjectDir <工程根>` 约定模式 + 显式 `-InPath/-OutPath/-LogFile`）→ 断言「敏感明文消失 / 契约名保留 / 禁止名不存在」。随后库 `confuse-host.ps1`（ConfuserEx 1.6.0，`-InDir artifacts\release-obf -OutDir artifacts\release-conf`，不改名）做第二层加固。**ConfuserEx 的 OutDir 必须为空目录**（先把输入文件拷进去会让 SaveModules 报 IOException）；依赖补进 `InDir` 后再跑（缺 GxIAPINET 等会 Failed to resolve dependency）；`confuse-host` 成功后才把非模块文件补进 OutDir。本项目把 `Kaleidoscope.dll` 一起全量改名，因此 `harden-release.ps1` 必须带 `-AllowRenamedPublicApi`；native 必须先在 `release-conf` 里产出并完成 signtool 签名，再带 `-SkipNative` 调 harden 生成清单（否则签完又被重编，哈希对不上）。**托管 `Security` 里需要隐藏的文件名/敏感字符串禁止写成 `const string`**（const 值进元数据 Constant 表，Obfuscar HideStrings 只加密方法体 ldstr → `obfuscate-release.ps1` 的明文断言会 FAIL；v0.0.77 实测 `const string NativeDllName = "KxSecurityNative" + ".dll"` 踩坑，用 `static readonly string` 解决） |

## 角色权限与调试助手（v0.0.68 起，改权限/页面入口前必读）

> 权限口径**单点定义**在 `Domain/Entities/UserAccount.cs` 的 `UserRolePolicy`，页面门禁与回归用例共用它，
> 不要在各处另写 `Role == Developer` 判断。

| 能力 | 允许角色 | 口径 |
| --- | --- | --- |
| 调试助手（通信体检 / 报文抓包 / **手动 MES 上报**） | dev + admin | 现场负责人要能自己排查「MES 通不通 / 读写器连不连上」，不必每次等厂商到场（`UserRolePolicy.CanUseDiagnostics`） |
| 天线感应灯墙（只读观测 / 现场测试） | 所有角色（含未登录） | 不写配置、不另开连接、不影响采集，只把生产轮询的 `TagObserved` / `AntennaPolled` 画成设备 × 天线口灯墙；现场任何人员都要能确认天线有没有感应（`MainViewModel.IsSensePageSelected` 不设权限拦截；设置菜单所有角色可见） |
| 工位映射 / 通用配置 / 项目档案导入导出 / 用户管理 | 仅 dev | 属「建线改配置」：改错映射整线读点错位、导入档案整份覆盖配置（`UserRolePolicy.CanUseDeveloperTools`） |

- `MainViewModel.CanUseDiagnostics` 是唯一绑定口：页面切换（`SelectedPage`）、账号变化回落（`SetCurrentUser`）、
  设置菜单显隐三处都接它；`CanUseDiagnostics` 必须在 `SetCurrentUser` 的 `RaiseAll` 里通知，否则登录后菜单不刷新。
- 设置菜单把「调试助手」放在「排障」分组（角色胶囊「排障」/ `Tone=Info`），不再放「配置（仅 dev）」区。
- **手动 MES 上报**（调试助手 → MES 上报 → 「手动上报」）：手输载体号 + 工位号，按**生产同一套上行模板**组帧
  （`MesSelfTest.TryBuildManualReportBody` → `MesMessageCodec.BuildUpText`；模板 / 编码 / 行结束符 / 成败关键字全取当前配置），
  独立 TCP 连接发一帧并显示 MES 回复原文 + 本次发送字节。**不写采集记录、不进待上报队列、不改配置**；
  发送前 `PauseMesForDiagnostics()`、跑完 `ResumeMesAfterDiagnostics()`（服务端常限制单连接，否则第二条连接会被 RST 误判成连不上）。
  结论语气只看 `MesSelfTestResult.Tag`，不看中文文案。

## 复用通讯库的控件（V2.6.1 起）

> **UI 开工第 0 步：先查索引（禁止凭印象自绘）**
> `python ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\tools\kx_ui_index.py --find "<中文需求>"`
> —— 返回控件名 + 匹配分 + 卡片路径。命中就读
> `ThirdParty\Kaleidoscope\Kaleidoscope.UI\agent-index\cards\<wpf|winforms>\<名字>.md`
> 拿最小示例；返回「无命中」才是库里真的没有，才允许自绘，并在
> `agent-index\overrides.json` 补一条（否则下次同样需求还得重新找）。
>
> **UI 开工前置**：先读 `ThirdParty/Kaleidoscope/Kaleidoscope.UI/WPF/AGENT_UI_GUIDE.md`
> （30 秒决策树 + 最小代码 + 禁止清单）。本项目走**方案 E 自有键板**，只复用
> **行为/结构类**控件与转换器，不合并库的 Kx/Fresh 样式族（原因见下方复用矩阵）。
>
> 新增自绘件前跑一次审计：
> `python ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\tools\kx_ui_audit.py src`
> 收尾用 `--strict`（高置信命中退出码 1）；豁免理由写在仓库根 `.kx-ui-audit.json`。
> `--list-controls` 可现查库内全部控件类与资源键（自动读源码，不依赖文档抄写）。

升级 submodule 后，以下四个顶栏语义按钮**不要自己手写**，直接用库的子类：

| 控件 | 用途 | 宿主需要给的东西 |
| --- | --- | --- |
| `<ui:KxThemeSwitchButton>` | 深/浅主题开关（太阳↔月亮连续形变，全程线描无填充：光芒外扩缩短 + 太阳圆放大成满月并行 0.46s → 月相 0.18s，共 0.64s） | `IsDarkTheme` 双向绑定 + 配色五件套 |
| `<ui:KxRefreshButton>` | 刷新当前页（图标转一圈，不扫光弧） | `Command` + 配色五件套 |
| `<ui:KxPairPhoneButton>` | 手机扫码配对（图标摇摆） | `Command` + 配色五件套 |
| `<ui:KxSettingsButton>` | 设置菜单（字体齿轮字形 MDL2 E713：点击 Spin 从当前角转一圈 + 悬停预转一个齿距 45°） | `Click` + 配色五件套 |

- 控件自带的尺寸（26×26）、图标路径、动效时序、`ToolTip`、无障碍名全部在控件构造函数里，
  宿主只声明业务绑定。想改图标/动效才去库里改，不要在 XAML 里覆盖。
  **唯一例外是 `IconSize`**：顶栏账号按钮显式锁 `IconSize="16"`（与主题按钮的 14 目检对齐），
  库 V1.11.2 默认值已调到 20，删掉这个显式值图标就会变大。
- **配色五件套**：`Foreground` / `HoverForeground` / `GlowBrush` / `RingBrush` / `RippleBrush`。
  库默认走 `Brush.Shell.*` 键板；本项目用自己的方案 E 键板（未合并库键板），所以每个按钮都要显式覆盖，
  否则 `DynamicResource` 找不到键会退成默认黑色。
- `SunMoonGlyph` 是主题按钮的内部图形（太阳/满月/月牙/光芒同一个纯描边图形），不要单独实例化；需要太阳/月亮图形时说明场景特殊，先看控件是否已覆盖。
- 顶栏在 `WindowChrome` 的拖动区内，**每个可点击控件**都要加
  `sh:WindowChrome.IsHitTestVisibleInChrome="True"`（本项目的主题/设置/三个窗口钮已加）。

### 本项目复用矩阵（新增控件/样式前先查）

| 库控件 / 转换器 | 本项目用法 |
| --- | --- |
| `ChromeDialogWindow` | 全部 14 个弹窗的根元素（含 v0.0.45 的 `MesSelfTestDialog`；小屏高度按工作区在构造里钳制，底栏按钮不出屏） |
| `KxShellDefaults.UseContentClip` | `App.OnStartup` 设 `true`——**弹窗四角全圆的唯一开关**（Border 圆角不裁子元素，库给内容挂圆角 Clip）。新增弹窗自动继承，**不要自己写裁剪代码** |
| `KxShellDefaults.ShadowMargin` | 保持库默认 14（投影留白，`Fx.WinShadow` 落在留白里才完整），**不要改成 0** |
| `ChromeBorderlessWindow` | 主窗口（无边框 + 最大化工作区修正 + 库自带根框圆角 Clip） |
| `KxThemeSwitchButton` | 顶栏深/浅主题开关（太阳↔月亮连续形变全程线描无填充：深→浅光芒外扩变短 + 圆放大成满月并行 0.46s → 月相 0.18s，共 0.64s；`SunMoonGlyph` 只画描边） |
| `KxSettingsButton` | 顶栏设置按钮（V0.0.30 起，V0.0.31 改字体齿轮字形）：32px 圆壳 + 字体齿轮字形（`Segoe MDL2 Assets` U+E713、16px）+ 点击 Spin（从当前角续转一圈）+ 悬停预转一齿距（45°）。宿主给配色五件套 + `Click`；菜单展开高亮用 `Style BasedOn="{StaticResource {x:Type ui:KxSettingsButton}}"` 的 DataTrigger 只改 `Foreground`。字形与动效由库 V2.10.1 定稿，不要在宿主覆盖图标 |
| `KxCapsuleBorder` | 顶栏采集状态、断线提示、菜单角标、未映射提示等两级半圆胶囊 |
| `KxShadowCard` | Popup / 浮层圆角阴影卡片（V0.0.36 起）：内部自动处理阴影留白 + 独立投影层，正文不挂 Effect；宿主显式传 `Background` / `BorderBrush` / `Shadow="{DynamicResource Fx.DialogShadow}"`（方案 E 键板），`CardWidth` 固定卡片本体宽。V2.11.20 起模板 `PART_Card` 自动挂 `KxRoundedClip.ContentClip` 裁内缘圆角。Popup 定位原点在**含留白的外框**：新弹层与 `KxShadowPopup` 搭配（偏移自动补偿，见下行）；`SettingsPopup` 仍为直接放原生 Popup + 手工偏移（`-343/6` → `-379/-30`，各减 36），沿用原值会让卡片右下偏 36px、离按钮太远。`SettingsPopup` 已接入，后续新 Popup/浮层一律用 `KxShadowPopup` + `KxShadowCard` |
| `KxShadowPopup` | 自动补偿 `KxShadowCard` 阴影留白的 Popup（库 V2.11.20 新增，宿主已用于登录弹窗历史下拉 `HistoryPopup`）：`Child` 为 `KxShadowCard` 时监听 `EffectiveShadowMargin` 自动设 `HorizontalOffset=-margin.Left`、`VerticalOffset=Gap-margin.Top`（默认 `Placement=Bottom`、`Gap=4`），浅 36 / 深 44 随主题自动跟；`Child` 非 `KxShadowCard` 时不碰自设偏移。**偏移由控件管，宿主不要同时手设 HorizontalOffset/VerticalOffset，也不要再写一份 −margin 补偿**；卡片宽度 / 最小宽仍由宿主按需绑定（参考 `KxSelectBox` 的 `ScrollViewer.MinWidth` 或 `CardWidth`） |
| `CapsuleRadiusConverter` | `StatusChip` 样式、`AppSwitch` 轨道等无法换标签的模板内部 |
| `InverseBoolConverter` | `App.xaml` 的 `InverseBool` 资源（不再自写同款类） |
| `TrueToVisibilityConverter` | `App.xaml` 的 `BoolToVis` 资源（13 处页面显隐，不再自写同款类） |
| `KxIconButton` / `KxRefreshButton` / `KxPairPhoneButton` / `KxSettingsButton` | 顶栏按钮组按要求保持原样；页面内无其他圆形图标按钮场景 |
| `KxDateTimePicker` | 数据查询页两个日期筛选（V0.0.28 起，V0.0.29 表盘重做为真实双针时钟）。点整框弹「日历 + 时钟表盘」下拉卡片，日期与时分即时写回；表盘只有一组 1~12 + 长短双针，上午/下午靠转圈或点大字旁标签表达。**底部只有「今天 / 现在」两键，没有「完成」键**（选择即生效，收起靠点外部/Esc），两键是自绘圆角按钮（`BottomButtonCornerRadius` = 8）。**输入框自带默认尺寸 190×40，宿主不要再写 `Width`**（写了会覆盖默认值）；配色全走库内依赖属性（`AccentBrush` / `ForeBrush` / `MutedBrush` / `InputBackgroundBrush` / `InputBorderBrush` / `PanelBrush` / `CardBorderBrush` / `ButtonSecondaryBackgroundBrush` / `DialFaceBrush` / `DialFaceEdgeBrush` / `DialTrackBrush`），宿主用 `DynamicResource` 逐项传入 |
| `KxLiquidGlassBar` | 顶栏 tab 切换动效（V0.0.34 起）：**只画选中胶囊，不画玻璃块**。玻璃填充 / 亮边 / 外圈 / 柔影全部不设（库纪律「空刷子＝不画对应层」），只设 `ActiveFill`（`PrimaryDimBrush`）、`PillCornerRadius`（`10`＝原 `BtnCornerRadius`）。三个 `RadioButton`（`TopNavItem`）直接做子项，`IsChecked` 与 `ui:KxLiquidGlassBar.IsActive` 绑同一份数据。**三条纪律**：① `TopNavItem` 的选中背景必须 `Transparent`，否则盖住胶囊；② 子项 `Margin` 归零、间距走 `ItemSpacing`（胶囊矩形含 Margin，留着会多出一截）；③ `ActiveFill` 与圆角必须与旧选中底色一致——这个控件只接管"底色滑动"，不接管文字/字重/悬停 |
| `KxNavButton` | 未用（V0.0.34 试过整条玻璃导航，已回退：整条玻璃会改变按钮静态外观，需求只要切换动效）。库 V2.10.4 修复了「自定义内容（StackPanel/Grid）不跟随选中/悬停配色」，以后真要用时内容里的 TextBlock 不要显式设 `Foreground` |
| `FormField` / `KxTextBox` / `KxComboBox` / `KxSwitch` / `KxCard` / `KpiCard` / `KxStatusDot` / `KxInfoBox` / `KxSlimScrollBar` / 按钮族 | 未用：这些是绑 `Brush.Shell.*` 的 keyed 样式，本项目走方案 E 键板（见 `Themes/Controls.xaml`），合并整套库键板会串色 |
| `KxRoundedClip` | 卡片内缘圆角裁剪（库 V2.10.8 起走 `ContentClip`：挂在带 `CornerRadius` 的 `Border` 上自动裁 `Child`，半径按 外圆角 − 边框 − 内边距 算、主题/圆角/边框/内边距/Child 变化自动同步）。v0.0.52 起由 `Themes/Controls.xaml` 的 `AppCard` / `AppCardPad0` 样式 Setter 统一开启，14 处卡片已统一套 `AppCardPad0` 并删掉逐子元素 `Radius="12"`。单元素手动裁剪才用 `Radius`；不要挂在卡片 Border 自身（会裁掉边框圆弧）；整窗弹窗四角仍走 `KxShellDefaults.UseContentClip` |
| `KxDonutChart` / `KxToolGroup` / `KxWaterRippleLayer` / `KxImageStage` / `KxFrameSurface` / `NumericUpDownLite` / `PasswordInput` | 未用：当前页面无对应场景（无环形图、工具组、相机舞台、密码框） |
| `KxSelectBox` / `KxSelectItem` | 全部 WPF 下拉框（V0.0.54 起，12 处：数据查询、设备与通讯、调试助手、通用配置、日志与数据、用户管理、外观、设备编辑）。库 V2.10.9 新增，保留原生 ComboBox API，零主题键；宿主统一走 `Themes/Controls.xaml` 的 `AppComboBox`（`TargetType="{x:Type ui:KxSelectBox}"`）注入方案 E 配色：`AccentBrush=PrimaryBrush` / `ArrowBrush=MutedBrush` / `PanelBrush=PanelBrush` / `PopupShadow=Fx.DialogShadow` / `RowHoverBrush=RowHoverBrush` / `SelectedBrush=PrimaryDimBrush` / `SelectedForegroundBrush=CodeFgBrush`；不再写模板、不再用 `AppComboBoxItem`（已删）。下拉层用 `KxShadowPopup` + `KxShadowCard`（独立投影留白），留白偏移由 `KxShadowPopup` 自动补偿（V2.11.20 起，控件内不再手算 Offset），**不要再手写 Popup Offset** |

### tab / 页签切换动效（硬性，不要等用户提醒）

- 以后新增或改造任何 tab / 页签 / 分段单选（顶栏导航、页面内页签、状态分段），
  切换动效**一律液态玻璃**：复用 `KxLiquidGlassBar`，玻璃填充 / 亮边 / 外圈 / 柔影全空，
  只画选中胶囊；胶囊填充与圆角必须与旧选中底色一致（`PillCornerRadius` 传原按钮圆角）。
- **不要**把整条 tab 做成玻璃块——那会改变按钮的静态外观；也**不要**用瞬间切换的
  选中底色或自己写滑动动画。库的弹簧（液滴拖拽 / 按压缩放）是唯一实现。
- 结构：原 `RadioButton` / 按钮做 `KxLiquidGlassBar` 子项，
  `ui:KxLiquidGlassBar.IsActive` 与选中状态同源；子项 `Margin` 归零、间距走 `ItemSpacing`。

## 版本号规则（硬性，不要等用户提醒）

- 当前版本 **v1.0.17**（2026-12-31 起；「关于软件」删四行摘要（研发厂商 / 应用产线 / 接入设备 / 接入工位）并改 `Width="560" SizeToContent="Height" MinHeight="300" MaxHeight="620"` 等比收缩到约 329px 高，`MainViewModel` 删 `LineNameText` / `DeviceSummaryText` / `StationSummaryText`；按 Alt 不再出现系统黑色虚线焦点框——`App.OnStartup` 走 `InputManager.Current.PreProcessInput` 吞单独的 `LeftAlt/RightAlt`（`Key.System` 判断、只设 `ke.Handled=true` **不 `e.Cancel()`**），Tab 的 `AppFocusVisual` 紫框与 Alt+F4 保留；`_keys.json` 1822 键并补齐 7 包）。
- 上一版 **v1.0.16**（2026-12-31 起；登录弹窗历史账号下拉圆角修复：改用库 `KxShadowPopup` + `KxShadowCard`（库 WPF 线升 **V2.11.20**：新增 `KxShadowPopup` 自动补偿阴影留白偏移、`KxShadowCard` 模板自动内缘圆角裁剪、`KxSelectBox` 模板同步改用）+ 宿主删手算偏移代码；`_keys.json` 1829 键并补齐 7 包）。
- 上一版 **v1.0.15**（登录弹窗「记住密码」（DPAPI 当前用户加密存 `data\remembered_<账号小写>.dat`，明文 `user\npassword`，dev 完全不记住）+ 登录会话固定 10 分钟过期自动登出（`MainViewModel.CheckLoginSessionExpiry` 每秒检查、在授权巡检早退之前，过期 `SetCurrentUser(null)` + 运行日志）+ 改密/重置密码/删账号联动清理记住密码与登录历史；`_keys.json` 1829 键并补齐 7 包）。
- 上一版 **v1.0.14**（轮询与显示链路提速：`ReaderPoller.PollAllAntennas` 环形起点真正推进 `(start+1)%count`（`step=0` 起、每轮每口一次，打破固定顺序与流水线节拍共振）+ 轮询间隔改「最小轮询周期」（整圈耗时长于 `PollIntervalMs` 不再额外睡 200ms）+ 设天线无应答且解析规则带帧内天线号时继续盘存（不因偶发丢回包漏整口）+ `ReaderClient.TransactMulti` 的 `onFrame` 异常写 `处理上传帧异常：{0}` 通知（不再静默丢标签）+ `DailyFileLogger` 后台写线程异步落盘（调用线程只入队+同步触发 `EntryWritten`，`Dispose` 排干）+ `ViewModelBase.UiInvoke` 优先级 `Background → DataBind` + `AppHost.RaiseRecordEvent` 逐订阅者隔离；`_keys.json` 1826 键并补齐 7 包）。
- **默认只递增补丁位**：`0.0.2 → 0.0.3`，即只改最后一位 `x`。
  **minor（`0.x.0`）与 major（`x.0.0`）必须由用户明确指示**，不要自作主张跳号。
- **库版本与宿主版本各自独立**：改库时只升库的版本（WPF 线 patch，写库 `CHANGELOG.md`），
  宿主照常升自己的 patch；不要因为"这次改得大"就给任意一端跳 minor。
- 每次功能或修复收尾，以下位置的值必须**同时改、且完全一致**：
  1. `src/RFIDPostPro.App/RFIDPostPro.App.csproj` 的 `<Version>`；
  2. `CHANGELOG.md` 顶部新增 `## [0.0.x] — YYYY-MM-DD` 小节；
  3. `MainViewModel._footVersionText` 与 `SetCurrentUser` 里的兜底字符串
     （运行时读 `Assembly.GetName().Version`，兜底值也要跟着改，否则异常路径会显示旧号）；
  4. `README.md` 等文档里若写死了版本号，一并改。
- 页脚显示 `Assembly.GetName().Version.ToString(3)`，由 csproj `<Version>` 决定：
  改完 csproj 需重新构建才生效（输出的 exe 属性里也能核对到同一版本号）。
- 版本号只增不减；不要为了"整齐"回退或跳号。

## 图标与快捷方式（四处同源）

- **唯一图标源**：`tools/make_icon.py`（方案 E 渐变 + RFID 波纹）。
  改配色只改脚本里的 `C1` / `C2`，重跑即同时更新 `Assets/app.ico` 与 `Assets/app-64.png`。
- **四处必须指向同一张图**，改图标时一起核对：
  1. exe 内嵌图标：csproj `<ApplicationIcon>Assets\app.ico</ApplicationIcon>`
     （资源管理器、快捷方式默认取它）；
  2. 窗口图标（任务栏 / Alt+Tab）：`MainWindow.xaml` 的 `Icon="/Assets/app.ico"`
     （显式设置，避免不同 DPI 下取到 exe 的哪一帧不确定）；
  3. 快捷方式：桌面 + 开始菜单的 `.lnk`，`IconLocation` 指向 exe（`...exe,0`），
     **不要**单独指定别的 ico 文件，否则以后换图标只换一半；
  4. 界面品牌徽标：顶栏 `<Image Source="/Assets/app-64.png" />`
     （同源 64px PNG；WPF 直接显示 `.ico` 会取最大帧再缩，26px 下偏糊）。
- **新增资源要显式声明**：ico / png 不在 WPF 默认 `Resource` 通配里，
  csproj 必须写 `<None Remove="..." />` + `<Resource Include="..." />`，否则 `Window.Icon`
  在运行期找不到资源、窗口图标退回空白。
- **快捷方式位置（本机开发环境）**：
  `%USERPROFILE%\Desktop\RFID 产线数据采集.lnk`、
  `%APPDATA%\Microsoft\Windows\Start Menu\Programs\RFIDPostPro\RFID 产线数据采集.lnk`。
  目标 `00_ExeBuild\RFIDPostPro.exe`，工作目录 `00_ExeBuild`。换机器部署时按同样方式重建。
- 改完图标若资源管理器仍显示旧图，是系统图标缓存，执行 `ie4uinit.exe -show` 刷新。

## 文档同步（每次任务完成必做）

> **不要等用户提醒**：每次收尾按下面清单逐条过一遍，改到哪条就同步哪条；
> 改完在回复里说明"已同步哪些说明文件"，漏了的当场补。

- **`CHANGELOG.md`**：顶部更新当前版本小节（版本号按上节规则取 `0.0.x`）。
- **约定沉淀**：新踩的坑写进本文件"已知 UI 坑位"表或对应小节。
- **代码注释**：关键方法写清"做什么 + 为什么 + 怎么改"，中文 UTF-8，写完自查编码。
- **`Docs/00_项目总纲.md`**：业务口径变了要同步更新（帧结构、字段、策略）。
- **`Docs/01_反编译防护与授权加固方案.md`**：发布加固/授权改造任务按该文档 Phase 0~4 执行
  （开工前先读其「执行者须知」与 §2 待拍板决策，完成后更新文末「进度记录」）。
- **库控件语义索引（改 UI / 改库控件时必做）**：新增或改名了 `Kaleidoscope.UI` 的控件/样式键，
  或改了可复用行为 → 补 `ThirdParty\Kaleidoscope\Kaleidoscope.UI\agent-index\overrides.json`
  一条（别名 / 一句话 / 不要用于）→ 跑
  `python ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\tools\kx_ui_index.py --build` 和 `--check`
  （必须 0 FAIL）。**新增控件不补别名 = 下次需求还是找不到它**。
- **库侧说明文件**：动了库要在库仓库同步 `CHANGELOG.md`、`Kaleidoscope.UI/README.md`
  （agent-index 小节）、`WPF/AGENT_UI_GUIDE.md`（入口）；宿主侧的复用矩阵/坑位表同步更新。
- **控件画廊（外观/控件有变化时必做）**：库的 `docs/gallery/*.png` 是 `GALLERY.md` 的图源，
  由 `Kaleidoscope.UI/tools/KxGallery`（WPF）与 `tools/KxGalleryWin`（WinForms）生成。
  改了控件外观/新增控件 → 重跑两个工具覆盖图片，否则画廊页展示的是旧样子。
- **`README.md` / 用例**：新增可见功能、目录结构、部署文件、命令时同步；纯内部重构可跳过，
  但要在心里过一遍这个判断。
- **提交前自检**：`git status` + `git diff` 确认范围与文档同步；用户不要求 commit 时只留工作区改动。

## 文档（xlsx）生成坑位

> 改交给客户的 xlsx 表格（如 `Docs/天线逐口确认表.xlsx`），**能用 Excel COM 就不要用 openpyxl 重建**。下面每条都是实测踩过的。

| 症状 | 根因 | 正确做法 |
| --- | --- | --- |
| Excel 能开，WPS 报"文件已损坏" | 原文件由 WPS 创建，`docProps/custom.xml` 带私有 `ICV` 校验值；openpyxl 改了内容却原样保留旧 ICV | 删 `docProps/custom.xml`，**同时**删 `[Content_Types].xml` 里的 Override 与 `_rels/.rels` 里的 Relationship；只删文件不删引用反而更坏 |
| 长说明被截断，断在 `《天线逐口确认表》` 这类书名号处 | openpyxl 往返（load→save）写 sharedStrings 时截断 | 长文本一律用 Excel COM 写：`Range.Value = text` + `WrapText=True` + 显式 `RowHeight`，写完用 COM 读回比对 `len` |
| 重建 sheet 后原文件批注全丢 | openpyxl 删除 sheet 不会搬 `comments*.xml` / `vmlDrawing*.vml` | 逐个 `cell.comment = Comment(...)` 补回，或干脆整表走 Excel COM，不要 remove+create |
| 双击 .xlsx 报"损坏"，但 Excel 实测能打开 | `.xlsx` 关联被别的程序抢了（本机实测指向 `D:\Program Files\ZCode\ZCode.exe`） | `assoc .xlsx` 查关联，必要时改回 `Excel.Sheet.12`；别急着判定文件损坏 |
| 保存后行高 / 列宽与设定值差 0.05 | pt→px→pt 往返取整 | 正常，不用修 |

**改完必跑的校验链**：`zipfile.testzip()` 无错 → openpyxl 读回关键单元格并核对长度 → Excel COM 打开读 `.Value` 比对 → 导出 PDF 渲染 PNG 目检 → 确认未改动的 sheet 一字未变。

## 解决方案文件（不要删）

根目录 `RFIDPostPro.sln` 是**唯一入口**，`dotnet build` / VS 都从这里进。

- **项目顺序有意义**：`RFIDPostPro.App` 必须排在第一个非文件夹位置。
  VS 首次打开时把「项目列表里第一个可启动项目」当默认启动项目，sln 里
  没有单独的「启动项目」字段（它存在 `.vs\*.suo` 里，不随仓库分发）。
  如果 App 被排到后面，新克隆的人按 F5 会报「无法直接启动类库」。
- **项目类型 GUID 不能错**：SDK 风格工程（本项目 4 个 + `Kaleidoscope.UI`）
  必须用 `{9A19103F-16F7-4668-BE54-9A1E7A4F7556}`；老式 csproj
  （`Kaleidoscope` 主库）用 `{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}`。
  用 `dotnet sln add` 新增项目后要检查一遍，它默认全写成老式 GUID，
  VS 会用旧项目系统加载 SDK 工程并报「不支持」。
- 只放**被实际引用**的库项目。`ThirdParty/Kaleidoscope` 下的 `Demo` /
  `ConfigEditor` / `Kaleidoscope.UI.WinForms` / `Detection` 与本项目无关，
  加进来只会拖慢加载、多报警告。
- `Kaleidoscope.UI` 是多目标 `net472;net8.0-windows`。本项目只用 net472 产物，
  但 VS 会尝试解析两个目标；缺 .NET 8 SDK 时靠 NuGet 还原引用包即可，
  不要为了消警告去改 submodule 的 csproj。

## 远程仓库与 submodule

| 仓库 | 地址 | 说明 |
| --- | --- | --- |
| 主仓库 | <https://github.com/lq700212/RFIDPostPro> | 默认分支 **`main`** |
| 子模块 | <https://github.com/lq700212/kaleidoscope> | 挂在 `ThirdParty/Kaleidoscope` |

- **分支名必须是 `main`**。GitHub 仓库默认分支就是 `main`；若本地用 `master`
  推上去，远端会变成「main 空着、代码在 master」，新克隆的人拿到的是空仓库。
- **改库之前先更新库版本（硬性，不要等用户提醒）**：
  只要本轮要改 `ThirdParty/Kaleidoscope` 里的代码，第一步先
  `git submodule update --remote ThirdParty/Kaleidoscope`，确认基于最新库改动；
  然后**先升库的版本**（WPF 线 patch，`CHANGELOG.md` 顶部记条目），再动代码。
  基于旧子模块指针改库 = 改动会丢（上游早已改过同一段）或推不上去。
  只"使用"库控件时也先更新，保证读到的纪律/坑位说明是最新的。
- **改子模块后要两边推**：先在 `ThirdParty/Kaleidoscope` 里提交并 `git push`，
  再回主仓库提交指针。否则主仓库记录的 commit 在 kaleidoscope 仓库里不存在，
  别人 `git submodule update --init` 会报「找不到对象」。
- **提交前检查 submodule 指针是否可达**：
  `git -C ThirdParty/Kaleidoscope merge-base --is-ancestor <指针commit> origin/main`
  返回 0 才算安全。
- `git clone` 必须带 `--recurse-submodules`，否则 `ThirdParty/Kaleidoscope` 是空目录，
  sln 里两个库项目加载失败（见 README「克隆」）。
- 本机开发时 `submodule.*.url` 可临时指向本地路径（`E:/Project/kaleidoscope`）
  加速拉取，但**提交前要确认 `.gitmodules` 里是 GitHub 地址**，那是随仓库分发的。

## 常用命令

```powershell
# 构建整个解决方案
dotnet build RFIDPostPro.sln --nologo -v q

# 或只构建主程序（级联四层）
dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj --nologo -v q

# VS 自带 MSBuild（排查 VS 能打开但 CLI 构建失败的问题时用）
& "D:\Program Files\Microsoft Visual Studio\18\Enterprise\MSBuild\Current\Bin\MSBuild.exe" `
    RFIDPostPro.sln /t:Rebuild /p:Configuration=Debug /p:Platform="Any CPU" /v:m

# 冒烟（在运行目录启动，10 秒后确认进程存活且标题正确）
cd 00_ExeBuild; Start-Process .\RFIDPostPro.exe; Start-Sleep 10

# 协议 golden 用例（改协议/解析后必须先跑）
dotnet run --project tests\RFIDPostPro.Tests\RFIDPostPro.Tests.csproj

# 授权核 native 对照/回归（改授权核 / 薄封装后必须先跑；56 断言，含真实签发激活 + 放行票据）
dotnet build tests\LicenseNativeTests\LicenseNativeTests.csproj
tests\LicenseNativeTests\bin\Debug\net472\LicenseNativeTests.exe

# 单独构建 native 授权核（库内脚本，默认输出到子模块 bin 目录；ReleaseGuard 只给发布链）
powershell -NoProfile -ExecutionPolicy Bypass -File ThirdParty\Kaleidoscope\Tools\build-native.ps1 -Configuration Debug -OutDir 00_ExeBuild

# MES 模拟器（无 MES 时联调上报与重发）
dotnet build tools\MesSimulator\MesSimulator.csproj
tools\MesSimulator\bin\Debug\net472\MesSimulator.exe --port 6001

# Release 加固发布包：Release 构建 → Obfuscar 混淆 → ReleaseGuard native → 代码签名（默认自签开发证书）
# → integrity.dat（签名后文件哈希清单 + 私钥签）→ 混淆后 golden → zip → 解压冒烟 → SHA256SUMS
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build-release.ps1
# 正式发布：-CertPfx xxx.pfx -CertPwd *** -TimestampUrl http://timestamp.digicert.com；无证书流程可 -SkipSign

# 生成图标（改品牌色后重跑）
python tools\make_icon.py

# 重新生成 README 截图（离屏渲染，不抢焦点、不进任务栏）
dotnet build tools\UiShot\UiShot.csproj
tools\UiShot\bin\Debug\net472\UiShot.exe

# 登录弹窗离屏断言 + 浅/深截图，或前台真机目检历史下拉（12 秒后自动退出）
tools\UiShot\bin\Debug\net472\UiShot.exe --login-dialog
tools\UiShot\bin\Debug\net472\UiShot.exe --login-live

# 交互演示（浅色 + 演示数据，窗口停在屏幕上，退出时关闭窗口即可）
# 用于验证"静态截图看不出来"的交互，如 DataGrid 列宽拖动、报文流导出
tools\UiShot\bin\Debug\net472\UiShot.exe --live          # 停在数据查询页
tools\UiShot\bin\Debug\net472\UiShot.exe --live-diag     # 停在调试助手页
tools\UiShot\bin\Debug\net472\UiShot.exe --selftest-dialog  # 离屏渲染 MES 自测弹窗四态到 %TEMP%\rfidpostpro-uishot-selftest

# 查库里有没有现成控件（中文需求 → 控件名 + 卡片路径；改库控件后重建索引并校验）
python ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\tools\kx_ui_index.py --find "状态灯"
python ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\tools\kx_ui_index.py --build
python ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\tools\kx_ui_index.py --check
```

## 待办与已知限制（诚实记录）

- [ ] **未接真实读写器与真实 MES 联调**：协议实现只在 golden 用例与 MES 模拟器上验证过（最大风险）。
- [x] **读取记录已落盘 SQLite（v0.0.70）**：`ReadRecordStore` 写 `data\read-records.db`（18 列 + 4 索引，单写线程队列 + 独立短连接读），
      重启不丢、数据查询页可按日期范围跨天查询与导出；保留天数跟随 `logging.retainDays`（默认 90）自动清理；
      总览「今日读取」仍只统计本次运行产生的记录，历史看数据查询页。
- [x] **发布链补 SQLite 文件后已重跑 `scripts\build-release.ps1` 全链（v0.0.76，v0.0.77、v0.0.78、v0.0.79 复跑）**：`System.Data.SQLite.dll` 与
      `x64/x86\SQLite.Interop.dll` 随包分发并纳入 `integrity.dat`（v0.0.79 起 27 文件：原 10 项 + 16 个第三方 DLL + `RFIDPostPro.exe.config`，
      发布链 Step 6 后做清单覆盖断言）；混淆 + ConfuserEx 第二层 + 签名后
      golden 375/0、smoke 正常、`SHA256SUMS` 递归清单正常；篡改 native/interop/第三方 DLL/config 任一字节托管完整性与 native 自校验均拒（-6）。
      0.0.78 起 `integrity.dat` 使用 RFIDPostPro 专属完整性密钥（`tools\IntegrityKey\`）与项目 header，发布链断言 native 实际编译公钥/header == 清单首行；
      0.0.79 起自定义入口 `Program.Main` 启动配置守卫拒绝 `<codeBase>`/越界 `<probing>`/`<appDomainManager*>`。
- [x] **授权加固离线方案已落地（v0.0.63）并在 v0.0.76/v0.0.77/v0.0.78/v0.0.79 完成 P0/P1/P2 加固**：授权核下沉 `KxSecurityNative.dll`
      （指纹/验签/状态机/水位/激活 + 协议核心序号 16~24 + V2.11.8 放行票据序号 31/32）、令牌真消费（feature 3 上报组帧一次性令牌）、
      放行票据双向核销（主判定 `IsProductionAllowed` 令牌化）、多点 `CheckFeature(1/2/3)`、Release 自校验（27 文件清单 + 随机窗口 + 整段 `.text` 磁盘/内存比对 + 32 导出/内部函数入口 32 字节比对 + 反调试含 Dr7 使能位 + 全部导出 `KX_GUARD_CHECK` 无单点）、
      托管侧独立 `Kaleidoscope.Security.IntegrityGuard` 验签（Release 缺清单即拒；v0.0.78 起 header/公钥构建期注入、按项目隔离）、完整性专属密钥（`tools\IntegrityKey\`）、Obfuscar + ConfuserEx 双重加固、ViewModels 部分混淆、
      版本水位防降级；`LicenseNativeTests` 56 断言、发布链全链通过（0.0.79 全链 EXIT=0，zip `RFIDPostPro-0.0.79-win-x64.zip`）。
- [ ] **Release 本地运行注意（v0.0.79）**：托管 `IntegrityGuard` 在 Release 构建下要求同目录有合法 `integrity.dat`，
      直接跑 `00_ExeBuild`（`dotnet build -c Release` 产物，无清单）会被判未授权（界面能开、采集/上报被拦）；
      开发调试用 Debug 构建，联调/交付用 `scripts\build-release.ps1` 的 stage 包。
- [ ] **在线激活 / 周期租约未做**（D1=B：工厂工控机常无外网，用户 2026-12-22 确认暂不做）；客户端无联网判定。
- [ ] **正式代码签名证书未采购**：当前用自签开发证书打通流程（`%USERPROFILE%\.rfidpostpro\rfidpostpro-dev.pfx`），正式发布前换 OV/EV + 时间戳。
- [ ] native 未使用 LLVM/OLLVM 控制流混淆或商业壳（本机无 LLVM 工具链；现用源码级不透明谓词/手工平坦化 + ConfuserEx constants/ctrl flow）；
      自校验已做文件哈希 + 清单签名 + 整段 `.text` 磁盘/内存逐字节比对 + 全部导出/关键函数入口 32 字节比对（v0.0.77），
      托管侧另有独立验收（未做带密钥 CRC 校验，如遇误报优先调整检测位/软失败阈值而不是直接去掉检测（`NtGlobalFlag` 只能按 0x70 调试堆位判断））。
- [ ] 可选增强（尚未做）：激活码格式扩展（现 payload 绑定 fp8 32bit + challenge 32bit；可新增类型字节加长/缩短有效期，保持老码兼容）。
- [ ] **正式发布前验证升级盘上的既有 `data\LicenseState.ini` 仍能识别**（指纹/挑战/激活码口径未变，`tests\LicenseNativeTests` 已单机逐字节对照；换机器需重新比对 `fp8`）。
- [ ] **MES 6001 现网联调仍待确认**：v0.0.58 已按旧线口径对齐（无换行 + 每秒 `ALIVE` + ERR 节流），但 6001 的 RST/ERR 是否消失取决于服务端状态与监听进程（待 MES/IT 核实）；12-19 抓包已证“换行导致 RST”不成立。
- [x] **默认天线映射已按 2026-12-22 新口径预置**（48 口 / 24 站，工位号 `4101`~`4124`；
      同站进站 `41XX`、出站 `41XX_1`；7/10 号站单读点直接 `4107`/`4110`；2 个空口不启用）；
      换线或接线变化后仍需按现场实际核对/更新，改完在「工位映射」页保存生效。
- [ ] **上报闸门默认关闭**：交付前必须到「通用配置 → MES 对接」打开，否则记录只采集不上报。
- [ ] **默认设备 IP 是旧线实测值**（`192.168.0.171`~`176`），换线后按现场实际修改。
- [ ] **默认 MES 地址是旧线实测值**（`10.254.0.12:6001`），现场必须改。
- [ ] 报表/统计功能未做（当前只有查询 + 导出）。
- [ ] MES 自测固定按 **TCP 客户端** 直连目标 IP : 端口（现场当前传输方式）；串口 / HTTP / TCP 服务端模式
      尚未纳入自测（弹窗里可手改目标 IP : 端口临时测别的 TCP 端点）。
- [ ] 未做：PLC 联动、数据库中间表、TID/User 区读取、缓存模式、文本分隔符协议、
      记录归档回放、手动补过账（扩展思路见 `Docs/00_项目总纲.md` §十）。
      ~~超过 8 口的天线~~ 已于 v0.0.37 支持（1~32 口，`ReaderConfig.AntennaCount`）。
      ~~缓存位不上报~~ 已按 2026-12-22 现场口径更正：所有启用读点默认都上报（见 §10 上报口径）。
- [ ] 未做 24 小时以上稳定性测试。
- [ ] **设备一（192.168.0.171）设天线后仍轮转全部天线**：2026-12-12 现场报文流里设天线
      1/4/5/6/7/0 时，标签仍出现在天线 2/3，盘存结束帧天线号恒为 `07`；设备二正常回显所设天线。
      软件按应答天线号映射，业务结果正确；若要求严格单口轮询需核对设备一工作模式/固件，
      或改用快速轮询。
- [ ] 在场类上报策略（进入事件 / 周期重报 / 稳定确认 / 进出事件）状态在内存里，
      程序重启后正在工位上的载体会再报一次；对重复上报敏感的现场用时间窗。
