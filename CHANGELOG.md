# 变更日志

本文件记录 RFID 产线数据采集上位机（RFIDPostPro）的版本演进。
格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)。

> 版本号规则见 `AGENTS.md`「版本号规则」：默认只递增补丁位 `0.0.x`，
> 只有用户明确指示才动 minor / major。

## [1.0.17] — 2026-12-31 「关于软件」精简 + 按 Alt 不再出现系统虚线焦点框

### 变更

- **「关于软件」删除四行摘要**：移除研发厂商 / 应用产线 / 接入设备 / 接入工位四行及其上方分隔线；
  同步删掉 `MainViewModel` 的 `LineNameText` / `DeviceSummaryText` / `StationSummaryText` 属性与
  `RefreshBranding` 赋值（保留版权行用的 `CompanyName` 与 `AppTitle`）。弹窗由写死 `Height="456"` 改为
  `Width="560" SizeToContent="Height" MinHeight="300" MaxHeight="620"`，实机约 329px 高，无滚动条。
- **按 Alt 不再出现系统黑色虚线焦点框**：根因是 WPF 把单独的 Alt 当「显示键盘线索」切换信号——即使
  本程序没有菜单栏，焦点落在窗口/空白时也会画一圈系统虚线焦点框且一直不消失；在 `HwndSource` 钩子里
  吞 `WM_SYSKEYDOWN/WM_SYSKEYUP(VK_MENU)` 无效（WPF 键盘输入走 `InputManager`）。改为 `App.OnStartup`
  订阅 `InputManager.Current.PreProcessInput`：`Key == Key.System` 且 `SystemKey` 为 `LeftAlt/RightAlt`
  时设 `ke.Handled = true`（**只设 Handled，不 `e.Cancel()`**——取消整条输入会让 WPF 内部 Alt 修饰键
  状态收不到抬起而残留，紧接着第一次 Tab 被当成 Alt+Tab 不生效）。Tab 键盘导航的 `AppFocusVisual`
  紫色圆角焦点框保留；Alt+F4 / Alt+Tab 等组合键的 `SystemKey` 是目标键码，不受影响。
- 版本号 1.0.16 → 1.0.17（`csproj`、`MainViewModel` 三处兜底、`README.md` 徽章、`AGENTS.md`、`Docs/00_项目总纲.md`）。
- `_keys.json` 1829 → 1822 键（删 7 个过期键），7 个语言包同步 prune，并清理 `tools/i18n/{ug,bo}_part*.py`
  词库里的旧键；设计稿 `Docs/ui_design_mockups_v2.html` 关于弹窗同步删四行。
- **验证**：`RFIDPostPro.App` 构建 0 error（仅既有 `System.IO.Ports` 警告）；`tests\RFIDPostPro.Tests` 全通过；
  `verify_packs.py` 七包全 PASS；真机截图目检关于弹窗新布局（560×329，版本 v1.0.17）、主窗/弹窗按 Alt
  无黑虚线、按 Tab 显示紫色圆角焦点框、Alt+F4 可关弹窗。

## [1.0.16] — 2026-12-31 登录弹窗历史账号下拉圆角修复（改用库 KxShadowPopup + KxShadowCard）；库 WPF 线 V2.11.20

### 变更

- **背景（现场反馈）**：登录弹窗历史账号下拉卡片四角被切成直角、下沿露灰边，换深浅主题后还出现偏移。
- **根因**：`LoginDialog.xaml` 旧 `HistoryPopup` 手写 `Popup` + `Border`（`CornerRadius=13` 直接挂
  `Effect="{DynamicResource Fx.DialogShadow}"`）。Popup 是独立 HWND，窗口矩形只包住卡片本体、
  没有给投影留白，`DropShadowEffect`（浅 Blur 36/Depth 12、深 44/14）被矩形硬裁；Effect 还会把正文位图化。
  这是"没有复用库控件"的问题，不是 `DropShadowEffect` 参数本身。
- **库优化（`ThirdParty/Kaleidoscope` WPF 线 `2.11.19 → 2.11.20`）**：
  - 新增 `KxShadowPopup : Popup`（`WPF/Views/KxShadowPopup.cs`）：Child 为 `KxShadowCard` 时自动按
    `EffectiveShadowMargin` 补偿 `HorizontalOffset=-margin.Left`、`VerticalOffset=Gap-margin.Top`
    （默认 `Placement=Bottom` 左对齐、`Gap=4`），监听 `Child` 变化与留白 DP 变化、`Opened` 时重算；
    Child 非 `KxShadowCard` 时不碰宿主自设偏移。留白随主题 36↔44 自动跟随，宿主不再手算 `-margin`。
  - `KxShadowCard` 模板 `PART_Card` 挂 `views:KxRoundedClip.ContentClip="True"`：自动给内容挂内缘圆角裁剪，
    子元素的方角背景不再盖掉卡片圆角。
  - `KxSelectBox` 模板 `PART_Popup` 改用 `KxShadowPopup`（`Gap=4`），删除控件内手抄的留白偏移补偿字段/方法
    （`PopupGap` / `_popup` / 留白监听等），只保留下拉最小宽同步。
  - 库文档/索引同步：`overrides.json` 补 `KxShadowPopup` 条目并更新 `KxShadowCard` 意图；
    `AGENT_UI_GUIDE.md`、`WPF/README.md` 示例改用 `KxShadowPopup`。
- **宿主（`LoginDialog.xaml(.cs)`）**：`HistoryPopup` 改用 `ui:KxShadowPopup`（`Gap=4`）+ `ui:KxShadowCard`；
  删除 `HistoryPopupGap` / `UpdateHistoryPopupOffset` / `OnHistoryPopupOpened` 等手算偏移代码（偏移归控件管）。
- **harness（`tools/UiShot/Program.cs`）**：`--login-live` / `--login-live-dark` 目检期间临时 `StaysOpen=true`，
  避免截图切换窗口使弹窗失活、Popup 立刻收起导致深色目检拍不到下拉。
- **版本号** 1.0.15 → 1.0.16（`RFIDPostPro.App.csproj`、`MainViewModel` 兜底字符串、`README.md` 徽章同步）；库版本 2.11.19 → 2.11.20。

### 已验证

- 构建：`dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 与 `tools\UiShot\UiShot.csproj` 均 0 error（仅既有警告）。
- 真机目检：`tools\UiShot --login-live`（浅色）/ `--login-live-dark`（深色）整屏截图：下拉卡片四角圆润、投影完整、
  左缘对齐账号框、顶边 4px 间距；`--live-diag` 展开调试助手设备筛选下拉（`KxSelectBox` 模板改 `KxShadowPopup` 后）：
  偏移 / 宽度 / 圆角正常。
- golden：`tests\RFIDPostPro.Tests` 通过 421 / 失败 0；`verify_packs.py` 七包全 PASS（1829 键）；
  `kx_ui_audit.py src --strict` PASS（库 2.11.20，0 命中）；`kx_ui_index.py --build` / `--check` 通过（类 68，别名覆盖 68/68）。

## [1.0.15] — 2026-12-31 登录弹窗记住密码（DPAPI）+ 登录会话 10 分钟过期自动登出 + 账号变更联动清理

### 变更

- **记住密码（`LoginHistoryStore.cs` / `LoginDialog.xaml(.cs)` / `LoginViewModel.cs`）**：
  - 登录弹窗新增「记住密码」开关（复用 `AppSwitch` 样式）；登录成功时若勾选，按账号用 Windows DPAPI
    （`ProtectedData.Protect` + `DataProtectionScope.CurrentUser`）加密存到 `data\remembered_<账号小写>.dat`
    （明文内容 `user + "\n" + password`，UTF-8）；写盘/加密失败静默处理，不阻断登录。
  - 下次打开弹窗：默认回填上次账号；该账号有记住密码则回填密码框并勾选；切换账号（手输/下拉）同步
    回填或清空密码并同步勾选（`LoginViewModel.PasswordPrefillRequested` 事件把密码交给 code-behind，不进 VM 字段）。
    文件缺失/损坏/解密失败/文件内账号不一致一律按未记住处理。
  - 登录成功才保存或清除：勾选→保存当前非 dev 账号密码；未勾选→清除该账号记住密码。
- **dev 完全不记住**：账号名忽略大小写等于 `dev` 或角色为 `UserRole.Developer` 的账号不进登录历史、
  不写 `LastUserName`、不保存密码；构造时 `ClearDevResidue()` 清历史/密码残留，非 dev 登录成功也会再清一次；
  `SavePassword("dev", …)` 拒绝保存并顺手删残留文件。
- **登录会话固定 10 分钟过期（`MainViewModel.cs`）**：`LoginSessionTimeout = TimeSpan.FromMinutes(10)`，
  非滑动窗口；仅在登录/切换账号成功（`SetCurrentUser`）时重置 `_loginAtUtc`，`Logout` 时清除。
  `OnSecondTick()` 每秒调用 `CheckLoginSessionExpiry()`，位置在 `RefreshFoot()` 之后、授权巡检
  `if (DateTime.UtcNow < _nextLicenseRefreshAt) return;` 之前（避免被早退跳过）；过期调用
  `SetCurrentUser(null)` 并写运行日志 `Loc.F("登录会话已超时（10 分钟），已自动退出登录：{0}", name)`
  （走 `_host.Logger?.Write`，落盘与实时日志同一通道）。
- **改密 / 重置密码 / 删除账号联动**：`ChangePasswordViewModel` 改密成功清当前账号记住密码；
  `UserManagerViewModel` 重置密码清目标账号记住密码、删除账号清目标账号记住密码与登录历史；
  `DialogService` / `MainViewModel` 传入 `LoginHistoryStore`。
- **启动日志**：`AppHost` 登录历史就绪日志新增「已保存密码 N 个」（`CountRememberedPasswords()`）。
- **国际化**：新增 5 键（`记住密码`、开关 ToolTip、会话超时日志、2 条登录历史日志新格式），删除旧 2 键，
  `_keys.json` 共 1829 键，补齐 7 个语言包。
- **版本号** 1.0.14 → 1.0.15（`RFIDPostPro.App.csproj`、`MainViewModel` 兜底字符串、`README.md` 徽章同步）。

### 已验证

- 构建：`dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj --nologo -v q` 0 error（仅既有警告）。
- golden：`tests\RFIDPostPro.Tests` 通过 421 / 失败 0（新增「登录历史与记住密码」28 条断言：
  dev 过滤、去重忽略大小写/最近置顶、`MaxEntries=8`、非法账号名过滤、DPAPI 落盘非明文与回读、
  账号不一致/损坏文件按未记住、`ClearDevResidue`、`CountRememberedPasswords`、`Forget`/`ClearPassword`）。
- 国际化：`build_keys.py` 1829 键 → `verify_packs.py` 七包全 PASS。
- 界面：`tools\UiShot\bin\Debug\net472\UiShot.exe --login-dialog` 离屏校验浅/深两套登录弹窗截图与自动断言
  （初始回填/勾选、切账号清空与回填、勾选/取消勾选登录、dev 不记住）；`--login-live` 真机目检历史下拉
  （admin 在前、operator1 在后）与窗体圆角/阴影正常。

## [1.0.14] — 2026-12-31 轮询与显示链路提速：环形轮转修相位、轮间停顿按最小周期、设天线无应答容错、异步日志、UI 封送提优先级

### 变更

- **轮询提速与漏读修复（`ReaderPoller.cs`）**：
  - **环形轮转起点真正推进**：`PollAllAntennas` 的 `step` 改为从 0 起（本轮从 `_nextAntenna` 开始），
    整轮跑完把下一轮起点推进一格（`(start + 1) % count`），每轮仍是每口恰好一次。旧实现
    `step` 从 1 起、`_nextAntenna` 每次被设成本轮起点，起点永远不变（固定顺序 `1..7,0`）；
    固定顺序 + 流水线固定节拍会共振，让某些工位总落在「刚错过」的相位上。现在各口在不同轮里
    落在顺序的不同位置，等待分布更均匀。
  - **轮询间隔改为「最小轮询周期」**：一轮耗时已超过 `PollIntervalMs` 时不再额外 `Thread.Sleep`：
    旧实现每轮无条件睡 200ms，8 口一圈 1.3s+ 还要再等 200ms（约 13% 周期浪费，直接拉长
    「放下标签→读到」的等待）。只有整圈比配置间隔还快（如多口停用）才补足余量。
  - **设天线无应答容错**：设天线命令无应答（非被设备拒绝）时，若应答解析规则带帧内天线号
    （`TagReplyFormat.AntennaByte >= 0`，默认 `0`），继续发盘存命令——标签归属以帧内天线号为准，
    不会归错口；避免偶发丢一次设天线回包就整口漏读一轮。设天线被明确拒绝 / 解析规则无天线号
    仍按原逻辑跳过本口；设天线和盘存都无应答时原因合并为「设天线无应答且盘存无应答」。
- **盘存流式回调异常不再静默（`ReaderClient.cs`）**：`TransactMulti` 的 `onFrame` 回调（跑管道 + 记录 +
  写日志 + 推界面）异常原来被 `catch { }` 吞掉，标签静默丢失且无任何日志；现写一条通知
  「处理上传帧异常：{0}」，`校验失败/结构不合法` 之外任何回调异常都有迹可查。
- **日志异步落盘（`DailyFileLogger.cs`）**：调用线程只构造 `LogEntry` → 入队（`BlockingCollection`）
  → 同步触发 `EntryWritten`（实时日志界面照旧）；落盘与 `AutoFlush` 交给后台写线程按入队顺序处理，
  `Dispose` 排干队列（最多等 5 秒）再关流。旧版在调用线程同步 `WriteLine + AutoFlush`，而「读到标签」
  写日志在 `TransactMulti` 的 `lock(_io)` 内、又排在推界面之前，磁盘慢或杀软扫描会直接加到
  「感应 → 显示」延时上并拖慢同一台设备的后续收发。
- **UI 封送提优先级（`ViewModelBase.UiInvoke`）**：后台线程事件封送从 `DispatcherPriority.Background`
  提到 `DataBind`（高于 Render、低于 Normal）：后台记录/回包在下一帧渲染前更新绑定，界面繁忙时不再被
  渲染/输入反复插队；正常空闲时仍在同一拍执行。
- **记录事件逐个订阅者隔离（`AppHost.RaiseRecordEvent`）**：多播委托逐项 try/catch，某个界面订阅者
  抛异常不再阻断其它订阅者（否则会出现某块界面漏刷、其它界面正常，误判成「读不到」）。
- **国际化**：新增 2 键 `处理上传帧异常：{0}`、`设天线无应答且盘存无应答：{0}`，补齐 7 个语言包；
  `_keys.json` 同步补收 v1.0.13 的感应/耗时模板键，共 1826 键。
- **版本号** 1.0.13 → 1.0.14（`RFIDPostPro.App.csproj`、`MainViewModel` 页脚兜底字符串、`README.md` 徽章同步）。

### 已验证

- 构建：`dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj --nologo -v q` 0 error（仅既有警告）。
- golden：`tests\RFIDPostPro.Tests` 通过 393 / 失败 0（新增：异步日志 Dispose 后行数与顺序完整、
  设天线无应答仍继续盘存并交付标签）。
- 国际化：`build_keys.py` 1826 键 → `verify_packs.py` 七包全 PASS → `build_keys.py --check` 一致。
- 说明：现场「某些工位读不到」除轮询周期/相位外，还可能是载体在工位停留短于一圈（1.3s+）、单口盘存
  等处延迟；可用诊断页报文流看每口「设天线 → 标签帧/结束帧」耗时，并评估把 `InventoryMode` 改
  `FastRoundRobin`（需设备支持）。同一载体同一工位 120 秒内重复经过按去重窗不生成新记录（正常业务）。

## [1.0.13] — 2026-12-31 排查「识别载体号有延时」：读到标签日志附带天线感应时刻与耗时 + TCP 禁 Nagle

### 变更

- **「读到标签」运行日志附带天线感应时刻与耗时**（`OperationLog.cs` / `TagPipeline.cs` / `ReadRecord.cs`）：
  - `ReadRecord` 新增仅内存字段 `ObservedAt`（`DateTime?`）：进站记录取应答帧被接收并分帧的时刻
    `ReaderFrame.ReceivedAt`（`ReaderClient.HandleFrame` 打的 `DateTime.Now`）；离开记录（超时扫描补出）
    与没有帧的合成记录保持 `null`。不落 SQLite、不进 CSV 导出、不进待上报队列。
  - `OperationLog.FormatTagRead` 在 `ObservedAt` 有值时输出
    `【读到标签】：X0028 @ 4106_1（设备一/天线3）｜天线感应 14:03:22.118，耗时 27 ms`
    （耗时 = `ReadAt − ObservedAt`，时钟回拨夹到 0；行首时间戳就是生成记录时刻，两者一减即可核对）；闸门关闭时
    仍在末尾追加「未上报：上报闸门关闭」。无感应时刻时走原模板不附加信息。
  - 只在去重通过、生成记录时写这一行，重复读到的同一标签不写日志，避免刷屏；丢弃/去重/未映射路径不写。
  - 新模板已入 `_keys.json`（1824 键）并补齐 7 个语言包（en-US / zh-TW / ja-JP / ru-RU / th-TH / ug-CN / bo-CN）。
- **TCP 链路禁 Nagle**（`ByteLink.cs`：`TcpClientLink.Open` 与 `TcpServerLink.AcceptLoop` 补 `NoDelay = true`）：
  读写器是「发一帧命令 → 等一帧应答」的小包往返，Nagle + 延迟 ACK 可能让每笔事务凭空多出几十毫秒；
  与 `MesProbeRunner` 及库内 TCP 服务保持一致。
- **版本号** 1.0.12 → 1.0.13（`RFIDPostPro.App.csproj`、`MainViewModel` 页脚兜底字符串、`README.md` 徽章同步）。

### 已验证

- 构建：`dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj --nologo -v q` 0 error（仅既有警告）。
- golden：`tests\RFIDPostPro.Tests` 通过 389 / 失败 0（新增读到标签含感应时刻+耗时、闸门关闭组合、时钟回拨夹 0、
  进站记录注入 `ReceivedAt`、无帧/无时刻为 null 等断言）。
- 国际化：`build_keys.py` 1824 键 → `verify_packs.py` 七包全 PASS → `build_keys.py --check` 一致。
- 说明：现场「延时」口径（感应→界面显示还是记录→MES 回复）与根因尚未由真实标签日志确证，
  本轮先补齐可观测性并把明确的 TCP NoDelay 疑点修掉；日志行里「感应时刻 + 耗时 + 行首时间戳」可直接定位延时落在哪一段。

## [1.0.12] — 2026-12-31 主题切换揭示过渡再优化：旧图 PrintWindow 捕获 + 快照缓冲复用 + 主题字典缓存

### 变更

- **升级子模块 `Kaleidoscope.UI` WPF 线 V2.11.18 → V2.11.19**（`KxThemeRevealTransition`）：
  - 快照捕获拆出 `KxThemeRevealTransition.Capture.cs`，统一 `SnapshotData`（`Pixels/PixelWidth/PixelHeight/DpiX/DpiY`）；
  - 旧主题快照优先 `PrintWindow(PW_RENDERFULLCONTENT=2)` 直抓窗口合成表面（1800×1030@125% 实测
    12.9~25ms，原 RTB 40~54ms，点击启动延迟省 20~30ms）；窗口矩形与 host 物理尺寸/位置一致且根圆角
    可确定（`source.Clip` 的 `RectangleGeometry` 或 `Border.CornerRadius`）才采用，四角按圆角几何
    4×4 超采样重建 alpha（alpha=0 清 RGB），不满足/失败/异常一律回退 RTB；新图换肤后窗口表面未重呈递，
    继续走同步 RTB；
  - 旧/新快照各复用一块静态像素缓冲（尺寸不变零分配，避免每次换肤分配 2×~7.4MB 大对象堆数组），
    `StartReveal` 直接复用 `SnapshotData.Pixels`；
  - 删除临时计时 trace（`_RevealTrace.cs` 与所有打点）；揭示 560ms / 按钮形变 0.64s / 双 stage 权重混合 /
    收尾驻留 120ms / 原生失败降级路径均不变。
- **宿主 `ThemeService` 缓存深浅主题/外壳字典**（`Services/ThemeService.cs`）：
  `_darkDict` / `_lightDict` / `_shellDarkDict` / `_shellLightDict` 按需加载一次后复用（`GetCachedDictionary`），
  消除每次换肤在同步关键路径上重新 `new ResourceDictionary` + 解析 XAML 的开销（实测约 0.9~4.5ms）；
  字典替换语义（`MergedDictionaries[0]` 与 `DialogShell` 的替换位置）不变。
- **版本号** 1.0.11 → 1.0.12（`RFIDPostPro.App.csproj`、`MainViewModel` 页脚兜底字符串同步）。

### 已验证

- 构建：`dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj --nologo -v q` 0 error（仅既有警告）；
  00_ExeBuild\RFIDPostPro.exe 为 1.0.12。
- 临时探针（`tools\_RevealProbe`，已删除）7 轮浅↔深（1800×1030 @125% DPI，1920×1080@60Hz）：
  - 同步链耗时 85~125ms：旧图 PrintWindow 16~25ms / `applyCore` 5~7ms / `UpdateLayout` 16~18ms /
    新图 RTB 40~42ms / `StartReveal` 7~8ms；
  - 动画阶段（t < 780ms）帧间隔中位 16.1~16.3ms、p90 17.6~18.5ms（V2.11.18 p90 21~31ms），
    绝大多数帧 15~18ms；t≈790~830ms 的一次 31~46ms 尖刺为收尾恢复主窗可见后 WPF 首次整窗呈递
    （此画面已是覆盖窗新主题终态，无视觉变化）；
  - 已排除方案：ScreenBitBlt（受前台遮挡）、VisualBrush RTB（83~88ms）、PrintWindow(0/1) 内容不正确、
    换肤后 PrintWindow 拿不到新图。
- 真机双向切换目检（浅→深、深→浅）通过：四角圆角正确、按钮太阳/月亮态正常、收尾无旧浅色圆盘/残影。
- `kx_ui_index.py --build/--check` PASS、`kx_ui_audit.py src --strict` PASS（0 命中）。

## [1.0.11] — 2026-12-31 主题揭示过渡修浅→深收尾浅色圆盘 + 同步阻塞/收尾驻留优化

### 变更

- **升级子模块 `Kaleidoscope.UI` WPF 线 V2.11.17 → V2.11.18**（`KxThemeRevealTransition`；
  宿主 `ThemeService.Apply` 调用链不变，仍走 `TryPlayForApplication(() => ApplyCore(dark), ResolveRevealAccentColor, converge: dark)`）：
  - 修复浅→深（收缩）收尾按钮区残留一整块旧浅色圆盘：按钮投影改为新旧两套 stage
    （旧：旧快照底色 + 旧前景色；新：新快照底色 + 新前景色），按揭示遮罩权重逐像素混合；
    `BeginFinish` 与收尾驻留强制使用新主题 stage（`RenderButtonNewOnly`），不再按收缩终态半径重涂旧 stage；
  - 收尾驻留 `FinishTailMs` 300ms → 120ms，仅在真实按钮形变 DP 仍在变化时才重渲镜像并局部提交
    （形变走完即零工作）；`UpdateRingCore` 环带完全在窗口外时早退；
  - 性能：`SampleButtonFill` 由 8 次单像素 `CopyPixels` 改为一次矩形 `CopyPixels`；
    换肤后拍新快照前的 `UpdateLayout()` 保留（`DynamicResource` 延迟求值，删掉会让新快照仍为旧主题、
    整段揭示只播旧图、结束才瞬间变色，实测修复后恢复过渡可见）；
  - 降级路径 `WpfRevealSession` 按钮投影同步改为新旧双层 stage（旧层按半径线性淡出）。
  - 揭示 560ms 与按钮形变 0.64s 的节奏、两方向互为倒放的口径不变。

### 已验证

- 构建：`dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj --nologo -v q` 0 error（仅既有警告）；
  `kx_ui_index.py --build/--check` PASS（类 67｜样式键 172｜别名覆盖 67/67）；
  `kx_ui_audit.py src --strict` PASS（0 命中）。
- 真机耗时（1800×1030 物理快照 @125% DPI，临时打点测量后已删除）：
  - 浅→深同步阻塞约 `136ms`（含必要的 `UpdateLayout` ~23ms）；深→浅 `97.4ms`；
  - 回归修复：曾试删 `UpdateLayout()` 导致新快照仍拍到旧主题（old/new 中心像素同为 `#12203A`），
    真机抓帧全程旧色、结束瞬间直接变深色；恢复后新旧快照各异，真机抓帧可见收缩过渡帧；
  - 动画期每帧合成 work 中位：环带 0.8ms / 按钮 stage 0.4ms / `Present` 0.8ms；帧间隔中位 16.0ms；
  - 收尾驻留实测约 126~133ms，按钮形变走完后驻留期 work 恒 0.0ms。
