# 更新日志

本文件记录 RFID 产线数据采集上位机（RFIDPostPro）的版本演进。
格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)。

> 版本号规则见 `AGENTS.md`「版本号规则」：默认只递增补丁位 `0.0.x`，
> 只有用户明确指示才动 minor / major。

## [0.0.1] — 2026-12-03 首版（账号体系、弹窗统一、圆角与配色定稿）

面向 RFID 产线的数据采集上位机首版。从 6 台读写器的 48 个天线口轮询标签，
按天线映射到 9 个工位，读取记录上报 MES，失败自动重发，并按天落盘、支持查询导出。

### 新增

- **运行总览**：仪表条 + 9 个工位的实时状态表 + 6 台读写器状态方块 + 首屏实时日志。
  工位状态按最近读取时间判定：30 秒内为运行、5 分钟为停滞、30 分钟为超时，
  来源设备全部断线时显示断线；顶部横幅提示采集启停与在线设备数。
- **设备与通讯**：6 台读写器的连接清单（状态点 / 名称 / 地址 / 状态 / 详情），
  断线行淡红提示；支持添加、编辑、删除设备，可展开查看通讯参数。
- **工位映射**：按设备分组的 4 列映射表（天线口 / 工位号 / 载体类型 / 启用），
  行内开关改动即保存，未映射项标黄，顶部显示已映射计数并提供校验。
- **数据查询**：按载体号、工位、日期区间、上报结果组合筛选；4 个 KPI 汇总
  （总数 / 成功 / 失败 / 成功率）；6 列结果表 + 分页；支持导出 CSV。
- **通讯诊断**：4 个 KPI（收发帧数 / 异常数 / 平均往返 / 在线设备）+ 设备、方向、
  仅异常、十六进制筛选 + 收发报文流；十六进制切换即时刷新历史行。
  - 校验失败 / 帧结构不合法由 `IReaderClient.FrameIssue` 上报并标红；
    选天线、读 EPC 无应答时补一条异常记录（含失败原因）；MES 未识别回包同样标为异常。
  - "只显示异常"开关与"校验失败"KPI 均有真实数据源（KPI 只统计校验失败，超时不计入）。
  - 报文流使用虚拟化列表（5000 行上限），长时间抓包滚动不卡顿；
    空态区分"未开始抓包"与"等待报文"，清空时同步清理往返耗时配对缓存。
- **登录与用户管理**：顶栏人形图标点击登录（未登录弹登录框，已登录进账号中心）。
  - 预置 `dev`（最高权限，内置不可删）与 `admin`（管理员）；账号落盘
    `data/users.json`，密码只存 SHA-256，不保存明文。
  - 账号中心支持修改自己的密码；`dev` 额外可见"用户管理"入口，
    可新增 / 删除账号、重置任意账号密码、选择普通账号或管理员角色。
  - 登录不阻塞采集：未登录时采集、轮询、上报照常运行，仅权限入口受限。
- **统一胶囊控件 `ChipPresenter`**：圆点与文字均垂直居中，语义色 Tone
  （Info / Ok / Warn / Ng / Plain）统一映射主题画刷；支持 `ShowBorder`、
  `ShowBackground`、`ChipFontWeight`、`ChipHeight` 等参数，
  覆盖顶栏采集与异常设备、工位状态、设备状态、记录结果、诊断抓包、
  激活 / MES / 设备详情弹窗与设置菜单的"页面 / 弹窗"标签。
- **首屏实时日志**：运行总览右下原"最近读取"位置改为紧凑日志面板
  （级别筛选 / 自动滚动 / 清空 / 打开目录），完整能力保留在齿轮菜单
  "日志与数据"弹窗。

### 变更

- 顶栏横向导航（运行总览 / 设备与通讯 / 数据查询），
  工位映射、通讯诊断、使用帮助收进齿轮菜单；左上角品牌图标、右上角主题与窗口按钮常驻。
- 齿轮菜单提供设置入口：MES 服务器、日志与数据、软件授权、关于软件，
  均为独立弹窗，标题栏统一 46px。
- **弹窗标题栏去渐变、改淡紫品牌调**：`Brush.HeaderGrad` 由紫→青渐变改为
  淡紫纯色（浅色 `#F1EDFD` / 深色 `#171334`），靠底边线分隔内容区；
  标题/系统钮字色 `Brush.TopbarFg`、底边线 `Brush.TopbarBorder`、
  副题色 `Brush.Shell.TitleSubFg` 同步改为深浅两套，浅色底上不再白字不可读。
- **弹窗标题图标全部去掉**：12 个弹窗移除 `TitleIconChar`，标题栏只留
  标题文字 + 副题 + 关闭钮。
- **登录弹窗瘦身**：去掉品牌图标区、"RFID 产线数据采集"标题、
  "登录后可管理账号与修改密码；未登录也可正常采集"说明、
  分隔线、出厂账号提示（`LoginViewModel.HintText` 一并删除）、
  "回车直接登录"脚注；窗口由 440×486 缩到 440×330。
- 顶栏人形按钮改用库 `KxIconButton`（人形几何图形 + Wobble 点击动效），
  登录后主色高亮并显示当前账号名。
