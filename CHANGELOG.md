# 更新日志

本文件记录 RFID 产线数据采集上位机（RFIDPostPro）的版本演进。
格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)。

> 版本号规则见 `AGENTS.md`「版本号规则」：默认只递增补丁位 `0.0.x`，
> 只有用户明确指示才动 minor / major。

## [0.0.46] — 2026-12-18 顶栏 MES 状态胶囊（已连接 / 未连接 / 不上报）

> 现场要一眼看出 MES 上报通不通：之前顶栏只有「采集中」和「N 台设备断线」，
> MES 断开 / 闸门关闭要进设置或翻日志才能发现（现场正遇 MES 连接被对端 RST 断开）。

### 新增

- `MainViewModel`：`MesStateText` / `MesStateTone` / `MesStateToolTip` + `RefreshMesState()`；
  判定顺序：传输方式=不上报 → 上报闸门关闭 → 已连接=Ok（绿）→ 未连接=Ng（红）→ 不上报=Plain（灰）。
  悬停提示带 MES 目标地址；点击胶囊打开「MES 服务器」弹窗（复用 `OpenMesCommand`）。
- `MainWindow.xaml` 顶栏状态区（采集状态、异常设备之后）加 MES 胶囊，复用 `ChipPresenter`
  与同一套可点按钮模板；刷新沿已订阅的 `MesStateChanged` → `RefreshTopBar`，
  配置热更（设置弹窗保存 / 通用配置保存 / 项目档案导入）后由调用方主动调 `RefreshMesState`
  立刻同步，不等下一次连接事件（`MainViewModel.RefreshBranding` / `ProtocolViewModel.OnSaved`）。

### 验证

- 真机三态目检：绿「MES 已连接」（本地假 MES 连接成功）、红「MES 未连接」（无 MES）、
  灰「MES 不上报」（上报闸门关闭）；1180 最小宽度下三颗胶囊不重叠。
- README 截图由 UiShot 重拍（01~07 均带新胶囊）。

### 文档

- `AGENTS.md` 已知 UI 坑位补记 MES 胶囊口径、版本号 `v0.0.46`；
  `Docs/00_项目总纲.md` 版本基线 `v0.0.46` 并补说明；README 徽章同步 `0.0.46`。

## [0.0.45] — 2026-12-18 MES 自测弹窗（发一帧 · 看回包）

> 背景：现场「MES 上报失败」只凭日志分不清是本机没带换行符、连接被对端断开 0 回包、
> 服务器回了 ERR 还是网根本不通。新增傻瓜式自测：打开即带当前配置，点一下发一帧真实报文，
> 五步结果 + 一句人话结论 + 下一步建议，还能一键复制报告发 MES 工程师。
> 引擎与视图分离、参数全可配，换项目只改配置不改代码。

### 新增

- `Infrastructure/Tcp/MesSelfTest.cs`：MES 自测引擎（纯 .NET，无 UI 依赖）。
  `Run` 用独立 TCP 连接（复用 `TimeoutConnector.TryConnect`）→
  按生产同一套口径组帧（`MesMessageCodec.WithLineEnding` / `ResolveLineEnding` / `ResolveEncoding`）→
  发送 → 分段读回包（`LinkErrors.IsReadTimeout` 判超时；支持多行回包，命中可判定的完整行即提前收尾；
  记录对端关闭 FIN/RST 与字节数）→ 按当前配置的成功/失败关键字判定（`EchoMode=None`）；
  `RunLoopback` 在本机回环（`127.0.0.1` 随机端口）逐字节比对预期发送字节并走同一套关键字判定。
  结论固定机器可读 Tag：`reply-ok` / `reply-err` / `reply-unknown` /
  `closed-no-reply` / `timeout-no-reply` / `connect-failed` / `send-failed` /
  `invalid-input` / `loopback-ok` / `loopback-ok-no-ending` / `loopback-failed`。
- `App/ViewModels/MesSelfTestViewModel.cs`：弹窗 VM。默认取当前 `MesSettings`
  （IP / 端口 / 编码 / 行结束符 / 超时 / 成功失败关键字），测试报文按当前模板渲染
  （载体 / 工位 `0000` 占位，可临时改）；发送字节实时预览（字面 `\r\n` + HEX）；
  「本地回环自测」「按当前配置重置」「复制报告」与底栏「开始自测」；
  五步结果行预铺、`Task.Run` 执行、进度经 `UiInvoke` 封送（带运行序号防迟到回调盖结论）；
  结论条给语气胶囊（Plain/Info/Ok/Warn/Ng）+ 一句人话 + 下一步。
- `App/Views/MesSelfTestDialog.xaml(.cs)`：`ChromeDialogWindow` 弹窗
  （标题「MES 自测」副题「发一帧 · 看回包」，680 宽，高度按 `SystemParameters.WorkArea`
  实时收口——1366×768 / 1024×768 上不顶出屏幕、底栏按钮始终可点，内容区自动滚动）。
  步骤卡与「通信体检」同观感；结论与每步状态胶囊走项目 `ChipPresenter`（底层库 `KxCapsuleBorder`）；
  表单/按钮走 `Controls.xaml` 方案 E 样式，全部 `DynamicResource` 与无障碍名。
- 入口：设置菜单「系统」分组在「MES 服务器」与「日志与数据」之间新增「MES 自测」
  （`MainViewModel.OpenMesSelfTestCommand` → `DialogService.ShowMesSelfTest`）。

### 测试 / 工具

- `tests/RFIDPostPro.Tests`：新增「MES 自测（回环 / 假服务器）」24 条断言——组帧口径
  （默认 CRLF、HEX 末 `0D 0A`、LF、空换行）、回环通过/无换行注意/不校验目标 IP/自定义与空成功关键字/
  关键字冲突判失败、参数校验（空目标 / 空报文）、假 MES 成功 / 多行回包 / ERR / 未知应答 /
  一发送即被断开无回包（复现现场）/ 不回包超时 / 连不上；共 123 条全 PASS。
- `tools/UiShot`：新增 `--selftest-dialog` 离屏渲染 MES 自测弹窗（浅色初始态 / 回环结果态 /
  深色结果态 / 假 MES 一发送即断开失败态），输出到临时目录不写仓库文档图片。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error；
  `tests/RFIDPostPro.Tests` 123 条全 PASS；`kx_ui_audit.py src --strict` PASS（高置信命中 0）；
- 真机启动 `00_ExeBuild\RFIDPostPro.exe`：设置齿轮菜单「MES 自测」入口正常，
  点击打开弹窗渲染/滚动条/关闭正常；截图目检弹窗四态（浅色初始 / 浅色通过 / 深色通过 / 浅色失败）。

### 文档

- `AGENTS.md`：版本号 `v0.0.45`；复用矩阵弹窗数 `13→14`；已知 UI 坑位补 MES 自测三条；
  常用命令补 `UiShot --selftest-dialog`。
- `Docs/00_项目总纲.md`：版本基线 `v0.0.45`、12.1 已实现补 MES 自测、弹窗数 `14`、断言 `123` 条；
  `README.md` 徽章同步 `0.0.45` 并补「MES 自测」说明。

## [0.0.44] — 2026-12-18 MES 断开日志补原因与存活时长（现场定位「上传即断开」）

> 背景：现场日志只有「MES 服务器（TCP 客户端）连接已断开，后台将持续自动重连」，
> 看不出是对端关闭、接收异常、发送失败还是主动断开（设备断开日志有「原因 + 存活」，
> MES 没有），只能靠抓包定位。旧版参考程序同日 29,525 条上传、0 次断开；
> 现在「上传瞬间断开、2 秒重连」是异常，需先把断开原因落进日志。

### 修复

- `Business/Services/AppHost.cs`：`RaiseMesState` 断开日志改为
  `MES 服务器（xxx）连接已断开（原因，存活 Nms），后台将持续自动重连`；
  原因取 `IMesClient.LastError`（对端关闭连接 / 接收失败：… / 发送失败：… / 连接失败），
  无原因写「未记录，多为主动断开」；新增 `_mesConnectedAt` 记录本次连接建立时刻，
  存活时长区分「连上就被踢」（互踢/服务器拒绝）与「跑一段时间才断」（空闲超时/网络回收）。
- `Infrastructure/Tcp/MesClient.cs`：主动 `Disconnect()` / `Dispose()` 清空 `_lastError`，
  不把上一次的旧错误误报成本次断开原因；`SendLine` 发送失败改为内联收尾、保留失败原因。

### 文档

- `AGENTS.md` 已知通讯坑位补记口径；`Docs/00_项目总纲.md` 版本基线同步 `0.0.44`。

## [0.0.43] — 2026-12-17 激活弹窗复制设备码修复（剪贴板重试 + 选中兜底）+ 签发工具落 tools

> 背景：Release 包在客户机点「复制设备码」报 `OpenClipboard 失败（HRESULT:0x800401D0 CLIPBRD_E_CANT_OPEN）`；
> 旧代码 catch 里立刻再试一次，剪贴板被远程桌面/其他程序占用时来不及释放，必然再次失败。

### 修复

- 新增 `App/Services/ClipboardService.cs`：`TrySetText` / `TryGetText` 带重试
  （外层 10 轮 × 60ms，给占用方释放剪贴板的时间）；
- `ActivateViewModel`：复制失败不再把原始 COM 异常糊满屏幕，改为提示「已选中设备码，请按 Ctrl+C 手动复制」，
  并发 `SelectDeviceCodeRequested`；`ActivateDialog` 收到后 `DeviceCodeBox.Focus() + SelectAll()`；
  粘贴同样走重试读取；
- `DiagnosticsViewModel` 复制体检报告也改用 `ClipboardService`；
- 签发工具 `LicenseIssuer`（Release）编译到 `tools/LicenseIssuer/`，附带 DPAPI 保护的
  `LicenseSignKey.dat` 与使用说明（`--status` / `--issue <设备码> P|T [天数]` / GUI 双击）；
  该目录仅厂商内部使用，**不随 `00_Release` 发布包分发**，已加入 `.gitignore`。

### 文档

- `AGENTS.md` 已知 UI 坑位补两条（剪贴板占用、签发工具位置）；`Docs/00_项目总纲.md` 基线/12.1 同步；
  `README.md` 徽章与 `MainViewModel` 页脚兜底版本同步 `0.0.43`。

### 工具

- `tools/UiShot`：删除设备 IP 脱敏逻辑（原 `MaskAddresses` 将内存配置改为 `192.168.1.11~16`），
  演示日志改为读取当前配置的真实设备地址；README 截图按 `192.168.0.171~176` 重新生成，
  截图工具不再出现示例 IP，也不写回 `appsettings.json`。

### 验证

- `dotnet build ... -c Release` 0 error；`tests/RFIDPostPro.Tests` 99 条全 PASS；
- 混淆后 Release 包：golden 直接引用混淆 DLL 99 条全 PASS；启动冒烟正常（页脚 v0.0.43）；
- `LicenseIssuer.exe --status` 显示私钥存在且受保护；用截图设备码实测 `--issue ... P` 签发成功。

## [0.0.42] — 2026-12-17 运行日志改看十进制（读到标签 / 上传数据 / 服务器回复）

> 现场要求（对齐参考程序）：日志里看十进制数据，不显示十六进制原始 EPC。
> 参考程序日志形如「上传数据 @X1374&0006_1:OK」「服务器回复数据  ERR@X1374&0006_1:OK」。

### 变更

- 新增 `Business/OperationLog.cs`：统一运行日志的业务行格式。
  - 读到标签：`读到标签：X0028 @ 0006_1（设备一/天线3）`（闸门关时加「未上报：上报闸门关闭」；离开记录写「离开记录」）；
  - 发给 MES：`上传数据 @X0028&0006_1:OK` / 重发 `重发数据 @X0028&0006_1:OK`；
  - 服务器回复：`服务器回复数据  REC@X0028&0006_1:OK`（原文）。
- `AppHost` 接入：`OnRecordProduced` 写读到标签（只在去重后生成新记录时写，不刷屏）；
  `_resend.Trace` 发送帧转十进制写入；`OnMesReply` 写回复原文。同步进入界面实时日志与 `data/logs`。
- 原始 EPC 十六进制不再写进运行日志（仍保存在记录 `RawEpc`、CSV 导出与调试助手报文流里，排障可查）。
- 单测：新增运行日志 6 条断言，共 99 条。

### 文档

- `Docs/00_项目总纲.md` §8.5 / §九 / §12.1 同步；`AGENTS.md` 已知通讯坑位加一行；`README.md` 徽章、
  总纲基线同步 0.0.42；重跑 `tools/UiShot` 更新截图（页脚 v0.0.42）。

### 验证

- `dotnet run --project tests\RFIDPostPro.Tests\RFIDPostPro.Tests.csproj` 99 条全 PASS；
- 混淆后 Release 包：golden 用例直接引用混淆 DLL 99 条全 PASS；
  本机假读写器 + 假 MES 跑通一条完整链路，运行日志出现
  `读到标签：X0028 @ …`、`上传数据 @X0028…:OK`、`服务器回复数据  REC@X0028…:OK`（十进制）；
  启动冒烟正常（页脚 v0.0.42）。

## [0.0.41] — 2026-12-17 修复 MES 收发行结束符（CRLF 被 Trim 掉 + 发送未补行结束符）

> 背景：打联调 Release 包时用本机假 MES（按行读）实测发现，默认 `mes.lineEnding = "\r\n"`（真实控制字符）
> 被 `TextTemplate.ResolveLineEnding` 先 `Trim()` 成空串，导致：
> ① 发送报文不带 CRLF，MES 按行读收不到一整行；
> ② `MesClient` 接收分帧拿不到行结束符，`ReplyReceived` 永不触发。
> 两处叠加会让 MES 过账在默认配置下完全不可用（未混淆 Release / Debug 均可复现；此前未接真实 MES 联调未暴露）。

### 修复

- `TextTemplate.ResolveLineEnding`：先看原始字符串里是否含真实 `\r` / `\n`（默认值与旧配置就是真实控制字符），
  有则原样返回；不再先 `Trim()` 把 CRLF 截成空串。字面转义 `\r\n`、`HEX:03`、留空三种写法保持。
