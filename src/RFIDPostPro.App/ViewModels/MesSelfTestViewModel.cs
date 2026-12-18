using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;
using System.Threading.Tasks;
using RFIDPostPro.App.Services;
using RFIDPostPro.Business;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Protocols;
using RFIDPostPro.Infrastructure.Tcp;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// MES 自测弹窗 VM（「设置 → MES 自测」）。
    ///
    /// <para>
    /// 【傻瓜式】打开即从当前配置带走全套参数与一帧按模板渲染好的示例报文，
    /// 点「开始自测」就发、点「本地回环自测」只测本机发送字节；
    /// 五步结果逐行亮起，结论条只给一句人话 + 一个下一步。
    /// </para>
    ///
    /// <para>
    /// 【不碰生产】真正的收发在 <see cref="MesSelfTest"/> 里用独立 TCP 连接完成，
    /// 不经过 <c>MesClient</c>、不写待上报队列、也不改 appsettings；
    /// 弹窗里改的 IP / 报文 / 超时只对本次自测生效。
    /// </para>
    ///
    /// <para>
    /// 【线程】引擎是阻塞调用，放 <c>Task.Run</c>；进度回调在后台线程触发，
    /// 一律经 <see cref="ViewModelBase.UiInvoke"/> 封送回 UI 线程再改 <c>ObservableCollection</c>。
    /// UiInvoke 是 Background 优先级，可能晚于 await 续体到达：所以回调里校验运行序号 +
    /// <see cref="IsRunning"/>，并把 <see cref="Finish"/> 放在 <c>finally</c> 置 false 之前。
    /// </para>
    /// </summary>
    public class MesSelfTestViewModel : ViewModelBase
    {
        private readonly AppHost _host;

        /// <summary>本次自测是否正在跑（UI 按钮禁用用）。</summary>
        private bool _isRunning;

        /// <summary>最近一次实际运行的语义（真 MES / 本地回环；复制报告用）。</summary>
        private string _lastMode;

        /// <summary>运行序号：每次 BeginRun 递增，用来丢弃上一次运行迟到的后台进度回调。</summary>
        private int _runId;

        // ---------- 表单参数 ----------
        private string _mesHostText = "";
        private string _mesPortText = "";
        private string _messageText = "";
        private string _lineEndingText = "";
        private string _selectedEncoding = TextEncodingName.ASCII.ToString();
        private string _connectTimeoutText = "";
        private string _replyTimeoutText = "";
        private string _successKeywords = "";
        private string _failureKeywords = "";

        // ---------- 结论区 ----------
        private string _summaryText = Loc.T("还没开始：点「开始自测」向 MES 发一帧真实报文，或先点「本地回环自测」只验证本机发送字节。");
        private string _summaryTone = "Plain";
        private string _nextActionText = "";
        private string _statusNote = Loc.T("「开始自测」会向 MES 真实发送一帧，不写待上报队列、不改配置");

        /// <summary>五步结果行（组装 → 连接 → 发送 → 等回包 → 判定）。</summary>
        public ObservableCollection<SelfTestStepRowViewModel> Rows { get; private set; }

        /// <summary>编码下拉项（显示 UTF-8，值传枚举名 UTF8）。</summary>
        public IList<EncodingOption> EncodingOptions { get; private set; }

        public RelayCommand RunSelfTestCommand { get; private set; }
        public RelayCommand RunLoopbackCommand { get; private set; }
        public RelayCommand CopyReportCommand { get; private set; }
        public RelayCommand ResetFromConfigCommand { get; private set; }

        public MesSelfTestViewModel(AppHost host)
        {
            _host = host;

            Rows = new ObservableCollection<SelfTestStepRowViewModel>();
            EncodingOptions = new List<EncodingOption>
            {
                new EncodingOption { Value = TextEncodingName.ASCII.ToString(), Display = "ASCII" },
                new EncodingOption { Value = TextEncodingName.UTF8.ToString(), Display = "UTF-8" },
                new EncodingOption { Value = TextEncodingName.GBK.ToString(), Display = "GBK" }
            };

            ResetRows();

            RunSelfTestCommand = new RelayCommand(RunSelfTest, () => !IsRunning);
            RunLoopbackCommand = new RelayCommand(RunLoopback, () => !IsRunning);
            CopyReportCommand = new RelayCommand(CopyReport);
            ResetFromConfigCommand = new RelayCommand(ResetFromConfig, () => !IsRunning);

            ResetFromConfig();
        }

        // =====================================================================
        // 表单属性（任何改动都会刷新下方「发送字节预览」）
        // =====================================================================

        public string MesHostText
        {
            get { return _mesHostText; }
            set { if (Set(ref _mesHostText, value ?? "")) RaisePreview(); }
        }

        public string MesPortText
        {
            get { return _mesPortText; }
            set { if (Set(ref _mesPortText, value ?? "")) RaisePreview(); }
        }

        public string MessageText
        {
            get { return _messageText; }
            set { if (Set(ref _messageText, value ?? "")) RaisePreview(); }
        }

        public string LineEndingText
        {
            get { return _lineEndingText; }
            set { if (Set(ref _lineEndingText, value ?? "")) RaisePreview(); }
        }

        public string SelectedEncoding
        {
            get { return _selectedEncoding; }
            set { if (Set(ref _selectedEncoding, value ?? "")) RaisePreview(); }
        }

        public string ConnectTimeoutText
        {
            get { return _connectTimeoutText; }
            set { if (Set(ref _connectTimeoutText, value ?? "")) RaisePreview(); }
        }

        public string ReplyTimeoutText
        {
            get { return _replyTimeoutText; }
            set { if (Set(ref _replyTimeoutText, value ?? "")) RaisePreview(); }
        }

        public string SuccessKeywords
        {
            get { return _successKeywords; }
            set { if (Set(ref _successKeywords, value ?? "")) RaisePreview(); }
        }

        public string FailureKeywords
        {
            get { return _failureKeywords; }
            set { if (Set(ref _failureKeywords, value ?? "")) RaisePreview(); }
        }

        // =====================================================================
        // 发送字节实时预览（与生产同一套组帧口径）
        // =====================================================================

        /// <summary>行结束符可读说明，如 <c>\r\n（0D 0A）</c> 或 <c>无（不带换行）</c>。</summary>
        public string EndingPreview
        {
            get { return MesSelfTest.DescribeEnding(MesSelfTest.ResolveLineEndingText(BuildOptions())); }
        }

        /// <summary>实际发送文本（换行显示成字面 \r\n，看得见尾部有没有换行）。</summary>
        public string PayloadPreviewText
        {
            get { return TextTemplate.LineEndingToDisplay(MesSelfTest.BuildPayloadText(BuildOptions())); }
        }

        /// <summary>实际发送字节的大写 HEX。</summary>
        public string PayloadPreviewHex
        {
            get { return MesSelfTest.FormatHex(MesSelfTest.BuildPayloadBytes(BuildOptions())); }
        }

        /// <summary>字节数 + 编码 + 超时摘要。</summary>
        public string PayloadPreviewMeta
        {
            get
            {
                byte[] bytes = MesSelfTest.BuildPayloadBytes(BuildOptions());
                return Loc.F("{0} 字节 · 编码 {1}", bytes.Length, CurrentEncodingDisplay());
            }
        }

        // =====================================================================
        // 结论与状态
        // =====================================================================

        public string SummaryText
        {
            get { return _summaryText; }
            private set { Set(ref _summaryText, value ?? ""); }
        }

        /// <summary>结论胶囊的语气：Plain / Info / Ok / Warn / Ng。</summary>
        public string SummaryTone
        {
            get { return _summaryTone; }
            private set { Set(ref _summaryTone, value ?? "Plain"); }
        }

        public string NextActionText
        {
            get { return _nextActionText; }
            private set
            {
                if (Set(ref _nextActionText, value ?? ""))
                    Raise(nameof(HasNextAction));
            }
        }

        /// <summary>正向布尔（不要用 InverseBool 绑 Visibility，见 AGENTS.md 坑位表）。</summary>
        public bool HasNextAction
        {
            get { return !string.IsNullOrWhiteSpace(_nextActionText); }
        }

        /// <summary>底栏左侧提示语（初始为风险提示，运行/复制后给状态）。</summary>
        public string StatusNote
        {
            get { return _statusNote; }
            private set { Set(ref _statusNote, value ?? ""); }
        }

        public bool IsRunning
        {
            get { return _isRunning; }
            private set
            {
                if (!Set(ref _isRunning, value)) return;
                Raise(nameof(CanRun));
                if (RunSelfTestCommand != null) RunSelfTestCommand.RaiseCanExecuteChanged();
                if (RunLoopbackCommand != null) RunLoopbackCommand.RaiseCanExecuteChanged();
                if (ResetFromConfigCommand != null) ResetFromConfigCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>按钮 IsEnabled 直接绑这个（CanExecuteChanged 走 CommandManager 有延迟）。</summary>
        public bool CanRun
        {
            get { return !_isRunning; }
        }

        // =====================================================================
        // 命令实现
        // =====================================================================

        /// <summary>向真实 MES 发一帧（独立连接，不干扰生产）。</summary>
        private async void RunSelfTest()
        {
            if (IsRunning) return;

            MesSelfTestOptions options = BuildOptions();
            BeginRun();
            int runId = _runId;

            try
            {
                MesSelfTestResult result = null;
                try
                {
                    // 引擎回调在后台线程触发：统一走 UiInvoke 封送回 UI 线程再改行；
                    // 迟到的旧运行/已结束运行的 Running 进度直接丢弃（见类注释"线程"）。
                    Action<MesSelfTestStep> onStep = step => UiInvoke(() =>
                    {
                        if (runId != _runId || !IsRunning) return;
                        OnStep(step);
                    });
                    result = await Task.Run(() => MesSelfTest.Run(options, onStep));
                }
                catch (Exception ex)
                {
                    ShowUnexpectedError(ex);
                }

                // Finish 必须在 IsRunning 仍为 true 时执行，随后 finally 置 false 拦截迟到回调
                if (result != null) Finish(result, Loc.T("真 MES"));
            }
            finally
            {
                IsRunning = false;
            }
        }

        /// <summary>本地回环：只验证本机发出的字节与收发/判定链路，不经过网络。</summary>
        private async void RunLoopback()
        {
            if (IsRunning) return;

            MesSelfTestOptions options = BuildOptions();
            BeginRun();
            int runId = _runId;

            try
            {
                MesSelfTestResult result = null;
                try
                {
                    Action<MesSelfTestStep> onStep = step => UiInvoke(() =>
                    {
                        if (runId != _runId || !IsRunning) return;
                        OnStep(step);
                    });
                    result = await Task.Run(() => MesSelfTest.RunLoopback(options, onStep));
                }
                catch (Exception ex)
                {
                    ShowUnexpectedError(ex);
                }

                if (result != null) Finish(result, Loc.T("本地回环"));
            }
            finally
            {
                IsRunning = false;
            }
        }

        /// <summary>按当前生效配置重置全部参数（并重新生成示例报文、复位结果区）。</summary>
        private void ResetFromConfig()
        {
            MesSettings mes = GetMesSettings();

            _mesHostText = mes.Ip ?? "";
            _mesPortText = mes.Port.ToString();
            _selectedEncoding = mes.EncodingValue.ToString();
            _lineEndingText = ToEditableLineEnding(mes.LineEnding);
            _connectTimeoutText = mes.ConnectTimeoutMs.ToString();
            _replyTimeoutText = mes.SendTimeoutMs.ToString();
            _successKeywords = mes.SuccessKeywords ?? "";
            _failureKeywords = mes.FailureKeywords ?? "";
            _messageText = BuildDefaultMessage(mes);

            _lastMode = null;
            ResetRows();
            SummaryText = Loc.T("还没开始：点「开始自测」向 MES 发一帧真实报文，或先点「本地回环自测」只验证本机发送字节。");
            SummaryTone = "Plain";
            NextActionText = "";
            StatusNote = Loc.T("「开始自测」会向 MES 真实发送一帧，不写待上报队列、不改配置");

            RaiseAll(
                nameof(MesHostText), nameof(MesPortText), nameof(MessageText),
                nameof(LineEndingText), nameof(SelectedEncoding),
                nameof(ConnectTimeoutText), nameof(ReplyTimeoutText),
                nameof(SuccessKeywords), nameof(FailureKeywords));
            RaisePreview();
        }

        /// <summary>复制整份自测报告（含参数、五步证据、结论），方便转给 MES 工程师。</summary>
        private void CopyReport()
        {
            string error;
            if (ClipboardService.TrySetText(BuildReportText(), out error))
            {
                StatusNote = Loc.T("报告已复制到剪贴板");
                try
                {
                    if (_host != null && _host.Logger != null)
                        _host.Logger.Info(Loc.T("MES 自测报告已复制到剪贴板"));
                }
                catch { }
            }
            else
            {
                StatusNote = Loc.F("复制报告失败（剪贴板被占用）：{0}", error);
            }
        }

        // =====================================================================
        // 运行流程
        // =====================================================================

        private void BeginRun()
        {
            _runId++;
            IsRunning = true;
            ResetRows();

            SummaryText = Loc.T("正在自测，请稍候…");
            SummaryTone = "Info";
            NextActionText = "";
            StatusNote = Loc.T("正在自测，请稍候…");
        }

        /// <summary>
        /// 引擎每报一步就更新对应行（已由 <see cref="ViewModelBase.UiInvoke"/> 封送到 UI 线程）。
        /// 结论条只由 <see cref="Finish"/> 统一写，这里不碰 Summary：
        /// UiInvoke 是 Background 优先级，可能晚于 await 续体到达，中途改结论会把最终结论盖掉。
        /// </summary>
        private void OnStep(MesSelfTestStep step)
        {
            if (step == null) return;

            SelfTestStepRowViewModel row = FindRow(step.Key);
            if (row != null) row.Apply(step);
        }

        /// <summary>把最终结果写进结论条，并把所有步骤兜底落一遍（防止最后一条进度晚到）。</summary>
        private void Finish(MesSelfTestResult result, string mode)
        {
            if (result == null) return;

            for (int i = 0; i < result.Steps.Count; i++)
            {
                MesSelfTestStep step = result.Steps[i];
                SelfTestStepRowViewModel row = FindRow(step.Key);
                if (row != null) row.Apply(step);
            }

            _lastMode = mode;

            SummaryText = result.Summary ?? "";
            SummaryTone = SelfTestStepRowViewModel.ToneOf(result.Level);
            NextActionText = result.NextAction ?? "";
            StatusNote = result.Success ? Loc.T("自测完成：通过") : Loc.T("自测完成，请按结论条处理");

            try
            {
                if (_host != null && _host.Logger != null)
                {
                    _host.Logger.Info("MES 自测（" + mode + "）[" + (result.Tag ?? "") + "] "
                                      + (result.Summary ?? ""));
                }
            }
            catch { }
        }

        private void ShowUnexpectedError(Exception ex)
        {
            SummaryText = Loc.F("自测过程出错：{0}", ex == null ? Loc.T("未知错误") : ex.Message);
            SummaryTone = "Ng";
            NextActionText = Loc.T("重试一次；仍失败则点「复制报告」发给开发者。");
            StatusNote = Loc.T("自测出错");
        }

        // =====================================================================
        // 内部辅助
        // =====================================================================

        private MesSettings GetMesSettings()
        {
            if (_host != null && _host.Settings != null && _host.Settings.Mes != null)
                return _host.Settings.Mes;
            return new MesSettings();
        }

        /// <summary>把界面表单收成引擎参数。解析不了的数字传 0 / -1，交给引擎统一报"参数有误"。</summary>
        private MesSelfTestOptions BuildOptions()
        {
            int port, connectMs, replyMs;
            int.TryParse((_mesPortText ?? "").Trim(), out port);
            int.TryParse((_connectTimeoutText ?? "").Trim(), out connectMs);
            int.TryParse((_replyTimeoutText ?? "").Trim(), out replyMs);

            return new MesSelfTestOptions
            {
                Host = (_mesHostText ?? "").Trim(),
                Port = port,
                MessageText = _messageText ?? "",
                LineEndingText = _lineEndingText ?? "",
                EncodingName = string.IsNullOrWhiteSpace(_selectedEncoding)
                    ? TextEncodingName.ASCII.ToString()
                    : _selectedEncoding,
                ConnectTimeoutMs = connectMs,
                ReplyTimeoutMs = replyMs,
                SuccessKeywords = _successKeywords ?? "",
                FailureKeywords = _failureKeywords ?? ""
            };
        }

        private void RaisePreview()
        {
            RaiseAll(
                nameof(EndingPreview), nameof(PayloadPreviewText),
                nameof(PayloadPreviewHex), nameof(PayloadPreviewMeta));
        }

        private string CurrentEncodingDisplay()
        {
            for (int i = 0; i < EncodingOptions.Count; i++)
            {
                if (string.Equals(EncodingOptions[i].Value, _selectedEncoding, StringComparison.OrdinalIgnoreCase))
                    return EncodingOptions[i].Display;
            }
            return "ASCII";
        }

        private void ResetRows()
        {
            Rows.Clear();
            Rows.Add(new SelfTestStepRowViewModel(MesSelfTest.KeyPayload, "1", Loc.T("组装发送字节"),
                Loc.T("按当前配置拼出发送字节（含行结束符与编码）")));
            Rows.Add(new SelfTestStepRowViewModel(MesSelfTest.KeyConnect, "2", Loc.T("连接 MES"),
                Loc.T("用独立连接连到上面的 IP : 端口，不碰生产连接")));
            Rows.Add(new SelfTestStepRowViewModel(MesSelfTest.KeySend, "3", Loc.T("发送测试报文"),
                Loc.T("发出一帧，确认字节真的写入连接")));
            Rows.Add(new SelfTestStepRowViewModel(MesSelfTest.KeyReply, "4", Loc.T("等待服务器回包"),
                Loc.T("等服务器回复；对端断开或超时都会说明")));
            Rows.Add(new SelfTestStepRowViewModel(MesSelfTest.KeyVerdict, "5", Loc.T("应答判定"),
                Loc.T("按成功 / 失败关键字判定结果")));
        }

        private SelfTestStepRowViewModel FindRow(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            for (int i = 0; i < Rows.Count; i++)
            {
                if (string.Equals(Rows[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    return Rows[i];
            }
            return null;
        }

        /// <summary>
        /// 按当前配置模板渲染一帧示例报文：载体号 / 工位号用 0000 占位。
        /// 界面会提示把它改成真实盘子号、工位号。
        /// </summary>
        private static string BuildDefaultMessage(MesSettings mes)
        {
            if (mes == null) mes = new MesSettings();

            ReadRecord sample = new ReadRecord();
            sample.CarrierId = "0000";
            sample.StationId = "0000";
            sample.ReadAt = DateTime.Now;

            return MesMessageCodec.BuildUpText(sample, mes, 1);
        }

        /// <summary>
        /// 把配置里的行结束符转成适合放进输入框的文本：
        /// \r\n\t 组合显示成字面 <c>\r\n</c>；其它控制字节显示成 <c>HEX:xx</c>，保证往返可解析。
        /// </summary>
        private static string ToEditableLineEnding(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";

            string resolved = TextTemplate.ResolveLineEnding(raw, MesMessageCodec.DefaultLineEnding);
            if (resolved.Length == 0) return "";

            bool simple = true;
            for (int i = 0; i < resolved.Length; i++)
            {
                char c = resolved[i];
                if (c != '\r' && c != '\n') { simple = false; break; }
            }
            if (simple) return TextTemplate.LineEndingToDisplay(resolved);

            byte[] bytes = Encoding.ASCII.GetBytes(resolved);
            StringBuilder sb = new StringBuilder("HEX:");
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("X2"));
            return sb.ToString();
        }

        private string BuildReportText()
        {
            MesSelfTestOptions options = BuildOptions();
            byte[] payload = MesSelfTest.BuildPayloadBytes(options);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Loc.T("MES 自测报告"));
            sb.AppendLine(Loc.F("时间：{0}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
            sb.AppendLine(Loc.F("运行模式：{0}", _lastMode ?? Loc.T("尚未运行（以下为当前参数与步骤）")));
            sb.AppendLine(Loc.F("目标：{0} : {1}", MesHostText ?? "", MesPortText ?? ""));
            sb.AppendLine(Loc.F("测试报文：{0}", TextTemplate.LineEndingToDisplay(MesSelfTest.BuildPayloadText(options))));
            sb.AppendLine(Loc.F("发送 HEX：{0}", MesSelfTest.FormatHex(payload)));
            sb.AppendLine(Loc.F("行结束符：{0}", EndingPreview));
            sb.AppendLine(Loc.F("编码：{0}", CurrentEncodingDisplay()));
            sb.AppendLine("超时：连接 " + (ConnectTimeoutText ?? "") + " ms / 等待回包 "
                          + (ReplyTimeoutText ?? "") + " ms");
            sb.AppendLine("成功关键字：" + (string.IsNullOrWhiteSpace(SuccessKeywords)
                ? "空（有应答即成功）" : SuccessKeywords.Trim()));
            sb.AppendLine("失败关键字：" + (string.IsNullOrWhiteSpace(FailureKeywords)
                ? "空" : FailureKeywords.Trim()));
            sb.AppendLine();

            for (int i = 0; i < Rows.Count; i++)
            {
                SelfTestStepRowViewModel r = Rows[i];
                sb.AppendLine(r.IndexText + ". " + r.StepTitle + " —— " + r.StatusText);

                if (!string.IsNullOrWhiteSpace(r.Detail))
                    sb.AppendLine("   " + r.Detail);

                if (!string.IsNullOrWhiteSpace(r.Advice))
                    sb.AppendLine(Loc.F("   建议：{0}", r.Advice));

                if (!string.IsNullOrWhiteSpace(r.Evidence))
                {
                    sb.AppendLine(Loc.T("   报文："));
                    string[] lines = r.Evidence.Replace("\r\n", "\n").Split('\n');
                    for (int k = 0; k < lines.Length; k++)
                        sb.AppendLine("     " + lines[k]);
                }

                sb.AppendLine();
            }

            sb.AppendLine(Loc.F("结论：{0}", SummaryText ?? ""));
            if (HasNextAction)
                sb.AppendLine(Loc.F("下一步：{0}", NextActionText));

            return sb.ToString();
        }
    }

    /// <summary>编码下拉项（显示名与配置值分开，避免界面把 UTF-8 传给只认枚举名 UTF8 的解析器）。</summary>
    public sealed class EncodingOption
    {
        public string Value { get; set; }
        public string Display { get; set; }

        public override string ToString()
        {
            return Display ?? Value ?? "";
        }
    }

    /// <summary>
    /// MES 自测的一步结果行（模式照搬 DiagnosticsViewModel.ProbeRowViewModel）。
    ///
    /// <para>
    /// 颜色通过 <see cref="Tone"/> 字符串交给 <c>ChipPresenter</c> 与样式触发器，
    /// 不在 VM 里存画刷快照（换肤后快照会失效，见 AGENTS.md 坑位表）。
    /// </para>
    /// </summary>
    public class SelfTestStepRowViewModel : ViewModelBase
    {
        public SelfTestStepRowViewModel(string key, string indexText, string title, string hint)
        {
            Key = key;
            IndexText = indexText;
            _stepTitle = title;
            _level = MesSelfTestLevel.Pending;
            _statusText = Loc.T("待自测");
            _tone = "Plain";
            _iconText = "○";
            _detail = hint ?? "";
            _advice = "";
            _evidence = "";
        }

        /// <summary>稳定标识，与引擎的 <see cref="MesSelfTestStep.Key"/> 对应。</summary>
        public string Key { get; private set; }

        /// <summary>序号（"1"~"5"）。</summary>
        public string IndexText { get; private set; }

        private string _stepTitle;
        public string StepTitle
        {
            get { return _stepTitle; }
            private set { Set(ref _stepTitle, value); }
        }

        private MesSelfTestLevel _level;
        public MesSelfTestLevel Level
        {
            get { return _level; }
            private set { Set(ref _level, value); }
        }

        private string _statusText;
        public string StatusText
        {
            get { return _statusText; }
            private set { Set(ref _statusText, value); }
        }

        /// <summary>"Ok" / "Warn" / "Ng" / "Info" / "Plain"，给 ChipPresenter 与样式触发器用。</summary>
        private string _tone;
        public string Tone
        {
            get { return _tone; }
            private set { Set(ref _tone, value); }
        }

        private string _iconText;
        public string IconText
        {
            get { return _iconText; }
            private set { Set(ref _iconText, value); }
        }

        private string _detail;
        public string Detail
        {
            get { return _detail; }
            private set { Set(ref _detail, value); }
        }

        private string _advice;
        public string Advice
        {
            get { return _advice; }
            private set
            {
                if (Set(ref _advice, value))
                    Raise(nameof(ShowAdvice));
            }
        }

        private string _evidence;
        public string Evidence
        {
            get { return _evidence; }
            private set
            {
                if (Set(ref _evidence, value))
                    Raise(nameof(ShowEvidence));
            }
        }

        public bool ShowAdvice
        {
            get { return !string.IsNullOrWhiteSpace(_advice); }
        }

        public bool ShowEvidence
        {
            get { return !string.IsNullOrWhiteSpace(_evidence); }
        }

        /// <summary>把引擎结果贴到这一行上。</summary>
        public void Apply(MesSelfTestStep step)
        {
            if (step == null) return;

            if (!string.IsNullOrWhiteSpace(step.Title))
                StepTitle = step.Title;

            Level = step.Level;
            StatusText = StatusOf(step.Level);
            Tone = ToneOf(step.Level);
            IconText = IconOf(step.Level);
            Detail = step.Detail ?? "";
            Advice = step.Advice ?? "";
            Evidence = step.Evidence ?? "";
        }

        public static string ToneOf(MesSelfTestLevel level)
        {
            switch (level)
            {
                case MesSelfTestLevel.Pass: return "Ok";
                case MesSelfTestLevel.Warn: return "Warn";
                case MesSelfTestLevel.Fail: return "Ng";
                case MesSelfTestLevel.Running: return "Info";
                default: return "Plain";
            }
        }

        private static string StatusOf(MesSelfTestLevel level)
        {
            switch (level)
            {
                case MesSelfTestLevel.Pass: return Loc.T("通过");
                case MesSelfTestLevel.Warn: return Loc.T("注意");
                case MesSelfTestLevel.Fail: return Loc.T("失败");
                case MesSelfTestLevel.Running: return Loc.T("自测中");
                case MesSelfTestLevel.Skip: return Loc.T("跳过");
                default: return Loc.T("待自测");
            }
        }

        /// <summary>图标只用项目已验证过的字符（✓ ⚠ ✕ ◐ ○ –），避免缺字形画成空心方框。</summary>
        private static string IconOf(MesSelfTestLevel level)
        {
            switch (level)
            {
                case MesSelfTestLevel.Pass: return "✓";
                case MesSelfTestLevel.Warn: return "⚠";
                case MesSelfTestLevel.Fail: return "✕";
                case MesSelfTestLevel.Running: return "◐";
                case MesSelfTestLevel.Skip: return "–";
                default: return "○";
            }
        }
    }
}