- 主按钮改为实色品牌紫 + 轻阴影（浅色 `#7C3AED` / 深色 `#8B5CF6`），
  去掉紫→青渐变与紫色发光。
- 导航从 6 页收敛为 5 页，删除独立日志页；快捷键改为 `Ctrl+1~5` 切页、
  `Ctrl+D` 切主题、`F1` 打开帮助，帮助页同步。
- 可点击胶囊（顶栏采集状态、异常设备）改为 Button 外壳 + `ChipPresenter`
  内容，hover 仅降透明度，避免 VM 画刷快照在换肤后失效。
- 开关轨道改用库 `KxCapsuleBorder`，去掉自写的半高 Binding；
  项目内不再保留 `CapsuleRadiusConverter` 键。
- 通讯诊断空态删除与工具条重复的"开始抓包"按钮（避免无障碍树同名冲突），
  空态文案改为"点右上角「开始抓包」"。
- 用户管理列表项补充 `AutomationProperties.Name`，无障碍名不再是类名。
- 深 / 浅双主题热切换（`Ctrl+D`），主题字典与弹窗外壳同步切换，选择写入运行配置；
  默认浅色（车间强光下更易读），配置为空或写错时同样回退浅色，只有明确 `dark` 才进深色。
- 顶栏「6 台设备断线」胶囊可点击，直达「设备与通讯」，带悬停描边与无障碍名称。
- 键盘焦点视觉统一为主色半透明圆角描边，替换 WPF 默认黑色虚线焦点框；
  按 Alt / Tab 导航时自定义样式与系统默认模板表现一致。
- 尺寸口径：表格主体 15px、卡片头 15.5px、顶栏导航 16px、按钮 40/32px 高、
  输入框 40px、表格行 52~54px、卡片圆角 13px、页面留白 20/14px。
- 全断线只显示顶部细横幅，内容区照常可用，配置入口不被遮挡。
- 页面容器只实例化当前页，避免无障碍树重复节点与后台空转。

### 修复

- **弹窗四角全圆**：复用库 `KxShellDefaults.UseContentClip = true`
  （`App.OnStartup` 设一次，全部弹窗生效）。根因是 WPF 的
  `Border.CornerRadius` 只裁自身背景、不裁子元素——本项目弹窗内容根是
  实底 `Grid`（`Background=PanelBrush`），把库骨架卡片下两角的圆弧填成了方角，
  弹窗呈"上圆下方"。库基类已有现成根治开关（HJVision 36 窗同款案例），
  无需自绘任何裁剪代码。
  开启后库给内容挂 `RectangleGeometry` 圆角 Clip，半径 = 外弧 − 1px 边框内缘弧：
  角部既透空又不盖住 1px 描边，最大化自动归零、还原自动恢复。
  `ShadowMargin` 保持库默认 14——卡片与窗边留白，浮层投影落在留白里才完整。
- 弹窗标题栏图标与标题重叠：库 `TitleBar` 在有图标时为标题补 10px 左间距，
  一处修改覆盖全部弹窗（含本轮新增的登录 / 账号 / 用户管理）。
- 胶囊文字上下不居中、各页面胶囊实现不一致（样式散落、换肤后颜色不跟手）。
- 主按钮渐变与发光在浅色主题下对比度差、观感突兀。
- 通讯诊断页空态与工具条两个"开始抓包"导致自动化无法唯一定位。
- 浅色主题下弹窗标题栏变白、白字看不见：库 `TitleBar.ApplyTitleBackground`
  在 `TitleBackground` 为 null 时会清掉键引用——每个 `ChromeDialogWindow`
  均显式写 `TitleBackground="{DynamicResource Brush.HeaderGrad}"`。

### 业务流程

- 六步流水线：解析帧 → 去重 → 建记录 → 入队 → 上报 MES → 归档。
- 天线轮转轮询，单天线失败不影响同设备其他天线；连接监控按 5→10→20→30 秒退避重连。
- 去重基于载体号 + 天线 + 时间窗，状态落盘，重启后延续。
- 上报失败进入待重发队列，单消费者调度，按载体 / 工位 / 结果三要素匹配回执；
  队列满时丢弃最旧记录并记录告警。
- 读取记录与日志按天写入运行目录 `data/`，配置为 JSON，便于备份与迁移。

### 架构

- 四层结构，依赖单向向下：`Domain`（模型与协议，零依赖）→
  `Infrastructure`（TCP、存储、日志）→ `Business`（编排，零 UI 依赖）→
  `App`（WPF + MVVM）。
- `Domain`：`Carrier` / `Station` / `ReadRecord` / `ReadStatus` / `MesResult` /
  `ReaderConfig` / `AntennaMapping` / `AppSettings`；`ReaderFrame` /
  `ReaderFrameParser` / `IReaderChecksum` / `MesMessageCodec` / `EpcParser`。