- 真机逐帧抓帧（浅→深，按钮区 32×32 每 16ms 抓帧）：浅色阶段按钮底色正常，进入深色后统一变为
  `(10,10,19)` 并渐变至悬停深色 `(32,28,51)`，无旧浅色圆盘残留。
- `tools\UiShot` 全页离屏渲染正常，`Docs/images/desktop/*.png` 已重生成。

## [1.0.10] — 2026-12-30 主题按钮深→浅改版：光芒向外扩散缩短 + 太阳圆同步放大成满月

### 变更

- **改版主题按钮深→浅（太阳→月亮）形变动画**（子模块 `Kaleidoscope.UI` WPF 线 V2.11.13 → V2.11.14，
  `WPF/Views/SunMoonGlyph.cs` / `KxThemeSwitchButton.cs` / `KxThemeRevealTransition.cs` / `Themes/Generic.xaml`）：
  - 用户口径：光芒不再往回收，改为向外发射；太阳圆同时放大，光芒外扩时越来越短、圆越来越大，
    圆达到满月大小时光芒刚好短到消失，随后圆再变为月牙。
  - `SunMoonGlyph.OnRender` 删除旧 `RaySwell` 中段外冲包络：`RayProgress` 改「光芒外扩进度」，
    `spread = 1 - rays`，内端 `inner = (9 + 4*spread)*scale`、外端 `outer = (11 + 2*spread)*scale`
    （`progress=1` 严格 r9~r11 静态太阳不变；`progress→0` 内端 r9→r13、外端 r11→r13，长度 2→0 线性缩短，
    在 `RayFadeRadius = 13` 归零不画）。
  - `PlayToMoonAsync`（深→浅）改两段：① `RayProgress 1→0` 与 `Radius 4→9` 同段并行 0.46s
    （同用 `SineEase InOut`，圆到满月 R9 时 RayProgress 同步归零、光芒刚好消失）→
    ② `Phase 0→1` 0.46~0.64s 0.18s `SineEase InOut`。
  - `PlayToSunAsync`（浅→深）为严格时间倒放：① `Phase 1→0` 0.00~0.18s →
    ② `Radius 9→4` 与 `RayProgress 0→1` 同段并行 0.18~0.64s（光芒从 r13 由零长出并向内聚拢恢复 r9~r11）。
  - `SwitchDurationSeconds = RaySegmentSeconds(0.46) + ShapeSegmentSeconds(0.18) = 0.64`（原 0.82s）。
  - `KxThemeRevealTransition`（揭示仍 560ms）与 `KxThemeSwitchButton` 注释同步为按钮总形变 0.64s / 连续形变；
    `Themes/Generic.xaml` 注释同步；库版本 2.11.14。

### 已验证

- 构建：`Kaleidoscope.UI`（net472）/ `RFIDPostPro.App` / `UiShot` 均 0 error；
  `kx_ui_index.py --build`、`--check` 退出码 0（类 67｜样式键 172｜别名覆盖 67/67）；
  `kx_ui_audit.py src --strict` PASS（0 命中，退出码 0）。
- 真机逐帧目检（`00_ExeBuild\RFIDPostPro.exe`，2560×1440，BitBlt 92×66 小区域约 7ms/帧连续抓帧、放大 4× 抽帧）：
  - 深→浅：太阳 R4 + 8 条光芒 → 光芒向外扩散并越来越短、太阳圆同步放大（同一 `SineEase InOut`）→
    约 0.46s 圆到满月 R9、光芒在 r13 缩尽消失（不提前消失）→ 0.46~0.64s 满月变月牙，之后稳定；
    全程线描无填充，静态太阳/月亮外观不变。
  - 浅→深：0~0.18s 月牙→满月 → 0.18~0.64s 圆 R9→R4 + 光芒从 r13 由零长出并向内聚拢恢复 r9~r11
    （严格时间倒放）；揭示覆盖层（560ms）结束后按钮继续完成剩余形变，衔接无跳变。
  - `Ui.Theme` 回写：点击后 `00_ExeBuild\appsettings.json` 的 `Ui.Theme` 正确写为 `light`
    （验收后保持 `light`，测试进程已关闭）。

## [1.0.9] — 2026-12-30 主题按钮太阳光芒动画加长：光芒段 0.18s → 0.46s + 中段外冲包络，收起/发散清晰可见

### 变更

- **优化主题按钮太阳光芒收起/发散动画**（子模块 `Kaleidoscope.UI` WPF 线 V2.11.12 → V2.11.13，
  `WPF/Views/SunMoonGlyph.cs` / `KxThemeSwitchButton.cs` / `KxThemeRevealTransition.cs`）：
  - 根因：此前三段各 0.18s（总 0.54s），光芒段与圆/月相段同长，14px 图标上光芒从 0↔r11
    的细线短行程几乎一闪而过，实机反馈收起/发散基本看不到。
  - 光芒段单独加长到 0.46s（`RaySegmentSeconds`），圆/月相段保持 0.18s（`ShapeSegmentSeconds`），
    总时长 0.82s（`SwitchDurationSeconds = 0.18 + 0.18 + 0.46`）：
    - 浅→深（月亮→太阳）：月牙铺平 `Phase 1→0` 0.18s → 满月缩小 `Radius 9→4` 0.18s
      → 发散光芒 `RayProgress 0→1` **0.46s `QuadraticEase EaseOut`**（先甩出再缓缓落位）；
    - 深→浅（太阳→月亮）：收起光芒 `RayProgress 1→0` **0.46s `QuadraticEase EaseIn`**
      （发散的时间倒放，先蓄势后加速收拢）→ 太阳圆放大 `Radius 4→9` 0.18s → 满月切月牙 `Phase 0→1` 0.18s。
  - 光芒绘制（`OnRender`）叠中段外冲包络：`RaySwell = 4.4`，
    `inner = (4 + 5*rays)*scale`，`outer = (4 + 7*rays + RaySwell*sin(π·rays))*scale`；
    `rays=0` 不画、`rays=1` 严格 r9~r11，静态太阳/月亮外观不变；中段外端冲到约 r12.5、
    线长拉长约 1 倍，先外冲再回落。绘制允许中段超出 14×14 图标框（`KxIconButton` 模板与控件
    无 `ClipToBounds`/Clip，26px 按钮内峰值半径约 7.9px < 按钮半径 13px，不会被裁）。
  - 揭示过渡保持 560ms（`DurationMs=560`/`LeadInMs=140` 未动），只负责整窗换色；按钮 0.82s
    在揭示结束后继续完成剩余光芒/月相形变；浅→深收缩方向旧图上方镜像层与真实图标绑定同一组 DP，
    移除覆盖层时形态一致无缝衔接。
- 文档/索引同步：库 `CHANGELOG.md`（V2.11.13）、`WPF/README.md`、`WPF/AGENT_UI_GUIDE.md`、
  `KxThemeSwitchButton.cs`/`KxThemeRevealTransition.cs` 注释、`agent-index` overrides + 重建索引；
  宿主 `AGENTS.md`（版本号与主题坑位行）、`CHANGELOG.md`、`README.md`、`Docs/00_项目总纲.md`。

### 验证

- `dotnet build ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\Kaleidoscope.UI.csproj -f net472`、
  `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj`、`dotnet build tools\UiShot\UiShot.csproj` 0 error。
- 真机 `00_ExeBuild\RFIDPostPro.exe` 鼠标点击顶栏主题按钮抓帧（10~15ms 间隔，裁按钮区 92×66，8× 放大逐帧比对）：
  - 浅→深（收缩）：月牙→满月→太阳圆缩小→光芒在 0.46s 内从圆壳逐条甩出、中段外冲伸展更长、
    再回落到静态太阳（r9~r11），揭示结束后继续完成光芒落位；
  - 深→浅（扩散）：静态太阳 8 条光芒先外冲再逐条收回圆壳→圆放大成满月→切出月牙，三段连续无跳变；
  - 结束后 `00_ExeBuild\appsettings.json` 的 `Ui.Theme` 为 `light`。
- `python ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\tools\kx_ui_index.py --check` PASS（67/67）；
  `python ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\tools\kx_ui_audit.py src --strict` 0 命中 PASS。

## [1.0.8] — 2026-12-30 浅→深收缩揭示修复：旧图上方叠旧底色 + 独立 SunMoonGlyph 图标镜像，按钮三段形变全程可见

### 变更

- **修复浅→深（月亮→太阳）方向按钮三段形变被揭示过渡遮住看不见的问题**（子模块 `Kaleidoscope.UI` WPF 线
  V2.11.11 → V2.11.12，`WPF/Views/KxThemeRevealTransition.cs`）：
  - 根因：V2.11.9 起收缩方向（`converge:true`）旧主题快照完整覆盖整窗（含按钮），按钮形变在后台照常完成但
    屏幕上被旧图整块遮挡，实机表现像“动画没生效”（exe / DLL 实际均为最新）。
  - 修复：换肤成功后、在旧图上方叠一层 `Canvas _buttonStage`（`OverlayZIndex + 2`，高于旧图与柔光）：
    - **底板**：只盖 22px 图标区圆片（`min(w,h) - 4`，即 `KxIconButton` 模板悬停柔光 `Glow` 尺寸），
      保留外侧 26px 按钮描边环不被盖掉、点击瞬间按钮外壳不闪；底色从旧快照按钮内环（半径 `按钮半径 × 0.76`）
      8 方向采样平均（只取 alpha=255 像素）——悬停态=旧浅紫柔光底、非悬停=旧顶栏底色。
    - **图标镜像**：独立 `SunMoonGlyph`（尺寸/描边沿用真实图标，`Stroke` 用换肤前抓到的旧 `Foreground`），
      `Phase` / `Radius` / `RayProgress` 三 DP 单向绑定真实图标，按钮三段形变逐帧同步投影到旧背景上；
      不镜像按钮外壳（避免提前露出新主题深色圆壳）。
  - 踩坑沉淀：① 首版用 `VisualBrush(button)` 镜像整个按钮——换肤后按钮 chrome 立即变新主题配色
    （深色 `RingBrush` 粗边 + 新悬停底/前景），旧浅色背景上出现“白底灰框”，改独立 glyph 保留旧前景色；
    ② `VisualBrush` 的 `ViewboxUnits=Absolute + (0,0,w,h)` 相对 `Visual` 根而非按钮局部，按钮在窗口右上角会取到
    窗口左上空白（镜像全空白），必须用 `RelativeToBoundingBox`——最终方案不再用 VisualBrush。
  - `TryPlayCore` 增 `KxThemeSwitchButton? button` / `Brush? oldForeground` 两参（`TryPlayForApplication` 传
    `FindThemeSwitchButton(target)` 与换肤前 `button?.Foreground`；公开 `TryPlay` 传 `null`）；
    `CleanupCurrent` 移除 `_buttonStage` 并清空引用；采样不到不透明像素 / 找不到 `SunMoonGlyph` / 旧前景色为空
    时返回 `null` 退回仅旧图覆盖的原行为。
- 文档/索引同步：库 `CHANGELOG.md`（V2.11.12）、`WPF/README.md`、`WPF/AGENT_UI_GUIDE.md`、
  `KxThemeSwitchButton.cs` 与 `KxThemeRevealTransition.cs` 注释、`agent-index` overrides + 重建索引；
  宿主 `AGENTS.md`（版本号 v1.0.8、坑位行）、`CHANGELOG.md`、`README.md`（徽章与主题说明）、`Docs/00_项目总纲.md`。

### 验证

- `dotnet build ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\Kaleidoscope.UI.csproj -f net472`、
  `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj`、`dotnet build tools\UiShot\UiShot.csproj` 0 error。
- 真机 `00_ExeBuild\RFIDPostPro.exe` 鼠标点击顶栏主题按钮抓帧（10~15ms 间隔，裁按钮区 92×66）：
  - 浅→深（收缩）：全程旧浅色顶栏背景不变，按钮在旧背景上逐帧完成月牙→满月（R9）→太阳圆（R4）→光芒发散→太阳，
    光晕收束结束后移除覆盖层露出深色新主题按钮；无白底灰框、无提前变深；
  - 深→浅（扩散）：透明孔从按钮轮廓向外涨开，中心露出浅色悬停底 + 月牙，与静态终态一致；
  - 结束后 `00_ExeBuild\appsettings.json` 的 `Ui.Theme` 为 `light`（验证前已切回）。
- `python ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\tools\kx_ui_index.py --check` PASS（67/67）；
  `python ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\tools\kx_ui_audit.py src --strict` 0 命中 PASS。

## [1.0.7] — 2026-12-30 主题按钮太阳↔月亮三段连续形变（SunMoonGlyph 统一图形，全程线描无填充）

### 变更

- **主题切换按钮太阳↔月亮改为三段链式形变**（子模块 `Kaleidoscope.UI` WPF 线 V2.11.10 → V2.11.11，
  `WPF/Views/SunMoonGlyph.cs` 新增 / `MoonPhaseGlyph.cs` 删除 / `WPF/Views/KxThemeSwitchButton.cs` 重写）：
  - 月亮与太阳合一为 `SunMoonGlyph`（24 单位坐标系纯描边图形：`Radius` 4↔9、`Phase` 满月↔月牙、
    `RayProgress` 8 条放射光芒 r9~r11），两个方向三段挂在同一条 0.54s 时间线上
    （`BeginTime` 0 / 0.18 / 0.36s，每段 0.18s `SineEase EaseInOut`，段间无等待空档、无交叉淡入淡出）：
    - 深 → 浅（太阳 → 月亮）：收起光芒 `RayProgress 1→0` → 太阳圆放大到满月 `Radius 4→9` → 满月变月牙 `Phase 0→1`；
    - 浅 → 深（月亮 → 太阳）：月牙变满月 `Phase 1→0` → 满月缩小成太阳圆 `Radius 9→4` → 发散光芒 `RayProgress 0→1`。
  - 月亮全程只描边、无填充（`SunMoonGlyph` 无填充层）；整圆改 4 段三次贝塞尔 `CreateCircle` 画
    （`EllipseGeometry` 在 R4 小半径下略呈八边形），`Radius` 缩放段全程圆滑；静态浅色月牙 / 深色太阳外观不变
    （画廊截图无需重跑）。
  - `KxThemeSwitchButton` 删除旧太阳层 / 月亮层 / `FadeTo` / `ScaleTo`；`_switching` 防连点，
    `finally` 收敛静态图标，外部改 `IsDarkTheme` 不播动画。
- 文档/索引同步：库 `CHANGELOG.md`（V2.11.11）、`WPF/README.md`、`WPF/AGENT_UI_GUIDE.md`、`KxThemeRevealTransition.cs` 注释、
  `agent-index`（`MoonPhaseGlyph` 删卡片 → `SunMoonGlyph` 卡片 + overrides 重建 67/67）；
  宿主 `AGENTS.md`（版本号 v1.0.7、复用矩阵、坑位行、`SunMoonGlyph` 说明）、`CHANGELOG.md`、`README.md`（徽章与主题说明）、
  `Docs/00_项目总纲.md`。

### 验证

- `dotnet build ThirdParty\Kaleidoscope\Kaleidoscope.UI\WPF\Kaleidoscope.UI.csproj -f net472`、`dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj`、`dotnet build tools\UiShot\UiShot.csproj` 0 error。
- 4× 放大逐帧抓图（月亮→太阳 46 帧 / 太阳→月亮 47 帧、约 15ms 间隔、`RenderTargetBitmap` 384 DPI，渲染后读 DP 与帧同步）：
  - 月亮→太阳：`Phase 1→0`（0~180ms）→ `Radius 9→4`（180~360ms）→ `RayProgress 0→1`（360~540ms），三段零重叠，终态 `P0 R4 Y1`；
  - 太阳→月亮：`RayProgress 1→0`（0~180ms）→ `Radius 4→9`（180~360ms）→ `Phase 0→1`（360~540ms），三段零重叠，终态 `P1 R9 Y0`；
  - 目检：静态太阳/月牙正确、月亮全程线描无实心填充、R4 圆环贝塞尔圆滑无棱角、三段首尾相接无空档。
- 实机 `tools\UiShot.exe --live`（v1.0.7）点击顶栏主题按钮两次（浅→深→浅）：深色整窗 + 太阳、浅色整窗 + 线描月牙、无覆盖层残留；
  `00_ExeBuild\appsettings.json` 的 `Ui.Theme` 为 `light`。
- `kx_ui_index.py --check` PASS（67 类｜172 样式键｜67/67）；`kx_ui_audit.py src --strict` 命中 0 PASS；
  版本号 1.0.6 → 1.0.7（csproj / `MainViewModel` 兜底 / README 徽章 / AGENTS / Docs）。

## [1.0.6] — 2026-12-30 主题按钮月相全程线描：去除月亮注墨填充动画

### 变更

- **主题切换按钮月亮去掉填充动画，全程保持线描月牙**（子模块 `Kaleidoscope.UI` WPF 线 V2.11.9 → V2.11.10，
  `WPF/Views/MoonPhaseGlyph.cs` / `WPF/Views/KxThemeSwitchButton.cs`）：
  - `MoonPhaseGlyph` 删除 `Fill` / `FillOpacity` / `StrokeOpacity` 与 `PlayInkAsync`，只保留描边
    （`Stroke` / `StrokeThickness`）与月相 `Phase`（`PlayPhaseAsync`），`OnRender` 只画描边轮廓；
    月亮不再出现"空心↔实心"的中间态。
  - `KxThemeSwitchButton` 删除 `InkSeconds` 与两处注墨/收墨段，两方向改为两段各 0.22s（共 0.44s，
    与揭示过渡 560ms 同拍）：
    - 浅 → 深：点击瞬间换肤 → 月牙 Phase 1→0（边缘线张成线描圆环）→ 圆环缩小淡出 + 太阳放大淡入；
    - 深 → 浅：点击瞬间换肤 → 太阳缩小淡出 + 线描圆环（Phase=0）放大淡入 → 圆环 Phase 0→1（边缘线收缺成月牙）。
  - 两个方向全程只有描边轮廓变化、无填充；静态浅色月亮与深色太阳外观不变（画廊截图无需重跑）。
- 文档/索引同步：库 `CHANGELOG.md`（V2.11.11 条目）、`WPF/README.md`、`WPF/AGENT_UI_GUIDE.md`、
  `KxThemeSwitchButton.cs` / `KxThemeRevealTransition.cs` 注释、库 `agent-index`（overrides + 重建索引）；
  宿主 `AGENTS.md`（版本号、复用矩阵、坑位行）、`CHANGELOG.md`、`README.md`（徽章与主题说明）、
  `Docs/00_项目总纲.md`。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 与 `dotnet build tools\UiShot\UiShot.csproj` 0 error。
- 4× 放大逐帧抓图（月亮→太阳、太阳→月亮各 29 帧）：全程仅前景色描边线，月牙↔圆环轮廓随 Phase 变化、
  中心与内部始终透底（无填充；点击瞬间的圆环为 `KxIconButton` 既有涟漪），两方向均无实心色块。
- 实机 `tools\UiShot --live` 点击顶栏主题按钮（浅→深→浅）切换正常、静态外观正确、无覆盖层残留。
- `kx_ui_index.py --check` 通过；版本号 1.0.5 → 1.0.6（csproj / `MainViewModel` 兜底 / README 徽章 / AGENTS / Docs）。

## [1.0.5] — 2026-12-30 主题收缩不挖按钮孔：按钮保持旧浅色外观，收缩完才变深

### 修复

- **浅→深收缩方向不再挖按钮圆孔**（子模块 `Kaleidoscope.UI` WPF 线 V2.11.8 → V2.11.9，`WPF/Views/KxThemeRevealTransition.cs`）：
  - 覆盖层 `Image` 不再加 EvenOdd 复合 `Clip`（移除全屏矩形 − 按钮透明圆孔的挖空），旧主题快照完整覆盖整窗（含按钮本身）；
    收缩全程按钮保持旧浅色月亮外观（不再提前变深），外圆半径收到按钮圆心（`ConvergeEndRadius = 0.5`）后移除覆盖层，
    才露出新主题深色太阳。按钮月相形变仍在后台按 0.44s 同拍完成、被旧图遮挡。
  - `CreateRadiusTrack` 的收缩分支终点由 `start × SolidEdgeStart` 改为 `ConvergeEndRadius`；径向遮罩/柔光带/节奏与 1.0.4 一致。
  - 扩散方向（深→浅）不变：透明孔从按钮轮廓蓄力晕开后铺满、按钮形变全程可见；仍禁用 `DropShadowEffect`，
    `ThemeService.Apply` 同步链与配置 `Task.Run` 异步落盘不变。
- 库文档/索引同步：库 `CHANGELOG.md`（V2.11.10 整库条目归档 4af07f4 未发布条目 + 双向揭示/不挖孔）、
  `WPF/README.md`、`WPF/AGENT_UI_GUIDE.md`、`KxThemeSwitchButton.cs` 注释、`agent-index` overrides + 重建索引。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 与 `dotnet build tools\UiShot\UiShot.csproj` 0 error。
- 实机 `00_ExeBuild\RFIDPostPro.exe` 真机鼠标点击顶栏主题按钮抓帧（10~15ms 间隔裁按钮 120×120 区域 + 70ms 间隔整窗）：
  - **浅→深（收缩）**：按钮中心亮度在 0~约 690ms 全程保持约 241（旧浅色月亮，无提前变深）；四周深色新主题向圆心收拢，
    收缩结束覆盖层移除后露出深色太阳，界面完整。
  - **深→浅（扩散）**：约 143ms 按钮区域亮起，光波边界外扩，约 560ms 铺满浅色；结束后配置回 `"light"`、无覆盖层残留。
- 快速连点打断上一轮（代际号保护）正常；`kx_ui_index.py --check` PASS、`kx_ui_audit.py src --strict` 0 命中 PASS。
- 版本号 1.0.4 → 1.0.5（csproj / `MainViewModel` 兜底 / README 徽章 / AGENTS / Docs 本总纲）。

## [1.0.4] — 2026-12-30 主题切换双向揭示：浅→深反向收缩 + 深→浅正向扩散

### 变更