- `MesMessageCodec.WithLineEnding`：给上行正文按 `mes.lineEnding` 补行结束符（已带同一结束符不重复、留空不补）。
- `MesClient.SendLine`（TCP / 串口）：发送前经 `WithLineEnding` 补行结束符，HTTP 只发正文不变；
  报文记录 `MessageText`、界面试算与诊断显示仍是不带结束符的正文。
- 单测：新增 6 条行结束符断言（真实控制字符 / 字面转义 / 默认发送带 CRLF / 已带不重复 / 自定义 LF / 留空不补），共 93 条。

### 文档

- `Docs/00_项目总纲.md` §4.3 / §8.4 注明收发都按 `mes.lineEnding`，§12.1 断言数同步；
  `README.md`、`AGENTS.md`（已知通讯坑位加一行）、总纲基线同步 0.0.41；重跑 `tools/UiShot` 更新截图（页脚 v0.0.41）。

### 验证

- `dotnet run --project tests\RFIDPostPro.Tests\RFIDPostPro.Tests.csproj` 93 条全 PASS；
- 混淆后 Release 包：golden 用例直接引用混淆 DLL 93 条全 PASS；本机假读写器 `ReaderClient.Transact` 事务 PASS；
  本机假 MES 按行收 `@X0028&0006_1:OK` 并回 `REC@X0028&0006_1:OK`、`ReplyReceived` 判定 REC PASS；
  界面 6 页与通用配置/试算工具冒烟正常（试算输出 `首发/重发 @X0028&0006_1:OK`、载体号 `0028`）。

## [0.0.40] — 2026-12-17 最终报文口径：@X0028&0006_1:OK（4 位前导零 + 删除重发后缀）

> 客户 2026-12-17 确认：过账报文只有「盘子号 + 工位号 + 固定 `OK`」，例 `@X0028&0006_1:OK`——
> `0028` 是盘子号（4 位、不足左补零）、`0006_1` 是出工位号、`OK` 是读取成功上报就写的固定后缀；
> 没有重发标记。

### 变更

- `BusinessSettings.CarrierPadWidth` 默认 0 → 4：十六进制转十进制后不足 4 位左补零
  （`28` → `0028`，5 位盘子号不截断）；`00_ExeBuild/appsettings.json` 同步。
- 删除重发后缀机制：`MesSettings.ResendSuffix`、`MesMessageCodec.DefaultResendSuffix`、`{resend}` 占位符、
  通用配置「重发后缀」字段、`ReadRecord.HasResendSuffix`；默认模板改为 `@X{carrier}&{station}:OK`
  （重发与首发报文相同）。
- 单测：删「自定义重发后缀」，新增 `@X0028&0006_1:OK` 端到端断言，共 87 条。

### 文档

- 精简 `Docs/00_项目总纲.md`：删除 `MRFID_LOCATION` 位置注册与旧线全量统计等过时内容；
  §1.2 / §1.3 / §2.2 / §3.2 / §4.3 / §4.4 / §六 / §七 / §8.3 / §8.4 / §12 同步最终口径
  （§12.3 明确不做 MES 心跳：参考程序 `1004RFID.exe`、`data\系统文件.ini` 与全部日志均无 `ALIVE` / 心跳）；
  删除 `Docs/上海旧线调研清单.md`、`Docs/数据信息.xlsx`。
- `README.md`、`AGENTS.md` 同步；版本号 0.0.40（csproj / 页脚兜底 / 徽章 / 总纲基线 / AGENTS）。
- 重跑 `tools/UiShot` 更新 README 截图（页脚 v0.0.40）。

### 验证

- `dotnet run --project tests\RFIDPostPro.Tests\RFIDPostPro.Tests.csproj` 87 条全 PASS；
- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error。

## [0.0.39] — 2026-12-17 出工位号口径：`_1` 是出工位号后缀，不是重发后缀

> 背景：2026-12-17 上海现场调研照片确认，旧系统进/出工位成对上报
> （`@X19528&4051:OK` → `@X19528&4051_1:OK`），`4107_1` 是出工位号；
> 旧线日志里 61.5% 的 `_1` 报文是出工位，不是重发。原实现把 `_1` 当重发后缀
> 且默认工位号正则 `^\d{4}$` 不允许下划线，会导致 `4107_1` 配不进、重发变 `4107_1_1`。

### 修复

- **工位号默认正则** `BusinessSettings.DefaultStationIdPattern`：`^\d{4}$` → `^\d{4}(_\d+)?$`，
  映射页可配置出工位号（如 `4107_1`）；`00_ExeBuild/appsettings.json` 同步。
- **重发后缀默认空**：`MesMessageCodec.DefaultResendSuffix` 由 `_1` 改为空串，重发报文与首发相同
  （不再自动追加 `_1`）；`ResendSuffix` 仍可配置，换 MES 有约定时可填。
- **回显解析保留 `_1`**：`MesMessageCodec.ParseEcho("REC@X1351&4107_1:OK")` 的工位号为 `4107_1`
  （原来会裁成 `4107`），诊断展示不再丢出工位标识。
- **回显核对精确比对**：`EchoMode.CarrierStation` 对旧格式回显按载体号与工位号精确匹配，
  避免 `4107_1` 的应答被子串匹配误认成 `4107` 的；非旧格式（自定义模板 / 关键字）仍按子串核对。
- 通用配置页「工位号格式」「重发后缀」说明同步；`tools/MesSimulator` 不再把 `_1` 当重发后缀。

### 文档

- `Docs/00_项目总纲.md`：§六 与 §12.3 清理 `MRFID_LOCATION` 位置注册待确认项（与上位机无关）；
  §1.4 / §2.2 / §4.3 / §8.3 / §8.4 / 联调检查单 / §12.1 / §12.3 同步出工位号与重发口径；
  删除 `Docs/MES位置注册与确认事项.xlsx`、`Docs/PTM主数据分工确认与信息需求.md`。
- `README.md`、`AGENTS.md`、`Docs/上海旧线调研清单.md` 同步；版本号 0.0.39
  （csproj / 页脚兜底 / 徽章 / 总纲基线 / AGENTS）。
- `tools/MesSimulator/README.md` 应答口径同步。

### 验证

- `dotnet run --project tests\RFIDPostPro.Tests\RFIDPostPro.Tests.csproj` 86 条全 PASS
  （新增 8 条：出工位报文 / 回显命中 / 回显保留 `_1` / `4107_1` 不误认成 `4107` / 自定义重发后缀 / 工位号正则 3 条）；
- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error。

## [0.0.38] — 2026-12-16 载体号解析：EPC 前 12 字节大端转十进制（本线现场确认口径）

> 背景：现场用计算器核对 `HEX 751 = DEC 1873`，确认盘子号就是 EPC 前 12 字节
> 按大端转十进制的值（`0x751` → `X1873`，`0x752` → `X1874`，后 12 字节是芯片 TID）。
> 原配置 `EpcDecode=None + 整串透传` 会把 48 位十六进制整串当载体号上报，
> MES 查不到必回 ERR；读取本身（24 字节 EPC + TID、PC 长度、去重窗口）没有问题。

### 新增

- **`BusinessSettings.CarrierDecimalBytes`**（`0` = 整串，默认 `12`）：
  `EpcDecode` 为 `HexToDecimal` / `ReverseHexToDecimal` 时只取前 N 字节转十进制，
  24 字节 EPC 的前 12 字节 → `0x751` = `1873`；`Validate()` 校验 0~64。
- **通用配置 → 载体号与过滤** 新增「十进制取前 N 字节」输入框
  （解码方式选十六进制转十进制 / 字节倒序转十进制时显示）。
- 单测：真实 24 字节 EPC → `1873` / `1874`、`CarrierDecimalBytes=0` 整串、端到端
  `@X1873&0004:OK`。

### 修复

- 设置菜单弹窗离齿轮按钮太远：迁移 `KxShadowCard` 后沿用无留白时代的偏移
  `-343 / 6`，可见卡片被 36px 阴影留白向右下推远；按留白补偿回
  `-379 / -30`，可见卡片位置恢复 0.0.33 的紧贴距离。

### 变更

- `BusinessSettings` 出厂默认改为 `HexToDecimal` + `CarrierDecimalBytes=12`
  （换线改配置即可）；`00_ExeBuild/appsettings.json` 同步。
- `SettingLabels` 的 `HexToDecimal` 提示补「取前 N 字节」说明。

### 文档与截图（含 0.0.37 通用化）

- `README.md`：补载体号默认口径（EPC 前 12 字节大端转十进制，后 12 字节 TID）、
  文档表补 `MES位置注册与确认事项.xlsx` / `PTM主数据分工确认与信息需求.md` /
  `上海旧线调研清单.md`，明确代码出厂默认值与运行目录 `appsettings.json` 的区别；
  8 张界面截图用 `tools/UiShot` 重新生成（页脚 v0.0.38），删除已废弃的 `06c_protocol_frame.png`。
- `Docs/00_项目总纲.md`：版本基线改 v0.0.38；同步载体号默认配置
  （`epcDecode=HexToDecimal` + `carrierDecimalBytes=12`）与 §8 默认值纪律、§6.4 交付表与
  待客户确认状态、78 条断言、v0.0.37/v0.0.38 已实现说明，清理旧「整串透传」表述。
- `Docs/MES位置注册与确认事项.xlsx`：`待客户确认` 第 4/5 项标注 2026-12-16 已确认
  （EPC 前 12 字节十进制 / 现场样本），第 6 项保留位数与补前导零待确认，
  底部出厂默认值说明同步为十进制口径。
- `Docs/PTM主数据分工确认与信息需求.md`：撤下已确认的载体号规则 / EPC 样本两项，
  保留其余分工与信息需求。
- `Docs/上海旧线调研清单.md`：按已确认事实重写为 2026-12-17 现场调研清单
  （已确认事实、P0/P1 必查项、抓包 / MES 同源 / 位置表维护 / 盘子号绑定 / 设备网络 PLC、访谈与纪要模板）。
- `AGENTS.md`：§8 通用化配置、§9 载体号十进制口径、复用矩阵与坑位表
  （`KxShadowCard` 留白偏移补偿）及版本号 v0.0.38 同步。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error；
- `dotnet run --project tests\RFIDPostPro.Tests\RFIDPostPro.Tests.csproj` 78 项全 PASS；
- 离屏截图目检通用配置 → 载体号与过滤：新增「十进制取前 N 字节 = 12」正常显示；
- 真机整屏截图目检设置菜单：可见卡片恢复紧贴顶栏下方、右缘与齿轮按钮齐平的旧距离。

## [0.0.37] — 2026-12-16 通用化：天线口数 / 工位号格式 / 批量建线 / 项目档案

> 背景：原实现按本线「6 台×8 口 / 24 站」写死，换一条线要改代码或手填几十行映射。
> 本次把结构参数全部配置化，并补上"整套配置搬家"的出口，目标是一份程序适配任意类似 RFID 项目。

### 新增

- **天线口数参数化**（1~32 口）：
  - `ReaderConfig.AntennaCount` / `EffectiveAntennaCount` / `EnsureAntennaChannels()`；
    `AntennaMask` 由 `byte` 扩为 `uint`；新建设备默认 8 口全开（`0xFF`）。
  - `ReaderPoller`、`ReaderCommandSet.BaseVariables(antennaCount)`、`DefaultSettingsFactory`、
    `DeviceDetailViewModel`、`StationsViewModel` 全部去掉 `a < 8` 硬编码。
  - 设备编辑弹窗新增「天线口数」输入框（1~32），勾选区由 `UniformGrid 8 列` 改 `WrapPanel`；
    改口数时缩回再放大保留原勾选，新增口默认启用。
- **工位号格式参数化**：`AppSettings.StationIdPattern`（正则，默认 `^\d{4}$`）+
  `IsValidStationId`（坏正则回落出厂规则）；映射页工位号输入去掉 `MaxLength="4"` 与
  「必须是 4 位数字」写死文案，校验统一走配置；「通用配置」新增「工位编号」分组，
  正则可在界面直接改，保存时 `Validate()` 拦非法正则。
- **批量建线**：`Views/BatchBuildDialog` + `BatchBuildViewModel`（设备数 / 每台口数 / 每站读点数 /
  起始工位号 / 步长 / 名称模板 / 读点名模板 / 上报读点 / 清空现有 + 实时预览与校验）；
  生成即落盘（二次确认），之后可回映射表微调。工具栏入口「批量建线」。
- **项目档案（.rfidproj）导入导出**：`Infrastructure/Storage/ProjectArchive`
  （JSON + 元信息 + `Format/Version` 校验，先写 tmp 再替换）；设置菜单「项目档案」
  导出/导入（仅 dev），导入后 6 处页面刷新 + 主题跟随档案。

### 修复

- 设备编辑弹窗把 `AntennaMask` 高 32 位全填进勾选暂存表，扩口数时新口（8~15）显示成灰色
  「未启用」且点不动 —— 只填当前口数范围。
- 设备编辑弹窗固定 `Height="600"`，16 口以上内容被裁、底部出现滚动条 —— 改
  `MinHeight/MaxHeight + SizeToContent="Height"`，随口数自适应。
- 通用确认框固定 `Height="240"`，长确认文案（如导入档案摘要）被裁 —— 同步改
  `SizeToContent="Height"` + `MaxHeight="620"`。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error；
- 真机目检：添加读写器弹窗口数 8→16 按钮数量与配色即时变化、新增口默认启用、
  窗口高度自适应无滚动条；批量建线弹窗 600×630 内容完整无滚动条；
- 项目档案导出 → 读回 `.rfidproj` 校验 `Format/Version/Summary/Settings`（6 台 / 48 口 /
  24 站 / 48 已映射），导入 → 确认框 → 热更生效。

## [0.0.36] — 2026-12-15 圆角阴影 Popup 卡片沉淀为库控件 KxShadowCard

> 背景：0.0.35 为修复「设置与工具」菜单圆角，在宿主里手写了
> `Grid Margin=36` 留白 + 独立投影层 + 内容卡的三层结构。Popup 是独立 HWND，
> 裸挂 `DropShadowEffect` 会被窗口矩形硬裁、且内容被位图化发虚，这是所有 WPF 宿主
> 共有的坑，不能每次都靠宿主抄一遍。本次把三层结构收进 Kaleidoscope 库。

### 变更（库 V2.10.6，子模块工作区）