- `Infrastructure`：`TimeoutConnector`（强制连接超时）、`ReaderClient`（每台一实例、
  锁串行化、失败即断连、帧级重试）、`MesClient`（读线程 + CRLF 流式分帧）、
  `DedupStore`、`PendingQueue`、`JsonConfigRepository`、`DefaultSettingsFactory`、
  `DailyFileLogger`、`CsvExporter`。
- `Business`：`TagPipeline`、`ConnectionMonitor`、`ReaderPoller`、`ResendScheduler`、
  `AppHost`（装配 / 启停 / 热更 / 释放的唯一门面）。
- `App` 只做展示，开窗统一走 `DialogService`，ViewModel 不直接创建 Window。

### 移除

- `AppearanceDialog` 视图与 code-behind（外观 / 品牌改由顶栏日夜开关与配置文件承担）。
- `SettingsViewModel` 的外观 / 品牌相关属性与 `ThemeOptions` 集合。
- `LoginViewModel.HintText`（出厂账号提示）。
- `LogsView` / `LogsViewModel` 独立日志页及导航入口（日志并入首屏与设置弹窗）。
- 旧胶囊样式 `StatusChip` / `StatusChipText` / `StatusChipDot` / `StatusDot` /
  `AlarmChipButton`，统一由 `ChipPresenter` 取代，无兼容分支。

### 验证

- 12 个弹窗（登录 / 软件激活 / MES / 日志与数据 / 关于 / 消息框 / 确认框 /
  设备详情 / 添加读写器 / 工位映射 / 导出 / 用户管理）× 深浅两套主题，
  逐个离屏渲染并按四角 alpha 像素检测：**24 组全部为透明（已圆角）**，无一漏网。
  主窗（`ChromeBorderlessWindow`，库自带 `UpdateRootClip`）圆角经真机截图确认正常。

### 工程与部署

- 运行时 .NET Framework 4.7.2，C# 8.0；WPF + MVVM，AnyCPU 且 `Prefer32Bit=false`。
- 通讯与 UI 控件来自 `ThirdParty/Kaleidoscope`（git submodule，V2.6.1），
  含 `ChromeDialogWindow` 弹窗基类、`KxThemeSwitchButton` / `KxRefreshButton` /
  `KxPairPhoneButton` 三个语义按钮控件；授权库登记 `ProductRfid = 0x5246`（设备码前缀 `RFID-`）。
- 默认品牌：公司名「华际光电」、产线名「2# 总装线」，
  交付时直接改 `appsettings.json` 的 `Ui` 段（`CompanyName` / `LineName`），
  顶栏 / 关于弹窗同步生效；程序集 `<Company>` 同源。
- `RFIDPostPro.sln` 为唯一入口，`RFIDPostPro.App` 位于项目列表首位，
  VS 打开即可直接 F5 启动。
- `00_ExeBuild/` 为编译输出兼运行目录，包含 exe、`appsettings.json` 与 `data/`；
  运行配置不在源码内写死。
- 图标单源生成（`tools/make_icon.py`），exe 内嵌图标、窗口图标、快捷方式、
  顶栏品牌徽标四处同源。
- 软件授权：启动时校验授权记录（`data/LicenseState.ini`），设备码前缀 `RFID-`，
  激活弹窗支持复制设备码、粘贴激活码、字符计数与就地失败提示。
- **控件复用**：弹窗基类 `ChromeDialogWindow`、无边框主窗 `ChromeBorderlessWindow`、
  主题开关 `KxThemeSwitchButton`、胶囊边框 `KxCapsuleBorder`、胶囊半径与
  `InverseBool` 转换器统一来自 `Kaleidoscope.UI`；与方案 E 键板冲突的 keyed 样式
  保留自有实现，避免合并整套库键板串色。

### 文档

- `README.md`：图文版对外说明，含界面速览（6 个页面 + 弹窗 + 深浅双主题）、
  构建部署、首次配置、架构与文档导航；截图路径与仓库目录大小写一致
  （`Docs/images/desktop`），GitHub 上可正常显示。
- `tools/UiShot/`：README 截图 harness，离屏渲染主窗，不抢焦点、不进任务栏。

### 关键取舍

- **校验算法默认 `None`**：逆向 1,255 帧穷举 10 类算法最高命中 7.6%，未能确认；
  以插件化 `IReaderChecksum` 预留（Xor8 / Sum8 / None / Registry），靠 `A0 + LEN`
  分帧兜底，待厂家协议补充。
- **导出 CSV 而非 xlsx**：Excel 原生支持、零第三方依赖；UTF-8 带 BOM 防中文乱码，
  数字型编码（如载体号 `0244`）用 `="0244"` 包裹，防止前导零丢失。
- **全断线不遮屏**：现场未接设备是常态，遮屏会让配置入口一并消失。
- **主题键统一 `DynamicResource`**：换肤通过替换字典实现，避免值被提前固化。

### 已知限制

- 读写器校验算法未确认，默认不校验。
- 默认配置的设备 IP 为旧线实测值、天线映射为循环占位，现场必须重配。
- 尚未与真实 MES 做端到端联调。
- 报表 / 统计功能暂未提供，当前为查询 + 导出。
- 日志与诊断的日期范围为当天，跨天查询与天线维度筛选待数据源补齐后再提供。
