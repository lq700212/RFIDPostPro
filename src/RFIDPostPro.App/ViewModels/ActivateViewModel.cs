using System;
using System.Windows;
using System.Windows.Input;
using Kaleidoscope.Security;
using RFIDPostPro.App.Services;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 软件激活弹窗 VM（设计稿 dlg-activate，660×620）。
    ///
    /// <para>
    /// 【信息顺序 = 用户实际动作顺序】<br/>
    /// 看状态 → 复制设备码 → 发厂商 → 拿回激活码 → 粘贴 → 立即激活。
    /// 每一步都在同一屏内完成，失败原因就地显示在按钮上方，
    /// 不弹二次提示框（现场"弹窗套弹窗"最容易点丢）。
    /// </para>
    ///
    /// <para>
    /// 【契约在库，本类只做壳】<br/>
    /// 指纹采集 / 挑战值派生 / 验签 / 落盘全部走 <see cref="LicenseGate"/>，
    /// 本类不碰密钥、不自己拼设备码格式。产品 ID 由 App 启动时统一覆盖为
    /// <c>LicenseCodec.ProductRfid</c>，所以这里拿到的设备码前缀是 <c>RFID-</c>。
    /// </para>
    ///
    /// <para>
    /// 【为什么成功也不自动关窗】<br/>
    /// 激活是低频、关键、需要留证据的操作：让用户亲眼看到状态从"试用中"
    /// 变成"永久授权"再自己关闭，比"一闪就消失"踏实。按钮随后变成"完成"。
    /// </para>
    /// </summary>
    public class ActivateViewModel : ViewModelBase
    {
        /// <summary>激活成功后的回调（设置页用来刷新授权卡）。</summary>
        private readonly Action _onActivated;

        /// <summary>本机设备码里带出的挑战值（提交时校验，防重放）。</summary>
        private string _challenge;

        private string _deviceCode;
        private string _codeText;
        private string _charCountText;
        private string _messageText;
        private string _messageKind;
        private string _stateText;
        private string _metaText;
        private string _badgeText;
        private string _badgeKind;
        private string _submitText;
        private bool _isActivated;
        private bool _isBusy;

        /// <summary>复制设备码（写系统剪贴板）。</summary>
        public ICommand CopyDeviceCodeCommand { get; private set; }

        /// <summary>从剪贴板粘贴激活码。</summary>
        public ICommand PasteCommand { get; private set; }

        /// <summary>清空输入框。</summary>
        public ICommand ClearCommand { get; private set; }

        /// <summary>提交激活（已激活后变成"完成"=关闭）。</summary>
        public ICommand SubmitCommand { get; private set; }

        /// <summary>稍后再说 / 关闭。</summary>
        public ICommand CloseCommand { get; private set; }

        /// <summary>请求关闭窗口（View 订阅它）。</summary>
        public event EventHandler CloseRequested;

        /// <summary>
        /// 复制设备码彻底失败（剪贴板被占用）时触发：View 收到后聚焦并全选设备码输入框，
        /// 用户直接按 Ctrl+C 就能手动复制，不用自己拖选。
        /// </summary>
        public event EventHandler SelectDeviceCodeRequested;

        /// <summary>弹窗结果（true = 本次会话内激活成功过）。</summary>
        public bool? DialogResult { get; set; }

        public ActivateViewModel(Action onActivated = null)
        {
            _onActivated = onActivated;

            CopyDeviceCodeCommand = new RelayCommand(CopyDeviceCode);
            PasteCommand = new RelayCommand(PasteCode);
            ClearCommand = new RelayCommand(ClearCode);
            SubmitCommand = new RelayCommand(Submit);
            CloseCommand = new RelayCommand(Close);

            _messageKind = "info";
            _submitText = Loc.T("立即激活");

            LoadDeviceCode();
            RefreshState();
        }

        // ---------- 对外属性 ----------

        /// <summary>本机设备码（RFID-XXXXXXXX-XXXXXXXX-XXXX，30 天内恒定）。</summary>
        public string DeviceCode
        {
            get { return _deviceCode; }
            private set { Set(ref _deviceCode, value); }
        }

        /// <summary>用户粘贴的激活码原文。</summary>
        public string CodeText
        {
            get { return _codeText; }
            set
            {
                if (!Set(ref _codeText, value)) return;
                UpdateCharCount();
            }
        }

        /// <summary>字符计数（"0 / 128 字符"；忽略空格与 '-'）。</summary>
        public string CharCountText
        {
            get { return _charCountText; }
            private set { Set(ref _charCountText, value); }
        }

        /// <summary>底部提示/失败原因文字。</summary>
        public string MessageText
        {
            get { return _messageText; }
            private set
            {
                if (!Set(ref _messageText, value)) return;
                Raise(nameof(HasMessage));
            }
        }

        /// <summary>有提示内容（无消息时整个提示条不占位）。</summary>
        public bool HasMessage
        {
            get { return !string.IsNullOrEmpty(_messageText); }
        }

        /// <summary>提示语义：info / ok / ng（XAML 用 DataTrigger 换色）。</summary>
        public string MessageKind
        {
            get { return _messageKind; }
            private set { Set(ref _messageKind, value); }
        }

        /// <summary>状态头主文案（"试用中 · 剩余 27 天"）。</summary>
        public string StateText
        {
            get { return _stateText; }
            private set { Set(ref _stateText, value); }
        }

        /// <summary>状态头副文案（到期后果/激活效果）。</summary>
        public string MetaText
        {
            get { return _metaText; }
            private set { Set(ref _metaText, value); }
        }

        /// <summary>状态徽章文字（试用 / 永久 / 已过期 / 未激活）。</summary>
        public string BadgeText
        {
            get { return _badgeText; }
            private set { Set(ref _badgeText, value); }
        }

        /// <summary>徽章语义：ok / warn / ng / idle（XAML 用 DataTrigger 换色）。</summary>
        public string BadgeKind
        {
            get { return _badgeKind; }
            private set
            {
                if (Set(ref _badgeKind, value))
                    Raise(nameof(BadgeTone));
            }
        }

        /// <summary>状态徽章语义色（ChipPresenter.Tone）：ok=Ok、warn=Warn、ng=Ng、其余=Plain。</summary>
        public string BadgeTone
        {
            get
            {
                switch (_badgeKind)
                {
                    case "ok": return "Ok";
                    case "warn": return "Warn";
                    case "ng": return "Ng";
                    default: return "Plain";
                }
            }
        }

        /// <summary>底部主按钮文字（未激活"立即激活"；已激活"完成"）。</summary>
        public string SubmitText
        {
            get { return _submitText; }
            private set { Set(ref _submitText, value); }
        }

        // ---------- 设备码 ----------

        /// <summary>
        /// 取设备码：指纹 + 当前 30 天档挑战值 → 库拼成 RFID-XXXXXXXX-XXXXXXXX-XXXX。
        /// 指纹采集失败时显示原因而不是空串（空设备码发给厂商等于白跑一趟）。
        /// </summary>
        private void LoadDeviceCode()
        {
            string fp8, error;
            if (!LicenseGate.TryGetFingerprint(out fp8, out error))
            {
                DeviceCode = Loc.F("无法获取本机设备指纹：{0}", error);
                _challenge = null;
                return;
            }

            _challenge = LicenseGate.NewChallenge();
            DeviceCode = LicenseCodec.BuildDeviceCode(LicenseGate.HostProductId, fp8, _challenge);
        }

        // ---------- 状态 ----------

        /// <summary>按 LicenseGate 当前状态刷新状态头与徽章。</summary>
        private void RefreshState()
        {
            LicenseGate.Refresh();

            switch (LicenseGate.CurrentState)
            {
                case LicenseState.Permanent:
                    StateText = Loc.T("已激活 · 永久授权");
                    MetaText = Loc.T("重装不用重新激活；换机需重新提供设备码。");
                    BadgeText = Loc.T("永久");
                    BadgeKind = "ok";
                    break;

                case LicenseState.Trial:
                    int days = Math.Max(0, (LicenseGate.TrialExpiry.Date - DateTime.Now.Date).Days);
                    StateText = Loc.F("试用中 · 剩余 {0} 天", days);
                    MetaText = Loc.T("到期后停止采集，已存数据不丢；激活立即生效。");
                    BadgeText = Loc.T("试用");
                    BadgeKind = "warn";
                    break;

                case LicenseState.Expired:
                    StateText = Loc.T("试用已到期 · 采集已停止");
                    MetaText = Loc.T("输入激活码后立即恢复采集。");
                    BadgeText = Loc.T("已过期");
                    BadgeKind = "ng";
                    break;

                case LicenseState.FingerprintError:
                    StateText = Loc.T("设备指纹不符 · 需要重新激活");
                    MetaText = Loc.T("换主板或系统盘后需用新设备码重新签发。");
                    BadgeText = Loc.T("指纹异常");
                    BadgeKind = "ng";
                    break;

                default:
                    StateText = Loc.T("未激活");
                    MetaText = Loc.T("输入激活码后即可开始采集。");
                    BadgeText = Loc.T("未激活");
                    BadgeKind = "idle";
                    break;
            }
        }

        // ---------- 命令 ----------

        private void CopyDeviceCode()
        {
            if (string.IsNullOrEmpty(_deviceCode)) return;

            string error;
            if (ClipboardService.TrySetText(_deviceCode, out error))
            {
                SetMessage(Loc.T("设备码已复制。"), "ok");
                return;
            }

            // 剪贴板被其他进程长期占用：不把原始 COM 异常糊满屏幕，选中输入框让用户 Ctrl+C
            SetMessage(Loc.T("复制失败（剪贴板被占用），已选中设备码，请按 Ctrl+C 手动复制。"), "ng");
            EventHandler handler = SelectDeviceCodeRequested;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private void PasteCode()
        {
            string text, error;
            if (!ClipboardService.TryGetText(out text, out error))
            {
                SetMessage(Loc.T("读取剪贴板失败（剪贴板被占用），请点输入框手动粘贴。"), "ng");
                return;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                SetMessage(Loc.T("剪贴板里没有文本。"), "ng");
                return;
            }

            CodeText = text.Trim();
            SetMessage(Loc.T("已粘贴，点「立即激活」。"), "info");
        }

        private void ClearCode()
        {
            CodeText = string.Empty;
            SetMessage(Loc.T("已清空。"), "info");
        }

        private void Submit()
        {
            // 已激活：按钮语义变成"完成"，直接关窗
            if (_isActivated)
            {
                Close();
                return;
            }

            if (_isBusy) return;

            if (string.IsNullOrWhiteSpace(_codeText))
            {
                SetMessage(Loc.T("请先粘贴激活码。"), "ng");
                return;
            }

            _isBusy = true;
            try
            {
                // 契约：第二个参数必须是设备码里的挑战值（收旧码重放在库内拦下）
                string error = LicenseGate.TryActivate(_codeText, _challenge);

                if (error == null)
                {
                    _isActivated = true;
                    SubmitText = Loc.T("完成");
                    RefreshState();
                    SetMessage(Loc.T("激活成功，永久授权已生效。"), "ok");

                    Action cb = _onActivated;
                    if (cb != null) cb();
                }
                else
                {
                    SetMessage(error, "ng");
                }
            }
            catch (Exception ex)
            {
                SetMessage(Loc.F("激活过程出错：{0}", ex.Message), "ng");
            }
            finally
            {
                _isBusy = false;
            }
        }

        private void Close()
        {
            DialogResult = _isActivated;
            EventHandler handler = CloseRequested;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        // ---------- 辅助 ----------

        private void UpdateCharCount()
        {
            int n = 0;
            if (!string.IsNullOrEmpty(_codeText))
            {
                for (int i = 0; i < _codeText.Length; i++)
                {
                    char c = _codeText[i];
                    if (char.IsWhiteSpace(c) || c == '-') continue;
                    n++;
                }
            }

            CharCountText = Loc.F("{0} / 128 字符", n);
        }

        private void SetMessage(string text, string kind)
        {
            MessageText = text;
            MessageKind = kind;
        }
    }
}