- **新增 `Kaleidoscope.UI/WPF/Views/KxShadowCard.cs`** + `Generic.xaml` 默认样式：
  - 圆角 + 独立投影层 + 自动阴影留白；`ShadowMargin` 默认按 `Shadow` 的
    `BlurRadius` / `ShadowDepth` 自动计算（`ceil(max(Blur, Depth + 2))`），显式赋值可锁定像素；
  - `CornerRadius` / `Shadow` / `CardWidth` / `CardHeight` / `Padding` 可配；默认色走库
    `Brush.Shell.*` + `Fx.WinShadow`，方案 E 宿主显式注入四件即可；
  - 库 `agent-index/overrides.json` 补别名并重建索引（`--build` / `--check` 0 FAIL），
    同步库 `CHANGELOG.md`、`README.md`、`WPF/README.md`、`WPF/AGENT_UI_GUIDE.md`、
    `GALLERY.md` 并重跑 `KxGallery` 更新 `04-cards.png`。

### 变更（宿主）

- **`MainWindow.xaml` 的 `SettingsPopup`**：改用 `<ui:KxShadowCard>`（`CardWidth="372"`、
  `ShadowMargin="36"` 锁定原留白、`CornerRadius="13"`、`Padding="6"`），删除手写的三层
  结构；Popup 偏移仍为 `-343 / 6`，菜单相对齿轮的位置不变。
- **`AGENTS.md`**：坑位表与复用矩阵同步为 `KxShadowCard` 口径；版本号改 `v0.0.36`。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error；
- 真机打开「设置与工具」菜单（浅色 / 深色）截图并放大四角目检：四角圆润、阴影
  无直角灰边、文字清晰；
- 库画廊 `04-cards.png` 中 `KxShadowCard` 投影完整未裁切。

## [0.0.35] — 2026-12-15 关于软件弹窗改为商业软件口径文案

> 背景：关于弹窗原先写着"内部生产辅助工具"、.NET / WPF / Kaleidoscope 技术栈，
> 不符合对外销售商业软件的定位，需要按商业软件标准标签与版权声明改写。

### 变更（宿主）

- **`AboutDialog.xaml`**：
  - 产品名统一为「RFID 产线数据采集系统」，副标题同步；版本行去掉 `.NET Framework 4.7.2`；
  - 信息标签改为商业软件口径：研发厂商 / 应用产线 / 接入设备 / 接入工位；
  - 说明区改为商业授权声明（著作权归属 + 禁止复制 / 传播 / 修改 / 反向工程 + 授权入口指引），
    删除"内部生产辅助工具"与 WPF / MVVM / Kaleidoscope 技术栈版本；
  - 页脚版权补「保留所有权利」。
- **设置与工具菜单（`SettingsPopup`）圆角修复**：卡片阴影原来直接挂在 Border 上且 Popup
  没有阴影留白，`Fx.DialogShadow` 被弹出窗口矩形硬裁，圆角外侧出现直角灰边。现改为
  `Grid Margin="36"` 阴影留白 + 独立同圆角投影层；内容卡片本体不再挂 Effect，文字不被
  位图化；Popup 偏移沿用原值（`-343 / 6`），菜单位置与改前完全一致。
- **`Docs/ui_design_mockups_v2.html`**：`dlg-about` 同步上述文案，弹窗高度改 456。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error；
- 真机打开「设置与工具」菜单（浅色 / 深色）放大目检：四角圆润、阴影无裁切，卡片相对
  齿轮的位置与改前一致（右缘 = 齿轮中心右侧约 12px）；
- 真机打开「关于软件」弹窗截图目检：无滚动条、无文字裁切、版本显示 v0.0.35。

## [0.0.34] — 2026-12-15 顶栏 tab 切换换成液态玻璃滑动胶囊（按钮静态样式不动）

> 背景：顶栏导航的选中底色原来是瞬间切换。需求是"tab 切换动效要液态玻璃，但按钮外观
> 不能变"——所以不做整条玻璃导航，只复用 `KxLiquidGlassBar` 的选中胶囊：玻璃填充 /
> 亮边 / 外圈 / 柔影全部留空（库纪律「空刷子＝不画对应层」），只留胶囊滑动。
> 胶囊填充 = `PrimaryDimBrush`、圆角 = `BtnCornerRadius(10)`，静态与旧选中底色完全一致。

### 变更（库 V2.10.5，子模块工作区）

- **`KxLiquidGlassBar` 新增 `PillCornerRadius`**（double，默认 `NaN`＝按高度自动半圆）。
  只画胶囊时，40px 高的导航项默认会变半圆胶囊（原按钮是 10px 圆角矩形）——静态形状
  就被改了。宿主传 10 即可保住原圆角；抬升缩放时圆角同步 × scale，不会放大变方。
  默认值保持既有宿主行为零变化。
- 保留 V2.10.4 的 `KxNavButton` 自定义内容配色修复（通用缺陷修复；本轮最终未使用该控件）。
- **子模块指针 → `0eaea84`**：库仓库已提交并推送（V1.14.5 之上含 V2.10.4 / V2.10.5），
  别人 `git submodule update --init --recursive` 即可拿到修复，不再依赖本地工作区。

### 变更（宿主）

- **`MainWindow.xaml` 导航**：`StackPanel` → `ui:KxLiquidGlassBar`
  （`ContentInset="0"`、`ItemSpacing="8"`、`PillCornerRadius="10"`、
  `ActiveFill="{DynamicResource PrimaryDimBrush}"`；不设任何玻璃刷子）。
  三个 `RadioButton` 原样保留：`Style="{StaticResource TopNavItem}"`、`IsChecked` 双向绑定，
  另加 `ui:KxLiquidGlassBar.IsActive` 同源绑定、`Margin="0"` 让出胶囊矩形。
- **`TopNavItem`**：只改一处——选中背景 `PrimaryDimBrush` → `Transparent`（让出胶囊）；
  文字色、字重（Bold）、悬停底色、圆角全部不动。外层右 `Margin` 补 8 抵消原最后一项
  的右边距，导航总宽不变。
- **`AGENTS.md`**：新增硬性规则「tab / 页签切换动效一律液态玻璃」；复用矩阵补
  `KxLiquidGlassBar` 条目（只画胶囊的三条纪律），`KxNavButton` 回到未用。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error；
- 浅 / 深截图与改前逐像素比对：选中底色采样点（300,33 / 280,20 / 340,45）完全一致，
  胶囊位置随选中项正确移动；
- 动效实测（反射读弹簧位置）：切换后 20ms 胶囊在 105px（目标 124px），随后回弹吸附
  ——是弹簧滑动，不是瞬移。

## [0.0.33] — 2026-12-14 控件画廊上线（库 README 图文并茂，控件样式有了二级展示页）

> 背景：库已沉淀 62 个控件、9 个宿主在用，但**一张图都没有**——"胶囊状态标签"和"药丸状态标签"
> 差在哪，只能靠读表格描述想象。README 里最该被看的东西（长什么样）恰好是唯一缺的东西。

### 变更（Kaleidoscope 库，纯文档 + 工具链，二进制无变化）

- **新增 `Kaleidoscope.UI/GALLERY.md`**：17 张实拍图按场景分组的画廊页（弹窗骨架 / 按钮族 /
  状态与徽标 / 输入族 / 卡片与指标 / 表格 / 标签体系 / 页签 / 图标按钮 / 导航 / 环形图 /
  日期时间 / 取像舞台 / 胶囊容器 + WinForms 三张），每张图配"件 / 一句话 / 何时用"三列表，
  末尾单列「没上图的件及原因」。
- **新增 `tools/KxGallery`（WPF）**：12 组离屏渲染（Measure/Arrange + `RenderTargetBitmap`，
  不开窗不抢焦点）；弹窗组真 Show 一次（标题条在 Window 模板里），用 `VisualBrush` 先铺画布色，
  避免分层透明窗的阴影留白在 GitHub 深色主题下变黑框。
- **新增 `tools/KxGalleryWin`（WinForms）**：真窗体 + `PrintWindow`。**不用 `DrawToBitmap`**
  ——它按 `Controls` 索引顺序画，`KxGroupCard` 跨在卡片边框上的标题胶囊会被卡片盖住（实测三次）；
  窗体也不能移出屏幕（-20000 时 `PrintWindow` 返回纯黑）。
- **`Kaleidoscope.UI/README.md` 重写为总入口**：定位 + 三个数字 + "我要做什么→去哪"导航 + 两张预览图 +
  30 秒接入（WPF/WinForms）+ 画廊生成命令 + 改库后要做什么清单。
- **`WPF/README.md` 重排**：场景索引提到第一节；原"一张表塞几百字"的内容清单拆成"短表 + 逐件细节"；
  补 `KxDateTimePicker` / `KxCapsuleBorder` / `KxFrameSurface` 等后加件的条目。

### 变更（宿主）

- `AGENTS.md`「文档同步」新增"控件画廊（外观/控件有变化时必做）：重跑两个工具覆盖 `docs/gallery/`"，
  防图与代码不一致。

### 说明

- 版本号推进到 **0.0.33**（子模块指针更新：指向库的 V1.14.3 / V2.10.3 文档与工具链）。
- 两个工具工程在 `Kaleidoscope.UI/tools/`，**不在任何工程的源码 glob 内**，不参与宿主编译；
  `bin/obj` 已被 `.gitignore` 忽略。

## [0.0.32] — 2026-12-14 控件语义索引落地（agent-index：中文需求 → 控件名）

> 背景：库已沉淀 62 个控件类 + 75 个可复用样式键，本仓库与其余 8 个宿主都在复用。
> 但库内标识符是英文（`KxStatusDot` / `BrandGridHeader`），需求是中文（"状态灯""表格列头"），
> 中间缺一张别名表——Agent 只能通读 532 行 `AGENT_UI_GUIDE.md` 或多轮 grep 英文名，
> 还分不清"库里有"与"库里没有"（把 `KxChip` 当任意标签、把 `KxLangButton` 当"控件"）。
> 本版把这一步成本前移成一次建卡：之后每次找控件只花一条命令 + 读一张卡。

### 变更（Kaleidoscope 库工具链，二进制无变化）

- **新增 `Kaleidoscope.UI/WPF/tools/kx_ui_index.py`**：`--build` 生成索引、
  `--find "<中文需求>"` 返回控件名 + 匹配分 + 卡片路径、`--check` 防腐烂门禁
  （别名覆盖率 / overrides 悬空条目 / 源码路径失效 / 注释命名空间过时）。
  清单解析复用 `kx_ui_audit.collect_library_classes/styles`，不另写一套正则。
- **新增 `Kaleidoscope.UI/agent-index/`**（入库，Agent 直接读）：`UI_INDEX.md` 单页速查 199 行、
  `ui-index.json` 机器数据、`cards/wpf|winforms/*.md` 118 张详情卡、
  `overrides.json` 唯一手工文件（中文别名 + 一句话意图 + 否定项，62 类覆盖 100%）。
- **`AGENT_UI_GUIDE.md`** 顶部加"先跑 `--find`"入口；`kx_ui_audit.py` 的 `--list-controls`
  末尾提示改指向语义索引，`collect_library_classes()` 补 `line` 字段（输出不变）。
- **`KxDonutChart.cs`** 注释 `clr-namespace` 由 `Kaleidoscope.UI.Controls` 更正为
  `Kaleidoscope.UI.Views`（`--check` 扫出的过时注释，照抄会编译失败）。

### 变更（宿主）

- **`AGENTS.md`「复用通讯库的控件」** 增加"UI 开工第 0 步：先查索引"，禁止凭印象自绘；
  返回「无命中」才允许自绘，并必须回补 `overrides.json`。

### 说明

- 纯工具链与文档：不改任何控件 API，不改变运行时行为，`App` 侧仅版本号同步。
- **子模块指针已更新**：其他克隆需 `git submodule update --init --recursive` 才拿到索引；
  改库后要两边提交（先 kaleidoscope 仓库，再主仓库指针）。

## [0.0.31] — 2026-12-14 设置齿轮定稿为 Windows 设置同款字形（MDL2 E713）+ 动效连续化

> 背景：0.0.30 把库齿轮改成了"闭式轮廓"描边风格，但圆壳里图标小、描边轮廓仍与主题
> 按钮的太阳/月亮同属线框族，深色主题下不好认。用户先指出"换成库控件之前那版字体 ⚙
> 的样式比较好看"；换成 U+2699 后又给了一张 **Windows 系统设置齿轮**的样式图，
> 要求"用这个样式"——齿粗、齿宽、环厚、带中心点。
> 落实方式仍是改库（不在宿主覆盖图标）：设置按钮字形定稿为 **Segoe MDL2 Assets 的
> U+E713**，32px 壳 + 16px 字；库给图标族补一条字体字形绘制通道，字形/字体/字号收进
> `KxIconButtonCore` 两栈单源。

### 变更（Kaleidoscope 库 V1.14.1，WPF 2.10.1 / WinForms 1.13.1）

- **设置按钮改字体字形**（双栈 `KxSettingsButton`）：图标 = `Segoe MDL2 Assets` 的
  U+E713（Windows 系统设置同款：粗环 + 8 枚宽方齿 + 中心点），字号 16，壳 32px（原 34）。
  WPF 走 `Content`（`TextBlock`，在模板 `PART_Glyph` 层内，点击/悬停旋转天然生效），
  WinForms 走新增的 `KxIconButton.GlyphText` 绘制通道；字体显式指定——E713 在私有区，
  不能靠回退（回退不到就是方框）。
- **字形常量两栈单源**（`KxIconButtonCore`）：`SettingsGlyphChar` /
  `SettingsGlyphFontFamily` / `SettingsGlyphFontSize` 三个常量，两栈都从这里取，
  避免各写一份慢慢走形。
- **字体字形绘制通道**（WinForms `KxIconButton`）：新增 `GlyphText` /
  `GlyphFontFamily` / `GlyphFontSize` 三个属性；字形用 `GraphicsPath.AddString`
  转轮廓再 `FillPath`（`DrawString` 在非恒等旋转变换下不绘制），与矢量路径共用
  同一个 `_iconAngle` 旋转与 `_iconOffsetY` 位移通道。
- **动效连续性**（双栈）：点击 Spin 改为"从当前实时角起转、终点 = 齿位 + 360°"，
  结束时按鼠标悬停态落到 45°/0°；点击转圈期间悬停预转不插队。
  这样悬停停在 45° 时点击不会先跳回 0°，点完也不会再跳一下。
