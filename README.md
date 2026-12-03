<div align="center">

<img src="src/RFIDPostPro.App/Assets/app-64.png" width="64" alt="RFIDPostPro" />

# RFID 产线数据采集上位机

**读取 RFID 标签 → 按天线映射到产线工位 → 记录上报 MES，失败自动重发，按天落盘可查可导。**

![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.7.2-512BD4)
![WPF](https://img.shields.io/badge/UI-WPF-0C54C2)
![C%23](https://img.shields.io/badge/C%23-8.0-239120)
![Version](https://img.shields.io/badge/version-0.0.10-A78BFA)

面向 RFID 产线的数据采集上位机，运行在 Win10/11 工控机上。
默认按 6 台读写器、48 个天线口、9 个产线工位配置，支持深 / 浅双主题热切换。

</div>

---

## 桌面端（RFIDPostPro 上位机）

运行在产线工控机上的 WPF 采集上位机，是本项目唯一交付端。

| 运行总览 | 设备与通讯 |
| --- | --- |
| ![](Docs/images/desktop/01_overview.png)<br><sub>运行总览（含首屏实时日志）</sub> | ![](Docs/images/desktop/02_devices.png)<br><sub>设备与通讯</sub> |
| ![](Docs/images/desktop/03_stations.png)<br><sub>工位映射</sub> | ![](Docs/images/desktop/04_records.png)<br><sub>数据查询</sub> |
| ![](Docs/images/desktop/05_diagnostics.png)<br><sub>调试助手（通信体检 + 报文抓包，仅 dev）</sub> | ![](Docs/images/desktop/07_overview_light.png)<br><sub>浅色主题（`Ctrl+D` 热切换）</sub> |

弹窗采用圆角卡片 + 淡紫标题栏，深浅两套主题同步换肤：

| 登录 | 软件授权 |
| --- | --- |
| ![](Docs/images/desktop/08_login.png)<br><sub>登录（未登录时点顶栏人形图标）</sub> | ![](Docs/images/desktop/09_activate.png)<br><sub>软件授权（设备码 / 激活码）</sub> |

## 功能

| 页面 | 快捷键 | 说明 |
| --- | --- | --- |
| 运行总览 | `Ctrl+1` | 仪表条、9 个工位实时状态、6 台读写器方块、首屏实时日志 |
| 设备与通讯 | `Ctrl+2` | 连接清单、断线提示、增删改设备、通讯参数一览；名称 / 位置 / IP / 端口行内直接编辑，↑↓ 调整顺序，点「保存修改」生效 |
| 工位映射 | `Ctrl+3` | 天线口 → 工位号对照（仅 dev），工位号 / 名称 / 启用行内编辑，点「保存修改」生效，支持校验 |
| 数据查询 | `Ctrl+4` | 载体 / 工位 / 日期 / 结果组合筛选，KPI 汇总、分页、导出 CSV |
| 调试助手 | `Ctrl+5` | 仅 `dev` 可见：一键 6 步通信体检（配置 / 网段 / Ping / TCP / 固件 / 天线），逐步给结论与整改动作，报告可直接发厂家；下方保留实时报文流 |
| 设置菜单 | 顶栏 ⚙ | MES 服务器、日志与数据、软件授权、关于软件 |

**账号与权限**：未登录也能正常采集，只有权限入口受限。登录后点顶栏账号按钮展开菜单——
修改密码 / 用户管理（仅 dev）/ 切换账号 / 退出登录；修改密码需先验原密码。
账号落盘 `data/users.json`，密码只存 SHA-256。

**调试助手（仅 `dev`）**：现场通讯排障用。齿轮菜单 › 调试助手进入，一键跑完
6 步体检——配置核对 → 本机网段 → Ping → TCP 4001 → 读固件版本 → 读工作天线——
每步都给出结论、具体整改动作和原始报文，一键复制报告可直接发厂家。
体检走独立探针，不影响生产采集链路；页面下方保留实时报文流对照。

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
- 已经克隆但没拉子模块：`git submodule update --init --recursive`。

**部署**：把整个 `00_ExeBuild\` 目录拷到工控机即可，`appsettings.json` 与 `data/` 跟 exe 放在一起。

## 首次配置

程序自带一套占位配置，现场必须按实际情况修改：

1. **设备**：进「设备与通讯」，名称 / 位置 / IP / 端口直接在行内改，↑↓ 调顺序，
   改完点「保存修改」；地址或端口变了会重建连接，只改名称/位置不重连。
2. **工位**：用 dev 账号登录后进「工位映射」，点天线行的工位号 / 名称 / 启用开关编辑
   （4 位数字，如 `0003`；清空 = 取消映射），改完点「保存修改」；回车跳下一行，
   Esc 还原当前行。
3. **MES**：顶栏设置菜单（⚙）→「MES 服务器」，填写服务器地址与协议模式。
4. **品牌**：直接编辑 `appsettings.json` 的 `Ui` 段（`CompanyName` / `LineName`），改后重启生效。

配置保存在 `00_ExeBuild\appsettings.json`，可手工编辑或直接覆盖。

## 架构

```mermaid
graph LR
    App["App<br/>WPF + MVVM"] --> Business["Business<br/>流水线 / 监控 / 重发"]
    Business --> Infrastructure["Infrastructure<br/>TCP / 存储 / 日志"]
    Infrastructure --> Domain["Domain<br/>模型与协议"]
```

依赖单向向下：`App → Business → Infrastructure → Domain`，上层可以调下层，下层不反向依赖。

- `Domain`：帧结构、解析器、校验插件、MES 报文编解码、配置模型，零第三方依赖。
- `Infrastructure`：强制连接超时、失败即标记断连、每台读写器一个客户端实例、锁串行化；另含去重存储、待重发队列、按天日志与 CSV 导出，以及独立于采集链路的通信体检探针 `ReaderProbe`（自带双口径分帧判定）。
- `Business`：六步流水线（解析 → 去重 → 建记录 → 入队 → 上报 → 归档）、天线轮转、退避重连、单消费者重发。
- `App`：只做展示，开窗统一走 `DialogService`，ViewModel 不直接创建 Window。

## 目录结构

```text
RFIDPostPro/
├── src/
│   ├── RFIDPostPro.Domain/           # 纯模型与协议（零依赖，可单测）
│   ├── RFIDPostPro.Infrastructure/   # TCP / 存储 / 日志
│   ├── RFIDPostPro.Business/         # 业务编排（零 UI 依赖）
│   └── RFIDPostPro.App/              # WPF 宿主（Views / ViewModels / Themes）
├── ThirdParty/Kaleidoscope/          # 通讯与 UI 库（git submodule）
├── Docs/                             # 调研与设计文档（业务口径的事实来源）
├── tools/                            # 图标生成、README 截图
├── 00_ExeBuild/                      # 编译输出兼运行目录
├── RFIDPostPro.sln                   # 唯一解决方案入口
└── CHANGELOG.md
```

## 关键设计取舍

| 决策 | 原因 |
| --- | --- |
| .NET Framework 4.7.2 而非 .NET 8 | 通讯库是 net472 工程，net8 无法直接 ProjectReference；Win10/11 自带运行时，绿色部署更省事 |
| 校验算法默认 `None` | 逆向 1,255 帧穷举 10 类算法最高命中 7.6%，未确认；以插件化 `IReaderChecksum` 预留，靠 `A0 + LEN` 分帧兜底 |
| 导出 CSV 而非 xlsx | Excel 原生支持、零第三方依赖；UTF-8 带 BOM 防乱码，数字编码用 `="0244"` 保前导零 |
| 全断线只加顶部横幅 | 现场未接设备是常态，遮屏会让配置入口一起消失 |
| 只实例化当前页 | 避免无障碍树重复节点，也让不可见页面的订阅与动画不空转 |
| 弹窗圆角交给通讯库 | WPF 的 `Border.CornerRadius` 不裁子元素，库基类已内置圆角 Clip 开关，一处设置全部弹窗生效 |

## 文档

| 文档 | 内容 |
| --- | --- |
| [01_逆向分析报告](Docs/01_逆向分析报告.md) | 旧程序行为、现场数据与问题清单 |
| [02_系统需求规格说明](Docs/02_系统需求规格说明.md) | 功能与非功能需求 |
| [03_架构设计说明](Docs/03_架构设计说明.md) | 分层、模块与关键流程 |
| [04_通讯协议规范](Docs/04_通讯协议规范.md) | 读写器帧格式与 MES 报文 |
| [05_数据字典与配置规范](Docs/05_数据字典与配置规范.md) | 字段定义、状态机与配置项 |
| [06_界面信息架构](Docs/06_界面信息架构.md) | 页面结构与交互 |
| [07_UI设计说明](Docs/07_UI设计说明.md) | 色板、排版与控件口径 |
| [ui_design_mockups_v2.html](Docs/ui_design_mockups_v2.html) | 可交互的界面设计稿 |

## 已知限制

- 读写器校验算法尚未确认，默认不校验，等厂家协议补齐。
- 默认设备 IP 与天线映射是占位值，现场必须重配。
- 尚未与真实 MES 做端到端联调。
- 报表 / 统计功能暂未提供，当前为查询 + 导出。
- 日志与诊断的日期范围为当天，跨天查询待数据源补齐后再提供。

## 依赖

- [Kaleidoscope](https://github.com/lq700212/kaleidoscope)：通讯队列、设备服务基类、WPF 弹窗基类与部分控件（git submodule）。
- .NET Framework 4.7.2（系统自带）。