- **主题切换揭示过渡改为双向**（子模块 `Kaleidoscope.UI` WPF 线 V2.11.7 → V2.11.8，`WPF/Views/KxThemeRevealTransition.cs`）：
  - `TryPlayForApplication(Action applyTheme, Func<Color>? accentColorProvider = null, bool converge = false)` 与
    `TryPlay(..., bool converge = false)` 新增可选第三参 `converge`：`false`（默认）= 正向扩散（深→浅，透明孔从按钮圆心向外推开旧图）；
    `true` = 反向收缩（浅→深，旧图圆从窗口四周向按钮圆心收拢消失，露出新主题）。
  - 宿主 `ThemeService.Apply` 按方向传 `converge: dark`：切深色（月亮→太阳）反向收缩、切浅色（太阳→月亮）正向扩散，
    两个方向的揭示几何与按钮月相形变保持对称。
  - **收缩模式实现**（v1.0.5 已改为不挖按钮孔，见顶部 1.0.5 节）：覆盖层 `Image` 加 EvenOdd 复合 `Clip`（全屏矩形 − 按钮透明圆孔 `clearRadius = start * SolidEdgeStart`），
    按钮轮廓内始终可见新主题下的形变；径向遮罩渐变与扩散镜像（中心不透明 → `SolidEdgeStart` → 多档 alpha 衰减 → 外缘透明），
    初始半径 = `endRadius`（全窗不透明旧图），缩至 `clearRadius` 时旧图不透明区全部落进按钮孔、彻底消失。
  - **半径轨道倒放**：`CreateRadiusTrack` 新增 `converge` 分支——扩散 `start → leadInEnd`（前 140ms `QuadraticEase EaseOut`）`→ endRadius`（后 420ms `SineEase EaseInOut`）；
    收缩倒放 `endRadius → leadInEnd`（前 420ms `SineEase EaseInOut`）`→ clearRadius`（最后 140ms `QuadraticEase EaseIn`）。
    主色柔光带共用同一轨道、初始半径 `converge ? endRadius : start`；收缩时柔光透明度从 0 渐入后随尾段淡出（避免首帧四角突现紫光），
    扩散保持原淡出。仍禁用 `DropShadowEffect`；`ThemeService.Apply` 同步链与配置 `Task.Run` 异步落盘不变。
- 文档/索引同步：库 `CHANGELOG.md`、`WPF/README.md`、`WPF/AGENT_UI_GUIDE.md`、`KxThemeSwitchButton.cs` 头部接线示例、
  `agent-index/cards/wpf/KxThemeRevealTransition.md`、`agent-index/overrides.json` + 重建索引；
  宿主 `AGENTS.md`（版本号与主题揭示坑位行）、`README.md`（版本徽章与主题说明）、`Docs/00_项目总纲.md` 本节。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 与 `dotnet build tools\UiShot\UiShot.csproj` 0 error。
- 实机 `00_ExeBuild\RFIDPostPro.exe` 真机点击顶栏主题按钮抓帧（`reveal_frames` / `reveal_back`）：
  - **浅→深（收缩）**：约 267ms 四周先露深色新主题、中央旧浅色圆向按钮收拢；约 492ms 残留浅色圆环环绕按钮（按钮孔 Clip 挖空、太阳图标清晰可见）；
    约 728ms 全深色、无旧图残留，最终界面完整。
  - **深→浅（扩散）**：约 283ms 按钮外圈紫色柔光晕蓄力；约 471ms 径向光波外扩中段；约 664ms 基本满浅色 + 边界柔光带；结束后配置回 `"light"`、界面完整。
- `kx_ui_index.py --check` 67/67 PASS，`kx_ui_audit.py src --strict` 0 命中 PASS。
- 版本号 1.0.3 → 1.0.4（csproj / `MainViewModel` 兜底三处 / README 徽章 / AGENTS / Docs 本总纲）。

## [1.0.3] — 2026-12-30 主题切换揭示动效融合修复：从按钮轮廓起跳、与月相形变同拍

### 修复

- **主题切换圆形揭示"像从右上角拉窗帘、按钮自身被旧图盖住"的观感问题**（子模块 `Kaleidoscope.UI` WPF 线 V2.11.6 → V2.11.7，`WPF/Views/KxThemeRevealTransition.cs`）：
  - **起点改到按钮轮廓**：起始透明孔按 `KxThemeSwitchButton` 实际尺寸 + 1px 余量反推遮罩半径（`(按钮半径 + 1) / 0.86`，找不到按钮/公开 `TryPlay` 退回 `DefaultStartRadius=16`），圆心透明区全程覆盖按钮；旧主题快照不再盖住按钮，月亮↔太阳形变与涟漪在新主题下完整可见，成为扩散光波的起点。
  - **总时长 560ms 两段式与按钮同拍**：前 140ms 贴按钮蓄力晕开（透明孔约 14 → 43px，`QuadraticEase EaseOut`，对应按钮"注墨/收光"阶段；旧版 560ms `CubicEase EaseOut` 起手一帧就掀开半屏，是"拉帘感"来源），随后 420ms `SineEase EaseInOut` 平缓加速铺满窗口并柔收。
  - **取消硬边三层描边圆环，改为贴边主色柔光带**：铺满层 `Rectangle` + `RadialGradientBrush`（相对半径 78%~100%、峰值 alpha 110 的光带），半径与遮罩共用同一套关键帧轨道同步扩散、后段淡出；`SolidEdgeStart` 0.96 → 0.86（14% 宽柔边、多档 alpha 近似 S 曲线）。仍禁 `DropShadowEffect`；`ThemeService.Apply` 同步链与配置 `Task.Run` 异步落盘不变。
- 库文档/索引同步：库 `CHANGELOG.md`、`WPF/README.md`、`WPF/AGENT_UI_GUIDE.md`、`agent-index/cards/wpf/KxThemeRevealTransition.md`、`agent-index/overrides.json` + 重建索引（类 67、别名覆盖 67/67）；宿主 `AGENTS.md` 坑位行、`Docs/00_项目总纲.md`。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` / `dotnet build tools\UiShot\UiShot.csproj` 0 error；
- `tools/UiShot --live` 真实鼠标点击顶栏主题按钮抓帧（30ms 间隔）：浅→深 / 深→浅双向，0~140ms 按钮轮廓内月相形变 + 小范围光晕蓄力，随后光波边界单调外扩，约 560ms 收尾，按钮全程在新主题透明孔内可见、无覆盖层残留；
- `kx_ui_index.py --check` 67/67 PASS，`kx_ui_audit.py src --strict` 0 命中 PASS；
- 版本号 1.0.2 → 1.0.3（csproj / `MainViewModel` 兜底三处 / README 徽章 / AGENTS / Docs 本总纲）。

## [1.0.2] — 2026-12-29 主题切换圆形揭示过渡（核心下沉到库 KxThemeRevealTransition）

### 变更

- **主题切换从"瞬间换色"改为圆形揭示过渡**（点击顶栏主题开关时，旧主题界面以按钮为圆心向外被径向遮罩推开，露出下方新主题；同时扩散三层同心描边光晕圆环；浅→深、深→浅双向通用）：
  - 实现：点击时把当前界面旧主题快照（`Window.Content`，含底色 Border）盖在最上层 → 立刻调用换肤回调替换资源字典 → 以顶栏 `KxThemeSwitchButton` 圆心为原点的径向遮罩把旧图向外擦除（0~0.96 全透明柔边、560ms `CubicEase EaseOut`），露出下方新主题；光晕三层 `Ellipse` 描边同步放大渐隐，**不用 `DropShadowEffect`**（避免全窗位图化拖慢动画）。
  - 连续点击自动先清上一轮，代际号防旧 `Completed` 回调误删新覆盖层；窗口关闭 / 离屏截图前调用 `CancelCurrent()` 清理；启动阶段主窗未可见或捕获失败返回 false 直接换肤（不播动画）；`applyTheme` 抛异常时撤掉覆盖层后原样抛出。
  - 配置落盘仍保持 `Task.Run(() => _host.SaveConfigOnly())` 异步，不引入同步 IO，不回归"点主题按钮卡顿"。
- **核心逻辑下沉到 Kaleidoscope.UI 库（WPF 线 V2.11.5 → V2.11.6）**：
  - 新增 `Kaleidoscope.UI/WPF/Views/KxThemeRevealTransition.cs`（`Kaleidoscope.UI.Views.KxThemeRevealTransition`，静态助手）：
    `TryPlayForApplication(Action applyTheme, Func<Color>? accentColorProvider = null)` / `TryPlay(FrameworkElement? captureSource, Panel host, Point origin, Action applyTheme, Func<Color>? accentColorProvider = null)` / `CancelCurrent()`。
    自动找可见 `KxThemeSwitchButton` 作圆心（不依赖 x:Name）、自动取捕获源与覆盖宿主；库内不引用任何宿主专有资源键或 x:Name。
  - 宿主删除 `src/RFIDPostPro.App/Services/ThemeRevealTransition.cs`；`ThemeService.Apply` 改调
    `KxThemeRevealTransition.TryPlayForApplication(() => ApplyCore(dark), ResolveRevealAccentColor)`，
    只保留自己的换肤回调 `ApplyCore` 与光晕主色 `ResolveRevealAccentColor()`（`BtnPrimaryBrush` → `PrimaryBrush` → `#7C3AED`，库不碰宿主键）；
    `MainWindow.OnClosed` 与 `tools/UiShot/Program.cs` 改调 `KxThemeRevealTransition.CancelCurrent()`。
  - 库文档 / 索引同步：`agent-index/overrides.json` 补条目并重建（类 67、别名覆盖 67/67）；`WPF/README.md` 新增段落、
    `WPF/AGENT_UI_GUIDE.md` §4.4 补接线、`Kaleidoscope.UI/README.md` 控件计数 66→67（WPF 33→34）；库 `CHANGELOG.md` 记 `未发布（2026-12-29）`。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 与 `dotnet build tools\UiShot\UiShot.csproj` 均 0 error。
- 实机 `tools/UiShot --live` 真实主窗验证：鼠标点击顶栏主题按钮浅↔深双向揭示正常（100ms 径向遮罩+光晕、300ms 旧图推至边缘、900ms 稳定态无残留）；快速连点约 140ms 间隔正常打断收尾；离屏全量截图无半截动画残影。
- `kx_ui_index.py --check` 67/67 PASS；`kx_ui_audit.py src --strict` 命中 0 PASS。
- 版本号 1.0.1 → 1.0.2（csproj / `MainViewModel` 兜底三处 / README 徽章 / AGENTS / Docs 本总纲）。

## [1.0.1] — 2026-12-28 天线感应灯墙区分有效载体 / 其他（非载体）

### 变更

- **灯墙按业务口径区分有效载体与其他（非载体）标签**（客户后续也要用灯墙；原实现非本线标签如 ASCII `CUX…` 也亮绿并显示 EPC 短写，容易误判成该站有货）：
  - 判定在 `AntennaSenseViewModel.HandleObserved`：`CarrierParser.TryParse` 成功且 `carrierId` 非空 = 有效载体；解析失败、超限或为空 = 其他（非载体）。`TagObserved` 仍在 `TagPipeline` 之前发出，语义不变。
  - 灯格新增 `State = "NonCarrier"`（橙色警告），有效载体仍为 `Lit`（绿）；亮灯优先于 Disabled/Offline。徽标「有效」/「非载体」；底部文案「有效 X0028」/「其他（非载体）」；灯格正文不再显示 EPC 短写（原始 EPC 留在悬停提示与最近感应列表）；非载体提示补「其他（非载体）标签不会生成读取记录，也不会向 MES 上报」。`Polled`/`Idle` 也保留最后一次标签的类别显示。
  - 汇总保留「亮灯 N / 启用 M 口」统计全部亮灯，新增橙色「其他（非载体）N 口」（仅存在非载体亮灯时显示）；「累计感应」仍为物理累计次数。
  - 「最近感应」行：有效载体显示「有效 X0028」，非载体橙色显示「其他（非载体）」；合并计数不变。
  - 副标题 / 空态提示更新为「绿色=有效载体，橙色=其他（非载体）」；`RefreshLanguage` 同步刷新分组/灯格/最近感应行及汇总。
  - 视觉微调：灯格 `LampDetail` 字号 10.5→10、Padding 5,4→3,4；最近感应载体列 96→104，保证「其他（非载体）」不截断。
- **截图种子**（`tools/UiShot/DemoSeeder.cs`）：`SeedSense` 增加一张 ASCII 非载体标签（`CUX_PMES041M` + Impinj TID），用于截图展示橙色灯格与最近感应非载体行。

### 国际化

- `build_keys.py` 重建 `_keys.json`：1823 键（+10 条新文案，清理 5 条废弃键），7 个语言包补齐（各 1823 条），`verify_packs.py` 七包全 PASS；`tools/i18n/GLOSSARY.md` 补「有效载体 / 其他（非载体）」术语行。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error。
- `tools/UiShot` 重新生成 `Docs/images/desktop/10_sense.png` / `10b_sense_light.png`，深 / 浅色目检通过：橙色灯格与「其他（非载体）」、汇总橙色「其他（非载体）1 口」、最近感应非载体行均完整无截断。
- 版本号 1.0.0 → 1.0.1（csproj / `MainViewModel` 兜底三处 / README 徽章 / AGENTS / Docs 本总纲）。

## [1.0.0] — 2026-12-28 首个正式版：修复实时日志重复打印 + 重连失败日志节流 + 轮询启用天线动态生效 + MES 网络排查脚本

### 修复

- **实时日志同一条消息打印两次**（现场截图：同一秒两条「MES 服务器重连失败，第 1 次，5 秒后重试（…）」）：
  - 根因是 `AppHost` 双通道双写：`_logger.Write(msg)` 写文件并通过 `DailyFileLogger.EntryWritten` →
    `LogsViewModel.OnLogEntry` 追加到实时日志；同时 `RaiseNotice(msg)` → `MainViewModel.OnHostNotice` →
    `Logs.AppendNotice(message)` 又追加一行。日志文件里只有一条，界面实时日志重复两行。
  - 修复：**日志只保留 Logger 一条路**。删除 `AppHost.Notice` 事件、`RaiseNotice` 方法与
    `MainViewModel.OnHostNotice` 订阅/方法；所有业务消息统一只 `_logger.Write(msg)`（落盘 + `EntryWritten` 推界面）。
    涉及 `_pipeline.PipelineWarning`、`poller.Warning`、`_monitor.ReconnectNotice`、`_resend.Warning`、
    `_feedback` 回调、`OnReaderNotice`、授权拒绝启动、配置未生效/配置保存失败等全部调用点。
  - 配置保存失败原先分两条写（`配置保存失败` + 异常、`配置保存失败：<原因>`），合并为一条
    `_logger.Write(LocCore.F("配置保存失败：{0}", ex.Message), ex)`。
  - 界面侧操作提示仍走 `Logs.AppendNotice`（只显示不落盘），行为不变。
- **重连失败日志节流**（`ConnectionMonitor`）：
  - 触发条件由「第 1 次 + 每 5 次失败」（30 秒退避封顶后每 2.5 分钟一条）改为
    **「首次失败立即记录 + 失败原因变化立即记录 + 同一原因每 10 分钟最多一条」**
    （`FailNoticeIntervalMs = 10 * 60 * 1000`），设备与 MES 同口径；
  - 重连成功时清除原因记录，下次失败重新从首次提示开始；文案模板与 7 个语言包键不变。
- **运行中保存工位映射 / 批量建线 / 改设备非连接参数后，新启用的天线口永远不参与轮询（现场第 6 站读不到码的根因）**：
  - 现场报文流（`报文流_20261228_101854.log`）实证：设备二只轮询 `{0,1,4,6,7}`（每轮 6 次，天线 6 重复），从未出现 6 号站的两个口 `2/3`（`4106` / `4106_1`）；设备三只轮询 `{2,4,5,6,7}`（天线 4 重复），从未出现 9 号站的 `0/1`（`4109` / `4109_1`）；灯墙对应显示「等待轮询」。
  - 根因：`ReaderPoller` 构造时把 `_activeAntennas` 算成只读 `HashSet<int>` 固化下来；工位映射保存 / 批量建线 / 设备非连接参数保存都走 `SaveConfigOnly`（只原地改内存里的同一个 `ReaderConfig`，不重建 poller），轮询线程一直按启动时的旧启用集合轮询，直到彻底重启程序。
  - 修复：`ReaderPoller` 每轮轮询前 `RefreshActiveAntennas()` 按当前 `ReaderConfig` 的 `EffectiveAntennaCount` + `ShouldPollAntenna(a)` 重算启用集合；内容变化时整体替换成新 `HashSet<int>` 快照并调用 `BuildFrames()` 重建逐口 / 快速盘存帧（快速轮询的 `antN` 变量随集合实时更新）；本轮统一使用同一份集合快照（`PollAllAntennas` / `PollOneAntenna` / `FastInventory` / `RaiseAntennaPolledAll`）。口数变化时 `_nextAntenna` 越界归零。
  - `StationsViewModel.ApplyBatchBuild` 改为先建完整的新 `Antennas` 列表再一次性替换引用，避免轮询线程看到「刚清空、还没填完」的中间态。
- **逐口轮询环形步进错乱：每轮重复部分口、漏掉部分口**：
  - `PollAllAntennas` 旧实现一边累加 `step` 一边在循环内更新 `_nextAntenna`，`antenna = (_nextAntenna + step) % antennaCount` 导致起点每口漂移：现场 6 台设备报文流全部出现一轮只轮 6 个口且 2 个口重复（设备二 `7 1 4 0 6 6`、设备一 `2 6 3 1 0 0 1 3 6 2 7 5 4 4 5 7` 等）。
  - 修复：本轮起点固定为 `start = _nextAntenna`，`antenna = (start + step) % antennaCount`，循环内不再改 `_nextAntenna`（每口每轮恰好轮到一次）；结束后 `_nextAntenna` 自然停在最后轮到的口，跨轮仍环形衔接。

### 版本号 1.0.0

- 按用户指示从 0.0.79 直接定位到 **1.0.0**（首个正式版）；csproj / `MainViewModel` 兜底三处 / README 徽章 / AGENTS 当前版本 / Docs 01 宿主版本同步。
- 新增 `scripts/test-mes-network.ps1`：现场 MES 网络一键排查脚本（本机 IP/网关/DHCP/路由 → 网关 ping → MES ping → tracert → TCP 6001 端口探测 → ARP）。

### 发布包

- `artifacts\RFIDPostPro-1.0.0-win-x64.zip`（7,280,402 字节，SHA256 `21f811a33737971d54628b8a47bc393b149835fd16efcceae2ddc125e46f0364`），
  校验清单 `artifacts\SHA256SUMS-1.0.0.txt`；GitHub Release + tag `v1.0.0`（轮询修复与首个正式版合并为同一笔提交、同一 tag / Release 重新发布）。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error。
- `tests\RFIDPostPro.Tests`：**383 通过 / 0 失败**（新增「读写器轮询（启用天线动态生效 / 环形不重复）」分组 8 条断言，`FakeReaderClient` 假客户端：逐口首轮每口恰好一次、运行中启用天线 2/3 后下一轮即参与轮询且 7 口不重复、快速轮询启用集合变化后 `ant2` 从 255 变 2）。
- `scripts\build-release.ps1` 全链 EXIT=0：Obfuscar 断言 PASS、ConfuserEx PASS、ReleaseGuard native 注入断言 PASS、
  `integrity.dat` 27 文件签名/复核 PASS、混淆后 golden 383/0、组装 29 文件、完整性清单覆盖断言 PASS、
  解压冒烟主窗口正常、SHA256SUMS 生成完成。

## [0.0.79] — 2026-12-26 P0：第三方 DLL 与 exe.config 纳入完整性清单 + 启动配置守卫拒绝 codeBase 重定向

### 变更

- **完整性清单 10 → 27 个受保护文件**（`scripts/build-release.ps1`）：
  - 原 10 项（7 个自家文件 + `System.Data.SQLite.dll` + `x64/x86\SQLite.Interop.dll`）不变；
  - 新增 16 个随包分发的第三方 DLL：`GxIAPINET.dll`、`HslCommunication.dll`、`Microsoft.Bcl.AsyncInterfaces.dll`、
    `Mv3dLpNet.dll`、`MvCameraControl.Net.dll`、`NModbus.Serial.dll`、`NModbus.dll`、`NModbus4.dll`、
    `System.Buffers.dll`、`System.Memory.dll`、`System.Numerics.Vectors.dll`、
    `System.Runtime.CompilerServices.Unsafe.dll`、`System.Text.Encodings.Web.dll`、`System.Text.Json.dll`、
    `System.Threading.Tasks.Extensions.dll`、`System.ValueTuple.dll`；
  - 新增 `RFIDPostPro.exe.config`（含 `System.Runtime.CompilerServices.Unsafe` bindingRedirect）；
  - 新增文件只进清单（SHA-256 校验），仍不签 Authenticode、不参与混淆；
  - 发布链 Step 6 组装 stage 后新增**清单覆盖断言**：stage 内所有 `.exe/.dll/.config` 必须在清单、清单每项必须存在于 stage、
    条目数 == `$protectedFiles.Count`（27），漏一个/多一个直接失败。