- **悬停预转**（双栈）：`KxIconButton` 新增 `HoverSpinDegrees`（默认 0，既有实例
  零变化）。`KxSettingsButton` 设为 45°（8 齿字形 45° 对称，转一格视觉等价），
  时长 `KxIconButtonCore.HoverSpinDurationMs=220`。
- **已撤除的中间方案**：先按字形比例矢量复刻"实心齿轮"（`SolidGear*` /
  `BuildSolidGearPath` / WPF `IconFilled` / WinForms `GlyphFilled` / `GearSolid`），
  后试 U+2699（Segoe UI Symbol，齿细环薄、32px 下仍像太阳）——两版都被用户否决；
  相关代码与 `Generic.xaml` 双 Path 分支已全部删除，`KxIconGeometry` 恢复为只有描边齿轮。

### 验证

- 库双栈四目标构建 0 error；宿主构建 0 error；
- 真机截图目检（浅色）：静态态为 E713 齿轮（与主题按钮的月亮形态明显区分），
  悬停点亮并预转，点击中途处于旋转中、结束回到齿位，设置菜单正常弹出；
  页脚版本仍显示 v0.0.31；
- WinForms 侧属性回读断言（U+E713 / `Segoe MDL2 Assets` / 16px / 32×32）与离屏截图目检。

## [0.0.30] — 2026-12-14 顶栏设置按钮换成库预设 KxSettingsButton（齿轮重制 + 悬停预转）

> 背景：顶栏设置按钮一直是文字"⚙"字号凑出来的（旧 `AppIconButton` 样式），
> 与旁边三个库语义按钮（主题/刷新/配对）不是一套，点击也只有一个涟漪。
> 库 V1.14.0 沉淀了 `KxSettingsButton`（34px 圆壳 + 矢量齿轮 + 点击 Spin）。
> 换上后用户反馈两点：① 库里的齿轮是"外圈 + 8 枚放射短齿"，深色主题下
> 与主题按钮的太阳形态几乎同构，认不出哪个是设置；② 旧文字齿轮虽粗糙但
> "会转"，新钮只有点击才转。结论：直接改库——齿轮恢复经典闭式轮廓
> （齿从盘面连体长出），并给设置按钮加"悬停预转一个齿距"动效。

### 变更

- **顶栏设置按钮换库预设**（`MainWindow.xaml`）：`Button Content="⚙"` →
  `ui:KxSettingsButton`（库 WPF 线 V2.10.x）。保留 `x:Name="SettingsButton"`
  （设置 Popup 的 `PlacementTarget` 依赖）与 `Click="OnSettingsClick"`；
  配色走宿主方案 E 键板五件套（`Foreground` / `HoverForeground` / `GlowBrush` /
  `RingBrush` / `RippleBrush`）；菜单展开高亮沿用旧口径，用
  `Style BasedOn="{StaticResource {x:Type ui:KxSettingsButton}}"` 的 DataTrigger
  只覆盖 `Foreground`。
- **库齿轮图标重制**（Kaleidoscope V1.14.1，双栈）：`Shared/KxIconGeometry.cs`
  的齿轮参数从"外圈 + 放射短齿"改为经典闭式轮廓——齿根弧（盘面外沿）→
  齿侧线升 → 齿顶弧 → 齿侧线落，绕一圈首尾自然闭合，中心轴孔保留；
  8 齿 × 45° 整圈闭合误差 < 1e-14，一枚齿正对正上方（相位 −90°）。
  WinForms `KxIconGlyph.Gear` 与 WPF `BuildGearPath()` 读同一份常量，形状同源。
- **悬停预转动效**（Kaleidoscope V1.14.1，双栈）：`KxIconButton` 新增
  `HoverSpinDegrees`（默认 0，既有实例零变化）。`KxSettingsButton` 构造里设为
  `360°/齿数 = 45°`——鼠标进入齿轮"咔"转一个齿距（220ms），离开转回 0°；
  点击 Spin 转一整圈保留，悬停中点击由后启动的动画自然覆盖。
- **文档**：`AGENTS.md` 复用矩阵补 `KxSettingsButton`，坑位表补"齿轮与太阳
  同构"与"8 齿 45° 是对称等价角"两条经验。

### 验证

- 库几何自检：每齿 = 齿根弧 25° + 齿顶弧 14° + 齿侧线 6° = 45°，8 齿整圈闭合；
- 库 `Kaleidoscope.UI` 与 `Kaleidoscope.UI.WinForms` 双栈四目标构建 0 error；
- 宿主构建 0 error；真机截图目检顶栏（浅色）：齿轮为盘面连体宽齿 + 中心轴孔，
  与左侧月牙区分明显，悬停姿态正常，设置菜单点击链路完好。

## [0.0.29] — 2026-12-14 日期时间选择器表盘重做为真实双针时钟（上午/下午靠转圈）

> 背景：0.0.28 引入的选择器表盘是"内外双环 24 数字 + 单针 + 圆泡数字"，
> 用户现场否决：不像真实时钟、看时间费劲、24 个数字挤在一起。
> 要求改成真实钟表形态：只留一组 1~12 数字、一长一短两根针同时显示、直接拖着走，
> 上午/下午靠"把时针转一圈"表达；两栈样式与交互必须一致，宿主最多改颜色。

### 变更（Kaleidoscope 库）

- **表盘内核重写**（`Shared/KxClockDialCore.cs`）：单环 1~12 + 60 刻度 + 长短双针；
  时针 12 小时一圈（含分钟偏移，半点不跳）、分针 60 分钟一圈；去掉内外双环与 `KxDialMode`。
- **选针**：按下按"距哪根针更近"决定拖时针还是分针；两针重合时内圈=时针、外圈=分针
  （`HourPickRadiusRatio = 0.55`）。按下本身不改值，防止误点改时间。
- **多圈拖动与跨日**：逐帧角度增量累加，时针可越界（25 = 明天 1 点、−1 = 昨天 23 点），
  宿主按"总偏移 − 已加偏移"只加一次日期；分针满 60 分钟自动进 1 小时。
- **卡片放大**：440×309 → **464×333**，表盘 186 → **210**；分针长度比例 0.70 → 0.66
  （原针尖戳穿"12"）、中心白点 1.8 → 1.2。
- **顶部大字改 12 小时制**：`10 : 30` + 可点击「上午 / 下午」标签，点一下平移 12 小时。
- **输入框默认宽度内建**：`FieldDefaultWidth = 190`（高 40），两栈构造函数直接生效；
  宿主需要更宽/更窄时显式赋 `Width` 覆盖即可。
- 两栈拖动入口加 `_dragging` 防御，重复按下不再重新选针。

### 变更（项目）

- `RecordsView.xaml` 两个 `ui:KxDateTimePicker` 去掉显式 `Width="190"`
  （控件已内置同值默认宽度，宿主不再重复声明尺寸）。
- **日期卡片去掉「完成」键**（用户截图指出）：选择即生效，完成键只是收起弹层，
  与点外部/Esc 完全等价，留着会让人误以为"要点它才算数"。两栈底部现在只有
  「今天」「现在」两键（按钮组宽 202 → 120，`BottomButtonsX` 由常量自动右移；
  宿主 `RecordsView.xaml` 同步删掉已无用的 `OnAccentBrush` 绑定）。
- **底部两键改成自绘圆角按钮**（用户截图指出 WinForms 侧是直角系统按钮）：
  WinForms 由系统 `Button` 改库内 `KxPillButton`（PillShape=Rounded、
  PillRadius=`BottomButtonCornerRadius`=8、底色 `ButtonSecondaryBg`、1px `InputBorder`
  描边、悬停底色 `ButtonSecondaryHoverBg` 且描边转主色）；WPF 的 `Border` 补同一圆角与
  1px `InputBorderBrush` 描边、悬停描边转 `AccentBrush`、按下轻度透明。两栈形态一致。
- 表盘、日历、底部两键的交互与 0.0.28 一致：点整框弹卡、点日期/拖表盘即时写回并重新查询、
  `Esc` / 点外部收起。上午/下午现在既可直接点标签，也可拖时针转过 12 点自动翻转。

### 修复

- **日期卡片两处文字不垂直居中**（用户截图指出）：「上午 / 下午」标签比「03 : 25」大字、
  底部 `2026-12-14 03:25` 比同一行的按钮都高几像素。根因是 WPF `TextBlock`
  显式设了 `Height` 后文字仍从内容区顶部排，`VerticalAlignment=Center` 管不到文字自身；
  改为统一走 `PlaceCenteredText`（同尺寸 `Grid` + 自适应高度 `TextBlock`，
  `Background=Transparent` 保证整格可点）。WinForms 侧 `Label`+`MiddleCenter` 本就居中，未改。
- **拖动时针时日期反复变动**（实测最严重时每次移动都多一天）：
  - 拖动中 `Hour` 必须保持连续越界值（24、25…），**不许归一化**——归一化后下一帧用同一
    累计角度又回到越界值，日期会被反复加；归一化只在松手时做。
  - 松手顺序不能反：先归零"已加偏移"再归一化 `Hour`，否则 `FloorDiv` 会把日期退回一天。
  - `PushToHost` 合成 `DateTime` 与随后的一致性比较必须用 `Mod(Hour, 24)`，
    否则 `DateTime` 自动进位到次日会被误判成"宿主夹紧了值"而重置拖动状态。

### 验证

- `dotnet build RFIDPostPro.sln` → 0 error。
- 逻辑内核 16 项回归全 PASS（选针重合内/外圈、780° 与 −30° 越界、`FloorDiv`/`Mod` 负数、
  分针 780°、12 小时制格式化、增量归一）。
- WPF 真机：拖时针 780°（26 小时）→ 次日 02:00、日期高亮次日；拖分针一圈 → 分钟归零、
  小时 +1、日期不变；点「上午/下午」→ ±12 小时；「今天」→ 今天同一时刻；「现在」与系统一致。
- WinForms 真机：同一组交互结果一致（26 小时 → 次日 02:00；分针一圈 → 01:00；
  标签翻转 → 13:00）；深色/浅色渲染正常。
- 浅色/深色两栈截图目检：单环数字、双针、60 刻度、中心帽、上午/下午标签位置均正常。
- 居中对齐像素复测（截图扫描墨迹行范围）：「上午」与大字同为 y=161..177（中心 169），
  底部预览与按钮文字同为 431..441 / 432..440（中心 436）；WinForms 对照同为 759.5 与 1026.5。
  点击「上午」→「下午」实测时间 `03:25 → 15:25`，输入框与底部预览同步。
- 两栈弹层截图目检：底部只余「今天」「现在」两键、靠右无重叠；点「今天」→ 日历高亮当天、
  输入框与预览同为 `2026-12-14 12:51`，弹层保持打开（WPF 与 WinForms 结果一致）。
- 底部两键圆角复测（4 倍放大目检 + 像素扫描）：两栈都是圆角 8 + 1px 描边。
  WPF 程序化触发 `MouseEnter` 边框读回 `#FFDCE6F0 → #FF9370DB`、`MouseLeave` 恢复；
  WinForms 悬停实测描边 `218,225,235 → 163,167,240`、底色 `236,240,245 → 226,232,239`，
  无系统按钮直角/悬停灰/焦点虚线残留。

## [0.0.28] — 2026-12-14 数据查询日期筛选改为「日历 + 时钟表盘」选择器（沉淀为库控件）

> 背景：数据查询页原来的两个日期筛选是普通 `DatePicker`，只能选日期、时间要另外输，
> 且输入框窄得显示不全 `yyyy/MM/dd HH:mm`。现场反馈"想查某小时的数据得手敲时间"。
> 用户要求：点整个输入框弹出日历 + 时钟表盘（参考 IrisVision 的 WinForms 实现），
> 并把这套控件沉淀进 Kaleidoscope 库，WinForms / WPF 两栈共用一套逻辑与外观。

### 新增（Kaleidoscope 库）

- **公共层** `Kaleidoscope.UI/Shared/`（纯 C#，零 UI 框架依赖，两栈 csproj 链接同一份源文件）：
  - `KxClockDialCore.cs`：表盘几何（内外环半径、圆泡、刻度）、值↔角度、命中测试、缓动常量；
  - `KxCalendarGridCore.cs`：42 格日期计算、月份归一、全部文案模板；
  - `KxDateTimePickerLayout.cs`：卡片与输入框全部尺寸常量（440×309、CardPad 14、DialSize 186、CalendarWidth 210），两栈唯一事实来源。
- **WinForms 线**：`WinForms/KxClockDial.cs`（GDI+ 自绘，`KxThemeTokens` 取色）、
  `WinForms/KxCalendarGrid.cs`、`WinForms/KxDateTimePicker.cs`（内嵌无边框弹层 Form，
  Region 圆角 + `CS_DROPSHADOW` + 失焦关闭）。
- **WPF 线**：`WPF/Views/KxClockDial.cs`、`KxCalendarGrid.cs`、`KxDateTimePicker.cs`
  （自绘 `FrameworkElement` + `Popup`，颜色全部走依赖属性由宿主传入，库内零主题键）。
  表盘外观与 WinForms 版逐项对齐：径向渐变的表盘面、当前环画数字另一环画弱化圆点、
  已选弧 + 指针 + 尖端圆泡、分钟模式 60 刻度 + 每 5 分一个数字。
  WPF 自绘控件重写 `OnCreateAutomationPeer` 暴露 `IInvokeProvider`，UIA 树可按无障碍名定位。

### 变更（项目）

- **数据查询页两个日期筛选**改为 `<ui:KxDateTimePicker Width="190">`，日期与时分都在
  同一个输入框里完整显示；点整框弹出下拉卡片，左日历右时钟，点日期或表盘即时写回并重新查询。
- 底部三键：**今天**（只改日期）、**现在**（日期 + 时分取当前时间，分钟截断）、**完成**（收起）。
  `Esc` 与点击卡片外部均可收起。
- `RecordsViewModel` 默认区间改为**今天 00:00 ~ 23:59**，`Matches` 按时间比较（终点含整分钟），
  「重置筛选」同步回默认值。
- 项目内自建的 `Controls/DateTimePickerField.xaml(.cs)` 删除，不再维护第二套实现。

### 验证

