<div align="center">

<img src="src/RFIDPostPro.App/Assets/app-64.png" width="64" alt="RFIDPostPro" />

# RFID 产线数据采集上位机

**读取 RFID 标签 → 按天线映射到产线工位 → 记录落盘 SQLite 并上报 MES，失败自动重发，重启不丢、跨天可查可导。**

![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.7.2-512BD4)
![WPF](https://img.shields.io/badge/UI-WPF-0C54C2)
![C%23](https://img.shields.io/badge/C%23-8.0-239120)
![Version](https://img.shields.io/badge/version-1.0.12-A78BFA)

面向 RFID 产线的数据采集上位机，运行在 Win10/11 工控机上。
默认按 6 台读写器、48 个天线口、24 个产线工位（每站 2 个读点）配置：产线标识 `41` + 站号 = 工位号 `4101`~`4124`，
同一站首读点（进站）`41XX`、次读点（出站）`41XX_1`，只有一个启用读点的站（7、10 号站）直接 `41XX`；支持深 / 浅双主题热切换（点击顶栏主题按钮时圆形揭示过渡：深→浅从按钮向外扩散，浅→深从四周向按钮圆心收缩，按钮投影为新旧两套 stage 按揭示遮罩权重混合、收尾只留新主题终态，按钮连续形变在旧/新背景上逐帧可见；揭示由原生分层覆盖窗位图合成驱动，旧主题快照优先 `PrintWindow` 抓取 + 四角圆角 alpha 重建、旧/新快照复用像素缓冲，动画期帧间隔稳定在 60Hz 级；按钮太阳↔月亮连续形变全程线描无填充：深→浅 光芒向外扩散并越来越短 + 太阳圆同步放大成满月（同段并行 0.46s，圆到满月时光芒刚好消失）→ 满月变月牙 0.18s，总 0.64s；浅→深为严格时间倒放）。
**结构参数可配**：每台天线口数 1~32、工位号格式（正则）、设备台数与连接方式、天线→工位映射
（「批量建线」一次生成）都在界面里改；换 42/43 产线只改批量建线起始工位号（`4201` / `4301`）或逐口工位号，不改代码；整套配置可用「项目档案」导出/导入 `.rfidproj` 搬到另一条线。

</div>

---

## 桌面端（RFIDPostPro 上位机）

运行在产线工控机上的 WPF 采集上位机，是本项目唯一交付端。

| 运行总览 | 设备与通讯 |
| --- | --- |
| ![](Docs/images/desktop/01_overview.png)<br><sub>运行总览（含首屏实时日志）</sub> | ![](Docs/images/desktop/02_devices.png)<br><sub>设备与通讯</sub> |
| ![](Docs/images/desktop/03_stations.png)<br><sub>工位映射</sub> | ![](Docs/images/desktop/04_records.png)<br><sub>数据查询</sub> |
| ![](Docs/images/desktop/05_diagnostics.png)<br><sub>调试助手（通信体检 + 报文抓包，dev / admin）</sub> | ![](Docs/images/desktop/05b_diagnostics_mes.png)<br><sub>调试助手 › MES 上报分段：手动上报并显示 MES 回复原文</sub> |
| ![](Docs/images/desktop/07_overview_light.png)<br><sub>浅色主题（`Ctrl+D` 热切换）</sub> | 深 / 浅双主题切换：从顶栏主题按钮轮廓起跳的光波扩散揭示（深→浅）/ 四周向按钮收缩（浅→深，核心在库 `KxThemeRevealTransition`），按钮太阳↔月亮连续形变全程线描无填充（光芒外扩变短 + 圆放大成满月并行 0.46s，再变月牙 0.18s，共 0.64s），弹窗与卡片同步换肤，无需重启 |

天线感应灯墙（现场测试，所有角色含未登录可用；不依赖抓包开关）：拿标签靠近天线，对应口亮灯并保持几秒；
绿=有效载体（`有效 X0028`），橙=其他（非载体，不生成记录也不上报），灰=轮询正常但空读，红=轮询异常，暗=未启用/未映射，设备离线时整组标红。
| 全部设备（深色） | 单设备放大（浅色） |
| --- | --- |
| ![](Docs/images/desktop/10_sense.png)<br><sub>6 台设备 × 8 口灯墙 + 最近感应明细（同一标签连续感应合并计数）</sub> | ![](Docs/images/desktop/10b_sense_light.png)<br><sub>筛选单台设备后灯格放大；顶部统计与明细只算当前筛选范围</sub> |

通用配置页（仅 dev）：协议、解析、上报策略、MES 接口都在这里改，不需要改代码。

| 配置项 | 试算工具 |
| --- | --- |
| ![](Docs/images/desktop/06_protocol.png)<br><sub>11 组 80 余项配置，每项带说明与默认值</sub> | ![](Docs/images/desktop/06b_protocol_tools.png)<br><sub>贴真实数据校准解析规则</sub> |

弹窗采用圆角卡片 + 淡紫标题栏，深浅两套主题同步换肤：

| 登录 | 软件授权 |
| --- | --- |
| ![](Docs/images/desktop/08_login.png)<br><sub>登录（未登录时点顶栏人形图标）</sub> | ![](Docs/images/desktop/09_activate.png)<br><sub>软件授权（设备码 / 激活码）</sub> |

## 功能

| 页面 | 快捷键 | 说明 |
| --- | --- | --- |
| 运行总览 | `Ctrl+1` | 仪表条、24 个工位实时状态、6 台读写器方块、首屏实时日志 |
| 设备与通讯 | `Ctrl+2` | 连接清单、断线提示、增删改设备、通讯参数一览；名称 / 位置 / IP / 端口行内直接编辑，↑↓ 调整顺序，点「保存修改」生效 |
| 工位映射 | `Ctrl+3` | 天线口 → 读点工位号对照（仅 dev；进站 `4101` / 出站 `4101_1`），工位号 / 工位名称（逐口，如 `1_1号站`）/ 读点名（如 `进站（缓存）` / `出站（人工）` / `出站（螺丝机）`）/ 是否上报 / 是否启用行内编辑，点「保存修改」生效，支持一站多点与校验；「批量建线」按设备数与每台口数一次生成全部映射（第 2 个读点起自动加 `_1`、`_2`…） |
| 数据查询 | `Ctrl+4` | 历史记录落盘 SQLite（`data\read-records.db`），程序重启后仍可查；载体 / 工位 / 日期范围（支持跨天）/ 结果组合筛选，KPI 汇总、分页、导出 CSV；列宽可拖动，长载体悬停看全文，状态用明确文案（待确认 / 重发中 / 未上报 / 失败） |
| 调试助手 | `Ctrl+5` | `dev` / `admin` 可见：一键 6 步通信体检（配置 / 网段 / Ping / TCP / 固件 / 天线），逐步给结论与整改动作，报告可直接发厂家；下方保留实时报文流，可导出 `.log`（全量缓冲，UTF-8 带 BOM）；MES 上报分段可「手动上报」——填载体号 + 工位号直接看 MES 回复，不必叫人去工位放盘子 |
| 天线感应 | 齿轮菜单 | 所有角色（含未登录）可用：只读观测页，把生产轮询的感应/轮询结果画成设备 × 天线口的灯墙——拿标签靠近天线对应口亮灯（保持 1~10 秒可调），绿=有效载体（`有效 X0028`）、橙=其他（非载体，解析失败 / 超限 / 空载体号，不生成记录也不上报，顶部另计橙色「其他（非载体）N 口」）、灰=待感应、红=轮询异常（设天线被拒/无应答、盘存无应答）、暗=未启用/未映射/未通电、整组标红=设备离线；附最近感应明细（时间/设备/天线/工位号/有效载体号或「其他（非载体）」/RSSI/EPC，同一标签连续感应合并计数）；不依赖抓包开关、不另开连接、不改配置 |
| 通用配置 | 齿轮菜单 | 仅 `dev` 可见：读写器协议、帧格式、命令模板、采集方式、标签解析、载体号、上报策略、工位编号、MES 接口、现场反馈，共 11 个配置组 80 余项；含载体号 / 报文应答 / 命令帧 / 应答帧四个试算工具 |
| 设置菜单 | 顶栏 ⚙ | MES 服务器、MES 自测、日志与数据、软件授权、关于软件；仅 `dev` 额外有「项目档案」导出/导入 `.rfidproj`（整套配置搬家） |

**顶栏状态胶囊**：从左到右为「采集中 / 已停止」、异常设备（有断线才显示，如「设备一 断线」/「2 台设备断线」）、
MES 状态——已连接（绿）/ 未连接（红）/ 不上报（灰，传输方式为「不上报」或上报闸门关闭）。
悬停显示 MES 目标地址与状态，点击直达「MES 服务器」设置；配置保存/导入后立即同步。

**账号与权限**：未登录也能正常采集，只有权限入口受限。登录后点顶栏账号按钮展开菜单——
修改密码 / 用户管理（仅 dev）/ 切换账号 / 退出登录；修改密码需先验原密码。
账号落盘 `data/users.json`，密码只存 SHA-256。

**调试助手（`dev` / `admin`）**：现场通讯排障用。齿轮菜单 › 调试助手进入，一键跑完
6 步体检——配置核对 → 本机网段 → Ping → TCP 4001 → 读固件版本 → 读工作天线——
每步都给出结论、具体整改动作和原始报文，一键复制报告可直接发厂家。
体检优先复用生产采集连接（同一条 TCP、同一把 IO 锁、同一套分帧校验），
体检通过即生产链路可用；设备停用或未启动采集时才退回独立探针。
页面下方保留实时报文流对照。

**天线感应灯墙（现场测试）**：现场读写器没有指示灯，读码读不到时分不清"天线根本没感应到"
还是"感应到了但没过业务"。齿轮菜单 ›「天线感应」打开灯墙页（设置菜单「排障」区，所有角色含未登录都可用）：
每台设备一组、每个天线口一格，直接显示该口映射的工位号/读点名与当前状态；
拿标签靠近天线，读到的口立即亮灯并保持 3 秒（可调 1~10 秒），即使该标签随后被业务管道
过滤/去重/不上报也照样亮——**灯亮只代表物理层读到了标签**。灯墙按业务同一口径区分：
**绿色 = 有效载体**（底部显示 `有效 X0028`），**橙色 = 其他（非载体）**（解析失败 / 超限 / 空载体号，
如非本线 ASCII 标签，不生成读取记录也不向 MES 上报），顶部汇总另计橙色「其他（非载体）N 口」；
「最近感应」明细显示有效载体号 / 其他（非载体）、RSSI、原始 EPC 与合并次数；点击「清空记录」开始新一轮测试。
数据源是生产轮询层的 `TagObserved` / `AntennaPolled` 语义事件，不依赖抓包开关、不另开连接；
轮询失败（设天线被拒、盘存无应答）直接标红并显示原因，采集停止时顶部给提示与「启动采集」按钮。
要看原始收发字节仍去「调试助手」抓包。

**MES 自测（现场排障傻瓜化）**：齿轮菜单 ›「MES 自测」打开弹窗——默认取当前 MES 配置与
按模板渲染好的示例报文（示例号取当前配置第一个启用读点，如 `4101`，改成真实盘子号 / 工位号），点「开始自测」用独立 TCP 连接
发一帧真实报文并等回包，五步结果逐行亮起（组装字节 → 连接 → 发送 → 等回包 → 应答判定），
最后给一句人话结论 + 下一步建议；「本地回环自测」不经过网络，只验证本机发送字节（含行结束符）。
参数可临时改、不改配置、不写待上报队列；「复制报告」生成全文可直接发 MES 工程师。
典型现场结论：`closed-no-reply`（连上后一发送服务器就断开、0 回包）→ 带报文 HEX 与出口 IP
去找 MES 查服务端日志 / 白名单 / 盘子号是否录入。

## 快速开始

```powershell
# 1) 克隆（必须带子模块，否则通讯/UI 库缺失，解决方案加载失败）
git clone --recurse-submodules https://github.com/lq700212/RFIDPostPro.git
cd RFIDPostPro

# 2) 构建
dotnet build RFIDPostPro.sln

# 3) 运行
cd 00_ExeBuild
.\RFIDPostPro.exe
```

- 运行时：**.NET Framework 4.7.2**（Win10/11 自带，无需安装）。
- 构建需要 .NET SDK；用 Visual Studio 2019+ 打开根目录 `RFIDPostPro.sln` 亦可，`RFIDPostPro.App` 已排在项目列表首位，直接 F5。
- 构建还会编译原生授权核 `KxSecurityNative.dll`（源码在子模块 `ThirdParty/Kaleidoscope/native/KxSecurityNative`），需要 Visual Studio 安装**「使用 C++ 的桌面开发」**工作负载；
  `dotnet build` 会自动调用库内 `ThirdParty/Kaleidoscope/Tools/build-native.ps1`（输出到 `00_ExeBuild`），未装 C++ 工具链会构建失败（不是可选组件）。
- 已经克隆但没拉子模块：`git submodule update --init --recursive`。

**部署**：把整个 `00_ExeBuild\` 目录拷到工控机即可（须包含 `KxSecurityNative.dll`，与 exe 同级），
`appsettings.json` 与 `data/` 跟 exe 放在一起；运行还需要 `System.Data.SQLite.dll` 与
`x64\SQLite.Interop.dll` / `x86\SQLite.Interop.dll`（构建会自动复制到运行目录）。发布包（`scripts\build-release.ps1`）额外带 `integrity.dat` 完整性清单。

> **Release 本地运行注意**：托管 `IntegrityGuard` 在 Release 构建下要求同目录有合法 `integrity.dat`；直接跑 `00_ExeBuild`（`dotnet build -c Release` 产物，无清单）会被判未授权（界面能开，采集/上报被门禁拦截）。开发调试用 Debug 构建（无清单跳过校验），联调/交付用 `scripts\build-release.ps1` 产出的发布包（自带清单）。

**发布加固工具链**：原生授权核、混淆/签名/清单脚本统一收在子模块 `ThirdParty/Kaleidoscope/Tools`（宿主不再保留副本）；
本仓库只维护工程根目录的 `obfuscar.xml`（模块清单与 Skip 规则，按库模板约定；ViewModels 保留属性名、方法字段参与改名），
发布链 = Obfuscar 改名/字符串加密（`obfuscate-host.ps1`，`-ProjectDir` 约定模式）→ ConfuserEx 1.6.0 第二层加固
（`confuse-host.ps1`：anti tamper + constants + ctrl flow + anti ildasm，工具缓存 `Tools/ConfuserEx/` 不入库）→
ReleaseGuard native（32 个导出入口内联 `KX_GUARD_CHECK` + 协议核心 + 令牌真消费 + 放行票据双向核销 + 项目专属完整性公钥/清单 header + 整段 `.text` 磁盘/内存比对）→ 签名 → `integrity.dat`（27 文件 + VERSION 行，清单覆盖断言校验全部 `.exe/.dll/.config`）→ 打包。
启动配置守卫在自定义入口 `Program.Main`（纯 BCL，早于 `App` 构造与 `App.xaml` 加载）：拒绝 `<codeBase>`、越界 `<probing>` 与 `<appDomainManager*>`，`exe.config` 缺失/损坏/过大同样 fail-closed。
托管 `LicenseGate` 经 `Kaleidoscope.Security.IntegrityGuard` 用**构建期注入的项目专属完整性公钥与 header**（`Directory.Build.props`：`KxIntegrityInjected=true` / `KxIntegrityHeader` / `KxIntegrityPubKeyB64` 取自 `tools\IntegrityKey\integrity-pubkey.txt`，库 V2.11.7 起不在源码里写死）独立验签 `integrity.dat`（`Refresh` 全量 15~60s 缓存；`CheckFeature` / `IsProductionAllowed` / `TryActivate` 轻量 1s 缓存；Release 缺清单直接失败，Debug 无清单跳过）；主判定 `IsProductionAllowed` 走放行票据（native 签发 + 回传核销，库 V2.11.8）。
完整性签发密钥按项目隔离存放在 `tools\IntegrityKey\`（`integrity-signing.key` 专属密钥不入库，换机用 `IntegritySigner keygen <路径>` 生成），
与激活码签发私钥 `tools\LicenseIssuer\` 分开、也与其他项目的完整性密钥分开；换钥必须整体重跑发布链、现场整包替换；换项目接入时脚本无需重写。
协议核心（MES 组帧/应答判定、读写器帧拆装、校验算法、标签解析）实现全部在 `KxSecurityNative.dll`，
托管 `Domain.Protocols` 只做参数封送；上报组帧必须消耗 `CheckFeature(3)` 令牌。

## 首次配置

程序默认按客户《天线逐口确认表》及 2026-12-22 新口径预置（6 台设备 IP、48 口映射、24 个工位，
站级工位号 `4101`~`4124`；同站首读点 `41XX` 进站、次读点 `41XX_1` 出站；7 / 10 号站单读点无进站出站，
整站直接用 `4107` / `4110`，2 个空口不启用），现场按实际接线核对后微调；换一条线时不必手填几十行——
「工位映射」右上「批量建线」按设备数 × 每台口数 × 每站读点数一次生成（起始工位号：41 线填 `4101`、
42 线填 `4201`、43 线填 `4301`，第 2 个读点起自动加 `_1`、`_2`…），或直接用「项目档案」导入上一份配置。

1. **设备**：进「设备与通讯」，名称 / 连接方式 / IP / 端口（或串口 / 波特率）/ 地址直接在行内改，
   ↑↓ 调顺序，改完点「保存修改」；连接参数变了会重建连接，只改名称/位置不重连。
2. **工位**：用 dev 账号登录后进「工位映射」，点天线行的工位号 / 工位名称 / 读点名编辑，
   「上报」「启用」两个开关控制该读点是否生成记录、是否轮询（默认所有启用读点都打开「上报」，含缓存位；「上报」仅排障时临时关闭）
   （工位号按「通用配置 → 工位编号」的正则校验，默认 4 位数字如 `4101`，可带出站后缀 `4101_1`（`_1` 是出站读点，不是重发后缀）；清空 = 取消映射），改完点「保存修改」；回车跳下一行，
   Esc 还原当前单元格。**工位名称逐口填**（客户表格口径：`1_1号站` / `1_2号站`），
   同一站的两个读点名字不同、互不影响。**一站多点**（同站进站 + 出站）：第 1 个有效读点填进站号 `41XX`，
   第 2 个有效读点填出站号 `41XX_1`，用读点名区分；两个读点工位号不同，缓存位与出站位均默认上报。
   若现场把两个读点填了同一工位号，可用读点级「上报」关掉一个只采集不占去重窗口。
   **读点名称 2026-12-22 起按进/出站命名**：双读点站第 1 个填 `进站（原读点类型）`、第 2 个填 `出站（原读点类型）`
   （如 `进站（缓存）` / `出站（人工）` / `出站（螺丝机）` / `出站（重合机出料）`）。
   只有一个启用读点的站（7 号站口子胶、10 号站重合机进料）没有进站/出站之分，该站读点直接 `41XX`（不带 `_1`），
   读点名保留原工艺名 `口子胶` / `重合机进料`，空口行 `空`。
   **出厂映射已按逐口确认表配好，换线或接线变化时再按实际调整；2 个空口默认不启用。**
3. **协议与解析**：dev 登录 → 齿轮菜单 →「通用配置」，按 `Docs/00_项目总纲.md` §七 的现场流程逐组校准；
   用「试算工具」贴真实帧 / 标签 / 应答，改到对为止。**载体号默认已按现场确认口径配置**：
   取 24 字节 EPC 的前 12 字节按大端转十进制、不足 4 位左补零（`0x751` → `1873`、`0x1C` → `0028`，
   后 12 字节为芯片 TID 不参与）；上报示例 `@X0028&4106_1:OK`（`0028` 盘子号、`4106_1` 6 号站出站读点、`OK` 固定后缀；进站 `4106`）。
   换线可在「载体号与过滤」改解码方式 / `CarrierDecimalBytes` / 补零宽度。
4. **MES**：顶栏设置菜单（⚙）→「MES 服务器」改地址与超时；传输方式、报文模板、
   应答判定、保活与错误节流在「通用配置 → MES 对接」。**上报闸门默认关闭，联调完记得打开。**
   默认按旧线现场抓包实测口径：业务帧不带换行（`@X0028&4106_1:OK`）、连接后约每秒发 5 字节裸
   `ALIVE` 保活（只计不回复）、收到 `ERR` 后按 `errThrottleMs` 节流再发下一条。
   联调或上报失败时用设置菜单 ›「MES 自测」发一帧看回包，先分清是本机字节 / 连接问题还是服务器拒收。
5. **品牌**：直接编辑 `appsettings.json` 的 `Ui` 段（`CompanyName` / `LineName`），改后重启生效。

配置保存在 `00_ExeBuild\appsettings.json`，可手工编辑或直接覆盖。代码里的出厂默认值
（新建设备 / 配置重置时回落）仍为旧线实测口径；**现场实际设备 IP 与 MES 地址以运行目录 `appsettings.json` 为准**。

## 架构

```mermaid
graph LR
    App["App<br/>WPF + MVVM"] --> Business["Business<br/>流水线 / 监控 / 重发"]
    Business --> Infrastructure["Infrastructure<br/>TCP / 存储 / 日志"]
    Infrastructure --> Domain["Domain<br/>模型与协议"]
```

依赖单向向下：`App → Business → Infrastructure → Domain`，上层可以调下层，下层不反向依赖。

- `Domain`：帧格式与命令模板、六种校验、流式分帧、标签应答解析、载体号解析、MES 报文编解码的配置模型与托管 API（校验/分帧/应答/组帧核心算法在 `KxSecurityNative.dll`，Domain 只做封送与本地化文案），零第三方依赖。
- `Infrastructure`：TCP 客户端 / 服务端 / 串口三种字节链路、读写器客户端（读线程 + 帧队列 + 心跳 + 初始化命令）、MES 五种传输、去重存储、待发队列、读取记录仓储（SQLite，`ReadRecordStore`）、按天日志（不分等级，统一写 `RunLog.txt`），以及通信体检（优先复用生产客户端事务，`ReaderProbe` 仅作回退探针）。
- `Business`：标签管道（过滤 → 解析 → 路线 → 上报策略）、在场状态机、三种采集方式、退避重连、单消费者上报与重发、现场反馈。
- `App`：只做展示，开窗统一走 `DialogService`，ViewModel 不直接创建 Window。

## 目录结构

```text
RFIDPostPro/
├── src/
│   ├── RFIDPostPro.Domain/           # 纯模型与协议（零依赖，可单测）
│   ├── RFIDPostPro.Infrastructure/   # TCP / 存储（含读取记录 SQLite 仓储）/ 日志
│   ├── RFIDPostPro.Business/         # 业务编排（零 UI 依赖）
│   └── RFIDPostPro.App/              # WPF 宿主（Views / ViewModels / Themes）
├── ThirdParty/Kaleidoscope/          # 通讯与 UI 库（git submodule；含原生授权核 + 全部加固脚本，UI 控件语义索引在其 Kaleidoscope.UI/agent-index/）
├── Docs/                             # 调研与设计文档（业务口径的事实来源）
├── obfuscar.xml                      # 宿主混淆配置（Obfuscar 2.2.50，置工程根目录，随仓库入库）
├── scripts/                          # build-release.ps1（发布加固链：Obfuscar → ConfuserEx → native → 签名 → 清单）
├── tests/RFIDPostPro.Tests/          # 协议 golden 用例（dotnet run 即测）
├── tests/LicenseNativeTests/         # 授权核 native 对照/回归（56 断言：指纹/状态机/激活/多点校验/令牌消费/放行票据/版本水位）
├── tools/                            # 图标生成、README 截图、MES 模拟器
├── tools/IntegrityKey/               # 本项目专属完整性清单签发密钥（私钥 *.key 不入库；公钥/README 入库）
├── 00_ExeBuild/                      # 编译输出兼运行目录（含 KxSecurityNative.dll、SQLite 驱动与 x64/x86 interop）
├── RFIDPostPro.sln                   # 唯一解决方案入口
└── CHANGELOG.md
```

## 关键设计取舍

| 决策 | 原因 |
| --- | --- |
| .NET Framework 4.7.2 而非 .NET 8 | 通讯库是 net472 工程，net8 无法直接 ProjectReference；Win10/11 自带运行时，绿色部署更省事 |
| 协议全参数化 | 各家国产读写器的帧头、长度口径、校验、命令、应答布局都不同；全部做成配置 + 四个试算工具，换设备不改代码 |
| 校验默认累加取反加一（含帧头） | 手册 V4.2.0 第 44 页 + 示例帧 `A0 03 01 72 EA` 复算确认；早期"算法未知、默认不校验"的结论已被推翻 |
| 上报闸门默认关闭 | 映射与报文没核对就往生产 MES 灌数据，是这类项目最难挽回的事故 |
| 导出 CSV 而非 xlsx | Excel 原生支持、零第三方依赖；UTF-8 带 BOM 防乱码，数字编码用 `="0244"` 保前导零 |
| 读取记录用 SQLite 落盘 | 关掉软件再开历史不能丢，还要跨天按日期范围查询；复用通讯库 `KxSqliteStore`（单写线程队列 + 独立短连接读），后台查询 / 翻页不卡 UI，保留天数跟随日志保留天数（默认 90 天）并自动清理 |
| 载体号取 EPC 前 12 字节大端转十进制 | 2026-12-16 现场计算器核对 `HEX 751 = DEC 1873`（盘子 `X1873`）；24 字节 EPC 后 12 字节是芯片 TID。2026-12-17 确认盘子号 4 位、不足左补零（`0028`）：默认 `HexToDecimal` + `CarrierDecimalBytes=12` + `CarrierPadWidth=4`，换线只改配置 |
| 全断线只加顶部横幅 | 现场未接设备是常态，遮屏会让配置入口一起消失 |
| 只实例化当前页 | 避免无障碍树重复节点，也让不可见页面的订阅与动画不空转 |
| 弹窗圆角交给通讯库 | WPF 的 `Border.CornerRadius` 不裁子元素，库基类已内置圆角 Clip 开关，一处设置全部弹窗生效 |
| 授权核下沉 native C++ DLL | 托管 IL 可被反编译改一行绕过；native 无符号无 PDB、序号导出，配合 Release `integrity.dat` 清单签名/文件哈希（27 文件：自家文件 + SQLite/interop + 16 个第三方 DLL + `exe.config`）+ 启动配置守卫（拒 `<codeBase>`/越界 `<probing>`）+ 托管 `IntegrityGuard` 用**构建期注入的项目专属公钥/header** 独立验签 + 反调试（含 Dr7 使能位/线程隐藏）+ 整段 `.text` 磁盘/内存比对 + 32 导出全守卫 + 多点 `CheckFeature` + 主判定放行票据双向核销，把绕过成本抬到逆向级别（离线，不依赖网络；密钥按项目隔离，换钥整包替换） |
| 协议核心下沉 + 令牌真消费 | MES 组帧/应答判定、帧拆装、校验算法、标签解析全部在 native 实现（托管只做封送），每个导出入口内联 `KX_GUARD_CHECK`（不透明谓词 + 反调试 + 自校验）；上报组帧必须带 `CheckFeature(3)` 一次性令牌并由 native 校验消费，patch 托管 bool 拿不到合法令牌也拼不出报文 |

## 文档

| 文档 | 内容 |
| --- | --- |
| [00_项目总纲](Docs/00_项目总纲.md) | 项目文档（唯一）：业务语义、架构、协议、现场配置、联调、状态与待确认 |
| [反编译防护与授权加固方案](Docs/01_反编译防护与授权加固方案.md) | 加固设计、D1–D4 决策记录、Phase 0–4 进度（native 授权核 / 完整性清单 / 签名） |
| [ui_design_mockups_v2.html](Docs/ui_design_mockups_v2.html) | 可交互的界面设计稿 |
| [控件语义索引](ThirdParty/Kaleidoscope/Kaleidoscope.UI/agent-index/UI_INDEX.md) | 库内 62 个控件 + 可检索样式键的中文别名速查（`kx_ui_index.py --find` 检索，`overrides.json` 手工维护） |
| [控件画廊](ThirdParty/Kaleidoscope/Kaleidoscope.UI/GALLERY.md) | 17 张库控件实拍图（弹窗/按钮/状态/输入/卡片/表格/导航/环形图…），按场景分组，看效果先翻这里 |

## 已知限制

- 所有协议实现只在 golden 用例与 MES 模拟器上验证过，**尚未接真实读写器与真实 MES 联调**。
- 上报闸门默认关闭，现场须按 `Docs/00_项目总纲.md` §七 的流程核对配置、打开闸门后才会上报。
- 默认设备 IP（`192.168.0.171`~`176`）与 MES 地址（`10.254.0.12:6001`）是代码出厂默认值（旧线实测口径），实际以 `00_ExeBuild\appsettings.json` 为准，换线必须改。
- 载体号默认取 24 字节 EPC 前 12 字节大端转十进制、不足 4 位左补零（后 12 字节为 TID）；换线标签编码不同时，在「通用配置 → 载体号与过滤」调整解码、`CarrierDecimalBytes` 与补零宽度，不改代码。
- 报表 / 统计功能暂未提供，当前为查询 + 导出；读取记录保存在本机 `data\read-records.db`，按 `logging.retainDays`（默认 90 天）自动清理。
- 未做：PLC 联动、数据库中间表、TID/User 区读取、缓存模式、记录归档回放、手动补过账。
- 授权加固为**离线方案**：未做在线激活/周期回连（现场工控机常无外网，D1=B）；native 未使用 LLVM/OLLVM 控制流混淆或商业壳（本机无相应工具链，现用源码级不透明谓词/手工平坦化 + ConfuserEx 第二层加固替代）；正式发布前应把自签开发证书换为 OV/EV 代码签名证书（`scripts\build-release.ps1 -CertPfx ... -CertPwd ... -TimestampUrl ...`）。

## 依赖

- [Kaleidoscope](https://github.com/lq700212/kaleidoscope)：通讯队列、设备服务基类、SQLite 存储（`KxSqliteStore`）、WPF 弹窗基类与部分控件（git submodule）。
- .NET Framework 4.7.2（系统自带）。
- 原生授权核 DLL `KxSecurityNative.dll`（源码与构建脚本在子模块 `ThirdParty/Kaleidoscope/native/KxSecurityNative` 与 `ThirdParty/Kaleidoscope/Tools/build-native.ps1`，需 VS C++ 工具链；随 exe 同级部署）。
- SQLite：`System.Data.SQLite.dll` + `x64\SQLite.Interop.dll` / `x86\SQLite.Interop.dll`（随 `00_ExeBuild` 一起部署，无需安装）。
- 除此之外运行时无需额外安装依赖（native 授权核使用 `/MT` 静态 CRT）。