- **启动配置守卫（P0，`src/RFIDPostPro.App/Program.cs`）**：
  - 新增自定义入口 `Program.Main`（csproj `<StartupObject>RFIDPostPro.App.Program</StartupObject>`），替代 WPF 自动生成的
    `App.Main`；守卫通过后才经 `[MethodImpl(NoInlining)] StartApp()` 触碰 `App` 类型（`new App()` + `InitializeComponent()` + `Run()`）。
  - 守卫只依赖 BCL（`System.Xml` / `mscorlib` / `user32!MessageBoxW`），**不引用 Loc/Domain 或任何第三方 DLL**：
    WPF 自动 Main 在 `App.InitializeComponent()` 时就会加载 `Kaleidoscope.UI`，早于 `App.OnStartup`；而 `LocCore` 在
    `RFIDPostPro.Domain.dll` 里，同样可能正是被 `<codeBase>` 重定向的对象。
  - 检查 `AppDomain.CurrentDomain.SetupInformation.ConfigurationFile`（`XmlDocument` + `XmlResolver=null` + `DtdProcessing.Prohibit`，
    元素/属性名忽略大小写，1MB 上限）：拒绝任何 `<codeBase>`（含无 href）、越界 `<probing privatePath>`（`..`、盘符/冒号、
    以 `\`/`/` 开头、`Path.IsPathRooted`）、`<appDomainManagerAssembly>` / `<appDomainManagerType>`；合法子目录 probing
    （如 `plugins`）与 `bindingRedirect` 放行。
  - 失败策略 fail-closed：config 缺失、为空、无法解析、过大均拒绝；拒绝时写 `data\logs\yyyy-MM-ddRunLog.txt`
    （UTF-8 无 BOM，`启动守卫拒绝 / Startup guard refused: ...`）+ 弹系统错误框（内置中英双语）+ 退出码 1。
  - 守卫文案硬编码中英文、不走 `Loc.T`（原因见上）；`_keys.json` 维持 1818 条，7 个语言包无需新增。
- **版本号 0.0.79**：csproj / `MainViewModel` 兜底三处 / README 徽章；文档同步 `AGENTS.md`、`README.md`、
  `Docs/01_反编译防护与授权加固方案.md`、`Docs/00_项目总纲.md`。

### 注意

- 官方发布包必须带 `RFIDPostPro.exe.config`（缺了会被启动守卫拒绝，且缺 bindingRedirect 本身也起不来）。
- `<appDomainManagerAssembly>` 由 CLR 在进入 `Main` 之前实例化，Main 内检查只能作为纵深（若同时放了恶意程序集，
  它可能在 Main 前执行；能写发布目录的攻击者本就能替换 exe）。`<codeBase>` 是惰性加载，Main 守卫能可靠拦截。
- 新增第三方 DLL 进清单后，替换其中任一字节都会在 `Refresh`（启动/激活/每小时）与 native 自校验时被判
  `完整性清单文件哈希不匹配：<文件名>`；`VerifyFast` 仍只查 native 哈希（1s 缓存），全量在 `Refresh`。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error（自定义 `StartupObject` 与 WPF 生成 Main 无冲突）。
- `tests\LicenseNativeTests`：**56 通过 / 0 失败**；`tests\RFIDPostPro.Tests`：**375 通过 / 0 失败**。
- 启动守卫实测（Debug 副本）：正常 config / 合法 `probing privatePath="plugins"` / 注释里的 `<codeBase>` 正常进主窗；
  `<codeBase href="...">`、大小写变体 `<CODEBASE HREF=...>`、`probing privatePath="..\evil"` / `"libs;../evil"` / `"C:\evil"`、
  缺失 config 均弹「启动错误 / Startup error」、退出码 1、日志含 `启动守卫拒绝 / Startup guard refused: ...`。
- 发布链 `scripts\build-release.ps1` 自签全链 EXIT=0：Obfuscar 6 模块断言 PASS → ConfuserEx PASS →
  ReleaseGuard native（注入断言 PASS）→ 签名 7 文件 → `harden-release.ps1`（native 明文扫描 PASS + 库混淆指纹 PASS +
  `integrity.dat` **27 个受保护文件**签名/复核 PASS）→ 混淆+第二层加固后 golden **375 通过 / 0 失败** →
  组装 29 文件 → **完整性清单覆盖断言 PASS：27 个受保护文件，发布目录全部运行文件均已覆盖** → zip
  `artifacts\RFIDPostPro-0.0.79-win-x64.zip`（7,277,957 字节，SHA256 `50c9f4ef5577dea52f132c46d55576d615b77f8cfb9c37ba3b38ee96b4f0ccb6`）
  → 解压冒烟主窗口标题正常 → `SHA256SUMS-0.0.79.txt` 首行 zip 哈希一致。
- 发布包 stage 副本实测：① 正常启动主窗口正常、仅「授权校验未通过（未激活），已拒绝启动采集」、无完整性错误；
  ② 篡改 `System.Text.Json.dll` / `HslCommunication.dll` / `RFIDPostPro.exe.config` 各一字节 → 日志
  `[License] 托管完整性校验未通过：完整性清单文件哈希不匹配：<文件名>`；③ 伪造 `<codeBase href="file:///C:/evil/Kaleidoscope.UI.dll">`
  与越界 `<probing privatePath="..\evil">` → 启动守卫弹「启动错误 / Startup error」、退出码 1、日志
  `启动守卫拒绝 / Startup guard refused: ...`。

## [0.0.78] — 2026-12-26 库升级 V2.11.8 + 完整性校验按项目隔离（专属密钥/注入）+ 放行票据主判定令牌化

### 变更

- **通讯库子模块升级到 V2.11.8**（`ThirdParty/Kaleidoscope` 指针 `78f5a35 → cf1bb82`，含 V2.11.6/V2.11.7/V2.11.8）：
  - V2.11.6：PLC 协议语义层下沉 native（导出序号 25~30）+ `IntegrityProbe`（本项目未使用；注：主库
    `Kaleidoscope.csproj` 的显式 Compile 清单未包含 `PlcProtocolNative.cs`/`IntegrityProbe.cs`，仅
    `Kaleidoscope.Security.csproj` 链接，不影响授权主链）；
  - V2.11.7：**完整性校验按项目隔离**——库 csproj 支持宿主构建期注入清单首行 header 与验签公钥
    （`KxIntegrityHeader`/`KxIntegrityPubKeyB64`/`KxIntegrityInjected=true` → 生成 `KxIntegrityConfig.cs`
    编进本程序集；native 侧 `build-native.ps1 -IntegrityHeader` + `harden-release.ps1` 同源传递）；
  - V2.11.8：**放行票据（主判定令牌化）**——`KxLicIssueGrant`(序号 31) 签发一次性 16 字节 HMAC 票据 +
    `KxLicVerifyGrant`(序号 32) 回传核销，`LicenseGate.IsProductionAllowed()` 两步都过才放行（独立密钥域
    `kGrantKeySecret`/独立账本；旧 native 无 31/32 从严判不放行）；反调试补 Dr7 使能位、发布态
    `KxLicInit` 调 `NtSetInformationThread(ThreadHideFromDebugger)`。
- **宿主适配：完整性校验按项目隔离（专属密钥 + 构建期注入）**：
  - `tools\IntegrityKey\` 用 `IntegritySigner keygen` 重新生成 **RFIDPostPro 专属完整性密钥对**覆盖旧共用密钥
    （新公钥写入 `integrity-pubkey.txt` 入库；私钥 `integrity-signing.key` 仍 gitignore 不入库）。
  - 仓库根 `Directory.Build.props` 新增 `KxIntegrityInjected=true` / `KxIntegrityHeader=RFIDPOSTPRO-INTEGRITY-V1` /
    `KxIntegrityPubKeyB64`（从 `tools\IntegrityKey\integrity-pubkey.txt` 读取），全局对仓库内所有工程生效：
    `Kaleidoscope.csproj` 的 `GenerateKxIntegrityConfig` 生成 `obj\<配置>\KxIntegrityConfig.cs` 并编进
    `Kaleidoscope.dll`，`IntegrityGuard.Header/PubKeyB64` 直接读注入值（不再依赖源码回落常量）。
  - 五个 csproj（App / UiShot / LocSwitchTest / LicenseNativeTests / RFIDPostPro.Tests）的 `BuildNativeSecurity`
    目标改为向 `build-native.ps1` 传 `-IntegrityPubKeyB64` 与 `-IntegrityHeader`，普通构建的 native 也注入同源公钥/header。
  - `scripts\build-release.ps1`：从 `Directory.Build.props` 读 `KxIntegrityHeader`、从公钥文件读公钥，分别传
    `build-native.ps1 -IntegrityHeader` 与 `harden-release.ps1 -Header`；新增**跨组件断言**——
    `native\KxSecurityNative\obj\obj-Release-guard\kx_integrity_build.h` 里的 `KX_INTEGRITY_HEADER`/`KX_INTEGRITY_PUBKEY_B64`
    必须与项目配置一致、`integrity.dat` 首行必须等于该 header（库 V2.11.7 实测踩坑：被注释吞掉传递导致
    "清单写新 header、native 认旧 header"时 `make-integrity -Verify` 单侧仍 PASS）。
- **`tests\LicenseNativeTests` 断言 47 → 56**（新增 9 项）：反射断言注入到 `IntegrityGuard` 的 `Header` 为项目专属
  header、`PubKeyB64` 等于 `tools\IntegrityKey\integrity-pubkey.txt`；未激活 `TryIssueGrant` 被拒；激活后
  `TryIssueGrant` 签发 16 字节票据 / `VerifyGrant` 回传核销成功 / 同一票据重复核销被拒（一次性） / 篡改票据被拒 /
  空 nonce 被拒。
- **版本号 0.0.78**：csproj / `MainViewModel` 兜底三处 / README 徽章；库版本 V2.11.8（库 `CHANGELOG.md`）；
  文档同步 `AGENTS.md`、`README.md`、`Docs/01_反编译防护与授权加固方案.md`、`Docs/00_项目总纲.md`、
  `tools/IntegrityKey/README.md`。

### 注意

- **换钥后必须整包替换**：新程序内嵌新公钥，验旧 `integrity.dat` 会报「完整性清单签名校验失败」；旧包自带旧程序自洽。
  发布链重建 `artifacts\release-conf` / stage 后整目录交付，不要只替换 exe。
- 本地 Debug 构建无 `integrity.dat` 时 `IntegrityGuard` 跳过校验（开发便利）；Release 语义与交付包仍必须带清单。

### 验证

- `dotnet build RFIDPostPro.sln` 0 error；反射读回 `IntegrityGuard.Header=RFIDPOSTPRO-INTEGRITY-V1`、
  `PubKeyB64 == tools\IntegrityKey\integrity-pubkey.txt`；`KxIntegrityConfig.cs` 与 `kx_integrity_build.h` 均含新公钥/header。
- `tests/LicenseNativeTests`：**56 通过 / 0 失败**（含放行票据闭环/一次性/篡改/空 nonce 断言）。
- `tests/RFIDPostPro.Tests`：**375 通过 / 0 失败**（Debug）。
- `scripts\build-release.ps1` 自签全链 EXIT=0：Release 构建 → Obfuscar 6 模块（断言 PASS）→ ConfuserEx 5 模块 PASS →
  ReleaseGuard native（`native 注入断言 PASS`：header=RFIDPOSTPRO-INTEGRITY-V1、公钥已注入 96 字符）→ 签名 7 文件 →
  `harden-release.ps1`（native 明文扫描 PASS + 库混淆指纹 PASS + `integrity.dat` 10 文件签名/复核 PASS，首行断言通过）→
  混淆+第二层加固后 golden **375 通过 / 0 失败** → 组装 29 文件 → zip
  `artifacts\RFIDPostPro-0.0.78-win-x64.zip`（7,269,288 字节，SHA256 `41993f5aa73aed0d7a9d288b8a2bcf85e5a056959a07aea0d4a11c3bdfb96efe`）
  → 解压冒烟主窗口标题正常 → `SHA256SUMS-0.0.78.txt` 首行 zip 哈希一致。
- 发布包明文扫描：7 个 DLL 中新公钥前 18 字符、`RFIDPOSTPRO-INTEGRITY-V1`、`KxIntegrityConfig`、
  `KxIntegrityHeader`、`KxIntegrityPubKeyB64` 均 0 命中（库自身混淆 + 宿主 Obfuscar + ConfuserEx 生效）。
- 真机 stage 副本三组验证：① 正常副本启动进程存活，日志仅「授权校验未通过（未激活），已拒绝启动采集」，无托管完整性错误；
  ② 篡改 `KxSecurityNative.dll` 一字节 → 日志 `[License] 托管完整性校验未通过：完整性清单文件哈希不匹配：KxSecurityNative.dll`
  + 协议层 `运行环境校验未通过`；③ 替换为 0.0.77 旧 `integrity.dat` → 日志 `[License] 托管完整性校验未通过：完整性清单签名校验失败`
  （证明已与旧共用密钥分离）。

## [0.0.77] — 2026-12-25 防逆向 P0：托管侧独立验签 + 全导出守卫内联 + .text 全段比对

### 变更

- **托管侧独立完整性校验（P0）**：库升级 Kaleidoscope V2.11.5，新增 `Kaleidoscope.Security.IntegrityGuard`：
  `LicenseGate` 不再只信 native 自校验，改用内置完整性公钥独立验证 `integrity.dat` 的 ECDSA P-256 签名 +
  SHA-256 清单 + 入口 exe FileVersion 与 `VERSION` 比对。`Refresh()` 走全量（10 文件，成功缓存 15~60 秒随机窗口），
  `CheckFeatureCore()` / `IsProductionAllowed()` / `TryActivate()` 走轻量（验签 + 版本 + native 哈希，成功缓存 1 秒）。
  Release 构建缺清单一律判失败（Debug 无清单跳过、有清单仍校验）；替换/伪造 `KxSecurityNative.dll`、内存 patch Guard、
  删除或改写清单都会在托管层被拦下；`Refresh()` 失败写 `[License] 托管完整性校验未通过：<原因>` 日志并置 `NotActivated`。
- **native 守卫去单点 + 全导出覆盖（P0）**：删除集中式 `GuardOk` 函数，改为 24 个导出入口直接展开
  `KX_GUARD_CHECK`（不透明谓词 + `DebuggerDetected` + `EnsureIntegrity`）；此前未守卫的授权管理类导出
  （`Init/Refresh/GetState/GetTrialExpiry/GetFingerprint/GetCpuSerial/NewChallenge/BuildDeviceCodeFor/GetDeviceCodePrefix/GetProductName/TryActivate/ClearActivation`）
  全部纳入，失败返回 `KXLIC_ERR_INTEGRITY`（`GetState` 输出置安全默认、`GetFingerprint` 清空缓冲）；
  `KxLicCheckFeature` 保留失败节流延迟。
- **整段 `.text` 磁盘 vs 内存比对（P0）**：`CheckModuleCodeIntact` 一次读入磁盘 `KxSecurityNative.dll`，对整段 `.text`
  逐字节比对（防运行期内存 patch / inline hook）；入口前 32 字节比对范围从 6 个函数扩到 24 个导出入口 +
  `DebuggerDetected/SoftFailDelay/CheckIntegrityFresh/EnsureIntegrity/CheckModuleCodeIntact/EcdsaVerifyIntegrityP256`。
- 版本号 0.0.77（csproj / `MainViewModel` 兜底 / README 徽章同步）；库版本 V2.11.5（`Kaleidoscope.UI.csproj` / 库 CHANGELOG）；
  `Kaleidoscope.Security.csproj` 同步链接 `IntegrityGuard.cs`；`Docs/01_反编译防护与授权加固方案.md` 进度与现状同步。

### 注意

- Release 配置本地直接运行 `00_ExeBuild`（目录无 `integrity.dat`）会被托管完整性校验判未授权（界面可正常打开、
  采集/上报门禁拦截）；开发调试用 Debug 构建，联调/交付用发布链生成的 `artifacts\RFIDPostPro-<版本>-win-x64`（自带清单）。

### 验证

- `tests/RFIDPostPro.Tests`：Debug 375/0；发布链混淆 + ConfuserEx + ReleaseGuard native 后 golden 375/0（`artifacts\tests-obf.log`，0 条运行环境校验异常）。
- `tests/LicenseNativeTests`：47/0；新 ReleaseGuard native 提前对照 `release-conf` 重签清单实测 golden 375/0（整段 `.text` 比对 + 全导出/关键内部函数入口检查无误报）。
- 托管 `IntegrityGuard` Release 语义自测（临时控制台直连 `Kaleidoscope.Security.IntegrityGuard`）：正常清单 Full/Fast=True；篡改 `KxSecurityNative.dll` 一字节 Full/Fast=False（哈希不匹配）；篡改 `RFIDPostPro.Business.dll` Full=False、Fast=True（Fast 按设计只查 native）；改清单 `VERSION` 行 Full/Fast=False（签名校验失败）。
- `scripts\build-release.ps1` 自签全链 EXIT=0：zip `artifacts\RFIDPostPro-0.0.77-win-x64.zip`（7,262,990 字节，SHA256 `a3c52e68feb9cf94bb80ea2646e0dfe6638c0430bf6f13836ea44de0311cdfd1`）；`SHA256SUMS-0.0.77.txt` 30 行全匹配；`integrity.dat` = `VERSION 0.0.77` + 10 文件 + SIG；解压冒烟通过。发布包 `Kaleidoscope.dll` 中 `KxSecurityNative.dll` / `RFIDPOSTPRO-INTEGRITY-V1` / `integrity.dat` / `IntegrityGuard` / 公钥前缀均无明文。
- 真机验证（stage 副本）：正常副本启动窗体存活、日志无「托管完整性校验未通过」；篡改 native 副本日志 `[License] 托管完整性校验未通过：完整性清单文件哈希不匹配：KxSecurityNative.dll` 且协议调用 `运行环境校验未通过`（界面仍可开、采集被拒）；篡改清单 `VERSION` 行日志 `完整性清单签名校验失败`。
- 性能实测（热缓存，发布链产物）：native `CheckFeature` 缓存命中 4.07 µs/次；native 全量 `SelfCheck` 中位 9.20 ms（15~60s 一次）；托管 `VerifyFull` 中位 61.34 ms（仅 `Refresh`）；托管 `VerifyFast` 冷缓存中位 3.05 ms（每秒最多一次），缓存命中 0.07 µs；不改轮询周期/超时/协议，对正常产线 RFID 读值与 MES 上传无感。

## [0.0.76] — 2026-12-25 防反编译逆向 P0+P1 加固（协议核心 native + 令牌真消费 + 自校验/反调试/密钥分离/ConfuserEx）

### 变更

- **协议核心下沉 native（P0）**：`ThirdParty/Kaleidoscope/native/KxSecurityNative` 新增导出序号 16~24
  （`KxLicMesRender` / `KxLicMesAppendLineEnding` / `KxLicMesClassifyReply` / `KxLicMesParseEcho` /
  `KxLicChecksum` / `KxLicFrameParse` / `KxLicFrameBuild` / `KxLicTagClassify` / `KxLicTagParse`）。
  宿主 `Domain.Protocols`（`MesMessageCodec` / `ReaderFrame` / `FrameChecksum` / `TagReplyParser`）不再保留算法实现，
  只留薄包装 + 本地化文案（新增 `ProtocolNative.cs`，绝对路径加载 + 序号取指针；Domain 仍零第三方依赖）；
  所有协议入口先过 native `GuardOk`（完整性/自身代码页/反调试），改托管 DLL 会让协议功能直接失效。
- **授权令牌真消费（P0）**：`LicenseGate` 新增 `TryCheckFeatureWithToken(featureId, out nonce, out token)`；
  `ResendScheduler` 每次上报/重发先取 feature 3 令牌，再由 `MesMessageCodec.BuildUpTextForReport` 交给 native
  `KxLicMesRender(featureId=3)` 校验并一次性消费（HMAC 混入 feature/nonce/授权态/指纹/进程纪元/完整性标记；
  同一 nonce 二次使用被拒、伪造令牌被拒、未激活被拒）。只 patch 托管层的 bool 判定拿不到合法令牌，拼不出上报报文。
- **native 加固（P0/P1）**：`kTokenKey` 编译期 XOR 去明文（运行期栈上还原、用完清零）；`VerifyAndConsumeFeatureTokenLocked` /
  `StateAllowedLocked` 手工控制流平坦化 + 不透明谓词（本机无 LLVM/OLLVM，未引入外部混淆器）；
  反调试增加 PEB `BeingDebugged`、`NtGlobalFlag`（只认 0x70 调试堆位，避免 0x4000 等 gflags 误报）、
  内核调试器 `NtQuerySystemInformation(35)`、已知注入工具模块（frida/SbieDll）；新增自身导出/关键函数入口
  32 字节与磁盘 DLL 同位置比对（防 inline hook）；自校验缓存由固定 5 分钟改为 15~60s 随机窗口；
  新增版本水位 `MaxVersion`（ini+注册表取高值，低于历史最高版本即判 Expired，防整目录降级）。
- **完整性边界扩大（P0）**：`integrity.dat` 受保护文件 7 → **10**（补 `System.Data.SQLite.dll`、
  `x64\SQLite.Interop.dll`、`x86\SQLite.Interop.dll`；只进清单不进 Authenticode 自签列表）；
  清单新增 `VERSION 0.0.76` 行（仅当当前入口 exe 本身在清单里时与 exe FileVersion 比对，Tests.exe 等测试入口跳过）；
  `make-integrity.ps1` / native 支持子目录相对路径（拒绝 `..`/盘符/前导分隔符）。
- **完整性密钥分离（P0）**：新增独立完整性签发密钥 `tools\IntegrityKey\integrity-signing.key`（DPAPI 保护，.gitignore 忽略）
  与公钥 `integrity-pubkey.txt`（入库），与激活码签发私钥彻底分开；`IntegritySigner` 新增 `keygen` 模式；
  `build-native.ps1` 新增 `-IntegrityPubKeyB64` / `-RequireIntegrityVersion`（构建期生成 `kx_integrity_build.h`，
  不传时回落激活公钥保持其他宿主兼容）；`make-integrity.ps1` 新增 `-PubKeyB64` / `-Version`；
  `harden-release.ps1` 透传；`scripts/build-release.ps1` 改读 `tools\IntegrityKey\`。
- **第二层混淆（P1）**：发布链新增 ConfuserEx 1.6.0 阶段（库工具 `ThirdParty/Kaleidoscope/Tools/confuse-host.ps1`，
  anti tamper + constants + ctrl flow + anti ildasm，不改名），作用于 `RFIDPostPro.exe`、`Domain`、`Infrastructure`、
  `Business`、`Kaleidoscope.dll`；顺序：Obfuscar → 补齐依赖（供 ConfuserEx 解析）→ ConfuserEx（`artifacts\release-conf`）
  → guard native → signtool → integrity.dat → 混淆后 golden → 打包；发布链后续全部以 `release-conf` 为准。
- **托管残余面（P1）**：`obfuscar.xml` 对 `App.ViewModels` 改为「部分混淆」——保留类型名/属性名（BAML `{Binding}` 契约），
  方法/字段参与改名；Views/Converters/Controls/Localization 仍保留原名。
- **国际化**：新增文案 `运行环境校验未通过`（协议 Guard 失败/校验失败提示）→ `build_keys.py` 后补齐 7 个语言包
  （`verify_packs.py` 七包全 PASS，各 1818 条）。版本号同步：宿主 `0.0.76`（csproj / `MainViewModel` 兜底 / README）；
  库 WPF 线 `2.11.4`（库 `CHANGELOG.md` 已记）。

### 验证

- `dotnet build RFIDPostPro.sln` 0 error；golden `tests\RFIDPostPro.Tests` **375 通过 / 0 失败**；
  `tests\LicenseNativeTests` **47 通过 / 0 失败**（新增令牌真消费 7 项 + 版本回退 2 项）。
- `python tools\i18n\verify_packs.py` 七包全 PASS（1818 条）；`tools\UiShot` 截图 EXIT=0；
  `tools\LocSwitchTest` 切换 EXIT=0（测试产物已清，文档截图未改动）。
- `scripts\build-release.ps1` 全链（含 signtool 自签）EXIT=0：Release 构建 → Obfuscar 6 模块（断言 PASS）→
  ConfuserEx 5 模块（PASS）→ ReleaseGuard native（独立完整性公钥 + 要求 VERSION）→ 签名 7 文件 → `integrity.dat`
  10 文件签名/复核 PASS → 混淆+第二层加固后 golden **375 通过 / 0 失败** → 组装 29 文件 → zip
  `artifacts\RFIDPostPro-0.0.76-win-x64.zip`（7,252,460 字节）→ 解压冒烟主窗口正常 → `SHA256SUMS-0.0.76.txt`。
- 真机功能实测（解压发布包运行）：主界面（总览/授权胶囊「未激活」/24 工位/6 设备/日志）与设备与通讯、数据查询页
  均正常渲染、绑定正常、版本显示 `v0.0.76`，运行日志无自校验失败；篡改 `RFIDPostPro.Business.dll` 或
  `x64\SQLite.Interop.dll` 任一字节 → 启动自校验 `-6` 被拒、进程不崩；
  另用临时控制台调用发布包 native 验证：SelfCheck=0、未激活 feature0 组帧可用/feature3 被拒（-2）、
  真实签发激活码在 guard 环境激活成功（state=2）、`CheckFeature(3)`+令牌组帧 `@X1351&0003:OK`、
  同令牌重放/篡改令牌/复用被拒、新令牌可用（临时目录与测试注册表项已清理）。
- 文档同步：`AGENTS.md`（授权核/发布链/坑位/待办）、`README.md`、`Docs/01_反编译防护与授权加固方案.md`、
  库 `CHANGELOG.md`（V2.11.4）。

## [0.0.75] — 2026-12-25 库升级 V2.11.3 + 宿主混淆接入约定模式（根目录 `obfuscar.xml` + `-ProjectDir`）

### 变更

- **通讯库子模块升级到 V2.11.3**（`ThirdParty/Kaleidoscope` 指针 `f85102d → 72c2c60`）：库新增宿主混淆配置模板
  `Tools/obfuscate-host.template.xml`、`Tools/obfuscate-host.ps1` 新增 `-ProjectDir` 约定模式（默认取
  `<工程根>\obfuscar.xml`、`<工程根>\bin\Release`、`<工程根>\bin\Obfuscated`，显式 `-Config/-InPath/-OutPath`
  优先；模板必须含 `%IN_PATH%`/`%OUT_PATH%` 占位符），并修复 `Tools/make-integrity.ps1` 中文文件名验签失败。
  库 WPF 线无控件/行为改动，宿主业务代码无需调整。
- **混淆配置迁到工程根目录**：`scripts/obfuscar.xml` → 根目录 `obfuscar.xml`（按库 V2.11.3 模板约定放置，
  保留 4 个占位符；注释补约定模式与显式覆盖说明）。模块清单与 Skip 规则不变（Domain 配置/实体/本地化、
  Infrastructure JSON DTO、App XAML 表面、Kaleidoscope 非 Security 命名空间仍保留原名）。
- **发布链改用约定模式**：`scripts/build-release.ps1` 以 `-ProjectDir <仓库根>` 调库 `obfuscate-host.ps1`
  （由约定取根目录 `obfuscar.xml`），因本项目编译输出在 `00_ExeBuild`、混淆中间目录在 `artifacts\`，
  仍显式传 `-InPath artifacts\release-raw` / `-OutPath artifacts\release-obf` / `-LogFile artifacts\obfuscar.log`。
- **文档同步**：`AGENTS.md`（通讯库版本 V2.11.3、目录结构、宿主混淆入口口径）、`README.md`（发布加固工具链、
  目录结构）、`Docs/01_反编译防护与授权加固方案.md`（进度表、V2.11.3 接入说明、附表现状）、`Docs/00_项目总纲.md` 本节。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 0 error；`tests\RFIDPostPro.Tests` **375 通过 / 0 失败**。
- `scripts\build-release.ps1 -SkipSign` 全链 EXIT=0：`obfuscate-host.ps1` 以 `-ProjectDir E:\Project\RFIDPostPro` 约定模式
  取根目录 `obfuscar.xml`（6 模块混淆、断言 PASS）→ ReleaseGuard native → `harden-release.ps1` 生成并复核
  `integrity.dat`（7 个受保护文件）→ 混淆后 golden 375 通过 / 0 失败 → 组装 29 文件 → zip 6,200,514 字节
  → 解压冒烟主窗口正常 → `SHA256SUMS-0.0.75.txt`。

## [0.0.74] — 2026-12-25 缩短「识别→上报 MES」延时（盘存流式交付 + 轮询间隔改整圈停顿）

### 变更

- **盘存标签帧一到就上报（流式交付）**：`IReaderClient.TransactMulti` 新增可选 `onFrame` 回调
  （`ReaderClient` 收到命令匹配帧即回调），`ReaderPoller` 逐口 / 快速轮询在 `MultiTagPolicy=All`
  下每解析出一条标签就立即 `EmitTags` 交管道生成记录并通知上报线程。
  旧实现要等整轮盘存收到结束帧（或等满 `inventoryTimeoutMs` 默认 1500ms）才统一交管道——
  盘存结束帧慢或旧固件不回结束帧时，每口多等这么久，表现为「读到了要过一会儿才上报」。
  `MultiTagPolicy=Strongest`（每口只取最强）仍需看完整轮，保留原路径。
- **轮询间隔改为整圈轮次之间停顿**：`pollIntervalMs`（默认 200ms）的界面说明本就是
  「两轮轮询之间的停顿」，实现却放在每个天线口之后 Sleep，8 口一圈白等 7×200ms。
  现 `ReaderPoller` 一圈轮完全部启用天线才按 `pollIntervalMs` 停顿；一圈耗时从约 2.9 秒降到约 1.5 秒，
  标签进入感应区后等到被轮询到的最大延时随之缩短（不改现场配置即生效）。
- **`FindNextAntenna` 硬编码 `% 8`**：口数改用设备 `EffectiveAntennaCount`，超过 8 口的设备不会再只轮前 8 口。

### 验证

- 构建 `RFIDPostPro.App` 0 error；golden `tests/RFIDPostPro.Tests` **375 通过 / 0 失败**。
- 现场日志对照（`2026-12-24/25RunLog.txt`）：读到标签→上传 MES 成功 0~17ms（P99 1ms）、
  上传→MES 回复 0~230ms，软件内部无排队；去重窗口 120 秒为业务策略（同载体同工位 120s 内不重复上报）。

## [0.0.73] — 2026-12-24 去掉 MES 心跳成功日志（不再刷屏实时日志与运行日志）

### 变更

- **移除 MES 保活心跳成功日志**：现场反馈首屏「实时日志」与 `data/logs/*RunLog.txt` 被
  `【上传MES心跳成功】：ALIVE`（默认每秒一条）刷屏，读到标签 / 上传 / MES 回复等业务行全被顶掉。
  - `AppHost` 不再订阅 MES 保活成功事件写日志；`OperationLog.FormatAlive` 与 `IMesClient.AliveSent`
    事件（含 `MesClient` / `MesHttpClient` / `MesNullClient` 上的声明与 `MesClient.RaiseAliveSent`）一并删除。
  - MES 连接状态由顶栏胶囊常显（已连接 / 未连接 / 不上报）；心跳失败仍走 `OnAliveFailed` 断开连接，
    由 `RaiseMesState` 记录断线原因（`保活发送失败：…`），排障不受影响。
- **国际化**：移除 `【上传MES心跳成功】：{0}` 键（`_keys.json` 与 7 个语言包各 1817 条）。

### 测试 / 国际化 / 验证

- 构建 `RFIDPostPro.App` 0 error；协议 golden `tests/RFIDPostPro.Tests` **375 通过 / 0 失败**（删掉心跳日志断言 1 条）；
  `verify_packs.py` 七包全 PASS。

## [0.0.72] — 2026-12-24 天线感应灯墙配置保存后自动刷新（保存映射/设备/通用配置不再显示旧内容）

### 修复

- **灯墙保存映射后不刷新**：`AntennaSenseViewModel` 原先只在 `_host.Settings` 对象引用变化时重建灯格，
  但工位映射 / 设备 / 通用配置保存都是原地改 `AppSettings` 字段再 `SaveConfigOnly`（引用不变），
  导致保存后灯格仍显示旧工位号 / 读点名 / 工位名称 / 启用状态，离开页面再进也不刷新（要重启或导入档案才变）。
  - `AppHost` 新增 `ConfigRevision`（单调递增修订号）：`SaveConfigOnly()` 与通过校验的 `TryApplySettings()` 都递增。
  - `AntennaSenseViewModel.NeedsRebuild()` 同时比较 `Settings` 引用与修订号；`OnNavigatedTo` / `OnTick` 共用该判据
    触发 `RebuildGroups(true)`（保留灯格运行态快照与最近感应历史）。
  - 效果：映射表点「保存修改」/ 批量建线、设备编辑保存、通用配置应用后，灯墙切回即按新映射显示；灯墙激活期间配置变更也会在下一个 200ms 刷新周期重建。

### 测试 / 国际化 / 验证

- 构建 `RFIDPostPro.App` 0 error；协议 golden `tests/RFIDPostPro.Tests` **376 通过 / 0 失败**；
  `_keys.json` 与 7 个语言包无新增/变更文案（各 1818 条，`verify_packs.py` 七包全 PASS）。

## [0.0.71] — 2026-12-24 天线感应灯墙（现场测试）+ 运行日志前缀对齐参考程序

### 新增

- **天线感应灯墙（`App/Views/AntennaSenseView.xaml` + `App/ViewModels/AntennaSenseViewModel.cs`）**：解决"读写器没有指示灯、
  读码读不到时分不清天线有没有感应"的现场排障痛点。
  - **入口**：齿轮菜单 →「排障」→「天线感应」（所有角色含未登录都可用；只读观测页，不改配置、不另开连接）。
  - **灯墙**：按设备分组、按物理天线口（`EffectiveAntennaCount` 1~32，最多 8 列自动折行）铺灯格；每格显示协议天线号（与映射表同口径）、
    读点工位号、读点名和状态徽标：**已感应（绿，保持期间整格绿底）** / 待感应（灰）/ 轮询异常（红）/ 等待轮询 / 设备离线·停用 / 未启用·未映射·未通电（暗）。
    设备头显示名称、地址、启用口数、在线/离线/停用胶囊；设备离线或停用时启用口整组标红/标灰，但不遮挡灯墙（遵循全断线不遮挡原则）。
  - **数据源**：`Business/ReaderPoller` 新增 `TagObserved`（轮询实际解析出标签，**在进入业务管道之前**触发，因此即使标签随后被映射/过滤/去重/上报闸门丢弃，灯也照样亮）
    与 `AntennaPolled`（某口本轮轮询成功/失败；失败带 `Ok=false` + 原因，覆盖设天线无应答/被拒、盘存无应答；快速轮询按全部启用口广播、被动接收按标签应答天线报成功）；
    `AppHost` 转发两个事件。灯墙直接订阅语义事件，**不依赖抓包开关**、无需解析原始报文。
  - **交互**：设备筛选（全部/单台；单台时设备卡占满整宽、灯格放大，顶部统计与明细只算当前筛选范围）；保持时长 1/2/3/5/10 秒（默认 3 秒）；
    「清空记录」重置灯格与明细；采集停止时顶部横幅提示并可一键「启动采集」。
  - **最近感应明细**：时间 / 设备 / 天线 / 工位号 / 载体号（解析不出显示 EPC 短写）/ RSSI / 合并次数 / 原始 EPC（等宽截断，悬停看全文）；
    同一设备+天线+标签 1.2 秒内连续读到合并为一条并累计次数（防止同一盘子被重复事件刷屏）。
  - **线程与性能**：后台事件只入 `ConcurrentQueue`，UI 定时器 200ms 批量出队刷新；离开页面即退订 + 停表；灯格用英文状态枚举驱动 `DynamicResource` 配色，深浅主题自动跟随。
  - **权限**：只读观测页，所有角色（含未登录）都可见可进；调试助手权限口径不变。
- **轮询事件埋点**：`ReaderPoller` 新增 `TagObservedEventArgs` / `AntennaPolledEventArgs`（`Ok`、`Error`），`AppHost.TagObserved` / `AntennaPolled`。

### 变更

- **运行日志前缀对齐参考程序**：`OperationLog` 改为 `【读到标签】：X0028 @ 4106_1（设备一/天线3）`、`【上传MES成功】：@X...`、
  `【重发MES成功】：@X...`、`【MES回复成功】：REC@...` / `【MES回复失败】：ERR@...`、`【上传MES心跳成功】：ALIVE`（保活写出成功时由 `MesClient.AliveSent` 上报，日志锁外写）。
- **诊断事件补齐**：`TagPipeline.TagSkipped` 携带 `CarrierId`（映射/过滤/解析失败时为空），供后续排障界面关联载体号。
- **UiShot 截图工具修复（v0.0.70 落库后的遗留）**：`DemoSeeder.SeedRecords` 不再写已删除的内存 `_all`，改为经 `ReadRecordStore.EnqueueInsert`
  写入 harness 自己的 `data\read-records.db` 后走真实 `DoQuery`；每次截图前清理该演示库；新增灯墙页离屏截图 `docs/images/desktop/10_sense.png`（深色全部设备）
  与 `10b_sense_light.png`（浅色单设备筛选）。

### 测试 / 国际化 / 验证

- 构建 `RFIDPostPro.App`、`tools/UiShot` 0 error；协议 golden `tests/RFIDPostPro.Tests` **376 通过 / 0 失败**；
  `kx_ui_audit.py src --strict` PASS（0 命中）。
- 国际化：`build_keys.py` 重建 `_keys.json` **1818 键**（+59 灯墙文案 / 日志前缀等；移除 3 条已改名的旧日志键），7 个语言包补齐 + 清理旧键，
  `verify_packs.py` 七包全 PASS（各 1818 条）。
- 离屏目检：深色全部设备（6 台设备 × 8 口一屏可见）、浅色单设备筛选（统计/明细随筛选收敛）、另临时渲染「采集已停止 + 单设备离线」状态确认
  提示横幅 / 离线徽标 / 启动采集按钮排版正常（临时截图与测试代码已删除，未入库）。
- 未接真实读写器联调灯墙（沿用项目已知限制：真机行为待现场验证；数据源与生产轮询同一条链路）。

## [0.0.70] — 2026-12-23 读取记录落盘 SQLite：数据查询可跨天查历史、重启不丢

### 新增

- **读取记录持久化（`src/RFIDPostPro.Infrastructure/Storage/ReadRecordStore.cs`）**：复用通讯库
  `Kaleidoscope.Stores.KxSqliteStore`（单写线程队列 + 独立短连接读），落盘到 `data\read-records.db`
  （SQLite，表 `ReadRecords` 18 列 + 4 个索引，文件随 exe 目录部署）。
  - 新增与状态更新事件经 `AppHost.OnRecordProduced` / `OnRecordUpdated` 非阻塞入队（`INSERT OR REPLACE` /
    `UPDATE`，目标行不存在时回退整行插入）；先落库「新增」再入待发队列，保证同一记录的更新不会先于新增执行；
  - 时间按 `yyyy-MM-dd HH:mm:ss.fff`（InvariantCulture，本地时间）存 TEXT，字典序=时间序；范围终点按
    含该整分钟（`To + 1 分钟 - 1 tick`）；载体筛选忽略首尾空白与前导 `X/x`、`instr` 区分大小写；
  - 启动时 `GetMaxId()` 预热记录号，重启后 Id 继续递增不撞主键；保留天数跟随 `Logging.RetainDays`（默认 90），
    启动预热后与每日跨天在后台清理过期记录（`CleanupBefore` 走 Solo 独占事务，等待上限 30 秒）；
  - 库未就绪（注册失败等）安全降级：写返回 false、读返回空，不抛异常；退出时先 `Close()` 排干写队列
    并把 `Log` 置空，再释放日志器；热更配置不重建、不关闭库。

### 变更

- **数据查询页改为按条件查库（`RecordsViewModel`）**：默认查今天全天，支持日期跨天范围 + 载体 / 工位 / 结果
  组合筛选；统计（命中 / REC / ERR / 去重载体数）与当页明细在同一短连接内完成，每页 50 条、按
  `ReadAt DESC, Id DESC` 倒序；查询 / 翻页 / 导出全部在 `Task.Run` 后台执行（SQLite 读同步阻塞，严禁在
  UI 线程直调），`_queryVersion` 丢弃迟到结果；实时事件只在第 1 页且命中当前筛选时本地插顶、状态更新刷新当前行；
  导出按最近一次查询固化的条件导出**全部命中记录**（CSV 保留）；翻页期间记录被清理导致页号越界时自动夹到末页。
- **总览「今日读取」与读取明细弹窗口径**：仍只统计本次运行产生的记录（KPI 与弹窗同源）；弹窗底栏文案改为
  「明细为本次运行的实时快照，历史记录请到「数据查询」页按日期查询」，不再让现场误以为重启丢数据。
- **部署三件套**：新增 `System.Data.SQLite.dll`（引用子模块 `Kaleidoscope/libs` 同一份）+
  `x64\SQLite.Interop.dll` + `x86\SQLite.Interop.dll`；`RFIDPostPro.Infrastructure.csproj` 以
  Content + `CopyToOutputDirectory=PreserveNewest` 随 ProjectReference 自动复制到 `00_ExeBuild` 与 tests 输出。
  发布链 `scripts\build-release.ps1` 补充：Step 5 复制 interop 到混淆目录（缺少即失败，混淆后 golden 会跑仓储测试）、
  Step 6 复制并校验、文件数统计改 `-Recurse -File`、Step 9 `SHA256SUMS` 递归输出相对路径；
  interop 不签名、不进 `integrity.dat`。
- **国际化**：新增/更新文案已进 7 个语言包，`_keys.json` 与 7 包各 1759 键，`verify_packs.py` 七包全 PASS。
- **文档**：`AGENTS.md` / `Docs/00_项目总纲.md` / `README.md` 同步版本号 v0.0.70、存储与部署口径、线程纪律与坑位。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` Debug 0 error；
- `dotnet run --project tests\RFIDPostPro.Tests\RFIDPostPro.Tests.csproj`：**374 通过 / 0 失败**
  （原 257 + 新增 117 条读取记录仓储断言：未注册降级、写入关闭重开、字段 / NULL / 毫秒往返、时间范围含整分钟
  与跨天、载体筛选、工位 / 结果 / 组合筛选、分页与越界、QueryAll、Update 与回退插入、GetMaxId、CleanupBefore、
  重启幂等）；
- `python tools\i18n\verify_packs.py`：7 个语言包全 PASS（各 1759 条）；
- 隔离目录（复制 `00_ExeBuild` 到临时目录，不碰真实运行数据）启动验证：生成 `data\read-records.db`，
  运行日志出现「读取记录库已就绪：…（历史最大记录号 0）」；
- 发布链脚本本轮已同步，但**未重跑全链**（Release / Obfuscar / 签名 / 冒烟留待发布时验证）。

## [0.0.69] — 2026-12-23 发布前全面目检修复：顶栏胶囊残留 + 双菜单互斥 + 静态提示校正

### 修复

- **顶栏导航胶囊残留（库 `KxLiquidGlassBar` V2.11.2）**：从有顶栏 tab 的页面切到「工位映射 / 通用配置 / 调试助手」
  等不在顶栏导航里的页面时，三个 tab 的选中文字已清除，但选中胶囊仍停在上一个 tab。根因是库
  `OnIsActiveChanged` 只在 `IsActive` 变 `true` 时发通知，全部变 `false` 时不发信号，导航条不会重新扫描；
  改为 true/false 都通知，所有子项都不活跃时 `UpdateActiveTarget` 目标宽 0，胶囊立即收起，切回 tab 重新吸附。
- **顶栏账号菜单与设置菜单可同时展开重叠**：`MainWindow.OnAccountClick` / `OnSettingsClick` 打开前先收起另一个
  （含未登录点账号弹登录框时）。
- **调试助手「生产实际发送的字节」悬停提示旧口径**：「末尾 0D 0A 即 CRLF」与当前默认行结束符为空
  （报文末尾无 0D 0A）矛盾，删除该静态 ToolTip（上方已有「换行显示成字面 \r\n」提示），
  并从 7 个语言包清掉该废弃键。
- **主窗口在缩放屏 / 小屏上启动即越界**：`MainWindow.xaml` 写死设计尺寸 1440×900 + `CenterScreen`，
  在 1920×1080@125%（工作区 1536×824 DIP）与 1366×768（工作区 1366×728）上窗口高过工作区，
  顶栏与右上角窗口按钮被顶出屏幕。`MainWindow.OnSourceInitialized` 调库内
  `KxScreenFit.ClampToScreen(this, KxScreenFit.WorkingArea(this))`：只缩不放，把窗口夹进所在屏工作区
  （大屏仍保持 1440×900 设计尺寸，不调等比缩放的 `FitDialog`）。

### 文档与截图

- `tools/UiShot` 新增 `05b_diagnostics_mes.png`（调试助手 › MES 上报分段：实跑一次手动上报，
  本机假 MES 回 `REC@X0028&4101:OK`），README 补图与说明；主流程补装 `DispatcherSynchronizationContext`，
  保证 `async void` 命令续体回到 UI 线程。
- `README.md` / `AGENTS.md` 版本号同步为 v0.0.69；库 `CHANGELOG.md` / `agent-index` 同步 V2.11.2 行为说明。

### 验证

- `dotnet build` Debug 0 error；`tests\RFIDPostPro.Tests` golden 257/257；`tests\LicenseNativeTests` 35/35；
  `python tools\i18n\verify_packs.py` 7 个语言包全 PASS（1755 条）。
- `scripts\build-release.ps1` 全链重跑 EXIT=0，混淆后 golden 257/257；最终产物
  `artifacts\RFIDPostPro-0.0.69-win-x64.zip`（4,241,396 字节，
  SHA256 `4d7887e139a795d142621093c084a3e98c2a38c27bb38f5e61a3f1438caa55a8`）与 `artifacts\SHA256SUMS-0.0.69.txt` 一致。
- 混淆包实机复测（1920×1080@125%）：
  - 最终包：主窗启动 bounds 1440×824 DIP 完全落入工作区（1536×824 DIP），顶栏 / 窗口按钮 / 页脚完整；
    未激活时日志「授权校验未通过（未激活），已拒绝启动采集」，顶栏「未激活」、采集保持停止；
    登录 dev 后在「调试助手 › MES 上报」填 `0028` / `4106_1` 点「手动上报一次」，模拟器回 `REC@X0028&4106_1:OK`，
    `data\pending.queue.json`、`data\dedup.snapshot.json` 仍为空、`appsettings.json` 哈希未变、数据查询页无新增记录；
  - 最终包多语言：ru-RU / th-TH / ug-CN（RTL 镜像）/ bo-CN 重启登录进调试助手 MES 分段目检，无空白块与文字越界；
  - 同版本加入主窗夹紧修复前打包的混淆包：工位映射页顶栏胶囊收起、切回「运行总览」胶囊归位、设置与账号菜单互斥（真实鼠标）、
    深色主题、旧「末尾 0D 0A 即 CRLF」ToolTip 全目录清除均通过。
- 未在本轮复跑真实 1366×768@100% 分辨率切换（窗口夹紧同一 `KxScreenFit.ClampToScreen` 宽/高 `Math.Min` 分支，
  1536×824 DIP 工作区已实测生效）。

## [0.0.68] — 2026-12-23 调试助手新增「手动 MES 上报」+ 调试助手开放给 admin

### 新增

- **调试助手 → MES 上报 → 「手动上报」按钮**：手动填载体号 + 工位号，按**生产同一套上行模板**
  （`MesMessageCodec.BuildUpText`，模板/编码/行结束符/成败关键字全取当前 MES 配置）组帧，
  独立 TCP 连接发给 MES，把**回复原文 + 本次发出的字节（文本与 HEX）**原样显示在界面上。
  现场验证 MES 通讯不必再叫人去某个工位放盘子。
  - 不写采集记录、不进待上报队列、不改配置，测试帧不污染数据查询与生产队列；
  - 发送前自动暂停生产 MES 连接（服务端常限制单连接，否则第二条连接会被 RST 误判成"连不上"），
    跑完自动恢复（与「报文对照诊断」同一套 `PauseMesForDiagnostics` / `ResumeMesAfterDiagnostics`）；
  - 结论语气只看机器可读 `MesSelfTestResult.Tag`（`reply-ok` / `reply-err` / `closed-no-reply` …），
    不看中文文案；收发帧同时进报文流（筛选里按「MES 自测」通道可单独看）。
- **组帧纯函数 `MesSelfTest.TryBuildManualReportBody`**：把「输入校验 + 生产模板渲染」抽成可单测的
  纯逻辑（空载体号 / 空工位号直接拒绝，前导零与出站 `_1` 后缀原样保留），界面只负责取值与展示。

### 权限

- **调试助手开放给 admin**：现场负责人（admin）也需要自己排查「MES 通不通 / 读写器连不连上」，
  不必每次等厂商到场。权限口径收敛到 `UserRolePolicy`（`Domain/Entities/UserAccount.cs`）单点定义：
  - `CanUseDiagnostics`：dev + admin；
  - `CanUseDeveloperTools`：仅 dev（工位映射 / 通用配置 / 项目档案导入导出属"建线改配置"）。
  `MainViewModel` 新增 `CanUseDiagnostics` 属性并接入三处门禁（页面切换、账号变化回落、设置菜单显隐）；
  设置菜单把「调试助手」从「配置（仅 dev）」区移到新的「排障」分组，角色胶囊由「开发者」改为「排障」。

### 国际化

- 新增 15 条文案（手动上报按钮/结论/回复/发送预览等）已进 7 个语言包（共 1756 条），
  `verify_packs.py` 全部 PASS。
- **踩坑记录**：`bo-CN.json` / `ug-CN.json` 的现有译文是逐条人工维护的完整表，而 `bo_part1~5` /
  `ug_part1~5` 只覆盖其中约 47%；重跑 `build_bo.py` / `build_ug.py` 会把未覆盖的键回填成中文原文
  （等于砸掉上千条译文）。**新增文案只能直接追加进这两个 JSON**，不要为了一条新键重建整包。

### 验证

- `tests\RFIDPostPro.Tests`：**257 通过 / 0 失败**（原 244 + 新增 13 条：组帧口径/前导零/`_1` 后缀/
  自定义模板与 `{seq}`/空值拦截/端到端假 MES 判 REC/角色权限矩阵）。
- `tests\LicenseNativeTests`：35 通过 / 0 失败。
- 混淆后 golden：257 通过 / 0 失败（与未混淆版同数）。
- 发布包解压实跑 + 篡改 `integrity.dat` / 删除清单反测：`SelfCheck=-6`、采集被拒。

## [0.0.67] — 2026-12-23 加固脚本全部沉淀进库（混淆入口通用化 + 改名不可读 + native 增量修复）

### 变更与修复

- **加固工具链迁入子模块（宿主不再保留副本）**：删除 `native/KxSecurityNative/`、`scripts/build-native.ps1`、
  `tools/IntegritySigner/`，改用库侧 `ThirdParty/Kaleidoscope/native/KxSecurityNative`、`Tools/build-native.ps1`、
  `Tools/IntegritySigner/`。五个 csproj 的 `BuildNativeSecurity` 目标改调库脚本并显式 `-OutDir 00_ExeBuild`；
  换项目接入不再重写脚本（签名/清单/混淆/native 构建全在库里）。
- **混淆配置入库**：`artifacts/obfuscar.xml`（被 `.gitignore` 忽略、换机即丢）迁为 `scripts/obfuscar.xml`，
  路径全部占位符化（`%IN_PATH%` / `%OUT_PATH%` / `%LOG_FILE%` / `%FRAMEWORK_PATH%`），由库新增
  `Tools/obfuscate-host.ps1` 替换后执行并断言（敏感明文消失 / 契约名保留 / `KX_DEV_LICENSE` 不存在）。
- **混淆强度提升**：两套配置（宿主 + 库内模板）加 `UseUnicodeNames=true`，类型/成员名改为不可读 Unicode
  （反编译只能看到 `?` / `??` 一类字形）；实测 `SuppressIldasm` 在 Obfuscar 2.2.50 不产出模块属性，未写入配置
  （不留「写了但没生效」的假防线）。
- **修复 `build-native.ps1` 增量误跳过**：stamp 原只记源指纹，Debug/Release 共用 `-OutDir`（`00_ExeBuild`）时
  后一档会覆盖同名 DLL，再构建另一档会误判「已是最新」而留下错档产物。改为两行 stamp（源指纹 + 产物 SHA256），
  任一不符即重编；实测连跑两次第二次正确跳过。
- **修复 `harden-release.ps1` 对全量改名宿主的误报**：新增 `-AllowRenamedPublicApi`——宿主把 `Kaleidoscope.dll`
  与自家程序集放进同一批 Obfuscar 全量改名时，`LicenseGate`/`IsProductionAllowed` 必然被二次改名，原正向断言会
  直接判发布链失败；新增 `-SkipNative`——发布链要求「native → signtool → 签清单」顺序时，避免 harden 内部重编
  guard native 改掉已签名文件的哈希。

### 验证

- `scripts\build-release.ps1` 全链通过：Release 构建 → 库工具混淆 → guard native → signtool → `integrity.dat`
  → 混淆后 golden → zip → 解压冒烟（主窗口在位）。
- `tests\RFIDPostPro.Tests`：未混淆 244/244、混淆后 244/244（含 MES 假服务器 / 回环 / ERR 节流等 mock 链路）。
- `tests\LicenseNativeTests`：35/35（指纹 / 挑战 / 设备码 / 五态状态机 / 回拨 / 激活全链路）。
- 反向验证：篡改 `integrity.dat` 签名 1 字节、删除 `integrity.dat`，两种情形启动后均 `SelfCheck=-6`、采集被拒
  （日志 `[License] 自校验未通过，返回码=-6`）。
- 发布包解压实跑 10 秒：主窗口正常；`appsettings.json`（6 设备 / 24 工位）、`data/users.json`、
  `data/login-history.json` 正常读写；未激活时门禁正确拒绝启动采集。
- 产物：`artifacts\RFIDPostPro-0.0.67-win-x64.zip`（SHA256 见 `artifacts\SHA256SUMS-0.0.67.txt`）。

## [0.0.66] — 2026-12-23 总览工位状态取消「停滞」档（≥30 秒统一「空闲」）

### 变更与修复

- **总览工位状态取消「停滞」，≥30 秒统一「空闲」**：`MainOverviewViewModel` 删除 `HoldIdleSeconds` 与
  `RefreshState` 的 `idleSeconds` 参数及停滞（`Warn`）分支；`RefreshState(now)` 只保留一档 30 秒阈值
  （常量 `HoldActiveSeconds` 收口到 `StationRowViewModel`，Tick 与 `RegisterRead` 共用，不再出现第二处字面量 30）：
  <30 秒 `Ok`/在读，≥30 秒（含本次运行从未读到）`Idle`/空闲。`StationRowViewModel` 删除 `Warn` 语义映射
  （`StatusTag` / `RowKind` 只保留 Ok/Ng/Plain 与 Ng 色条），三个调用点同步改签名。
- **断线判定口径修复**：`IsStationOffline()` 增加 `m.Enabled` 过滤，只认启用且已映射读点（与 `CountAntennas` 同口径）；
  停用读点即使挂在在线设备上也不再算「有连接」，避免同站双读点临时关一个时掩盖启用读点离线、漏报断线。
- **跨天读取时间补日期**：`LastTimeText` 当天仍显示 `HH:mm:ss`，跨天（昨天及更早）显示 `MM-dd HH:mm:ss`；
  `ResetTodayCount()` 在日切时通知 `LastTimeText` 重算（纯数字格式，不新增语言键）。
- **界面图例与表脚**：`MainOverviewView.xaml` 图例与 ToolTip 改为「30 秒无读取=空闲」，行左侧色条去掉 `Warn`
  分支；表脚统计改为「在读 N · 空闲 N · 断线 N」（有未接入站时追加「· 未接入 N」）。
- **设计稿同步**：`Docs/ui_design_mockups_v2.html` 图例去掉「· 5 分钟=停滞」、示例行「停滞」改「空闲」、
  表脚示例统计与 `data-points` 同步。
- **文档沉淀**：`Docs/00_项目总纲.md` §5.1 更新为四态判定（未接入 → 断线 → 空闲[从未读到] → 在读[<30 秒] →
  空闲[≥30 秒]），断线只认启用且已映射读点、跨天读取时间带日期、阈值清单与表脚口径同步；
  `AGENTS.md` 坑位表条目改为「取消超时/停滞」并补断线口径坑位。
- **国际化**：`build_keys.py` 重建为 1741 键（删「30 秒无读取=空闲 · 5 分钟=停滞」「在读 {0} · 空闲 {1} · 停滞 {2} · 断线 {3}」
  「停滞」，新增「30 秒无读取=空闲」「在读 {0} · 空闲 {1} · 断线 {2}」）；7 个语言包补齐新译文并清理旧键；
  `bo_part3.py` / `bo_part4.py` / `ug_part4.py` / `ug_part5.py` 分片同步。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj`：0 error（1 条既有 `System.IO.Ports` 警告）。
- `dotnet run --project tests\RFIDPostPro.Tests\RFIDPostPro.Tests.csproj`：244 通过 / 0 失败。
- `python -X utf8 tools\i18n\verify_packs.py`：7 个语言包全 PASS（各 1741 条）。
- `tools\LocSwitchTest`：同一窗口 zh-CN → en-US → ug-CN(RTL) → zh-CN 四步 `ALL PASS`。
- 离屏截图重生成并目检：
  - `tools\UiShot` → `Docs/images/desktop/01_overview.png`、`07_overview_light.png`（深/浅色总览：新图例、表脚「在读 4 · 空闲 20 · 断线 0」）；
  - 跨天日期显示：临时把演示工位 `4109` 设为昨天 15:21:43 离屏截图，`12-22 15:21:43` 在列宽内完整显示、状态「空闲」，验证后还原演示数据并重跑正式截图；
  - `tools\LocShot` → `Docs/images/i18n/main_*.png` / `appearance_*.png` 8 语言 16 张（新图例各语种正常、页脚 v0.0.66）。

## [0.0.65] — 2026-12-23 总览工位状态取消「超时」档（≥5 分钟统一「停滞」）+ 状态判定口径入档

### 变更与修复

- **总览工位状态取消「超时」，原「≥30 分钟=超时」并入「停滞」**：`MainOverviewViewModel` 删除 `HoldTimeoutSeconds`
  与 `RefreshState` 的 `timeoutSeconds` 参数及超时分支，`RefreshState(now, activeSeconds, idleSeconds)` 只保留
  30 秒 / 5 分钟两档；≥300 秒统一 `Warn`/停滞，表脚「停滞」自然涵盖原超时工位。三个调用点同步改签名。
- **界面图例与 ToolTip**：`MainOverviewView.xaml` 改为「30 秒无读取=空闲 · 5 分钟=停滞」（不再出现「超时」）。
- **设计稿同步**：`Docs/ui_design_mockups_v2.html` 图例去掉「· 30 分钟=超时」，示例行状态「超时」改「停滞」
  （行样式 `ng`→`warn`），表脚示例统计同步。
- **文档沉淀**：`Docs/00_项目总纲.md` 新增 §5.1「运行总览：工位状态标签判定标准」——判定优先级（未接入 → 断线 →
  从未读到空闲 → <30 秒在读 → 30 秒~5 分钟空闲 → ≥5 分钟停滞）、数据来源（只认生成读取记录的时刻，与 MES 返回
  ERR 无关）、跨天保留 `_lastReadAt`、重启清零、同站双读点合并口径；并注明状态标签是本项目首版自建的展示口径
  （v0.0.1 即有，出自本项目 UI 设计稿），**不是旧线程序逻辑**（旧线 LabVIEW 老程序无此判定）；`AGENTS.md` 坑位表补条目。
- **国际化**：`build_keys.py` 重建成 1742 键（新增短图例键、移除旧长图例键与废弃的「超时」键）；7 个语言包补齐
  新图例译文并清理旧键，顺手修 zh-TW「停滞」错字（`停滌`→`停滯`）；`bo_part4.py` / `ug_part4.py` 旧图例键同步改新。
  **删除 `tools/i18n/patch_fixed_labels.py`**（硬编码旧译文，重跑会回退已修译文并把废弃的「全部级别」加回清单）。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj`：0 error（1 条既有 `System.IO.Ports` 警告）。
- `dotnet run --project tests\RFIDPostPro.Tests\RFIDPostPro.Tests.csproj`：244 通过 / 0 失败。
- `python -X utf8 tools\i18n\verify_packs.py`：7 个语言包全 PASS（各 1742 条）。
- `tools\LocSwitchTest`：同一窗口 zh-CN → en-US → ug-CN(RTL) → zh-CN 四步 `ALL PASS`（即时生效、方向恢复）。
- 离屏截图重生成并目检：
  - `tools\UiShot` → `Docs/images/desktop/01_overview.png`、`07_overview_light.png`（深/浅色总览：新图例、在读/空闲/停滞状态、表脚）；
  - `tools\LocShot` → `Docs/images/i18n/main_*.png` / `appearance_*.png` 8 语言 16 张（顺带把 v0.0.50 旧图刷新到当前版本，图例各语种正常、RTL 与字体无异常）。

## [0.0.64] — 2026-12-23 本地化显示修复：筛选下拉即时刷新 + 弹窗标签列自适应

### 修复

- **数据查询页工位/结果筛选下拉切语言后仍显示中文**：`StationOptions` / `ResultOptions` 从字符串 + `FilterValueConverter`
  （一次性 `Loc.T` 转换，语言切换不重算）改为 `LocalizedOption`（`Key` 稳定比较 + `Display` 通知刷新），
  `RefreshLanguage()` 调 `LocalizedOptions.RefreshAll`；删除 `FilterValueConverter` 与 `App.xaml` 中的 `FilterValue` 资源。
- **MES 服务器弹窗英文标签被裁首字母**（`Transport mode`→`ansport mode`、`Reporting timeout`→`orting timeout`）：
  `MesDialog.xaml` 标签列由固定 `Width="104"` 改为 `Grid.IsSharedSizeScope` + `Width="Auto" MinWidth="104" SharedSizeGroup="MesLabel"`
  （标签 `TextWrapping="Wrap" MaxWidth="190"`），按当前语言最长标签自适应；说明区放入同一共享列布局，与输入列左缘对齐。
- **日志与数据弹窗同类问题一并修复**：4 处固定 `104` 标签列改共享尺寸（`SharedSizeGroup="LogsLabel"`）；
  「高频开关，仅排障时打开」加 `TextWrapping="Wrap"`；「清空前会二次确认」移到按钮下方第二行，英文不再被挤出可见区。

### 验证

- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj`：0 error（1 条既有 `System.IO.Ports` 警告）。
- `python tools\i18n\build_keys.py`：1743 键；`verify_packs.py`：7 个语言包全部 PASS。
- 实机截图目检（1920×1080 / 125%）：中文、English、ไทย 三语下数据查询筛选下拉、MES 服务器弹窗、日志与数据弹窗显示完整。
- 发布链 `scripts\build-release.ps1` 重新生成 `artifacts/RFIDPostPro-0.0.64-win-x64.zip`。

## [0.0.63] — 2026-12-22 授权加固：授权核下沉 native + 发布链完整性/签名 + 混淆范围补齐

> 按 `Docs/01_反编译防护与授权加固方案.md` 落地离线加固（D1=B 不做在线租约：工厂常无网）。
> 目标是把"改 1 条 IL 就解锁"抬到"逆向 native + 过自校验/反调试 + 多点 patch"。

### 新增与修改

- **新增纯 native 授权核 `native/KxSecurityNative/`（C++ x64 DLL，`/MT`，无 PDB，`.def` 序号 NONAME 导出）**：
  - 设备指纹（MachineGuid + WMI 主板/磁盘/CPU 序列 → SHA256 前 4 字节）、ECDSA P-256 验签（CNG BCrypt）、
    Crockford Base32、payload/设备码、五态状态机、ini+注册表+exe 时间防回拨水位、激活/清激活；
  - `KxLicCheckFeature(featureId, nonce, token)`：按 feature 独立判定并返回 16 字节 HMAC 令牌；
  - `KX_RELEASE_GUARD`（仅发布链启用）：`integrity.dat` 清单 ECDSA 签名 + 7 个自家文件 SHA256 校验（5 分钟缓存）
    + 反调试（IsDebuggerPresent / CheckRemoteDebuggerPresent / NtQueryInformationProcess / DR0~DR3，200–800ms 限频软失败延迟）；
  - 开发构建为非 guard 版（不拦调试器），Debug 自动授权兜底仅 `#if DEBUG`。
- **库 `Kaleidoscope.Security` 改薄封装**（`ThirdParty/Kaleidoscope`）：
  - `LicenseGate.cs` 只做配置同步/状态映射/调试兜底，全部判定走 `KxNative`（`LoadLibraryEx` 绝对路径 + 序号 `GetProcAddress` + 手动封送）；
  - `LicenseCodec.cs` 仅保留常量与设备码转发；**删除 `LicenseStateIni.cs`**；
  - `LicenseCodec.Full.cs`（原完整编解码）与 `LicenseIssuerCore.cs` **不再编进主库**，只供签发工具/IntegritySigner 源码链接；
  - `LicenseBridges.cs` 删除公开 mock 开关（`IsMockLicensedProvider`/`IsMockLicensed`）。
- **多点授权校验**：`AppHost.Start()` → `CheckFeature(1)`；`MainViewModel.OnSecondTick()` / 切换采集 / 激活恢复 → `CheckFeature(2/1)`；
  `ResendScheduler` 发送前 → `CheckFeature(3)`（`EnforceLicense` 仅 AppHost 装配时置 true，单元测试直建保持 false）。
  `CheckFeature(4/5/6)` 预留给导出/保存配置/诊断（未强制拦截，避免未激活时无法先配置/排障）。
  `IsProductionAllowed()` 改为每次问 native 轻量 `KxLicIsAllowed`（含到期/完整性/调试器）。
- **构建集成**：`scripts/build-native.ps1`（定位 VS `vcvars64.bat`、命名互斥 + 源指纹 stamp 增量）；
  `RFIDPostPro.App` / `UiShot` / `LocSwitchTest` / `LicenseNativeTests` 的 csproj 在 `Build` 前自动调用并复制 `KxSecurityNative.dll` 到输出目录；
  `00_ExeBuild\KxSecurityNative.dll` 随 exe 同级部署。
- **发布链 `scripts/build-release.ps1` 升级**：Release 构建 → Obfuscar → **ReleaseGuard native** → 代码签名
  （无证书时自动生成自签开发证书 `%USERPROFILE%\.rfidpostpro\rfidpostpro-dev.pfx`；支持 `-CertPfx/-CertPwd`/环境变量/`-SkipSign`/`-TimestampUrl`）
  → **`integrity.dat`**（签名后文件哈希清单，用签发私钥 ECDSA P-256 签名，`tools/IntegritySigner`）
  → 混淆后 golden 用例 → 组装（含 `integrity.dat`）→ zip → 解压冒烟 → `SHA256SUMS`；
  禁止分发检查加 `LicenseIssuer*` / `*.cs`；发布包不得出现 `LicenseIssuerCore`（实测 ilspycmd 无此类型）。
- **混淆配置 `artifacts/obfuscar.xml`**：新增 `Kaleidoscope.dll` 模块，只混淆 `Kaleidoscope.Security` 薄封装，
  其余通讯/相机/模型/配置/工具命名空间保持原名（避免 DataContract/XAML/设备序列化契约被改名）；
  App 层保留 Views/ViewModels/Converters/Controls/Services.Localization（XAML 绑定面），只混淆 `App.Services` 其余类型；
  `Kaleidoscope.UI.dll` 不参与混淆（控件模板/依赖属性名契约）。
- **版本与文档**：`0.0.62 → 0.0.63`（csproj / MainViewModel 兜底 / README 徽章）；同步 `AGENTS.md`、`README.md`、
  `Docs/00_项目总纲.md`、`Docs/01_反编译防护与授权加固方案.md`（决策 D1–D4 + 进度）、库 `CHANGELOG.md`（V2.10.10）。

### 验证

- `tests/RFIDPostPro.Tests`：**244 通过 / 0 失败**；混淆后同一套 golden 仍 **244 通过 / 0 失败**。
- 新增 `tests/LicenseNativeTests`：**35 通过 / 0 失败**——native 指纹逐字节等于旧 WMI 实现、挑战/设备码一致、
  五态状态机 + 时钟回拨 + 清激活 + 产品隔离 + 指纹不符 + 防重放 + 过期码 + 真实签发激活全链路 + CheckFeature。
- 发布包 guard 实测（zip 解压 + 临时校验 exe）：完整包 `selfcheck=0`；篡改任一受保护文件/删改 `integrity.dat` → `selfcheck=-6`、
  `allowed=0`、`check_feature=-6`；guard 下签发码激活 → `state=1 days=30 allowed=1 feature1=0`（含非零令牌），激活后篡改 → 立即失败。
- `verify_packs.py` 七包全 PASS；`UiShot` 全页渲染通过（截图更新）；`LocSwitchTest` 四步切语言/RTL 全 PASS；
  Debug 冒烟窗口正常；`third-party` 的 `LicenseIssuer` 与 `Kaleidoscope.Security` 工程可编译。

## [0.0.62] — 2026-12-22 总览设备卡片：天线口启用数加图标常显（断线也能看到口数）

### 修改内容

- **设备卡片右上角加天线图标 + 天线口启用数常显**：原来 `DeviceTileViewModel.AntennaText`
  把"状态"和"数字"塞在同一个字段——断线/停用只显示状态、看不到口数，在线才显示 "6/8"，
  现场排查断线时看不到这台设备配了几个天线口。现在：
  - 数字改为 `启用口数/物理口数` 常显（`AntennaText`），并在前面加自绘射频信号图标
    （`AntennaGlyph` / `AntennaDot`，16 网格 Path：两道同心弧 + 天线杆 + 杆顶小球；
    不依赖字体码位，避免 Segoe MDL2 版本差异变豆腐块；13px 下清晰可辨）。
    尝试过"三角信号塔"——13px 下会被看成警告标志 ⚠，已弃用。
  - 状态拆到 `StatusText`（"断线" / "停用" / 在线为空串），挪到卡片第二行 IP 右侧；
    图标与数字颜色跟随设备状态（在线灰 / 断线红 / 停用灰）。
  - 顺便修掉口数分母写死 `/8`：改用 `ReaderConfig.EffectiveAntennaCount`（1~32 口），
    统计启用口时只数物理口范围内的映射行（`m.Index < total`）。
  - 悬停提示 `AntennaToolTip`（`{0} / {1} 个天线口启用`，复用已有语言键）、
    无障碍名 `AntennaAutomationName`（带设备名，同页 6 台设备的 "6/8" 才唯一定位）。
  - 复用键无新增文案：`断线` / `停用` / `{0} / {1} 个天线口启用` 均已在 7 个语言包内。
- **验证**：`dotnet build src\RFIDPostPro.App` 0 error；UiShot 离屏截图（深/浅色）+
  真实程序全断线截图目检（红图标 + 红 "8/8"，第二行红色"断线"）。
- **文档**：`AGENTS.md` 坑位表补一条；`README.md` 版本徽章、`Docs/00_项目总纲.md` 版本基线与已实现小节同步。

## [0.0.61] — 2026-12-22 日志去掉等级机制 + 全部启用读点上报（确认表 G 列更正）

### 修改内容

- **日志不分等级**：按现场要求彻底移除日志等级机制——
  `DailyFileLogger` 只保留 `Write(string)` / `Write(string, Exception)`，统一追加到 `{日期}RunLog.txt`
  （行首只有 `yyyy-MM-dd HH:mm:ss.fff`，不再带 `[INFO]` / `[WARN]` / `[ERROR]` 标记），不再双写 `ErrorLog.txt`
  （`CleanupOldFiles` 仍清理历史遗留的 `RunLog` / `ErrorLog` 过期文件）；
  删除 `LoggingSettings.MinLevel` 与 `00_ExeBuild/appsettings.json` 的 `Logging.MinLevel`；
  实时日志面板与「日志与数据」弹窗去掉级别下拉、等级列、按等级着色、级别/合计计数，设置页去掉「最低级别」；
  `LogsViewModel` 只按关键词筛选；`AppHost` / `MainViewModel` / `DiagnosticsViewModel` / `App.xaml.cs`
  全部日志调用统一为 `_logger.Write(...)`（Kaleidoscope `LogHelper` 接管日志也统一写 RunLog）。
- **疑似非本线标签告警静默**：删除 `TagPipeline.NoticeInvalidCarrier` 与节流字段；超 `carrierMaxLength`
  的标签仍丢弃、不生成记录、不上报 MES，只计 `TagSkipped(InvalidCarrier)`，不再写日志、不弹通知（拦截口径不变）。
- **上报口径更正：全部启用读点都上报**（含缓存位）：
  - `DefaultSettingsFactory` 48 口种子：46 个启用口 `ReportEnabled = true`（原 23 个缓存位为 `false`），
    2 个空口（`4107 空` / `4110 空`）保持 `Enabled=false, ReportEnabled=false`；
    `00_ExeBuild/appsettings.json` 同步 23 处 `ReportEnabled` false→true；
  - 批量建线：删除弹窗「上报读点」输入项、`BatchBuildOptions.ReportPointIndex`、
    `BatchBuildDialogViewModel.ReportPointText` 与相关校验；生成时所有读点 `m.ReportEnabled = true`，
    预览文案改为「所有启用读点均上报」；
  - 《天线逐口确认表》`Docs/天线逐口确认表.xlsx` 用 Excel COM 原地把 46 个启用行 G 列「是否上报」
    改「是」（23 处 `否→是`），第 15/21 行两个空口保持「否」；仅 G 列 23 格变化，其余单元格/样式/合并/数据验证不变；
  - 映射页表头/行内「上报」提示改为「默认所有启用读点都上报，仅排障时可临时关闭」。
- **测试/国际化/文档**：`tests` 更新为 46 个启用且上报读点、缓存位 `4101` 生成记录并上报 `@X0028&4101:OK`、
  `SuppressedCount = 0`，共 **244 通过 / 0 失败**；`build_keys.py` 键清单 1743 条、7 个语言包补齐并清理旧键，
  `verify_packs.py` 全 PASS；同步 `Docs/00_项目总纲.md`、`AGENTS.md`、`README.md`。
- **发布脚本**：新增 `scripts/build-release.ps1`（Release 构建 → Obfuscar 混淆 → 混淆后测试 → 打包 zip →
  解压冒烟 → SHA256SUMS）；本轮发布包 `artifacts/RFIDPostPro-0.0.61-win-x64.zip`。

## [0.0.60] — 2026-12-22 读点名称按进/出站规范 + 确认表列名「芯片号」

### 客户确认（2026-12-22）

- 读点名称按红框规范：双读点站第 1 个读点 = `进站（原读点类型）`，第 2 个读点 = `出站（原读点类型）`；
  只有一个启用读点的 7/10 号站没有进站/出站，保留原工艺名（`口子胶` / `重合机进料`）；空口为 `空`。
- 确认表 D 列表头「工位号」改为「芯片号」（软件内字段仍叫工位号 / `StationId`，上报报文不变）。

### 修改内容

- **客户表格**：`Docs/天线逐口确认表.xlsx` 用 Excel COM 原地修改 D1 为「芯片号」，
  F 列 42 格改为新读点名（`进站（缓存）`、`出站（人工）`、`出站（螺丝机）`、`出站（重合机出料）` 等；
  9 号站 `进站（人工）`/`出站（缓存）`；23 号站 `进站（缓存）`/`出站（缓存）`）；行 2/3 已是规范保持不动；
  7/10 号站单读点与空口行保持原样；F 列宽 13.44→20（保证 `出站（重合机出料）` 完整显示）；
  除 D1 与 F 列外 0 差异，样式/合并/数据验证不变。
- **默认设置**：`DefaultSettingsFactory` 的 48 口 `AntennaSeed` 读点名同步新口径；
  `00_ExeBuild/appsettings.json` 的 48 口 `PointName` 同步（44 个变化，其余 4 个为单读点工艺名/空口）。
  `PointName` 只用于界面辨识与排障，不进 MES 报文，`StationId` / 上报开关不变。
- **注释同步**：`ReaderConfig`、`StationsViewModel` 中读点名示例与说明更新为新口径。
- **测试/截图/文档**：新增 16 条断言（含 48 口读点名称全表规则扫描：进站 22 / 出站 22 / 单读点站 2 / 空口 2），
  共 **242 通过 / 0 失败**；重跑 UiShot 更新 README 截图；同步 `AGENTS.md`、`Docs/00_项目总纲.md`、`README.md`。

## [0.0.59] — 2026-12-22 新工位号口径：产线标识 41 + 进站 `41XX` / 出站 `41XX_1`

### 客户确认（2026-12-22）

- 客户 MES 要的"芯片号"就是《天线逐口确认表》的**工位号**：本线增加产线标识前缀 `41`
  （后续其他线可能是 `42`/`43`，软件不写死 41），站级基础号 `4101`~`4124`。
- 同一站两个有效读点：第 1 个读点（进站）= `41XX`，第 2 个读点（出站）= `41XX_1`；
  **像 7 号站（口子胶）/ 10 号站（重合机进料）这种只有一个启用读点的站没有进站/出站之分，直接 `41XX`
  （空口行同号，不带 `_1`）**。上报报文沿用旧线程序做法：映射里的读点级工位号原样进 `@X{载体}&{工位号}:OK`。

### 修改内容

- **客户表格**：`Docs/天线逐口确认表.xlsx` 已用 Excel COM 原地批量更新 D 列 48 个工位号
  （`4101` / `4101_1` … `4124` / `4124_1`；7 号站两行 `4107`，10 号站两行 `4110`），
  保留原有文本格式（`@`）、列宽、样式、12 处合并单元格与「是,否」数据验证；除 D 列外 0 差异。
- **通用换算**：新增 `Domain/Entities/StationIdFormat.cs` —— `BaseOf()` 去掉末尾 `_数字` 得到站级基础号，
  `ForReadPoint()` 按站内读点序生成 `41XX`、`41XX_1`、`41XX_2`…；适用于 42/43 等任意前缀。
- **默认映射与运行配置**：`DefaultSettingsFactory` 与 `00_ExeBuild/appsettings.json` 同步为站级
  `4101`~`4124`、48 口逐口读点号（空口仍停用、上报开关不变，23 个上报读点保持）；
  `Stations` 站表只存基础号，`AntennaMapping.StationId` 存读点级上报号。
- **站级归类**：总览工位行/今日明细/读点数/离线判断、映射页校验与补站（不再给 `_1` 补站）、
  工艺路线校验（按基础站匹配）统一经 `StationIdFormat.BaseOf()` 归一，出站记录归入所属站且不漏计。
- **数据查询**：工位筛选下拉改为实际启用的读点级工位号（`4101`、`4101_1`…），进站/出站可分别筛选；
  记录、运行日志、CSV 导出与 MES 报文仍保留完整读点级工位号。
- **批量建线**：起始工位号默认取当前站表首站（出厂 `4101`，换线可直接填 `4201`/`4301`），
  第 2 个读点起自动加 `_1`、`_2`…；站表只建基础站；预览与提示文案同步。
- **探针/试算/演示**：`MesProbeRunner` 加 `_1` 前先取基础站号（避免已带后缀时拼出 `4101_1_1`），
  客户原例更新为 `0028&4106_1`；`ProtocolViewModel`、`DiagnosticsViewModel`、`MesSimulator`、
  `UiShot/DemoSeeder` 示例同步为 `41XX` / `41XX_1` 口径。
- **文档与测试**：新增 44 条单测（默认 24 站 / 48 口 / 46 启用 / 23 上报，进站/出站/单读点站端到端报文、
  站级归属、路线校验、探针后缀），共 **226 通过 / 0 失败**；同步更新 `AGENTS.md`、`Docs/00_项目总纲.md`、`README.md`、
  `MesSimulator/README.md`；9 条文案改动补齐 7 个语言包（`_keys.json` 1751 条），`verify_packs.py` 七包全 PASS。

## [0.0.58] — 2026-12-21 MES 6001 对齐旧线现场口径：无换行帧 + 每秒 `ALIVE` 保活 + ERR 节流

### 背景（2026-12-19 / 12-21 现场日志与抓包）

- **旧线现场抓包**（`Docs/抓包旧线程序.pcapng`，10:58~11:10，起点在建连之后）：主线
  `10.30.0.150:49875 ↔ 10.254.0.12:6001` 持续 541.897 秒**无 RST**；客户端 945 个 payload 中
  **538 个是 5 字节裸 `ALIVE`**（无换行、约 1 秒一条），**407 条业务帧全部不带 `\r\n` / `\n`**、
  以 `:OK` 结尾；服务端对 407/407 条业务帧均回 **19 字节**（`ERR` + 原报文 + 空格补齐到 19 字节），
  对 `ALIVE` 只回 TCP ACK、无应用层回包。另一条短连接建连后收到 16 字节 `Connect Success!` 欢迎语
  （无换行），与 12-21 日志中 `Connect Success!ERR@...` 的粘包现象一致。
- **12-19 我方程序两份抓包**：空闲 10 秒被对端 FIN；发任意一帧即 1.28~4.08 ms 被 RST；
  **无换行的 `@X1871&0013:OK` 与旧线逐字节相同仍被 RST**，证明"换行导致 RST"不成立，
  6001 至少存在服务状态/进程差异（需 MES/IT 确认）。
- **12-21 运行日志**（09:13 起）：`RetryOnReject=false` 时收到 `ERR` 后调度器出队即取下一条，
  5.5 秒集中补发断线积压 2604 条，随后 09:13:29 起出现大量对端关闭重连；高频发送是断开诱因之一。

### 修复：对齐旧线现场程序实测通讯口径（同时消除发送风暴）

- **默认无换行业务帧**：`mes.lineEnding` 默认由 `\r\n` 改为留空（`MesMessageCodec.DefaultLineEnding = ""`），
  上行按配置决定是否补结束符；仍兼容 CRLF / LF / `HEX:03` 配置与按行回包。
- **`ALIVE` 保活**：`MesClient` 连接建立后按 `mes.aliveIntervalMs`（默认 1000）原样发送
  `mes.aliveText`（默认 `ALIVE`，5 字节、不追加行结束符），断线重连后自动恢复、收尾停止；
  `aliveEnabled` 可关闭。
- **分帧兼容**：`MesMessageCodec` 收到数据时剥离 `Connect Success!` 欢迎语（含与首条 `ERR@` 粘包）；
  无换行模式下按 `REC` / `ERR` 头识别完整帧、兼容 19 字节空格填充，并在读超时/退出时
  `FlushPending` 冲刷已收齐的待判定帧，不把半截包当完整应答；保留 CRLF/LF/`HEX:03` 分帧。
- **ERR 节流**：`ResendScheduler` 在 `RetryOnReject=false` 且收到 `ERR` 时按 `mes.errThrottleMs`
  （默认 1000ms，0=不节流）等到下一条上报的最小间隔，避免毫秒级清空积压队列形成发送风暴。
- **配置与界面**：`MesSettings` 新增 `AliveEnabled` / `AliveIntervalMs` / `AliveText` / `ErrThrottleMs`
  及校验；通用配置页「MES 对接」接入 4 个字段与提示文案；MES 自测/探针默认取当前配置行结束符。
- **模拟器**：`tools/MesSimulator` 重写为字节流模拟器：支持裸 `ALIVE` 计数不回复、无换行业务帧 /
  带换行业务帧混流、`REC`/`ERR` 默认无换行 + 19 字节空格填充、`--crlf` 按行模式、
  `--welcome` / `--welcome-glue` 复现欢迎语与粘包。
- **国际化**：新增 14 条配置/校验/日志文案，`_keys.json` 重建为 1751 条，7 个语言包补齐且
  `verify_packs.py` 七包全 PASS。

### 验证

- `tests/RFIDPostPro.Tests`：**182 通过 / 0 失败**（含旧线口径默认分帧、无换行收发、`ALIVE` 保活、
  欢迎语粘连剥离、19 字节空格填充、CRLF 兼容、静默冲刷、`ERR` 节流转发联调）。
- `MesSimulator` 端到端：裸 `ALIVE` 无回包；`--welcome-glue --fail-every 2` 下首条粘欢迎语 `REC`、
  第 2/4 条 `ERR` 与第 3 条 `REC` 均为 19 字节空格填充、无换行；带 `\r\n` 报文可用。
- `dotnet build src\RFIDPostPro.App\RFIDPostPro.App.csproj` 构建通过并更新 `00_ExeBuild`。
- **边界**：本次为上位机侧按旧线现场实测口径对齐与客户端节流修复；6001 能否稳定接收仍需
  MES/IT 确认服务端状态、`ERR` 原因与 6001 监听进程，现场联调后再定性。

## [0.0.57] — 2026-12-21 修复「打开目录」打开"文档"而不是日志目录

### 修复：日志面板「打开目录」定位错误（v0.0.57）

- **现象**：运行总览页实时日志卡头点「打开目录」，打开的
  却是资源管理器"文档"文件夹（`C:\Users\...\Documents`），不是日志目录
  `00_ExeBuild\data\logs`。
- **根因**：配置 `Logging.Directory` 为 `data/logs`（正斜杠），`DailyFileLogger`
  用 `Path.Combine` 拼出 `...\00_ExeBuild\data/logs`（混斜杠）原样保留；
  `Process.Start("explorer.exe", "\"" + dir + "\"")` 走命令行参数，
  explorer 解析不了混斜杠路径 → 退回默认"文档"目录。另若目录以反斜杠结尾，
  `"...\logs\"` 的引号会被当转义字符吃掉参数。
- **修复**：
  - `DailyFileLogger` 构造里 `Path.GetFullPath` 规范化目录（正斜杠转反斜杠、
    去尾部分隔符），`Logger.Directory` / `LogFilePath` 从此统一为规范绝对路径；
  - 新增 `App/Services/ShellFolders.Open(dir)` 统一入口：ShellExecute 直接打开
    目录（`UseShellExecute = true`，FileName = 目录），不再手工拼 explorer 命令行；
    `LogsViewModel.OpenFolder` 与 `SettingsViewModel.OpenDataFolder` 都改走它。
  - `.gitignore` 补 `~$*`：忽略 Office 打开文档时生成的临时锁文件（Excel 编辑中
    `~$xxx.xlsx` 不再被当成待入库文件、也不再卡提交前预检）。
- **验证**：真机启动 v0.0.57 点「打开目录」，资源管理器打开
  `E:\Project\RFIDPostPro\00_ExeBuild\data\logs`（标题 `logs`，可见当日 RunLog/ErrorLog）。

## [0.0.56] — 2026-12-19 授权门禁接入采集起停 + 顶栏授权提示胶囊

### 授权门禁：未授权 / 过期 / 指纹异常一律停止采集（v0.0.56）

- **门禁口径只走一处**：采集起停判定唯一调用 `LicenseGate.IsProductionAllowed()`
  （永久授权 / 试用期内 / Mock 恒放行），界面与业务层不自己读 `LicenseState.ini`。
- **AppHost 门禁**：`Start()` 在锁内校验 `IsProductionAllowed()`，未通过时写本地化日志
  （`LocCore.F`）、`RaiseNotice`、`RaiseLicenseBlocked`、`RaiseRunningChanged` 并返回，
  保持 `_running=false`；成功启动与 `Stop()` 均触发 `RunningChanged`。
- **Refresh 调用时机（只在 UI 线程、禁止每秒调）**：`Refresh()` 会采集 WMI 指纹并读写
  授权文件（`data/LicenseState.ini`）。调用点统一为：`App.OnStartup` 首次（主窗构造前）、
  `MainViewModel.StartCollecting()`、`ToggleCollecting()` 恢复前、激活成功回调
  `OnActivated()`、1 秒定时器到点（约每小时一次）；每秒定时器只读缓存态
  `IsProductionAllowed()`（零 IO），运行中失效立即 `_host.Stop()` 并写日志/通知。
- **激活成功恢复采集**：`OpenActivateCommand` / `SettingsViewModel.OpenActivate()` 与
  激活弹窗提交成功统一走 `MainViewModel.OnActivated()`：刷新设置页授权卡片与顶栏胶囊；
  **仅当 `_licenseBlocked` 且已授权**时 `_host.Start()` 恢复采集（用户主动暂停不擅自拉起）。
- **顶栏授权提示胶囊**：位于顶栏状态区最前（采集状态之前），`ChipPresenter` 显示最短状态：
  永久授权隐藏；试用=Warn「试用中 · 剩余 {0} 天」；未激活 / 已过期 / 指纹异常=Ng；
  点击打开激活窗口（`IsHitTestVisibleInChrome=True` + `AutomationProperties.Name`）。
- **文案国际化**：授权门禁新增 5 条日志/通知/提示文案已重建 `_keys.json`（1742 条），
  7 个语言包各补 5 条，`verify_packs.py` 全 PASS。

## [0.0.55] — 2026-12-19 「日志/通知/错误提示全量国际化（8 语言）+ 载体号最大位数过滤拦截非盘子标签」

### 国际化：运行日志与错误提示接入 `LocCore`（切泰语不再输出中文）

- **根因**：Business / Infrastructure / Domain 中大量日志、通知、异常提示是裸中文字符串，
  既不会被 `build_keys.py` 收进语言包键，切换外语后也原样输出中文。
- **全量接入（整句模板，不拼接）**：Domain 12 文件、Business 7 文件、Infrastructure 9 文件
  统一改为 `LocCore.T` / `LocCore.F`（含 `AppSettings` 校验提示、帧/模板/解析器错误、
  轮询/在场/重发/连接监控、调试助手 `ReaderProbe` 82 处、MES 探针/自测、账号仓储与登录历史、
  CSV 导出、配置与项目档案、操作日志）。
- **机器判断去文案化**：`CommTraceEventArgs` 新增 `IsResend`（`ResendScheduler.RaiseTrace` 置位），
  `AppHost` 改用 `e.IsResend`，不再用中文前缀 `Note.StartsWith("重发")` 判定。
- **不译项（按规则有意保留）**：系统异常文本匹配判断（`LinkErrors.IsReadTimeout`、
  `ReaderProbe` 的「拒绝 / 超时 / 无法访问」，已注释说明）、出厂配置数据
  （`DefaultSettingsFactory` 146 条、公司名「华际光电」、产线名「2# 总装线」）、
  `SettingLabels.cs` / `ProtocolCatalog.cs` 键目录（`build_keys.py` `CATALOG_FILES` 整文件收键，
  `SettingLabels` 的中文是键、经 `LocCore.T(LabelKey/TipKey)` 查表）、`LocCore` 调试输出。
- **语言包**：`_keys.json` 重建为 1737 键（新增 467 条文案），7 份语言包各 1737 条译文
  （en-US / zh-TW / ja-JP / ru-RU / th-TH / ug-CN / bo-CN），删除 3 条过时键；
  `verify_packs.py` 七包全 PASS（键覆盖 / 无多余 / 占位符一致 / 无空值 / 无 CJK 残留 / 日语假名）。
- **验证**：真机 `00_ExeBuild/appsettings.json → Ui.Language=th-TH` 启动 10 秒，新增运行日志
  全部为泰语（仅保留子模块 Debug 专属 `[License]` 授权行与配置数据设备名）；
  `tools/LocSwitchTest.exe` 同一窗口对象 zh-CN → en-US → ug-CN → zh-CN 四步
  `FlowDirection` / `IsRtl` ALL PASS。

### 新增：载体号最大位数过滤（拦截 ASCII/非盘子标签误解析）

- `BusinessSettings.CarrierMaxLength`（`appsettings.json → business.carrierMaxLength`）：
  默认 **8**，`0` = 不限制；校验范围 0~128，且 >0 时不得小于 `CarrierPadWidth`。
- `CarrierParser.TryParse(rawTag, out carrierId, out rejectReason)`：解析结果超过最大位数时
  返回 `false` 并给出原因；仍通过 out 参数返回 `carrierId` 供通用配置试算页显示原值。
- `TagPipeline` 新增 `TagSkipStage.InvalidCarrier = 6`：非盘子标签（如 ASCII 标签被按十进制
  解出超长载体号）不生成记录、不上报 MES，计入跳过统计并节流告警；
  通用配置页 `ProtocolCatalog` / `ProtocolViewModel` 接入 `business.carrierMaxLength`。
- **测试**：`tests/RFIDPostPro.Tests` 新增 6 条载体过滤断言（超限拦截与原值输出、文本标签拦截、
  `0` 不限制放行、正常 4 位通过等），共 **139 通过 / 0 失败**。

### 文档同步

- 本 `CHANGELOG.md`、`AGENTS.md`（版本 / 已知坑位）、`Docs/00_项目总纲.md`（R7、`business` 8.3、日志 8.5）、
  `README.md` 版本徽标、`RFIDPostPro.App.csproj`、`MainViewModel` 兜底版本字符串同步 v0.0.55。

## [0.0.54] — 2026-12-19 「WPF 全部下拉框换库控件 KxSelectBox：圆角卡片 + 独立投影 + 选中前景色」

### 修复：WPF 下拉框展开态观感差，并沉淀进库控件（2026-12-19 逐一目检）

- **痛点**：旧宿主自写 `AppComboBox` 模板在展开后存在四类问题：① `Popup` 内
  `Border` 直接挂投影且没有阴影留白，投影被 HWND 矩形硬裁、圆角外侧露一圈灰边；
  ② 下拉卡片无内衬、条目贴边；③ 缺条目容器模板，落到系统默认 `ComboBoxItem`
  出现异常蓝色高亮块与虚线焦点框；④ 缺少 `Cursor=Hand`、`FocusVisualStyle=null`、
  最大下拉高度与原生态绑定覆盖。
- **库侧（kaleidoscope 子模块 V2.10.9，WPF 线）**：新增两个零主题键控件
  `KxSelectBox : ComboBox` 与 `KxSelectItem : ComboBoxItem`（`WPF/Views/`），
  默认样式追加到 `Themes/Generic.xaml`。
  - 保留 `ItemsSource` / `SelectedItem` / `DisplayMemberPath` / `ItemTemplate` 等原生 API；
  - 输入框 = 圆角 `Frame` + 叠层 `AccentEdge`（悬停/键盘聚焦/展开显示 `AccentBrush`）+
    `ContentPresenter` 绑定 `SelectionBoxItem` 四件套 + 矢量三角箭头 + 覆盖整块的透明
    `ToggleButton`；默认 `Height=34` / `Padding=12,0` / `MaxDropDownHeight=260` /
    `Cursor=Hand` / `FocusVisualStyle=null`；
  - 下拉层 = `Popup`（`AllowsTransparency` + `PopupAnimation=Fade`）内放库控件
    `KxShadowCard`（独立投影层 + 自动阴影留白），代码监听 `EffectiveShadowMargin`
    把 `HorizontalOffset`/`VerticalOffset` 补偿到 `-margin` / `4 - margin`，并让
    `ScrollViewer.MinWidth` 至少与输入框同宽（仅卡片 `CardWidth=NaN` 时）；
  - 条目模板 = 圆角 7 透明底 + `IsHighlighted` → `RowHoverBrush`、`IsSelected` 在后 →
    `SelectedBrush` + `SelectedForegroundBrush`；`PrepareContainerForItemOverride`
    把 `Foreground` 与三个 Brush 绑定到每个容器；
  - **选中前景色坑位**：`ContentPresenter` 直接写 `TextElement.Foreground="{TemplateBinding Foreground}"`
    时模板触发器优先级更低，选中项文字会变纯黑/不生效；改为内嵌本地 `Style`：
    默认绑 `TemplatedParent.Foreground`，`DataTrigger IsSelected=True` 再切到
    `SelectedForegroundBrush`。
  - 全部颜色走依赖属性、浅色安全默认值（零主题键），宿主只注入方案 E 配色。
- **宿主切换（12 处，不保留旧模板与兼容分支）**：`Themes/Controls.xaml` 的
  `AppComboBox` 改为 `TargetType="{x:Type ui:KxSelectBox}"`、
  `BasedOn="{StaticResource {x:Type ui:KxSelectBox}}"`，集中注入 `Height=40` /
  `Padding=13,0` / `FontSize=14.5` / `CornerRadius=BtnCornerRadius` / `AccentBrush=PrimaryBrush` /
  `ArrowBrush=MutedBrush` / `PanelBrush=PanelBrush` / `PopupShadow=Fx.DialogShadow` /
  `RowHoverBrush=RowHoverBrush` / `SelectedBrush=PrimaryDimBrush` /
  `SelectedForegroundBrush=CodeFgBrush`（浅色 `#6D28D9`、深色 `#A78BFA`，浅紫底上可读）/
  `MaxDropDownHeight=260`；删除旧 `AppComboBoxItem` 样式；12 处使用点全部改为
  `<ui:KxSelectBox>`（外观/设备编辑/设备传输方式/调试助手三处/实时日志筛选/日志与数据/
  通用配置两处/数据查询两处/用户管理）；`DevicesView` 的传输方式 `Height=30`、
  `Padding=9,0`、`FontSize=12.5` 本地覆盖；`AppearanceDialog` 的 `ItemTemplate` 内
  `TextBlock` 去掉显式 `Foreground` 以继承条目前景色。
- **顺带收拣**：`AppearanceDialog` 的「当前：浅色主题」显隐由 `DataTrigger`（`IsDarkTheme=False`）
  驱动，删除自写 `InverseBoolToVisibilityConverter` 与 `App.xaml` 的 `InverseBoolToVis` 资源
  （库 `InverseBoolConverter` 返回 bool 不能直接绑 `Visibility`；自写通用转换器会被
  `kx_ui_audit.py src --strict` 的 KX003 判为重复造轮子）；同步删除 `tools/UiShot`、
  `tools/LocShot`、`tools/LocSwitchTest` 中注册 `InverseBoolToVis` 的残留行。
  运行期快照验证 `AppearanceDialog` 浅/深两态文案显隐正确（切主题即时互换）。
- **验证**：库 net472 + 宿主 `dotnet build` 0 error；UiShot 真机逐框展开目检覆盖
  深浅主题、`ItemTemplate` 与 `DisplayMemberPath` 两种绑定、高度 28/30/32/34/40，
  圆角卡片/独立投影/条目圆角/选中态（浅紫底 + 紫字）/悬停态均正常；`UiShot.exe`
  无参离屏全页截图与 `--selftest-dialog` 通过；`kx_ui_audit.py src --strict` 全 PASS。
- **文档同步**：库 `CHANGELOG.md`（V2.10.9）、`Kaleidoscope.UI/README.md`、
  `WPF/README.md`、`WPF/AGENT_UI_GUIDE.md`、`agent-index/overrides.json`
  （`kx_ui_index.py --build` + `--check` 全绿）、画廊（`KxGallery` 重跑）；宿主
  `AGENTS.md`（版本号 / 复用矩阵 / 已知 UI 坑位）、`CHANGELOG.md`、`README.md` 版本徽标。

## [0.0.53] — 2026-12-18 「修 MES 对照诊断两处误导：不再发假抓包 + 诊断前暂停生产连接」

### 修复：MES 报文对照诊断的两个误导点（2026-12-18 现场 10.254.0.12:6001 复盘发现）

- **假"发送"帧**：`DiagnosticsViewModel.PublishVariantFrames` 对每个 `MesProbeResult`（含 `Skipped`）
  都无条件把变体 payload 写进报文流；对照组 RST 后第 1~6 组被短路跳过、一字节没发，抓包里却
  出现 6 条"对照诊断 [n] 发送"。`MesProbeResult` 新增 `Sent`（仅 `stream.Write` + `Flush`
  成功才置位），报文流只按 `Sent` 记发送帧；`RunAll` 对被短路跳过的组不再逐组空等 200ms。
- **诊断与生产连接并发**：诊断的对照组是独立 TCP 连接；生产 MES 还连着时，服务端若限制
  单连接，第二条连接会被 RST，结论却断言"6001 服务不接受本机连接，与报文格式无关"。
  新增 `AppHost.PauseMesForDiagnostics` / `ResumeMesAfterDiagnostics`：诊断前暂停
  `ConnectionMonitor` 的 MES 自动重连（`SetMesPaused`）、暂停 `ResendScheduler` 发送
  （`SetPaused`）、断开当前生产连接；`RunMesProbe` 在 `finally` 恢复。`TryConnectMes`
  在暂停期间连上也会立刻断开，避免和诊断抢单连接名额。
- **结论与提示口径**：`MesProbeRunner.BuildConclusion` 对照组 RST 改为"服务端没有接受
  这次连接（可能是单连接限制、已有别的客户端占用，或对本机的策略限制），尚未验证报文格式；
  请确认没有其他程序或旧连接占用 6001 后重测"；对照组 Purpose 与诊断中摘要同步说明
  "期间暂时断开生产 MES 连接"。
- 文档同步：`AGENTS.md`（版本号 + 已知通讯坑位）、`CHANGELOG.md`、`README.md` 版本徽章；
  7 份语言包补 2 条新文案并删旧键（`build_keys.py` + `verify_packs.py` 全 PASS）。
- 验证：`tests/RFIDPostPro.Tests` 新增「MES 报文对照诊断探针」10 条回归用例（只连接不发时
  `Sent=false`、收到回包 `Sent=true`、对照组连不上后其余组全 `Skipped` 且整轮无 `Sent`、
  `Skipped` 仍逐组回调、对照组 RST 结论不再断言"端口不接受本机连接"）；全部 133 条通过、0 失败。
  另在 `Docs/MES6001现场测试/` 准备裸 TCP 现场测试包（`Test-Mes6001.ps1` + 一键运行 bat + 指导），
  已用本地假服务器干跑 reply / hold / dead / reset 四种结局验证脚本判定与短路逻辑。

## [0.0.52] — 2026-12-18 「卡片圆角自动裁剪沉淀进库（KxRoundedClip.ContentClip）+ 卡片统一走样式」

### 优化：卡片内缘圆角裁剪不再逐卡片手写

- 痛点回看：0.0.51 用库已有 `ui:KxRoundedClip.Radius="12"` 救回了卡片四角残缺，但要
  逐卡片找到直接子元素手写、半径 12 靠人工按「外圆角 13 − 边框 1px」算；14 处重复，
  漏一处或挂到卡片 Border 自身（会连 1px 边框圆弧一起裁掉）就再次出问题。
- 库侧沉淀（kaleidoscope 子模块 **V2.10.8**，WPF 线）：`KxRoundedClip` 新增附加属性
  `ContentClip`（bool）。挂在带 `CornerRadius` 的 `Border` 上，自动给 `Border.Child`
  挂内缘圆角裁剪；半径自动算 `CornerRadius − BorderThickness − Padding`（四角取最小，
  ≤0 不裁），贴边卡片 13 − 1 = 12 自动得到。订阅 `CornerRadius` / `BorderThickness` /
  `Padding` 变更与 Loaded/SizeChanged/LayoutUpdated：切主题、换样式、换 Child 自动重算；
  关闭或 Child 被替换时先给旧 Child 摘裁。原 `Radius` 用法不变。
- 宿主统一入口：`Themes/Controls.xaml` 的 `AppCard` 样式加
  `<Setter Property="ui:KxRoundedClip.ContentClip" Value="True" />`（`AppCardPad0`
  继承，Padding=0，带 `ClipToBounds=True`）。以后新卡片套 `AppCard` /
  `AppCardPad0` 样式即自动裁子内容，不再手写 Radius。
- 14 处卡片（总览 3 / 设备 2 / 工位映射 1 / 数据查询 1 / 调试助手 2 / 通用配置 1 /
  用户管理、读取明细、设备详情、激活弹窗各 1）统一改套
  `Style="{StaticResource AppCardPad0}"`：面板底色 / 边框 / 圆角不再逐卡片内联重复，
  仅两张保留 `Panel2Brush` / `BorderBrush` 本地覆盖；全部移除直接子元素上的
  `ui:KxRoundedClip.Radius="12"` 与解释注释。`DeviceDetailDialog` / `ReadDetailDialog`
  原本已用 AppCardPad0，样式升级后自动生效。
- 文档同步：库 `CHANGELOG.md`（V2.10.8）、`WPF/README.md`、`WPF/AGENT_UI_GUIDE.md`、
  `GALLERY.md`、`agent-index/overrides.json`（`kx_ui_index.py --build` + `--check` 全绿）；
  宿主 `AGENTS.md`（复用矩阵 / 已知 UI 坑位）、`CHANGELOG.md`、`README.md` 版本徽章。
- 验证：库 `dotnet build -f net472` 0 error；宿主 `dotnet build` 0 error；UiShot 重拍
  01~07 深浅主题截图并放大目检各卡片四角（圆角完整、无方形底色溢出）。

## [0.0.51] — 2026-12-18 「修卡片圆角残缺：子内容改按内缘圆角裁剪」

### 修复：卡片四角被内部方形背景盖掉（圆角残缺）

- 根因：WPF 的 `Border.CornerRadius` 只裁自身背景/边框，**不裁子元素**；
  `ClipToBounds="True"` 也只是矩形裁剪。卡片里的卡头（`BandHeader`）/表头/
  底栏自带方形底色，盖住卡片的 1px 圆弧并溢出到圆角外——总览（工位实时状态 /
  读写器 / 实时日志）、设备与通讯（读写器 / 通讯参数）、工位映射（映射表）、
  数据查询（查询结果）、调试助手（通信体检 / 报文流）、通用配置（右内容）以及
  用户管理、读取明细、设备详情弹窗、激活弹窗均有此问题。
- 修法：库已有 `ui:KxRoundedClip.Radius`（V2.3.1 附加属性，按元素实际尺寸做
  圆角矩形裁剪）。把卡片 `Border` 的直接子元素（Grid / StackPanel / LogFeedView /
  ScrollViewer）挂上 `ui:KxRoundedClip.Radius="12"`（= 卡片外圆角 13 − 边框 1px，
  与边框内缘同心），删掉误导性的 `ClipToBounds="True"`。裁剪挂在子元素而不是
  卡片 Border 上，才不会连卡片 1px 边框的圆弧一起裁掉。
- `DevicesView` / `ProtocolView` 原先没有 `xmlns:ui`，本轮补上。
- 验证：`dotnet build` 0 error；UiShot 01~07 重拍，放大目检深/浅主题各卡片四角
  （上/下圆角与边框弧线完整、无方形色块溢出）。
- （v0.0.52 起本做法已沉淀为库 `KxRoundedClip.ContentClip` 并统一由卡片样式开启，
  逐子元素手写 `Radius="12"` 已全部移除。）

## [0.0.50] — 2026-12-18 「动态文案全量接入 Loc + 多语言防溢出 + 顶栏重排」

### 国际化：动态文案补齐与切换残留学修复

- 0.0.47 只覆盖了静态 XAML 文案，混淆版回归测试暴露动态文案仍是硬编码。
  本轮把 ViewModel / 探针 / MES / 确认弹窗 / 用户管理 / 设备编辑 / 配置目录等
  动态文案全部接入 `Loc.T` / `Loc.F`（Business/Infrastructure 用 `LocCore`），
  7 份语言包补齐到 1268 键，`verify_packs.py` 全 PASS。
- **一致性规则**：数据层存**中文原文键**（参数另存），显示时查表。
  `SettingOption` 改计算属性；状态条改 `_statusSource` + `_statusArgs` 双字段
  `RefreshStatusText()`；`LocCore.Key()` 标记仅被 SetStatus 类接口引用的键，
  供 `build_keys.py` 收集。修掉切换语言后残留上一语言 / 下拉显示空白。
- `build_keys.py`：`unescape` 从链式 `.replace` 改单遍扫描（修 `\r\n` 转义串扰导致
  键被截半截）；收集含中文的 `{DynamicResource '...'}` 键。
- `verify_packs.py`：堵掉「译文 == 原文」无条件放行的漏洞（改为仅 `PROPER_NOUNS`
  白名单放行），据此补了 bo-CN 5 条漏翻、修了 ja-JP 126 条残留中文词
  （工位→ステーション、上报→送信等）。
- 调试助手页：两个筛选下拉构造时必赋默认选中；`ReloadDeviceOptions` 重建后按
  `Key` 找回选中项（修打开空白、切语言/刷新后丢选中）。

### 顶栏重排与多语言防溢出

- 顶栏改两列布局（左区自适应 + 右侧账号区固定右对齐），宽度 <1160 折叠品牌标题；
  删去产线名（仅保留在「关于软件」）；8 语言顶栏文案用行业通用缩写。
- 无顶栏导航项的页面（工位映射 / 通用配置 / 调试助手）残留上一页选中胶囊：
  隐藏占位 `RadioButton` 绑定 `IsNoNavPageSelected` 清空分组选中。
- 工位映射页：工位号列 92→132 等列宽调整、表头裁剪 + ToolTip、状态条改 Grid 可换行。
- 数据查询页 / 调试助手页：载体号框 150→170、工位下拉 132→186、结果下拉宽 150、
  方向下拉 128→160，修俄/日/泰/维/藏占位与选项截断。
- 通用配置页：侧栏标题/摘要允许换行、标题行 Grid 防挤、状态条 Grid；
  总览与实时日志长文案裁剪 + ToolTip 防重叠。
- 清理 `ProtocolViewModel.cs` 两个编译警告；`LocShot` 支持尺寸参数与 `allpages` 分页渲染。

## [0.0.49] — 2026-12-18 「修通用配置页崩溃 + 模板文案改原生 DynamicResource + 删设置菜单 MES 诊断」

### 修复：打开通用配置页弹出一叠「运行错误」

- 根因：`{loc:Loc '...'}` 是自定义标记扩展，写在 `ControlTemplate` / `DataTemplate` /
  `Style.Setter` 里时运行期返回 `ResourceReferenceExpression`，模板延迟属性赋值只认
  原生 DynamicResource 节点，直接抛
  `XamlParseException: "System.Windows.ResourceReferenceExpression" 不是属性 "Text" 的有效值`。
  0.0.47 国际化脚本批量替换时把这类模板内文案也包成了 `{loc:Loc}`（设备页通讯参数展开区、
  天线口 ToolTip、工位映射「未映射」、用户管理列表/占位、通用配置「已改」胶囊等）。
- 修法：这些位置统一改成原生 `{DynamicResource '中文原文'}`（键仍是中文，语言包切换即时
  生效）；`build_keys.py` 增加 `{DynamicResource '含中文键'}` 收集，避免清单漏键导致空白。
- 验证：UiShot 01~07 全页离屏渲染通过（此前在设备页 / 通用配置页直接异常退出）。

### 删除：设置菜单「MES 诊断」菜单项

- 0.0.48 把它改成跳调试助手（开发者专属页面），非开发者账号可见但点击被权限静默拦截
  （表现为完全没反应），右侧还标着「弹窗」，口径不一致。
- 删除菜单项、`GoMesDiagnosticsCommand` 与专属文案键「MES 诊断」「报文对照 · 看回包」；
  7 个语言包同步清理，`verify_packs.py` 993 条全 PASS。
- 功能保留：最高权限账号从 设置 → 调试助手 进入，标题栏分段切「MES 上报」。

## [0.0.48] — 2026-12-18 「MES 自测并入调试助手 + 报文对照诊断」

> 现场反馈：MES 一上报就断开，而 MES 工程师说"没录入盘子号也会回包"。
> 光发一帧自测分不清是"报文格式不对"还是"6001 端口上根本不是 MES 应用"——
> 两者的处置完全不同，却都表现成"没有回包"。本次把自测并进调试助手，
> 并用**对照组实验**把这两种情况一刀切开。

### 新增：MES 报文对照诊断（调试助手「MES 上报」分段）

- 标题栏新增液态玻璃分段「读写器通讯 / MES 上报」：下拉继续只负责选设备，
  分段负责切工作流（MES 不是读写器，是另一个通讯对端，语义上必须独立成一档）。
- **7 组对照实验**，一键依次打一遍，每组都给出「发出去的字节 + 结局 + 回包」：
  | 组 | 内容 | 想验证什么 |
  | --- | --- | --- |
  | 0 | 只连接不发送 | **对照组**：它也被断 → 与报文格式无关 |
  | 1 | 生产实际报文 | 复现现场现象（基准） |
  | 2 | 工位号加 `_1` | 是否要求出工位后缀 |
  | 3 | 客户确认原例 `@X0028&0006_1:OK` | 该帧在别处能通 |
  | 4 | 仅 LF 结尾 | 行结束符是否必须 CRLF |
  | 5 | 不带行结束符 | 是否要求必须带换行 |
  | 6 | 4 位补零 + `_1` | 覆盖两个口径差异 |
- **结局分四类**（这是定位的关键，混在一起报"无回包"就查不出来）：
  `有回包` / `断开·FIN`（对端 `close()`，典型解析失败）/ `重置·RST`（10054，
  进程异常或不是那个服务）/ `超时无回`（连接活着但不说话）。
- **短路规则**：对照组就失败（连不上 / 被 RST）时后续全部标「跳过」——
  链路都不通，再打 6 种报文只会让现场更难读。
- 诊断帧以「MES 自测」为通道名**进报文流**（首次诊断自动开抓包），
  筛选可单独看、可导出；结论与原始字节在同一个视角。
- 高级参数（默认收起）：本机回环自测——不经网络验证发送字节（含行结束符），
  回环通过而远端被断即可把责任明确划到网络/服务端。
- 结论只按结构化枚举分支，不判中文文案（AGENTS.md：文案会改，枚举不会）。

### 变更：MES 自测弹窗删除，入口并入调试助手

- 删除 `MesSelfTestDialog.xaml(.cs)`、`MesSelfTestViewModel.cs`、
  `DialogService.ShowMesSelfTest`、`MainViewModel.OpenMesSelfTestCommand`，
  不留兼容分支。
- 设置菜单「MES 自测」改为「MES 诊断」，跳调试助手并自动切到「MES 上报」分段
  （`GoMesDiagnosticsCommand`）。
- 弹窗专属的 80 条过期文案键从 7 个语言包清除；新增 47 条译文，
  `verify_packs.py` 全部 PASS（995 条）。

### 变更：调试助手布局适配

- 体检卡 `MaxHeight=470` + 结果区 `ScrollViewer`：MES 档 7 张对照卡不再把
  下方报文流挤成一条缝。
- 分段按钮样式 `SegmentItem`：`Content` 用 `Binding` 而非 `TemplateBinding`
  （后者不跟随 `{loc:Loc}` 的 DynamicResource，实测文字宽度塌成 0）。
- UiShot 截图工具补 `Loc.Initialize`（不装语言包时所有 `{loc:Loc}` 解析成空值，
  截图整片空白，看不出排版问题）。

### 现场排查结论（写进文档，避免下次重新推）

- 旧版 174.5 万条上报里：工位号带 `_1` 100.0 万条、纯数字 74.5 万条，
  两种都大量成功 → **`_1` 后缀不是必需**；`ERR` 38.8 万条也有回包 →
  印证"非法报文也会回"；仅 2.0 万条无回复（1.15%，多为断线）→
  旧版从未出现新版这种 100% 断开的形态。
- 因此新版现象不能用"报文内容不对"解释，需用对照诊断区分链路/端口问题。

## [0.0.47] — 2026-12-18 「多语言国际化（8 种语言 + 完整 RTL）」

> 现场要交付给多个语种的产线：除简体中文外还要繁体中文、英语、日语、俄语、
> 泰语、维吾尔文、藏语。要求**在设置里切换、立即生效、不用重启**，
> 并且维吾尔文要**整界面从右到左镜像**。日志与错误提示也要跟着语言走。

### 新增

- `Domain/Localization/LocCore.cs`：语言核心（零 UI 依赖，Domain 层）。
  用「不可变字典快照 + volatile 引用」实现无锁读，后台采集线程安全。
  `T()` 查不到时**回落中文原文**（新增文案忘翻时界面不会空白）。
- `App/Services/Localization/`：
  - `Loc.cs`：App 层外壳，读语言包 → 装进 `Application.Resources.MergedDictionaries` 末尾 →
    整树 `DynamicResource` 自动重取（与深浅主题换肤同源机制）。
    字典**先用全量键清单铺底**再用语言包覆盖——`DynamicResource` 找不到键会变空值而非回落原文，
    这是本次踩到的第一个坑。
  - `LocExtension.cs`：XAML 标记扩展 `{loc:Loc '中文原文'}`，内部转 `DynamicResource`。
  - `LanguageCatalog.cs`：8 种语言的唯一定义处（代码 / 自称 / 中文名 / 是否 RTL）。
  - `LocalizedOption.cs`：**显示与比较值分离**的下拉项。
- `App/Services/UiDirection.cs`：RTL 接线。已开窗口逐个改 `FlowDirection`，
  之后新开窗口用 `Window.Loaded` 类处理器兜底（`Window` 的隐式样式在 WPF 里不生效）。
- `App/Views/AppearanceDialog.xaml`：新「界面与语言」弹窗（语言下拉 + 主题开关）。
  入口在齿轮菜单「系统」分组首项。
- 7 份语言包 `Assets/i18n/{zh-TW,en-US,ja-JP,ru-RU,th-TH,ug-CN,bo-CN}.json`
  + 键清单 `_keys.json`（嵌入资源，随 exe 走）。
  **每份 1028 条**，全部通过 `verify_packs.py` 校验（覆盖率 / 占位符 / 空值 / 残留中文 / 文字体系）。
- `tools/i18n/`：可复用的国际化工具链
  - `build_keys.py`：扫描源码收集翻译键（XAML `{loc:Loc}`、`Loc.T/F`、`LocalizedOption`）
  - `verify_packs.py`：语言包质量闸门（漏翻 / 多余键 / 占位符不一致 / 空译文 / 假翻译）
  - `rewrite_xaml.py` / `rewrite_cs.py` / `rewrite_catalog.py`：批量改写器
  - `build_ug.py` / `build_bo.py`：维吾尔文 / 藏语分片合并器
  - `patch_fixed_labels.py`：下拉固定项与状态词的后置补丁（幂等）
  - `GLOSSARY.md`：**术语表**（同一概念在所有语言用同一个词，避免"机器翻译感"）
- `tools/LocShot/`：8 种语言离屏渲染工具（验证排版 / 字体 / RTL）
- `tools/LocSwitchTest/`：语言切换即时生效验证工具
  （同一窗口对象 中文→英文→维吾尔文→中文，断言 `FlowDirection` 与 `IsRtl`）

### 改动

- **XAML 全量国际化**：25 个文件、509 处中文文案改为 `{loc:Loc '原文'}`。
  脚本按「属性名 + 语法位置」精确改写，**跳过 DataTrigger 的比较条件**
  （`<DataTrigger Value="中文">` 里的值是比较条件，翻译会让比较永远不成立）。
- **C# 文案国际化**：App 层 227 处自动包装为 `Loc.T/Loc.F`，
  拼接句（324 处）逐个人工改为 `Loc.F` 整句模板（语序因语言而异，不能拆段拼）。
- **分层改造**：`ConnectionMonitor` / `FeedbackService` / `OperationLog` /
  `ReaderErrorCode` / `ByteLink` / `ReaderClient` / `TimeoutConnector`
  共 94 处日志与错误提示改为 `LocCore`（Business / Infrastructure 禁止引 UI，
  所以用 Domain 层的核心）。`ReaderErrorCode` 的 42 条协议状态码全部翻译。
- **筛选器去中文比较值**：日志级别 / 设备 / 方向 / 工位 / 结果 5 个下拉原本把中文
  既当显示值又当比较值（`if (_filter != "全部工位")`），切语言后会**静默失效**。
  改为「哨兵值 + `LocalizedOption`」：显示走 `Display`（跟随语言），
  比较走 `Key`（永不翻译）。
- **VM 基类**：`ViewModelBase` 构造时订阅 `LocCore.LanguageChanged`，
  收到通知对**所有公开属性**发一次 `PropertyChanged`（反射，只在换语言这一拍执行）。
  新增属性自动覆盖，不必每个 VM 手写"要刷新的属性名清单"。
- **`MainViewModel.OnLanguageChanged()`**：除刷新顶栏/页脚/品牌外，
  还要**主动重算工位状态**（在读/空闲/停滞/断线是缓存字段，否则要等下一秒 Tick 才变）
  与**刷新 4 个下拉的 `Display`**（`LocalizedOption.Display` 是计算属性，不发通知界面不会变）。
- **启动顺序**：`Loc.Initialize(PeekConfiguredLanguage())` 提前到 `Host.Initialize` 之前。
  否则宿主初始化期间写的「设备重连失败」日志会固定成中文，切英文后现场看到的日志还是中文。
  `Host.Initialize` 之后再用规范化后的配置装一次（预读可能读到拼错的语种代码）。
- **字体按语种切换**：语言包顺带覆盖 `Fn.UiFont`——
  繁体用微软正黑、日语用游ゴシック UI、泰语用 Leelawadee UI、
  维吾尔文用 Microsoft Uighur、藏语用 Microsoft Himalaya（全部 Win10/11 自带）。

### 修复

- 自定义 ComboBox 模板下 `DisplayMemberPath` **不生效**（模板直连 `SelectionBoxItem`），
  必须用 `ItemTemplate` 才能显示 `LocalizedOption.Display`。
- `Style.Setter.Value` 里不能用标记扩展（会抛 `XamlParseException: 不是有效的 Style 值`），
  改用两个 TextBlock + `Visibility` 转换器分支。
- `InverseBool` 返回 `bool`，直接绑 `Visibility` 会**静默失败**（回落 Visible），
  新增 `InverseBoolToVisibilityConverter`。

### 验证

- `tools/i18n/verify_packs.py`：7 种语言各 1028 条，**全部 PASS**
  （覆盖率 100%、占位符一致、无空译文、无残留中文、文字体系正确）。
- `tools/LocSwitchTest`：同一窗口对象切换 中文→英文→维吾尔文→中文，
  `FlowDirection` 正确 LeftToRight→LeftToRight→**RightToLeft**→LeftToRight，**ALL PASS**。
- `tools/LocShot`：8 种语言主窗 + 语言弹窗离屏渲染，逐张目检
  （泰文无方框、藏文清晰、维吾尔文正确连写且整界面镜像）。
- 真机验证：`appsettings.json` 写 `Ui.Language=en-US` 重启，
  窗口标题、顶栏、KPI、工位状态、日志全部英文；
  日志 `Device [设备五] (192.168.0.173 : 4001) reconnect failed, attempt 1, retrying in 5 s (Connect timeout (3000 ms))`。
- 协议 golden 用例：**123 项全部通过**（国际化未影响业务逻辑）。

### 已知限制

- **用户配置数据不翻译**：设备名（`设备一`）、工位名（`1号站`）、公司名 / 产线名
  是现场自己填的内容，切语言后保持原样——这是有意为之，不是漏翻。
- 维吾尔文 RTL 下，**图表 / 工位轨道等自绘区域不镜像**（只镜像文字与布局方向）。
- 语言包按"界面 + 日志 + 错误提示"全量覆盖，但**第三方库（Kaleidoscope）自带的提示**
  仍是库内置文案，未纳入本次范围。