- `dotnet build RFIDPostPro.sln` → 0 error（WinForms / WPF 两栈与主程序全部通过）。
- 真机交互（深色 / 浅色各一遍）：点整框弹出、点日期即时生效、点表盘切换时/分并选值、
  今天 / 现在 / 完成、翻月、`Esc` 收起、点外部收起，全部正常；UIA 可按「起始时间 / 结束时间」
  定位到控件（role=button）。
- 像素目检：卡片本体 440×309，卡片左缘与输入框左缘逐像素对齐，日历内容距卡片边 14。

## [0.0.27] — 2026-12-12 通讯库升级 V1.11.2 / WPF V2.7.4（顶栏图标尺寸保持不变）

> 背景：上游库本次把 `KxIconButton` 的默认图标尺寸从 14 调大到 20（V1.11.2），
> 同时带来弹窗不进任务栏、owned 弹窗跟随主窗回前台等改进（V1.10.4/V1.10.5）。
> 本项目顶栏账号按钮此前已显式 `IconSize="16"`，升级后大小与观感完全不变。

### 变更

- **submodule `d56fb50` → `ffbcc9b`**：WinForms 线 V1.10.2 → V1.11.2，
  WPF 线 V2.7.3 → V2.7.4。
- **顶栏账号按钮图标继续锁定 16px**：库默认值已变为 20，XAML 里显式
  `IconSize="16"` 保持不动并补注释说明（删掉就会跟着库变大，破坏与主题 14 / 齿轮 15
  的平衡）。主题开关按钮的图标尺寸是库内独立常量 14，同样不受影响。
- 弹窗行为随库默认口径更新：弹窗不进任务栏（任务栏只留主窗一个图标）；
  弹窗自动挂主窗 Owner，从其它应用切回时弹窗跟随回前台。
  `DialogService` 显式传 owner 的路径保持原行为（库只在 owner 为空时兜底）。
- 其余库改动（新增 `Kaleidoscope.Reporting` 库、WinForms 焦点环开关、毛玻璃上溯）
  本项目未引用或不适用的部分，无行为影响。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` → 0 error。
- 真机截图对比升级前后顶栏右侧（账号 / 主题 / 齿轮 / 三个窗口钮）：
  裁切区域 12480 像素 **0 差异**（像素级一致）。

## [0.0.26] — 2026-12-12 现场日志三处修复：MES 重复日志 / 慢连接并发重连 / 报文流缺盘存发送

> 背景：分析现场 2026-12-12 运行日志与报文流（`报文流_20261212_115038.log`）时发现：
> ① 同一毫秒出现两行「MES 服务器 已连接」；② 设备三~六第 5 次重连失败出现在 11:50:14，
> 比 5→10→20→30 秒退避的理论时间（约 11:50:42）早了近半分钟——说明同一台设备被并发重连；
> ③ 报文流只记录「设天线」发送，看不到盘存命令（8B），现场会误以为程序漏发盘存。

### 修复

- **MES 连接状态被处理两遍**：`AppHost.BuildComponents` 直接订阅了
  `_mesClient.ConnectionChanged`，`ConnectionMonitor.SetMesClient` 又订阅同一事件并转发
  `MesStateChanged`，两处都调 `RaiseMesState` → 每次状态变化写两行日志、界面事件也重复。
  删除直接订阅，统一走 `ConnectionMonitor` 一条路。
- **慢连接导致同一设备并发重连**：心跳周期 2 秒、连接超时 3 秒，旧逻辑在连接任务还没结束时
  下一轮心跳又派一个，同一台设备出现多条并发 `EnsureConnected`：
  - 退避被后完成的尝试反复覆盖（现场第 5 次失败比正常早约 28 秒）；
  - 未接线设备每 2 秒多占一个 socket；
  - 连接慢但能连上的设备可能因"读写器只允许 1 个 TCP 客户端"而互相踢下线。
  修复：`ConnectionMonitor` 新增 `_connecting` 占位集合（MES 用 `_mesConnecting`），
  派发前 Add、连接结束（成功/失败/异常）Remove，保证同一设备同时只有一个连接尝试。
- **报文流缺盘存命令发送记录**：`ReaderPoller` 只对「设天线」调了 `RaiseAttempt(true,...)`，
  `TransactMulti` 内部的 8B 盘存发送没有上报，导出的报文流看起来"从未发过盘存"。
  逐口轮询与快速轮询的盘存帧现在都进报文流（`盘存（天线 N）` / `快速盘存`）。
- **重连失败日志补上地址**：`设备[设备三] 重连失败…` → `设备[设备三]（192.168.0.173 : 4001）重连失败…`，
  串口设备显示 `COM3 @ 115200`；现场能直接判断是哪台、是不是 IP 配错或没接线。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` → 0 error。
- **并发重连模拟测试**（临时工程：连接固定 3 秒超时、永远失败，观察 16 秒）：
  修复后 `calls=2 peak=1`（首次立即、第二次在 3+5 秒后，无并发）；日志输出带地址。
  修复前同一场景每 2 秒就会多派一个任务。

### 现场观察（非软件缺陷，供排查参考）

- **设备一（192.168.0.171）设天线后仍返回其他天线的标签**：报文流中设天线 1/4/5/6/7/0 时，
  标签应答仍出现在天线 2/3，盘存结束帧天线号恒为 `07`；设备二则始终回显所设天线号。
  说明设备一固件在"设天线"后仍轮转全部天线（或工作在自动模式）。软件按应答里的天线号归属工位，
  映射结果正确；若现场要求严格单口轮询，请核对设备一的工作模式/固件版本，或改用快速轮询。
- **设备三~六（192.168.0.173~176）连接超时**：抓包中只有设备一/设备二有收发。
  这四台连续 `连接超时（3000ms）`，通常是未接线 / 未上电 / IP 不在同一网段；
  不在现场使用的设备请在「设备管理」页停用，避免日志每 30 秒重复提示。

## [0.0.25] — 2026-12-12 登录账号历史下拉 + 默认回填上次账号

> 背景：现场每次登录都要手敲账号，账号名本身不是机密，值得记住；
> 但密码绝不落盘。这一版让登录框"默认带出上次账号、点开可挑历史账号"，
> 登录路径从"手输账号 + 手输密码"缩短为"确认账号 + 输密码回车"。

### 变更

- **新增 `LoginHistoryStore`（`data/login-history.json`）**：只记账号名与上次登录账号，
  不存任何密码/凭据；最近登录在前、大小写不敏感去重、最多 8 个；
  文件缺失/损坏/无权限一律按"无历史"处理，写盘失败不影响本次登录。
- **登录框默认回填上次成功登录的账号**：打开弹窗直接输密码回车即可；
  首次使用（无历史）仍是空白手输。
- **账号框右侧新增 ▾ 历史下拉**：列出登录过的账号，选中即回填并把焦点交给密码框；
  支持在账号框按 ↓ / F4 展开；首次无历史时下拉显示说明文字。
- **只有登录成功才写入历史**：输错的账号不会进下拉列表，也不会成为"上次账号"。
- **`AppHost.LoginHistory` 在 `Initialize` 装配一次**：路径按程序目录
  `data/login-history.json`，配置热更不重建，避免历史被配置重写连带影响。
- 登录历史独立文件存放（不塞进 `appsettings.json`）：配置页保存/主题切换会整份重写
  配置文件，混在一起容易出现"改配置把登录历史冲掉"。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` → 0 error。
- **端到端真机验证**：登录 admin → `data/login-history.json` 写入
  `LastUserName=admin`、`UserNames=[admin]` → 重启程序账号框默认显示 admin →
  ▾ 下拉列出 admin → 手动改成 test-user 后点历史项回填为 admin、下拉收起、
  焦点自动落到密码框。
- **浅色 / 深色两套主题真机截图目检**登录弹窗与历史下拉：箭头、列表项、
  空态说明、圆角与阴影均正常，无串色。

## [0.0.24] — 2026-12-12 报文流导出 + 数据查询表列宽可拖动 / 长载体可看全

> 背景：现场反馈两件事：① 抓包截图只能截图发人，研发要原始报文时只能干等；
> ② 数据查询页的载体列显示不全（真实 EPC 24 字节 = 48 个十六进制字符），
> 结果列又只有一个「…」，点它没反应，被当成 bug。
> 两者都是"信息看见了却拿不到/看不全"的问题，这一版一起收掉。

### 变更

- **通讯调试助手新增「导出报文」**：把抓包全量缓冲（最多 5000 条，不受界面筛选影响）
  写成 `.log` 文件，UTF-8 带 BOM（记事本/写字板打开中文不乱码）。文件头写明导出时间、
  发送/接收/校验失败/平均往返统计、当前筛选与条数；正文每条一行：
  `时间  方向 链路 | 报文(HEX) | 备注`，异常帧追加 `[校验失败]` / `[异常]`。
  写文件失败会弹提示，不静默丢数据。
- **数据查询结果表改 DataGrid**：列宽支持鼠标拖动（自定义列头模板里补了
  `PART_RightHeaderGripper`，否则替换模板后拖动会失效）、超出宽度出横向滚动条、
  保留行虚拟化；载体列默认 440px，24 字节 EPC 不用拖就能看全。
- **长内容可直接查看**：载体、工位、来源、重发、结果都加了 ToolTip（悬停显示全文 /
  完整说明），列被拖窄后也不会出现"看不到也没法问"的死角。
- **结果列的「…」改为明确状态**：`待确认` / `重发中` / `未上报` / `失败`，
  不再用省略号冒充截断；ToolTip 写清每种状态的含义与下一步（例如待确认时提示检查
  MES 上报闸门与连接）。CSV 导出与界面口径保持一致。
- **UiShot 演示数据补一条真实长度载体 + 待确认状态**：README 截图能同时看到
  24 字节载体完整显示与状态胶囊，不再只截短载体。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` → 0 error。
- `dotnet build tools\UiShot\UiShot.csproj` + 运行，真机目检 `04_records.png`：
  24 字节载体完整显示、列头与内容对齐、分页条正常；`05_diagnostics.png`：
  「导出报文」按钮在位、筛选条不拥挤。
- **列宽拖动真机验证**：UiShot 新增交互模式（`--live`），用真实鼠标事件拖动载体列
  右缘，列宽 440 → 300，工位/来源列跟随左移、星号列自动吸收，浅色主题下目检无错位。
- **导出端到端验证**（`--live-diag`）：点「导出报文」走系统保存框写出 `.log`，
  确认 UTF-8 BOM、文件头 5 行（时间/统计/条数/筛选/格式）、120 条 = 60 发送 + 60 接收。
- **UiShot 新增 `--live` / `--live-diag` 交互模式**（浅色 + 演示数据 + 窗口停在屏幕上），
  专门用来验证"静态截图看不出来"的交互，后续 UI 改动可复用。

## [0.0.23] — 2026-12-12 同步 Kaleidoscope UI 的 KxIconButton 跨栈动效内核

> 背景：IrisVision 项目把 WinForms / WPF 两份 `KxIconButton` 的重复动效逻辑
> 抽成库内共享内核（`Kaleidoscope.UI/Shared/KxIconButtonCore.cs`，库 V1.10.2 / V2.7.3）。
> RFIDPostPro 的账号按钮用的就是 WPF `KxIconButton`；上游本轮已正式发版，
> submodule 由 `359a43b`（V1.6.1 / WPF V2.5.3）统一升级到 `d56fb50`
> （V1.10.2 / WPF V2.7.3），原先准备的本地 cherry-pick 副本作废、不再保留。

### 变更

- **submodule 升级到上游正式版 `d56fb50`**：WinForms 线 V1.6.1 → V1.10.2，
  WPF 线 V2.5.3 → V2.7.3，包含 `KxIconButton` 动效内核下沉、圆形图标按钮族、
  标题栏双击修复等上游版本；不再本地维护 cherry-pick 副本。
- **WPF `KxIconButton` 接入跨栈内核**：`MotionDuration` 默认值、`PlayWobble`/`PlayNod`
  改走内核关键帧表（`BuildKeyFrames`）、`PlayRipple`/`PlayArc` 的时长与几何、
  提醒循环间隔全部改调内核常量。
- **`Kaleidoscope.UI.csproj`（WPF）** 以 `<Compile Include="..\Shared\KxIconButtonCore.cs" ...>`
  链接同一份源文件（与 WinForms 侧同写法），同时链接 V2.6.0 的 `KxFrostCore.cs`。

### 兼容性

- **控件行为零变化**：所有动效数值与接入前逐项等价（涟漪 0.5s、光弧 1.15 倍、Wobble/Nod
  关键帧与缓动不变），不改公开 API，账号按钮的图标/角色配色/Hover 逻辑不动。
- 主程序只复用行为/结构类控件，库整体升级不影响本项目键板与样式族。

### 验证

