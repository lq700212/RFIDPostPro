# 变更日志

本文件记录 RFID 产线数据采集上位机（RFIDPostPro）的版本演进。
格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)。

> 版本号规则见 `AGENTS.md`「版本号规则」：默认只递增补丁位 `0.0.x`，
> 只有用户明确指示才动 minor / major。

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