- `dotnet build ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\Kaleidoscope.UI.csproj` → 0 error。
- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` → 0 error（仅既有无害警告）。

## [0.0.22] — 2026-12-10 体检改为复用生产采集连接，体检结论即生产结论

> 背景：0.0.21 把体检的"串包误判"修掉了，但体检仍然是独立 TCP。现场提出更根本的问题：
> 体检走另一条连接，通过也证明不了生产链路健康；而这台读写器内部只有一条命令通道，
> 双连接本身还会互相抢应答。独立探针从架构上就不该是日常体检的主通道。

### 变更

- **体检优先复用生产采集连接**：选中设备且生产客户端存在（设备已启用、IP/端口与配置一致）时，
  第 5/6 步直接调用 `IReaderClient.Transact`，与轮询共用同一条 TCP、同一把 IO 锁、
  同一套分帧校验与应答过滤。体检通过 = 生产链路能正常完成协议事务，不存在"假绿"。
- **连接检查改用生产客户端状态**：第 4 步不再另开 TCP，先看 `IsConnected`，
  断开时调 `EnsureConnected` 尝试恢复；恢复失败直接判"生产采集连接不可用"。
- **独立探针降级为回退通道**：只在设备停用 / 未启动 / 手动输入了别的 IP 时使用，
  保留 0.0.21 的命令字过滤与跨帧缓冲。
- **串口设备也能体检**：串口没有 IP，复用生产连接（串口链路就在 `ReaderClient` 里），
  不再写"体检只支持 TCP"；无生产客户端时明确提示"需要先启动采集"。
- **界面不暴露实现通道**：体检页所有文案中性化，不显示"走生产连接 / 独立探针 /
  复用采集连接"，证据区只放发送/接收报文。用户看的是"设备通讯正不正常"，
  通道属于实现细节；`via-production` / `production-failed` 只做内部结论分支。
- AGENTS.md 沉淀硬原则：测试/体检必须复用生产同一套逻辑与同一条连接，
  独立实现只做回退，且界面不暴露通道。

### 验证

- 离线假客户端 4 场景全 PASS：生产连接正常（0x72 + 0x75 事务）、生产超时、
  IP 不匹配退回独立探针（生产 `Transact` 零调用）、生产断开且重连失败。
- 真机待现场复测：采集运行中连点体检应稳定通过；停采集后仍可用独立探针。

## [0.0.21] — 2026-12-10 通讯体检不再被无关报文误判（串线帧过滤）

> 背景：现场同一台设备（192.168.0.171）三次体检结果不一样——一次无回包、
> 一次收到命令字 0x88 的报文被判「协议不匹配」、一次正常读到 V8.2。
> 根因是体检连接与主程序采集连接是两条 TCP，读写器内部只有一条命令通道，
> 主程序轮询的应答会串到体检连接上；而体检工具原来「读到的第一帧就当回包」，
> 不校验命令字，于是把无关报文误判成设备协议异常（还拼出假版本号 V150.100）。

### 修复

- **体检按命令字过滤应答**：`ReaderProbe` 新增 `ReadMatchingFrame`，
  循环读帧、丢弃命令字不符的帧（迟到应答 / 采集连接串线帧）直到拿到本命令应答或超时；
  缓冲区跨帧保留，多帧粘包时不会把后面的目标应答切坏。
  与生产链路 `ReaderClient.TryTakeReply` 同一口径。
- **不再拼假版本号**：`DescribeFirmware` 先校验命令字，命令字不是 0x72 时
  明确报告「收到 0xXX 报文，不是 0x72」，不再把数据字节硬拼成「固件版本 V150.100」。
- **结论区分两种失败**：完全无回包 → 检查端口占用 / 型号 / 其它软件占用；
  收到别的命令应答（`reply-mismatch`）→ 提示「疑似与采集连接串线，先停止采集后重试」。
  被忽略的报文写进体检证据（「期间收到但不是 0x72 的报文」），方便现场直接看。
- 0x75 读工作天线同样过滤：只收到别的命令报文时，文案说明「已忽略无关帧」。

### 验证

- 离线模拟设备（TcpListener）四种场景全部 PASS：
  先 0x88 后 0x72（分开 / 粘包）均能跳过 0x88 拿到 0x72；
  只有 0x88 时超时并记录忽略帧；正常 0x72 直通。
- 真机待现场复测：采集运行中连点体检，应稳定通过或明确提示串线，不再随机报协议错误。

## [0.0.20] — 2026-12-10 读取明细可点开预览，今日计数跨天归零

> 背景：现场看总览只能看到「今日读取 5」「2 号站 3」，想知道到底读了哪些载体、
> 什么时间、从哪个天线读的、MES 认没认，只能去「数据查询」页按条件筛。
> 这次把两个读取数做成入口：点一下直接看明细，且与数字同源，不会对不上。

### 新增

- **总览「今日读取」大数字可点**：弹出「读取明细」窗，列出今天全部工位读到的载体
  （时间含毫秒 / 工位 / 载体号 / 来源设备+天线 / 结果胶囊）。
- **工位行「今日读取」数字可点**：只列该工位今天的记录，副标题带工位名，
  与行上的数字同一口径（如「0002 2号站 · 共 3 条」）。
- 明细窗按单日峰值 3 万条设计：`ListBox` + `Recycling` 虚拟化，只渲染可见行；
  行 VM 的属性现算（不预生成十几万个字符串），打开基本无等待。
- 空态（今天没读到 / 该工位没读到，文案分开）、截断提示（超过 5 万条只保留最近 5 万）、
  底栏明确标注「明细来自本机内存，程序重启后重新计数」。
- 数字按钮有无障碍名（「查看工位 0002 的今日读取明细」），24 行按钮可被自动化唯一定位；
  hover 变主色 + 下划线 + 手型光标，静态观感与设计稿一致。

### 修复

- **「今日读取」跨天不归零**：原来实际是「本次运行累计」，连续跑过夜后第二天仍显示昨天
  的数字，操作员拿它当班产对账会错。现在每秒 Tick 里做日期比较，过零点清零今日计数、
  今日明细、各工位计数，并把「HH:mm 起算」更新为 00:00；「最近 1 分钟」滚动窗口不清
  （跨天那一分钟的读取仍应算数，交给它自己出队）。

### 说明

- 读取记录目前没有按天落盘（只有待发队列与日志落盘），所以重启后今日明细从 0 开始，
  与 KPI 行为一致；弹窗里已写明，避免现场误以为丢数据。
- 弹窗是打开那一刻的快照，不跟随 MES 回包实时刷新——避免用户读一张边变边跳的表；
  要看最新状态关掉重开即可。

## [0.0.19] — 2026-12-10 修复中文 Windows 读超时误判导致的无限重连

> 背景：0.0.18 部署后现场日志显示设备一/二/三每 250~640ms 就「已连接 → 已断开」，
> 断开原因统一为「接收失败：无法从传输连接中读取数据: 由于连接方在一段时间后没有
> 正确答复或连接的主机没有反应，连接尝试失败。。」，5 分半产生 1355 次连接。

### 修复

- **读超时被误判为真断线**（现场无限重连根因）：`NetworkStream.Read` 超时在
  .NET Framework 上抛 `IOException`，内层是 `SocketException(TimedOut / 10060)`；
  中文 Windows 的异常消息是「由于连接方在一段时间后没有正确答复…」，
  既不含 `timed out` 也不含「超时」，旧判断只认这两个关键词 → 正常读超时被当成断线，
  读线程每 200ms 退出一次，连接断了又重连，永不停止。
- 新增 `LinkErrors.IsReadTimeout`：**按 `SocketException.SocketErrorCode == TimedOut`
  判断**，文本匹配只作兜底；TCP 客户端链路与服务端链路共用同一判断。
- **回归来源**：`IsReadTimeout` 是 v0.0.14（2026-12-07）通用化时随 `ByteLink` 新增的。
  v0.0.13 的旧 `ReaderClient` 对 `IOException` 一律当「暂时没数据」继续等（行为正确）；
  通用化想区分「读超时 / 真断线」，判据却只认 `TimeoutException` 与文本关键词，漏了中文系统的
  `SocketException(10060)`，反而把正常超时判成断线。

### 说明

- **为什么之前测试没暴露**：v0.0.14 验证时明确写明「未接真实读写器与真实 MES 联调」；
  golden 用例不覆盖 TCP 链路层；串口链路超时抛 `TimeoutException`（旧判据能命中）；
  只有「TCP 已连接 + 200ms 内没有任何数据」才会触发，模拟器/主动回包场景都碰不到。
- 真断线（`ConnectionReset` 等其它 `SocketException`）仍按断线抛出，不受影响。
- 修复后读超时按约定返回 0，读线程继续等下一帧，连接保持；
  设备无应答会体现在「等待应答超时」上，不再把连接层一起拖断。

## [0.0.18] — 2026-12-10 断连日志可诊断：带 IP、存活时长与原因

> 背景：现场反馈"开启软件后读写器一直断连重连"，但原日志只有
> 「设备[X] 已连接 / 连接已断开」两种文案。2026-12-10 的现场日志 5 分钟内
> 出现 1355 次连接、1358 次断开（设备一/二/三各数百次），断连原因完全缺失，
> 无法判断是对端拒绝、命令帧不认、还是多客户端互踢。

### 新增

- **设备断连日志带上诊断三要素**：`IP:Port`、本次连接存活时长（毫秒）、
  断开原因（接收失败 / 发送失败 / 心跳连续 3 次无应答 / 主动断开）。
  `ConnectionStateEventArgs` 新增 `Reason` 与 `ConnectedMs`，
  `ConnectionMonitor` 记录每次连接的建立时刻并在断开时算出存活时长。
- **连接日志也带 `IP:Port`**，多台设备同名前缀时能直接对上是哪台机器。

### 修复

- **主动断开不再误报旧原因**：`ReaderClient.Disconnect()` 明确写
  「主动断开（停止采集/配置热更）」；发送失败、心跳超时路径保留各自的具体原因，
  不再把上一次轮询超时的 `LastError` 误当成本次断开原因。

### 说明

- 诊断期每次断连记一行（可能较密）；定位稳定后可按需加节流。
- 现场仍建议同步排查：是否有旧程序/第二个实例在连同一批读写器
  （读写器通常只允许 1 个 TCP 客户端，会互踢）、`arp -a` 看设备 IP 的 MAC 是否重复。

## [0.0.17] — 2026-12-09 工位名称逐口化：严格照抄《天线逐口确认表》

> 背景：客户确认表的「工位名称」列是**逐天线口**的（`1_1号站` / `1_2号站` … `24_2号站`），
> 同一工位号下两个读点名字不同。原实现把工位名称当成站级共享字段（`1号站`…`24号站`），
> 映射页与客户表格对不上。

### 修复

- **工位名称改为逐口存储**：`AntennaMapping` 新增 `StationName`，映射页 48 行照抄确认表
  （`1_1号站` ~ `24_2号站`），不再读写站级 `Station.DisplayName`。
- **映射页交互**：工位名称逐口独立编辑，改工位号不再自动改写名称；
  保存时若工位号不在工位表，自动补一条站级记录（默认名 `1号站`），保证总览轨道
  与记录查询的工位下拉能找到它。
- **设备详情天线行**改为显示逐口名称（`0001 1_1号站`）。
- **读取记录的工位名**（界面、CSV、MES 模板 `{stationName}`）改为该读点的逐口名称，
  不再是站级名。
- **报文试算的工位名**同步取该工位号第一个已映射天线口的逐口名，与现场真实报文一致
  （该工位号还没有映射时落回站级名）。
- **映射表表头与行内容列对齐**：表头在 ScrollViewer 外、行在滚动区内，垂直滚动条占位
  被星号列吸收后「读点 / 上报 / 启用」整体左移。表头宽度改为绑定 ScrollViewer 的
  `ViewportWidth`（不含滚动条），列宽与行逐像素一致，不依赖写死的滚动条宽度。
- **表头文字与单元格文字左对齐（墨迹级）**：自定义 TextBox 模板把 `Padding` 又写成了
  `PART_ContentHost` 的 `Margin`，而 WPF 的 `TextBoxView` 内部已按 `Padding` 缩进一次，
  表格内文字因此比表头多右移「一个 Padding + 边框」（实测 7 逻辑像素，肉眼可见半格）。
  去掉 `StationsView` / `DevicesView` / `AppTextBox` / `AppPasswordBox` / 试算结果框
  五处模板里的重复 `Margin`（表单输入框文字也回到正常 13px 内距，不再缩成 26px）；
  表头三个左对齐列按字号差把内距从 14 调到 17，最终三列墨迹差 ≤1 物理像素。
- 出厂默认配置（`DefaultSettingsFactory`）与 `00_ExeBuild/appsettings.json`
  同步 48 个逐口名称。

### 说明

- 总览「工位实时状态」仍是 24 个工位行，显示站级名（`1号站`…`24号站`）——
  客户表没有站级名称列，一个工位下的两个读点不能共用一个逐口名。

### 文档

- 新增 `Docs/09_MES旧线协议复刻说明.md`：记录上海 1004RFID（LabVIEW）无法源码反编译的判定依据、
  从 513.5 MB 运行日志复刻 MES 协议的证据链、与总纲 §4.3 的对应、复刻边界与现场联调检查单；
  同时明确本期只上报 RFID 过站信息，客户提供的压力测试表（`YaheaTest`）不在协议范围内。

## [0.0.16] — 2026-12-09 逐口确认表落地：24 个工位 / 48 口默认映射

> 背景：客户 2026-12-09 填写《天线逐口确认表》（现存档为 `Docs/天线逐口确认表-20261209已确认.xlsx`），
> 逐口确认了设备、天线口、工位号、工位名称、读点名、是否上报、是否启用。
> 原「1~9 号站」口径与「出厂全部未映射」不再适用。

### 变更

- **默认工位表改为 24 个工位**（工位号 `0001`~`0024`，1~24 号站）：
  每站 2 个读点，与逐口表「每两台设备 8 口 = 4 个工位」的展开一致。
- **出厂默认天线映射按逐口表预置 48 口**：工位号、读点名（缓存 / 人工 / 螺丝机 /
  口子胶 / 重合机进料 / 重合机出料 / 空）、是否上报、是否启用全部逐口照抄。
  2 个空口（设备二 7_2、设备三 10_2）不启用；缓存位默认只采集、不上报。
- **设备位置默认填工位段**（1~4 / 5~8 / … / 21~24 号站），便于现场核对
  设备与站段的对应关系。
- 总览工位表、README、总纲同步 24 站口径；AGENTS 待办中的
  「默认天线映射为空」已关闭。

### 注意

- 23 号站两个读点在确认表中都是「缓存 / 不上报」，该站不会产生过账记录；
  已按表配置，需与客户复核是否本意（若应有设备位过账，请在表中改正后重配）。

### 文档

- `Docs/00_项目总纲.md`：工位规模、R5 路线校验口径、工位映射说明、
  附录 A 阻塞项同步为 2026-12-09 逐口确认结果。

## [0.0.15] — 2026-12-08 一站多点：读点名与读点级上报开关

> 背景：现场确认前 5 站每站接 2 个读点（缓存 + 人工），第 6 站起为缓存 + 各自设备点，
> 共 47 个天线口在用。原来「一个工位一个读点」的假设会让同工位先读到的读点占掉
> 120 秒去重窗口，另一个读点被静默吞掉。

### 新增

- **默认工位表按现场最新口径改为 1~9 号站**（工位号 `0001`~`0009`）：前 5 站为人工站，
  每站缓存 + 人工两个读点；旧线的 `0003`~`0012`（跳过 1/2/8）与工艺名不再作为出厂默认。
  天线映射出厂仍是「未映射、不启用」，由现场逐口配置。
- **工位映射新增「读点」列**：同一个工位号可接多个读点（缓存 / 人工 / 螺丝机等），
  读点名只用于界面辨识与排障，不进入 MES 报文；读点名在配置里是 `PointName`。
- **工位映射新增「上报」开关（读点级）**：关闭后该读点仍轮询、仍解析、仍计数，
  但不生成记录、不占用去重时间窗、不推进工艺路线。用于「缓存位只做兜底感知，
  人工位 / 设备位负责过账」，避免缓存位先读到导致人工位被吞。
- **映射校验语义调整**：同一设备多个天线映射到同一工位从「报错」改为「合法的一站多点」，
  只有读点名缺失或重名时才提示；未映射、工位号格式错误仍按原样提示。
- **测试**：新增 4 条断言（读点名往返、上报开关往返、旧配置缺 `ReportEnabled` 默认上报、
  旧配置读点名为空），共 73 条。

### 修复

- **未接线的工位显示「未接入」**（灰色），不再误报红色「断线」：第 6 站起尚未逐口配置时，
  0 个启用读点的工位被当成"设备全断"，现场会误以为设备坏了去排查；表脚统计同步区分
  「断线」与「未接入」。
- 旧配置（没有 `PointName` / `ReportEnabled` 字段）加载后 `ReportEnabled` 默认 `true`，
  避免升级后所有天线静默变成「只采集、不上报」，MES 一条都收不到。
- 工位映射页 Esc 只还原当前单元格：读点框按 Esc 不再误触发工位名称还原。
- 通用消息弹窗改为高度自适应（原来固定 `Height=200`，多行校验结果被裁得只剩前两行）；
  超长内容仍走滚动，短消息靠 `MinHeight` 保底。

### 文档

- **`Docs/00_项目总纲.md` §一改为「项目定位与业务语义」**，新增 §1.2 业务语义：
  讲清「过账」是什么、映射表只是字典、翻译层与兜底层各做什么、六类账务风险与对策、
  上位机与 MES 的职责边界，以及统计为何只是副产物（回答「上位机主要做什么」这一反复出现的疑问）。

## [0.0.14] — 2026-12-07 通用化：一套配置适配各家读写器与 MES

> 主题：把"到现场还要改代码"的地方全部变成配置项，并集中到 dev 专属的「通用配置」页。

### 新增

- **dev 专属「通用配置」页**（齿轮菜单 → 通用配置，非最高权限不可见）：10 个配置组 + 1 个试算工具组、80 余项配置，
  每项带中文名、配置路径、一句话说明与出厂默认值；条件显隐（如串口模式只显示串口参数）、
  「已改」标记、按组恢复默认、保存前整表自检；保存走后台线程热更并自动重连设备。
- **四个试算工具**（同页）：载体号试算（解码 / 提取 / 过滤结果）、报文与应答试算
  （首发 / 重发报文 + 按当前规则判定一行应答）、命令帧试算（模板 → 完整帧并逐段标注）、
  应答帧试算（贴一帧真实应答，验证帧格式、校验、标签解析）。都带「填示例」。
- **读写器协议参数化**：帧头 / 有无帧头 / 长度口径（0~3）/ 有无地址 / 命令与地址顺序 /
  校验算法（累加取反加一、累加和、异或、不校验、CRC16 Modbus、CRC16 MCRF4XX）/
  校验起始字节 / 应答帧头 / 应答命令字异或 / 成功状态码，全部可配。
- **命令模板化**：读固件、设天线、盘存、快速轮询、心跳、初始化命令都是十六进制模板
  （首字节是命令码，`{ant}` `{session}` `{ant0}~{ant7}` 等占位符，帧头 / 长度 / 校验自动补）。
- **三种采集方式**：逐口轮询（默认）、快速轮询（一条命令轮转多口）、被动接收（读写器主动上传）。
- **三种设备连接方式**：TCP 客户端（默认）、TCP 服务端（上位机监听）、串口（RS232/485，每台可单独配地址）。
- **标签应答解析参数化**：EPC 前导 / 尾部字节、是否按 PC 推 EPC 长度、天线号位置与掩码偏移、
  RSSI 位置与换算基准、结束帧 / 错误帧的数据区长度。
- **载体号解析两段式**：解码（不解码 / 转 ASCII / 转十进制 / 倒序转十进制）+
  提取（正则 / 末 N 位 / 固定位置 / 整串）+ 补零宽度。默认整串透传，保证标签不被静默丢弃。
- **标签过滤**：信号门限、只处理前缀、忽略前缀。
- **五种上报策略**：时间窗去重（默认，状态落盘）、进入事件、周期重报、稳定确认、进出事件
  （离开时产生一条 OUT 记录，报文用 `{direction}` 区分）。
- **多标签取舍**：全部处理 / 每天线只取信号最强。
- **工艺路线预校验**（默认关闭）：按工位顺序判断跳站 / 倒退，可只告警或拦截。
- **MES 五种传输**：TCP 客户端（默认）、TCP 服务端、串口、HTTP（GET/POST，可带请求头）、不上报。
- **MES 报文模板**：`{carrier} {station} {stationName} {resend} {epc} {rssi} {ant} {ant1}
  {reader} {readerName} {direction} {date} {time} {ms} {datetime} {seq} {id}`，
  支持 `\r` `\n` `\t` `\xHH` 转义；行结束符可写 `\r\n`、`HEX:03` 或留空。
- **应答判定可配**：成功 / 失败关键字、无应答模式、回显核对（载体+工位 / 流水号 / 不核对）。
- **上报闸门**（默认关闭）：关闭时照常采集与记录，记录标为「未上报」，不发给 MES；
  顶栏与 MES 设置弹窗都能看到闸门状态。
- **现场反馈**：成功 / 失败声音（默认只在失败时响）、向来源读写器下发结果命令（指示灯 / 三色灯），
  带全局节流。
- **设备行内编辑支持连接方式**：每台设备可选 TCP 客户端 / TCP 服务端 / 串口，串口填串口名与波特率。
- **`tests/RFIDPostPro.Tests`**：69 条 golden 断言（帧构造对照手册示例、CRC16 标准检查值、
  分帧粘包 / 噪声 / 重同步、标签解析、载体号解析、MES 报文与应答判定、配置往返、在场状态机）。
- **`tools/MesSimulator`**：MES 模拟器（TCP 服务端，可配全回 REC / 每 N 条回 ERR / 只收不回），
  没有 MES 也能把上报与重发链路跑通。

### 变更

- **帧校验默认改为「累加取反加一」**：重新核对手册 V4.2.0 第 44 页并复算示例帧
  （`A0 03 01 72 EA`），确认校验范围**含帧头**（原实现从 LEN 起算，差一个帧头）。
- **应答命令字与请求相同**（原实现按"或 0x80"识别，QBG985N 的应答其实不置高位）。
- **默认天线映射改为"未映射、不启用"**：不再用 0~7 循环填 9 个工位当占位，
  避免映射没核对就采集、报出错误工位。
- **默认上报闸门关闭**：先采集、在数据查询里核对载体号与报文，确认后再打开。
- **默认 EPC 解析规则改为整串透传**（原默认正则要求 4 位数字结尾，会丢弃真实标签）。
- 删除 `reader.checksum`、`mes.protocol`（legacy/extended）、`business.stationStartIndex`
  等旧配置项；配置结构见 `Docs/08_后续开发指南.md`。
- MES 设置弹窗只保留地址、端口与上报超时；传输方式、模板、应答判定移到「通用配置」页。
- 设备页底部「通讯参数」的校验算法改为显示中文算法名与帧头。

### 修复

- 分帧器在 LEN 非法 / 假帧头时逐字节重同步（原先会误吞后续合法帧）。
- 上报调度器等待重发间隔时不再被"新记录入队"打断（队头未定论时后面的记录不能越过它）。
- 待发队列快照补上方向、原始 EPC、RSSI、流水号、报文原文，重启后补发的仍是当初那一条。

### 验证

- `dotnet build RFIDPostPro.sln` 0 error（1 个警告来自 Kaleidoscope 库自身的 System.IO.Ports 引用）。
- `dotnet run --project tests\RFIDPostPro.Tests` 69 条断言全过。
- 离屏截图目检 6 个页面 + 通用配置页 3 个视图（`docs/images/desktop/06*.png`）。
- `kx_ui_audit.py src --strict` PASS。
- 冒烟启动：进程存活、窗口标题正确。

### 说明（未做 / 未验证）

- 所有协议实现只在 golden 用例与模拟器上验证过，**未接真实读写器与真实 MES 联调**。
- 未做：PLC 联动、数据库中间表、TID/User 区读取、缓存模式、文本分隔符协议、
  记录归档回放、手动补过账、超过 8 口的天线。

## [0.0.13] — 2026-12-04 设备详情弹窗不再被断线拖慢

### 修复

- **设备断线时点「详情」卡 2~3 秒**：详情弹窗绑定 `LastError`，而
  `ReaderClient.LastError` 原实现用 `lock (_sync)` 同步读；断线时 `ReaderPoller`
  每轮都在 `EnsureConnected` 里持锁做最长 `ConnectTimeoutMs`（现场 3000ms）的连接
  尝试，UI 线程跟着抢锁被整段卡住（锁探针实测 2515~2903ms）。
  改为 `volatile` 字符串**无锁读**（写入仍在通讯锁内，展示用途读到上一拍的值无影响），
  真实程序点详情实测 **52ms** 打开（首次）/ **47ms**（第二次）。
- **MES 客户端同款隐患**：`MesClient.LastError` 一并改为无锁读，避免服务器断线重连时
  设置页等界面被同步锁拖住。

### 优化

- **设备详情弹窗连接状态实时刷新**：打开期间订阅 `ReaderStateChanged`（后台线程封送
  UI），设备连上/断开时状态胶囊与错误文案自动更新；`DialogService.ShowDeviceDetail`
  在 `finally` 里 `Dispose` 退订，避免每次开弹窗留一个 VM 在事件链上。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error
- 锁探针（断线轮询 + UI 线程读 `LastError`）：修复前 2515/2887/2903ms → 修复后 0ms，
  错误文本「连接超时（3000ms）」正常返回
- 真实程序 UIA 计时：详情弹窗打开 52ms / 47ms；目检状态「断线重连中 · 连接超时（3000ms）」、
  8 个天线开关显示正常

## [0.0.12] — 2026-12-04 现场网络与设备地址对齐

### 修改

- **6 台读写器 IP 统一为 `192.168.0.171`~`176`**（设备一~设备六，端口统一 4001）：
  设备一由 `192.168.0.178` 改为 `192.168.0.171`，其余按设备编号顺延；
  `DefaultSettingsFactory` 默认值与 `00_ExeBuild\appsettings.json` 同步。
- **MES 地址改为 `10.254.0.12:6001`**：现场沟通群确认值，替换旧线 `10.63.100.54`；
  `DefaultSettingsFactory`、运行配置、MES 弹窗示例与总纲同步。
- **设备列表保持 6 台**：现场确认只有 6 台采集读写器（QBG985N-8P，每台 8 个天线口），
  另有 1 台写卡设备不纳入采集；配置中不存在“设备七”，无需删除。
- **设备位置文案去掉“跨网段”**：6 台已统一到 `192.168.0.x` 网段。
- **Kaleidoscope 子模块升级到 `359a43b`（UI 库 V1.6.1）**：库的 WPF 部分从
  `Kaleidoscope.UI/` 迁到 `Kaleidoscope.UI/WPF/`，`RFIDPostPro.sln` 与
  `RFIDPostPro.App.csproj` 的 ProjectReference 路径同步更新；
  `AGENTS.md` 的 UI 指南与审计脚本路径改为 `Kaleidoscope.UI/WPF/...`。
  本次仅做路径适配，未引入库的新控件。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error
- `dotnet build RFIDPostPro.sln` 0 error（仅库自带的 System.IO.Ports 警告）
- `python ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\tools\kx_ui_audit.py src --strict` PASS
- 运行配置与默认配置逐台核对：R1~R6 = `.171`~`.176`，MES = `10.254.0.12:6001`
- 天线↔工位映射仍为占位，待现场提供 48 口对应表后重配

## [0.0.11] — 2026-12-04 读写器区设备数自适应 + 设备一 IP 预置

### 新增

- **读写器区设备数自适应（超过 6 台怎么办）**：运行总览右侧的读写器方块区
  - 最多显示 6 台（= 2 列 × 3 行 或 3 列 × 2 行，始终是整齐矩形，不留半行空）；
  - 超出部分折叠成卡底一行提示「还有 N 台未显示：设备七、…」+「查看全部设备」
    链接，直跳「设备与通讯」页看完整清单；
  - 网格列数按**实际可见**台数自动选 2 或 3 列：6 台以内 2 列（大方块好读），
    3 台 / 5~6 台 3 列（末行不空），设备再多也不会把下方的实时日志挤没；
  - 读写器卡内改为可滚动 + 卡片最大高度 320px，日志区保底 180px。
- **停用设备不再冒充"断线"**：配置里关掉的设备在总览显示为灰色「停用」，
  红色「断线」只留给真正的通讯故障——以前停用设备标红会让操作员白跑一趟排查。

### 修改

- **设备一 IP 预置为 `192.168.0.178`**：`DefaultSettingsFactory` 默认值与
  `00_ExeBuild\appsettings.json` 同步改；`Docs/05` 的设备 IP 表同步更新。
  注意：本机在 192.168.4.x 网段，无 192.168.0.x 路由时该设备仍显示断线属正常。
- **总览「读写器」集合按启用优先排序**：启用设备先占可见名额，
  停用设备排后面，避免"在用的设备没显示、提示却说还有 N 台"。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error
- 真机目检：6 台 / 7 台 / 9 台 / 10 台四个设备数场景，
  折叠提示、列数对齐、日志区高度均正常；「查看全部设备」点击确认跳转到设备页。

## [0.0.10] — 2026-12-03 设备/工位行内编辑 + 账号下拉菜单

### 新增

- **设备与通讯页行内编辑**：名称、位置、IP、端口直接在表格行里改（原来只能看）。
  名称/位置为两行内联输入，IP 与端口分开；断线设备名仍标红，校验失败（名称空、
  IP 格式、端口范围、设备名或地址端口重复）在对应输入框描红并给出 ToolTip。
- **设备顺序可调**：每行 ↑↓ 按钮调整清单顺序，保存后写入配置并重建连接，
  顺序随 `appsettings.json` 持久化。
- **设备页「保存修改 / 还原」**：整表校验通过才落盘；地址/端口没变只存配置
  不重连（`SaveConfigOnly`），变了才 `SaveAndApply`。有未保存修改时底部状态条
  变黄提示，保存后转绿「已保存，配置已生效」。
- **工位映射页「保存修改 / 还原」**：工位号、工位名称、启用开关都改为草稿，
  点保存才生效（原来改完立即写配置）。改工位号时若名称没被手动改过，自动
  带出该工位号的共享名称（优先查其他行草稿，再查工位表）；空工位号 = 未映射
  （合法，只标黄），非空必须 4 位数字。
- **顶栏账号下拉菜单**：已登录点账号按钮展开菜单——修改密码 / 用户管理（仅 dev）/
  切换账号 / 退出登录；未登录仍直接弹登录框。切换账号 = 打开登录框，登录成功
  才替换当前账号，取消保持原登录态；退出登录直接清登录态并记日志。

### 修改

- **原「账号中心」拆为「修改密码」弹窗**：只保留账号卡片 + 原密码/新密码/确认
  三个输入 + 保存；用户管理、切换账号、退出登录移到顶栏账号菜单，弹窗不再堆入口。
- **设备保存与工位草稿的互斥保护**：设备保存会重建工位映射页（设备名/顺序变了），
  工位页若有未保存草稿先拦下提示，避免用户的修改被静默丢弃。
- **工位页键盘交互**：回车跳到下一行输入框，Esc 还原当前行；去掉失焦即提交
  （草稿模式下失焦提交会把"还没想好"的值写进草稿，反而制造脏数据）。

### 修复

- 设备/工位页的断线标红、未映射标黄改为 XAML `DataTrigger` + `DynamicResource`，
  不再用 VM 里的画刷快照，换肤后颜色跟着变。

### 文档

- AGENTS.md 补充设备/工位草稿编辑约定与账号菜单入口矩阵。

## [0.0.9] — 2026-12-03 弹窗关闭钮悬停红 + 账号按钮轻点头

### 修复

- **弹窗关闭按钮悬停是浅蓝**：右上角 × 悬停时被 WPF 默认 Button 模板的系统
  hover chrome 画成浅蓝，宿主配的红色被压在下面看不见。通讯库升级到 **V2.6.4**：
  `TitleBar` 的 —/▢/× 三钮自带最小 `ControlTemplate`，悬停色只由 `Background`
  决定。浅色/深色主题下均为红底白 ×（`Brush.Fresh.CloseHoverBg`）。
- README 版本徽章从 0.0.2 更正为当前版本。

### 修改

- **账号（登录）按钮动效重做**：`ClickMotion` 由 `Wobble`（左右摇摆）改为
  库新增的 `Nod`（垂直轻点头，2.2px 下沉回弹，0.36s）。保留悬停柔光、图标放大、
  按压缩放与点击涟漪；常规入口不再像"抖动"。

### 依赖

- `ThirdParty/Kaleidoscope` 子模块升级：V2.6.3 → V2.6.4。

## [0.0.8] — 2026-12-03 输入框聚焦双框修复

### 修复

- **输入框聚焦重影**：登录框密码框聚焦时出现内外两层紫框。原因是各输入控件模板
  已在 `IsFocused` 时把边框换主色，而 Style 又统一挂了 `AppFocusVisual`
  （`Margin="-3"` 的半透明主色外圈描边），两层叠在一起就像重影。
  `AppTextBox` / `AppPasswordBox` / `DatePicker` / `AppComboBox` 改为
  `FocusVisualStyle="{x:Null}"`，聚焦只用模板边框表达。
- **ComboBox 键盘焦点**：去掉外圈后模板原本只有 hover 变边框，补
  `IsKeyboardFocusWithin` 触发器，键盘 Tab 过去仍能看出焦点。
- **激活弹窗设备码框**：只读框也去掉焦点框（外层 Border 才是它的视觉容器）。

## [0.0.7] — 2026-12-03 激活弹窗精简 + 删除使用帮助页

### 修改

- **软件激活弹窗瘦身**：删掉「30 天内恒定」「换主板会变码」「授权记录随系统盘备份」
  「回车直接登录」等解释性段落，只留状态卡、设备码、激活码、提示条、两个按钮；
  窗口从 700×700 收到 620×580，提示条无内容时整条不占位。
- **提示文案缩短**：成功/失败/复制/粘贴等就地提示去掉括号补充与重复说明，
  保留结论和下一步动作。

### 删除

- **删除「使用帮助」页**：齿轮菜单「其他 › 使用帮助」入口、`HelpView` / `HelpViewModel`、
  页面枚举与 `DataTemplate`、`F1` 快捷键一并移除（帮助页内容与操作手册重复，
  现场更依赖纸质 SOP 与培训）。
- 齿轮菜单去掉「其他」分组标题，仅剩「系统」分组（授权 / MES / 日志数据 / 关于）。

## [0.0.6] — 2026-12-03 工位映射表格内联编辑（仅 dev 可编辑）

实机反馈：改一个天线要先点「编辑映射」开弹窗、选设备选天线再填工位号，
48 个口逐个配要开 48 次弹窗，太繁琐。

### 修改

- **单元格直接编辑**：工位号 / 工位名称列改成常驻输入框——平时透明无边框
  （看起来还是表格），鼠标移上去显示淡边框，点一下就能改，聚焦时主色边框。
  回车或失焦校验并落盘，Esc 撤销；回车后焦点自动跳到下一行同一列，
  连续录 48 个口不用碰鼠标。
- **工位号点一下全选**：4 位定长输入，避免光标落在末尾时再输入被 `MaxLength`
  挡住，看起来像"点不动"。
- **非法输入不弹窗**：工位号必须 4 位数字，清空 = 取消映射；非法值保留在框内、
  标橙框、错误写在 ToolTip 里，不打断连续录入。
- **未映射行可读性**：工位号列显示 `—`、名称列显示「未映射」、整行淡橙底，
  顶部摘要同步显示「已映射 X / Y」与「存在未映射天线」。
- **编辑权限收拢到 dev**：设置菜单入口、主页工位卡片链接、页面跳转、
  VM 提交四处拦截，非 dev 账号看不到也改不了工位映射。
- **删除「编辑映射」弹窗**（`MappingEditorDialog`）：页面已覆盖全部 48 个
  天线口，弹窗没有存在必要。
- **每个单元格带行标识无障碍名**（"设备一 天线 0 工位号"）：原先 96 个输入框
  的无障碍名全是同一句 ToolTip，自动化工具无法唯一定位、读屏也只能听到一串
  重复文本。

### 修复

- **空态与内容区叠在一起**：`InverseBool` 转换器返回 `bool`，直接绑
  `Visibility` 类型不匹配、绑定静默失败并回落默认值 `Visible`，导致无设备时
  表格和空态提示同时显示。映射页与设备页都改为独立的
  `HasGroups` / `HasReaders` 布尔属性。
- **补齐天线口按 0~7 逐个查**：原实现按配置里的天线总数补，`Index` 不连续
  （旧配置迁移过来）时会重复补同一个口号、漏掉别的口。

## [0.0.5] — 2026-12-03 账号中心弹窗紧凑化

实机反馈：账号中心弹窗定高 520×712，字段空隙大、下方一大片空白，信息密度低。

### 修改

- **高度随内容自适应**：窗口改 470 宽、`SizeToContent="Height"`，普通账号
  490 高、dev 549 高，不再为"用户管理"这一块固定留出空白。
- **账号卡收紧**：头像 44→34、内边距 16,14→13,11、角色胶囊 24→22，
  整卡高度约 72→58；账号名 16.5→15。
- **改密区压紧**：标题与"新密码至少 6 位"并排一行，删掉三行长说明；
  输入框 40→36、标签 12.5→12、字段间距 10→9。
- **状态提示与「保存新密码」同排**：提示占左、按钮靠右，省掉一整行，
  提示出现时也不再顶动按钮。
- **用户管理（仅 dev）改一行**：左侧标题 + 说明两行，右侧入口按钮，
  替代原来的"标题 + 说明 + 按钮"三行竖排。
- **底栏收紧**：内边距 24,14→22,10，退出/关闭按钮高度 34→32。

## [0.0.4] — 2026-12-03 主题切换即时响应 + 账号权限分级配色

实机反馈：点顶栏主题开关后，页面要等一下才变色，像卡了一下；账号登录后
人物按钮和账号名统一是品牌紫，看不出当前是什么权限。

### 修复

- **主题切换在点击瞬间生效**：`KxThemeSwitchButton` 浅→深原来等到动画
  "满月"（0.28s 后）才换字典，用户感知是"点了没反应、过一会儿才卡一下"。
  现在两个方向都在点击第一拍换肤，月亮→太阳的动画继续在新主题上播放。
- **换肤路径不再做同步磁盘 IO**：主题写回 `appsettings.json` 改到后台线程
  （JSON 序列化 + 临时文件替换 + 日志 flush 首次实测约 50ms，正好压在换肤那一拍）。
- **去掉换肤时无关的设置页刷新**：`ApplyTheme` 不再调用 `Settings.RefreshFromHost()`，
  它只和主题无关地刷新 MES/日志/许可证（含读文件/验签），平白占用换肤帧。

### 新增

- **账号权限分级配色**（符合行业惯例，权限越高越醒目）：
  - 普通账号：中性灰（最低调）
  - 管理员：蓝色（管理身份）
  - 最高权限（dev）：橙色（高危权限，与"断线红/在线绿"状态色区分）
  顶栏人物图标与账号名同色，不再统一品牌紫；账号中心/用户管理的角色胶囊
  同步为同一口径（新增 `InfoBrush` / `InfoDimBrush` 与 `ChipPresenter` 的
  `Info` 语义分支）。

## [0.0.3] — 2026-12-03 弹窗阴影重调（去硬裁、柔和浮层）

原来每个弹窗的投影都把模糊半径和偏移调得过大，超出了库给阴影预留的 14px
画布，被窗口矩形硬裁成"上边没影、下边一条直边灰带"；浅色主题下白卡片与
白背景之间只剩这道灰带，观感很怪。

### 修复

- **阴影参数回到 14px 画布能装下的范围**：`Fx.WinShadow` 从
  Blur 44/36、偏移 12/14 改为 **Blur 16、偏移 2**；浅色 `#2D3855` 22%，
  深色黑色 55%。四周都有均匀过渡、底部只略重，阴影尾部在窗口边缘自然收敛，
  不再出现硬切边。
- **深色主题保持轻层次**：黑色投影叠在 `#0E0E1A` 背景上本就显不出来，本次不靠
  加大模糊硬凑；弹窗轮廓仍由 1px 边框承担（记录为已知限制）。

### 记录

- **不要为"更柔的阴影"加大 `KxShellDefaults.ShadowMargin`**：留白是从窗口内容区
  让出来的，实测调到 18px 时「关于软件」弹窗内容溢出、出现竖向滚动条。
  阴影参数必须活在 14px 内，详见 `AGENTS.md` 已知 UI 坑位表。

## [0.0.2] — 2026-12-03 调试助手（通讯体检 + 报文抓包合一，仅开发者）

把原来只能"看报文"的通讯诊断页升级成现场排障用的调试助手：上半部分是一键体检，
下半部分保留实时报文流。入口只对 `dev` 账号显示。

### 新增

- **调试助手（原「通讯诊断」页）**：`dev` 登录后，齿轮菜单 › 调试助手进入。
  - **6 步引导式体检**：①配置核对（启用 / IP / 端口 / 天线映射）②本机网段
    （枚举网卡 + 掩码算同网段）③Ping ④TCP 4001 ⑤读固件版本 `0x72`
    ⑥读工作天线 `0x75`。步骤按"从便宜到贵"排序，前一步能定位的问题不必等超时。
  - 每步都给**结论 + 具体动作 + 原始报文**：例如网段不对时直接给出"把网卡改成
    10.63.11.100、掩码 255.255.255.0"，而不是"请检查网络"。
  - **结论条只给一句人话 + 一个下一步**；失败步骤自动跳过后续协议检测并说明原因。
  - **复制报告**一键把 6 步结论、建议和十六进制报文写入剪贴板，现场可直接发厂家。
  - 面板可收起，把高度让给抓包；检测期间锁定目标输入，避免"测到一半换了 IP"。
  - 每次进入本页都刷新设备下拉：现场常是"先在「设备与通讯」改 IP，再来检测"，
    不刷新会拿着旧地址测，白白折腾。
- **独立探针 `Infrastructure/Tcp/ReaderProbe.cs`**：自带 TCP 连接与分帧，
  **不共享生产采集链路**（`ReaderClient` / `ReaderFrameParser`）的任何状态，
  避免口径本身有问题时把设备正常回包误判成异常。
  - **双口径自动判定**：同时尝试 `总长 = LEN + 2`（标准 R2000）与
    `总长 = LEN + 1`（项目现有口径），两者的两补数校验都验，哪个自洽就报告哪个。
    这一步把"到底谁对"从争论变成现场证据，体检报告里会写明命中的口径。
  - 所有失败（连接超时、无回包、校验不匹配、异常）都转成结果对象，不向上抛异常；
    探测在 `Task.Run` 里跑，进度用 `IProgress<T>` 回主线程，界面不假死。

### 变更

- **页面更名与权限**：「通讯诊断」→「调试助手」，菜单项对非 `dev` 隐藏；
  `MainViewModel.SelectedPage` 与总览页断线横幅的快捷入口同步拦截/隐藏，
  退出登录时若停在调试助手自动退回总览，杜绝"藏了入口还能进"的假权限。
- **报文流压缩为一行小徽章**：发送 / 接收 / 校验失败 / 平均耗时改为标题栏内联数字，
  腾出的高度给体检卡；抓包开关、设备与方向筛选、只显示异常、十六进制、清空全部保留。
- 帮助页快捷键列表的「通讯诊断 Ctrl+5」改为「调试助手 Ctrl+5」且仅 `dev` 可见；
  MES 重发相关说明改为"联系管理员用开发者账号打开调试助手"。

### 说明

- 本机没有接 RFID 设备，协议口径（`LEN+2` / `LEN+1`、校验算法）**尚未经过真机验证**，
  需到现场用调试助手取证；本次不动生产采集链路的 `ReaderFrame` / `ReaderPoller`。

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
