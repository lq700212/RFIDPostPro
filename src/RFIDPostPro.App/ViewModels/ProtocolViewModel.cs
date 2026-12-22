using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows.Input;
using RFIDPostPro.Business;
using RFIDPostPro.Domain.Configuration;
using RFIDPostPro.Domain.Entities;
using RFIDPostPro.Domain.Localization;
using RFIDPostPro.Domain.Protocols;
using RFIDPostPro.Infrastructure.Storage;

using RFIDPostPro.App.Services.Localization;
namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// 一个配置项在界面上的编辑状态。
    /// <para>
    /// 【三态同源】文本框、下拉框、开关各自绑 <see cref="Text"/> / <see cref="SelectedOption"/> /
    /// <see cref="IsChecked"/>，按 <see cref="Def"/> 的形态只有其中一个可见；
    /// 写回配置时统一经 <see cref="RawValue"/> 取原始文本。
    /// </para>
    /// </summary>
    public sealed class FieldViewModel : ViewModelBase
    {
        private readonly ProtocolViewModel _owner;
        private string _text = "";
        private bool _isChecked;
        private SettingOption _selected;
        private bool _isVisible = true;
        private bool _isChanged;

        /// <summary>下拉里没有对应选项时保留的原值（手改配置写错的情况），写回时不丢。</summary>
        private string _orphan;

        internal FieldViewModel(FieldDef def, ProtocolViewModel owner)
        {
            Def = def;
            _owner = owner;
        }

        public FieldDef Def { get; private set; }

        public string Title { get { return Loc.T(Def.Title ?? ""); } }
        public string Path { get { return Def.Path; } }
        public string Unit { get { return Loc.T(Def.Unit ?? ""); } }

        /// <summary>说明文字：下拉项有自己的说明时拼在后面（选中什么解释什么）。</summary>
        public string Tip
        {
            get
            {
                string baseTip = Loc.T(Def.Tip ?? "");
                if (Def.Kind != FieldKind.Option || _selected == null || string.IsNullOrEmpty(_selected.Tip))
                    return baseTip;
                return string.IsNullOrEmpty(baseTip) ? _selected.Tip : baseTip + "\r\n" + _selected.Tip;
            }
        }

        /// <summary>出厂默认值（放在名称下面的小字，也是"恢复默认"的目标）。</summary>
        public string DefaultText
        {
            get
            {
                string raw = Def.DefaultValue ?? "";
                string shown = Def.ToDisplay == null ? raw : Def.ToDisplay(raw);
                return Loc.F("默认 {0}", string.IsNullOrEmpty(shown) ? Loc.T("（空）") : shown);
            }
        }

        /// <summary>与出厂默认值不同（名称旁标"已改"）。</summary>
        public bool IsChanged
        {
            get { return _isChanged; }
            internal set { Set(ref _isChanged, value); }
        }

        /// <summary>是否显示（依赖其它配置项）。</summary>
        public bool IsVisible
        {
            get { return _isVisible; }
            internal set { Set(ref _isVisible, value); }
        }

        public bool IsSingleLine { get { return Def.Kind == FieldKind.Text || Def.Kind == FieldKind.Number; } }
        public bool IsNumber { get { return Def.Kind == FieldKind.Number; } }
        public bool IsMemo { get { return Def.Kind == FieldKind.Memo; } }
        public bool IsOption { get { return Def.Kind == FieldKind.Option; } }
        public bool IsToggle { get { return Def.Kind == FieldKind.Toggle; } }
        public bool IsMono { get { return Def.Mono; } }

        /// <summary>没有单位时把"ms"之类的后缀藏起来。</summary>
        public bool HasUnit { get { return !string.IsNullOrEmpty(Def.Unit); } }

        public SettingOption[] Options { get { return Def.Options ?? new SettingOption[0]; } }

        /// <summary>无障碍名带路径，93 个输入框各有唯一的名字，自动化工具才定位得到。</summary>
        public string AutomationName
        {
            get { return "通用配置 " + Def.Path; }
        }

        public string Text
        {
            get { return _text; }
            set
            {
                if (Set(ref _text, value)) _owner.OnFieldEdited(this);
            }
        }

        public bool IsChecked
        {
            get { return _isChecked; }
            set
            {
                if (Set(ref _isChecked, value)) _owner.OnFieldEdited(this);
            }
        }

        public SettingOption SelectedOption
        {
            get { return _selected; }
            set
            {
                if (!Set(ref _selected, value)) return;
                Raise(nameof(Tip));           // 说明文字跟着选中项变
                _owner.OnFieldEdited(this);
            }
        }

        /// <summary>当前编辑状态的原始值（配置文件里的口径）。</summary>
        internal string RawValue
        {
            get
            {
                switch (Def.Kind)
                {
                    case FieldKind.Toggle: return _isChecked ? "true" : "false";
                    case FieldKind.Option: return _selected == null ? (_orphan ?? "") : _selected.Value;
                    default:
                        return Def.FromDisplay == null ? (_text ?? "") : Def.FromDisplay(_text ?? "");
                }
            }
        }

        /// <summary>从一份配置里读出这一项的当前值，填进编辑器（不触发"已编辑"）。</summary>
        internal void Load(AppSettings settings)
        {
            string raw = Def.Get(settings) ?? "";

            switch (Def.Kind)
            {
                case FieldKind.Toggle:
                    _isChecked = raw == "true";
                    break;

                case FieldKind.Option:
                    _orphan = null;
                    _selected = null;
                    SettingOption[] options = Def.Options;
                    for (int i = 0; options != null && i < options.Length; i++)
                    {
                        if (string.Equals(options[i].Value, raw, StringComparison.OrdinalIgnoreCase))
                        {
                            _selected = options[i];
                            break;
                        }
                    }
                    if (_selected == null) _orphan = raw;
                    break;

                default:
                    _text = Def.ToDisplay == null ? raw : Def.ToDisplay(raw);
                    break;
            }

            RaiseAll(nameof(Text), nameof(IsChecked), nameof(SelectedOption), nameof(Tip));
            RefreshFlags(settings);
        }

        /// <summary>重算"已改"标记（相对出厂默认值）。</summary>
        internal void RefreshFlags(AppSettings settings)
        {
            IsChanged = !string.Equals(RawValue, Def.DefaultValue ?? "", StringComparison.Ordinal);
        }

        /// <summary>恢复出厂默认值。</summary>
        internal void ResetToDefault()
        {
            string raw = Def.DefaultValue ?? "";
            bool saveOrphan = false;

            switch (Def.Kind)
            {
                case FieldKind.Toggle:
                    IsChecked = raw == "true";
                    break;

                case FieldKind.Option:
                    SettingOption[] options = Def.Options;
                    SettingOption match = null;
                    for (int i = 0; options != null && i < options.Length; i++)
                    {
                        if (string.Equals(options[i].Value, raw, StringComparison.OrdinalIgnoreCase))
                        {
                            match = options[i];
                            break;
                        }
                    }
                    if (match != null) SelectedOption = match;
                    else saveOrphan = true;
                    break;

                default:
                    Text = Def.ToDisplay == null ? raw : Def.ToDisplay(raw);
                    break;
            }

            if (saveOrphan) _orphan = raw;
        }
    }

    /// <summary>一个配置分组（左侧导航的一项）。</summary>
    public sealed class GroupViewModel : ViewModelBase
    {
        private bool _isSelected;
        private int _changedCount;

        internal GroupViewModel(GroupDef def, ProtocolViewModel owner, AppSettings settings)
        {
            Def = def;
            _owner = owner;

            Fields = new ObservableCollection<FieldViewModel>();
            if (def.Fields != null)
            {
                for (int i = 0; i < def.Fields.Length; i++)
                {
                    FieldViewModel field = new FieldViewModel(def.Fields[i], owner);
                    field.Load(settings);
                    Fields.Add(field);
                }
            }
        }

        private readonly ProtocolViewModel _owner;

        public GroupDef Def { get; private set; }

        public string Title { get { return Loc.T(Def.Title ?? ""); } }
        public string Subtitle { get { return Loc.T(Def.Subtitle ?? ""); } }
        public bool IsTools { get { return Def.IsTools; } }

        public ObservableCollection<FieldViewModel> Fields { get; private set; }

        /// <summary>本组里与出厂默认值不同的项数（导航角标）。</summary>
        public int ChangedCount
        {
            get { return _changedCount; }
            internal set
            {
                if (Set(ref _changedCount, value)) Raise(nameof(HasChanges));
            }
        }

        public bool HasChanges { get { return _changedCount > 0; } }

        public string ChangedText
        {
            get { return Loc.F("{0} 项已改", _changedCount); }
        }

        /// <summary>是否选中（导航用；设为 true 就切到这一组）。</summary>
        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (!value || _isSelected) return;
                _isSelected = true;
                Raise(nameof(IsSelected));
                _owner.Select(this);
            }
        }

        internal void SetSelectedSilently(bool value)
        {
            _isSelected = value;
            Raise(nameof(IsSelected));
        }

        /// <summary>本组有没有可以恢复默认的项。</summary>
        public bool CanReset
        {
            get
            {
                for (int i = 0; i < Fields.Count; i++)
                {
                    if (Fields[i].IsVisible && Fields[i].IsChanged) return true;
                }
                return false;
            }
        }

        internal void ResetVisibleToDefault()
        {
            for (int i = 0; i < Fields.Count; i++)
            {
                if (Fields[i].IsVisible) Fields[i].ResetToDefault();
            }
        }
    }

    /// <summary>
    /// 通用配置页 VM（仅最高权限账号可进）：把所有"不确定、因现场而异"的配置项集中在一页。
    ///
    /// <para>
    /// 【草稿纪律】界面上的编辑先落在草稿 <c>_draft</c> 上（试算也用草稿），
    /// 点「保存并生效」才写回宿主配置并热更。边改边试算不会影响正在运行的采集。
    /// </para>
    ///
    /// <para>
    /// 【只写自己登记的字段】保存时逐项把清单里的字段写进 <c>_host.Settings</c>，
    /// 而不是拿整份草稿去替换——设备列表、工位映射不归本页管，别的页面改过的值不能被这里盖掉。
    /// </para>
    ///
    /// <para>
    /// 【保存会重建连接】热更是"停采集 → 释放旧组件 → 按新配置重建"，连接会闪断一下。
    /// 这一步有线程 Join，放后台线程做，期间按钮置灰、状态条显示"正在保存"。
    /// </para>
    /// </summary>
    public sealed class ProtocolViewModel : ViewModelBase
    {
        private readonly AppHost _host;
        private readonly MainViewModel _main;
        private AppSettings _draft;
        private readonly List<FieldViewModel> _all = new List<FieldViewModel>();

        private GroupViewModel _selectedGroup;
        private string _statusSource = "";
        private object[] _statusArgs;
        private string _statusText = "";
        private string _statusTone = "Plain";
        private bool _hasUnsavedChanges;
        private bool _isSaving;

        // 试算工具的输入输出（输出先空着，getter 里给当前语言的引导语，切语言即时跟着变）
        private string _epcInput = "";
        private string _epcOutput;
        private string _msgCarrier = "";
        private string _msgStation = "";
        private string _msgReply = "";
        private string _messageOutput;
        private string _cmdTemplate = "";
        private string _cmdAddress = "1";
        private string _cmdAnt = "";
        private string _commandOutput;
        private SettingOption _selectedPreset;
        private string _frameInput = "";
        private string _frameOutput;

        public ProtocolViewModel(AppHost host, MainViewModel main)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            _host = host;
            _main = main;

            _draft = JsonConfigRepository.Clone(host.Settings);

            Groups = new ObservableCollection<GroupViewModel>();
            GroupDef[] defs = ProtocolCatalog.Groups;
            for (int i = 0; i < defs.Length; i++)
            {
                GroupViewModel g = new GroupViewModel(defs[i], this, _draft);
                foreach (FieldViewModel f in g.Fields) _all.Add(f);
                Groups.Add(g);
            }

            SaveCommand = new RelayCommand(Save, () => !_isSaving);
            RevertCommand = new RelayCommand(Revert, () => !_isSaving && _hasUnsavedChanges);
            ResetGroupCommand = new RelayCommand(ResetGroup, () => !_isSaving && _selectedGroup != null && _selectedGroup.CanReset);
            ResetAllCommand = new RelayCommand(ResetAll, () => !_isSaving);
            SelectGroupCommand = new RelayCommand(p =>
            {
                GroupViewModel group = p as GroupViewModel;
                if (group != null) Select(group);
            });
            TryEpcCommand = new RelayCommand(TryEpc);
            TryMessageCommand = new RelayCommand(TryMessage);
            TryCommandCommand = new RelayCommand(TryCommand);
            TryFrameCommand = new RelayCommand(TryFrame);
            FillExampleCommand = new RelayCommand(p => FillExample(p as string));

            CommandPresets = new ObservableCollection<SettingOption>();
            RefreshPresets();

            if (Groups.Count > 0) Groups[0].SetSelectedSilently(true);
            _selectedGroup = Groups.Count > 0 ? Groups[0] : null;

            // 按当前配置算一遍条件显隐与"已改"角标
            RefreshVisibility();
            for (int i = 0; i < Groups.Count; i++) Groups[i].ChangedCount = CountChanged(Groups[i]);

            // 配置自检有问题（命令模板非法、正则无效等）先报出来，别等保存时才发现
            string error = host.Settings.Validate();
            if (error != null) SetStatus("当前配置有一处不合理：{0}", "Warn", error);
            else SetStatus("改动先落在草稿上，点「保存并生效」才写入配置并重连设备。右下角「试算工具」可用真实数据验证解析规则。", "Plain");

            // 状态条与试算预设里存的是文案键，切语言时重算一遍（其余属性由 ViewModelBase 自动通知）
            LocCore.LanguageChanged += (s, e) => UiInvoke(RefreshLanguageTexts);
        }

        /// <summary>语言切换后重算：状态条按原文键重新查表；预设下拉重建（选项文案是拼出来的）。</summary>
        private void RefreshLanguageTexts()
        {
            if (!string.IsNullOrEmpty(_statusSource))
            {
                StatusText = (_statusArgs == null || _statusArgs.Length == 0)
                    ? Loc.T(_statusSource) : Loc.F(_statusSource, _statusArgs);
            }
            RefreshPresets();
        }

        public ObservableCollection<GroupViewModel> Groups { get; private set; }

        /// <summary>试算工具那个分组（左侧导航最后一项）。</summary>
        public GroupViewModel ToolsGroup
        {
            get
            {
                for (int i = 0; i < Groups.Count; i++)
                {
                    if (Groups[i].IsTools) return Groups[i];
                }
                return null;
            }
        }

        public GroupViewModel SelectedGroup
        {
            get { return _selectedGroup; }
            private set
            {
                if (Set(ref _selectedGroup, value))
                    RaiseAll(nameof(CurrentTitle), nameof(CurrentSubtitle),
                        nameof(IsFieldGroupSelected), nameof(IsToolsSelected));
            }
        }

        public string CurrentTitle
        {
            get { return _selectedGroup == null ? "" : _selectedGroup.Title; }
        }

        public string CurrentSubtitle
        {
            get { return _selectedGroup == null ? "" : _selectedGroup.Subtitle; }
        }

        /// <summary>右侧显示的是配置表单（正向布尔：显隐一律绑它，不用取反转换器）。</summary>
        public bool IsFieldGroupSelected
        {
            get { return _selectedGroup != null && !_selectedGroup.IsTools; }
        }

        public bool IsToolsSelected
        {
            get { return _selectedGroup != null && _selectedGroup.IsTools; }
        }

        /// <summary>与出厂默认值不同的项数（页头"已改 N 项"）。</summary>
        public int ChangedCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _all.Count; i++)
                {
                    if (_all[i].IsChanged) n++;
                }
                return n;
            }
        }

        public string ChangedText
        {
            get { return Loc.F("与出厂默认不同：{0} 项", ChangedCount); }
        }

        // ---------- 命令 ----------
        public ICommand SaveCommand { get; private set; }
        public ICommand RevertCommand { get; private set; }
        public ICommand ResetGroupCommand { get; private set; }
        public ICommand ResetAllCommand { get; private set; }
        public ICommand SelectGroupCommand { get; private set; }
        public ICommand TryEpcCommand { get; private set; }
        public ICommand TryMessageCommand { get; private set; }
        public ICommand TryCommandCommand { get; private set; }
        public ICommand TryFrameCommand { get; private set; }
        public ICommand FillExampleCommand { get; private set; }

        public string StatusText
        {
            get { return _statusText; }
            private set { Set(ref _statusText, value); }
        }

        /// <summary>状态条语义色：Plain / Ok / Warn / Ng。</summary>
        public string StatusTone
        {
            get { return _statusTone; }
            private set { Set(ref _statusTone, value); }
        }

        public bool HasUnsavedChanges
        {
            get { return _hasUnsavedChanges; }
            private set { Set(ref _hasUnsavedChanges, value); }
        }

        public bool IsSaving
        {
            get { return _isSaving; }
            private set
            {
                if (Set(ref _isSaving, value)) Raise(nameof(IsIdle));
            }
        }

        public bool IsIdle { get { return !_isSaving; } }

        // ---------- 试算工具：输入输出 ----------

        public string EpcInput { get { return _epcInput; } set { Set(ref _epcInput, value); } }
        public string EpcOutput
        {
            get { return _epcOutput ?? Loc.T("点「填示例」或贴一段真实标签数据，再点「试算载体号」。"); }
            private set { Set(ref _epcOutput, value); }
        }

        public string MsgCarrier { get { return _msgCarrier; } set { Set(ref _msgCarrier, value); } }
        public string MsgStation { get { return _msgStation; } set { Set(ref _msgStation, value); } }
        public string MsgReply { get { return _msgReply; } set { Set(ref _msgReply, value); } }
        public string MessageOutput
        {
            get { return _messageOutput ?? Loc.T("填载体号与工位号（或点「填示例」），再点「试算报文与应答」。"); }
            private set { Set(ref _messageOutput, value); }
        }

        public string CmdTemplate { get { return _cmdTemplate; } set { Set(ref _cmdTemplate, value); } }
        public string CmdAddress { get { return _cmdAddress; } set { Set(ref _cmdAddress, value); } }
        public string CmdAnt { get { return _cmdAnt; } set { Set(ref _cmdAnt, value); } }
        public string CommandOutput
        {
            get { return _commandOutput ?? Loc.T("选一条命令模板（或自己填），再点「试算命令帧」。"); }
            private set { Set(ref _commandOutput, value); }
        }

        /// <summary>命令模板下拉：选一条现成的模板填进输入框，省得手敲。</summary>
        public ObservableCollection<SettingOption> CommandPresets { get; private set; }

        public SettingOption SelectedPreset
        {
            get { return _selectedPreset; }
            set
            {
                if (!Set(ref _selectedPreset, value) || value == null) return;
                CmdTemplate = value.Value;
            }
        }

        public string FrameInput { get { return _frameInput; } set { Set(ref _frameInput, value); } }
        public string FrameOutput
        {
            get { return _frameOutput ?? Loc.T("贴一帧从调试助手复制的应答，再点「试算应答帧」。"); }
            private set { Set(ref _frameOutput, value); }
        }

        // ---------- 分组切换 ----------

        internal void Select(GroupViewModel group)
        {
            for (int i = 0; i < Groups.Count; i++)
            {
                if (!ReferenceEquals(Groups[i], group) && Groups[i].IsSelected)
                    Groups[i].SetSelectedSilently(false);
            }
            SelectedGroup = group;
        }

        // ---------- 编辑 ----------

        /// <summary>用户改了一项：把能解析的值同步到草稿（试算与条件显隐都看草稿），再刷新状态。</summary>
        internal void OnFieldEdited(FieldViewModel field)
        {
            field.Def.Set(_draft, field.RawValue);

            field.RefreshFlags(_draft);

            // 条件显隐：被依赖的项变了（如采集方式），相关的项要跟着出现/消失
            RefreshVisibility();

            // 采集方式变了，盘存命令的可选模板也跟着变（被动接收时快速轮询命令会藏起来）
            int changed = ChangedCount;
            for (int i = 0; i < Groups.Count; i++) Groups[i].ChangedCount = CountChanged(Groups[i]);
            RaiseAll(nameof(ChangedText));

            HasUnsavedChanges = ComputeUnsaved();
        }

        private int CountChanged(GroupViewModel group)
        {
            int n = 0;
            for (int i = 0; i < group.Fields.Count; i++)
            {
                if (group.Fields[i].IsChanged) n++;
            }
            return n;
        }

        private void RefreshVisibility()
        {
            bool touched = false;

            for (int i = 0; i < _all.Count; i++)
            {
                FieldDef def = _all[i].Def;
                if (def.Show == null) continue;

                bool visible;
                try { visible = def.Show(_draft); }
                catch { visible = true; }

                if (_all[i].IsVisible != visible)
                {
                    _all[i].IsVisible = visible;
                    touched = true;
                }
            }

            if (touched) Raise(nameof(ChangedCount));
        }

        /// <summary>有没有与"当前生效值"不同的项（还没保存的修改）。</summary>
        private bool ComputeUnsaved()
        {
            AppSettings live = _host.Settings;
            if (live == null) return false;

            for (int i = 0; i < _all.Count; i++)
            {
                if (!string.Equals(_all[i].RawValue, _all[i].Def.Get(live) ?? "", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 严格写回：把清单里的每一项写进 <paramref name="target"/>。
        /// 返回 false 表示有值没填对（输入到一半的数字之类），<paramref name="error"/> 指出是哪一项。
        /// </summary>
        private bool TryWriteAll(AppSettings target, out string error)
        {
            for (int i = 0; i < _all.Count; i++)
            {
                FieldViewModel f = _all[i];
                if (f.Def.TrySet(target, f.RawValue)) continue;

                error = Loc.F("「{0}」的值不对：{1}", f.Title,
                    string.IsNullOrEmpty(f.RawValue) ? Loc.T("（空）") : f.RawValue);
                return false;
            }

            error = null;
            return true;
        }

        private void Save()
        {
            // 设备页/工位页的行内编辑是草稿模式，还没写进配置。本页保存的是"配置文件"，
            // 两边各改各的互不影响；但真出现"那边改了一半、这边又保存生效"时，
            // 操作员容易以为那边的修改也生效了。先拦下来，让他把那边保存或还原。
            if (_main != null)
            {
                if (_main.Devices != null && _main.Devices.HasUnsavedChanges)
                {
                    SetStatus("还没保存。「设备与通讯」页有未保存的修改，请先在那边点「保存修改」或「还原」。", "Warn");
                    return;
                }
                if (_main.Stations != null && _main.Stations.HasUnsavedChanges)
                {
                    SetStatus("还没保存。「工位映射」页有未保存的修改，请先在那边点「保存修改」或「还原」。", "Warn");
                    return;
                }
            }

            string error;
            if (!TryWriteAll(_draft, out error))
            {
                SetStatus("还没保存。{0}", "Ng", error);
                return;
            }

            error = _draft.Validate();
            if (error != null)
            {
                SetStatus("还没保存，请先改好：{0}", "Ng", error);
                return;
            }

            // 只把本页登记的字段写进宿主配置；设备、工位等别的页面管的字段原样保留
            if (!TryWriteAll(_host.Settings, out error))
            {
                SetStatus("还没保存。{0}", "Ng", error);
                return;
            }

            IsSaving = true;
            SetStatus("正在保存并按新配置重连设备……", "Plain");

            System.Threading.Tasks.Task.Run(() =>
            {
                string result = _host.TryApplySettings(_host.Settings, true);
                UiInvoke(() => OnSaved(result));
            });
        }

        private void OnSaved(string error)
        {
            IsSaving = false;

            if (error != null)
            {
                SetStatus("没有生效：{0}", "Ng", error);
                return;
            }

            HasUnsavedChanges = false;
            SetStatus("已保存并生效。设备与 MES 已按新配置重连。", "Ok");

            // 通用配置页管 MES 传输方式 / 目标 / 上报闸门：热更后顶栏 MES 胶囊立刻按新配置重算
            _main.RefreshMesState();

            // 设备页底部"通讯参数"卡是只读回显，值变了要跟着换；不要调 Reload；
            // 设备列表与工位映射本页没动，热更也没有换掉配置对象，它们手里的引用仍然有效
            try { _main.Devices.RefreshCommParams(); } catch { }
            _main.Logs.AppendNotice(Loc.T("通用配置已保存并生效"));
        }

        /// <summary>放弃没保存的修改，回到当前生效值。</summary>
        private void Revert()
        {
            LoadAll();
            SetStatus("已还原为当前生效的配置", "Plain");
        }

        /// <summary>把当前组里显示着的项恢复出厂默认（其它组不动）。</summary>
        private void ResetGroup()
        {
            GroupViewModel group = _selectedGroup;
            if (group == null || group.IsTools) return;

            group.ResetVisibleToDefault();
            SetStatus("「{0}」已恢复出厂默认（还没保存，确认后点「保存并生效」）", "Warn", group.Title);
        }

        private void ResetAll()
        {
            for (int i = 0; i < _all.Count; i++) _all[i].ResetToDefault();

            SetStatus("全部配置项已恢复出厂默认（还没保存，确认后点「保存并生效」）", "Warn");
        }

        /// <summary>从当前生效的配置重新读一遍全部字段。</summary>
        private void LoadAll()
        {
            AppSettings live = _host.Settings;

            for (int i = 0; i < _all.Count; i++)
            {
                _all[i].Load(live);
                _all[i].Def.Set(_draft, _all[i].RawValue);
            }

            RefreshVisibility();
            for (int i = 0; i < Groups.Count; i++) Groups[i].ChangedCount = CountChanged(Groups[i]);

            RaiseAll(nameof(ChangedText));
            HasUnsavedChanges = false;
        }

        /// <summary>设状态条：存<b>原文键 + 参数</b>，切语言时按当前语言重算，不会留下上一语言的整句。</summary>
        private void SetStatus(string source, string tone, params object[] args)
        {
            _statusSource = source ?? "";
            _statusArgs = args;
            StatusText = (args == null || args.Length == 0) ? Loc.T(_statusSource) : Loc.F(_statusSource, args);
            StatusTone = tone;
        }

        // ==================== 试算工具 ====================

        /// <summary>
        /// 进页面时从生效配置读一次；别的页面（或上一次保存）改过配置后再进来，要看到最新的值。
        /// 有未保存修改时不覆盖正在编辑的内容。
        /// </summary>
        public void Refresh()
        {
            if (_hasUnsavedChanges) return;
            LoadAll();
            RefreshPresets();
        }

        private void RefreshPresets()
        {
            string previous = _selectedPreset == null ? null : _selectedPreset.Value;
            CommandPresets.Clear();

            ReaderCommandSet cmds = _draft.Reader.Commands;
            AddPreset(Loc.T("设天线"), cmds.SetAntenna);
            AddPreset(Loc.T("盘存"), cmds.Inventory);
            AddPreset(Loc.T("快速轮询"), cmds.FastInventory);
            AddPreset(Loc.T("读固件版本"), cmds.GetFirmware);
            AddPreset(Loc.T("心跳"), cmds.Heartbeat);

            string[] startup = _draft.Reader.StartupCommandList;
            for (int i = 0; i < startup.Length; i++)
                AddPreset(Loc.F("初始化命令 {0}", i + 1), startup[i]);

            AddPreset(Loc.T("成功反馈命令"), _draft.Feedback.SuccessCommand);
            AddPreset(Loc.T("失败反馈命令"), _draft.Feedback.FailureCommand);

            // 切语言重建下拉时把原先选中的那一条按模板值对回来
            if (!string.IsNullOrEmpty(previous))
            {
                for (int i = 0; i < CommandPresets.Count; i++)
                {
                    if (string.Equals(CommandPresets[i].Value, previous, StringComparison.Ordinal))
                    {
                        _selectedPreset = CommandPresets[i];
                        Raise(nameof(SelectedPreset));
                        break;
                    }
                }
            }
        }

        private void AddPreset(string name, string template)
        {
            if (string.IsNullOrWhiteSpace(template)) return;
            CommandPresets.Add(new SettingOption(template.Trim(), name + "：" + template.Trim(), ""));
        }

        /// <summary>
        /// 载体号试算：贴一段标签数据，看按当前的解码 / 提取 / 补零规则会得到什么载体号，
        /// 以及会不会被前缀规则过滤掉。
        /// </summary>
        private void TryEpc()
        {
            string raw = (_epcInput ?? "").Trim();
            if (raw.Length == 0)
            {
                EpcOutput = Loc.T("请先贴一段标签数据（十六进制，如 E20034120133FE0001533435）。");
                return;
            }

            SyncDraft();
            BusinessSettings business = _draft.Business;
            CarrierParser parser = new CarrierParser(business);

            StringBuilder sb = new StringBuilder();
            string decoded;
            if (parser.TryDecode(raw, out decoded))
            {
                sb.AppendLine(Loc.F("解码后：{0}", decoded.Length == 0 ? Loc.T("（空）") : decoded));
            }
            else
            {
                sb.AppendLine(Loc.F("解码失败：这段数据不是合法的十六进制（{0} 需要偶数个十六进制字符）。",
                    SettingLabels.Label(business.DecodeMode)));
            }

            string reject = new TagFilter(business).Reject(raw, TagReply.RssiUnknown);
            sb.AppendLine(reject == null
                ? Loc.T("前缀过滤：通过")
                : Loc.F("前缀过滤：会被丢弃 —— {0}", reject));

            string carrier, carrierReject;
            if (parser.TryParse(raw, out carrier, out carrierReject))
            {
                sb.AppendLine(business.CarrierPadWidth > 0
                    ? Loc.F("载体号：{0}（{1} 位，已按补零宽度补齐）", carrier, carrier.Length)
                    : Loc.F("载体号：{0}（{1} 位）", carrier, carrier.Length));
            }
            else if (carrierReject != null)
            {
                sb.AppendLine(Loc.F("载体号：{0} —— {1}，这张标签会被丢弃（疑似非本线标签）。",
                    carrier, carrierReject));
            }
            else
            {
                sb.AppendLine(Loc.F("载体号：解析不出 —— 按「{0}」规则得不到结果，这张标签会被丢弃。",
                    SettingLabels.Label(business.ExtractMode)));
            }

            if (parser.LastError != null) sb.AppendLine(Loc.F("注意：{0}", parser.LastError));

            EpcOutput = sb.ToString().TrimEnd();
        }

        /// <summary>
        /// 报文试算：按当前模板看一条过账发出去长什么样（首发 / 重发），
        /// 再贴一行 MES 的应答，看会被判成成功、失败还是"与这条记录无关"。
        /// </summary>
        private void TryMessage()
        {
            SyncDraft();
            MesSettings mes = _draft.Mes;

            if (string.IsNullOrWhiteSpace(_msgCarrier) && string.IsNullOrWhiteSpace(_msgStation))
            {
                MessageOutput = Loc.T("请先填载体号或工位号。");
                return;
            }

            ReadRecord record = new ReadRecord();
            record.CarrierId = (_msgCarrier ?? "").Trim();
            record.StationId = (_msgStation ?? "").Trim();
            record.StationName = FindStationName(record.StationId);
            record.ReaderId = "R1";
            record.ReaderName = Loc.T("设备一");
            record.Antenna = 0;
            record.ReadAt = DateTime.Now;
            record.RawEpc = (_epcInput ?? "").Trim();

            StringBuilder sb = new StringBuilder();
            string ending = TextTemplate.LineEndingToDisplay(MesMessageCodec.ResolveLineEnding(mes));

            record.ResendCount = 0;
            sb.AppendLine(Loc.F("首发：{0}{1}", MesMessageCodec.BuildUpText(record, mes, 1), ending));

            record.ResendCount = 1;
            sb.AppendLine(Loc.F("重发：{0}{1}", MesMessageCodec.BuildUpText(record, mes, 2), ending));

            if (mes.TransportValue == RFIDPostPro.Domain.Configuration.MesTransport.None)
            {
                sb.AppendLine(Loc.T("当前传输方式是「不上报」，这条报文不会发给任何服务器。"));
            }
            else if (mes.NoReply)
            {
                sb.AppendLine(Loc.T("应答方式是「不等应答」：发出去就算成功，不判应答。"));
            }
            else if (string.IsNullOrWhiteSpace(_msgReply))
            {
                sb.AppendLine(Loc.T("在「MES 应答」里贴一行服务器回复，这里会显示判定结果。"));
            }
            else
            {
                record.Sequence = 1;
                MesReply reply = MesMessageCodec.ClassifyReply(_msgReply.Trim(), mes, record);

                if (reply == null)
                {
                    MesReply loose = MesMessageCodec.ClassifyReply(_msgReply.Trim(), mes, null);
                    sb.AppendLine(loose == null
                        ? Loc.F("应答「{0}」：没有命中成功 / 失败关键字，不算有效应答（会等到超时）。", _msgReply.Trim())
                        : Loc.F("应答「{0}」：像是{1}应答，但核对不上当前这条记录（回显里没有{2}），按「与这条记录无关」丢弃。",
                            _msgReply.Trim(),
                            loose.Result == MesResult.Rec ? Loc.T("成功") : Loc.T("失败"),
                            DescribeEcho(mes.EchoModeValue)));
                }
                else
                {
                    sb.AppendLine(Loc.F("应答「{0}」：{1}", _msgReply.Trim(),
                        reply.Result == MesResult.Rec ? Loc.T("成功（REC）") : Loc.T("失败（ERR）")));
                }
            }

            MessageOutput = sb.ToString().TrimEnd();
        }

        private static string DescribeEcho(RFIDPostPro.Domain.Configuration.EchoMode mode)
        {
            switch (mode)
            {
                case RFIDPostPro.Domain.Configuration.EchoMode.Sequence: return Loc.T("本条报文的流水号");
                default: return Loc.T("本条记录的载体号和工位号");
            }
        }

        /// <summary>
        /// 命令帧试算：按当前帧格式把一条命令模板渲染成完整帧，并逐字节标出每一段的含义。
        /// 现场核对"手册上这帧长什么样"与"本软件发出去的是不是同一帧"就靠它。
        /// </summary>
        private void TryCommand()
        {
            SyncDraft();
            ReaderSettings reader = _draft.Reader;
            FrameFormatSettings format = reader.Frame;

            string template = (_cmdTemplate ?? "").Trim();
            if (template.Length == 0)
            {
                CommandOutput = Loc.T("请先填一条命令模板（或从上面的下拉里选一条）。");
                return;
            }

            int address;
            if (!int.TryParse((_cmdAddress ?? "").Trim(), out address) || address < 0 || address > 254)
            {
                CommandOutput = Loc.T("设备地址要是 0~254 的整数。");
                return;
            }

            Dictionary<string, int> vars = ReaderCommandSet.BaseVariables(address, reader);
            int antenna;
            if (int.TryParse((_cmdAnt ?? "").Trim(), out antenna)) vars["ant"] = antenna;

            string error;
            byte[] frame = ReaderCommandSet.BuildFrame(template, vars, format, format.CreateChecksum(), out error);
            if (frame == null)
            {
                CommandOutput = Loc.F("模板无效：{0}", error);
                return;
            }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Loc.F("完整帧：{0}（{1} 字节）", ReaderFrame.ToHex(frame), frame.Length));
            sb.AppendLine(DescribeFrame(frame, format));

            int command = frame[format.CommandIndex];
            string expected = format.ExpectedReplyCommand((byte)command).ToString("X2");
            string xorText = format.ReplyCommandXor != 0
                ? Loc.F("（请求 {0} XOR 0x{1}）", command.ToString("X2"), format.ReplyCommandXor.ToString("X2"))
                : "";
            string statusText = format.SuccessCode < 0
                ? Loc.T("不检查状态码。")
                : Loc.F("应答数据区第一个字节为 {0} 表示成功。", format.SuccessCode.ToString("X2"));
            sb.AppendLine(Loc.F("应答的命令字应为 {0}{1}；{2}", expected, xorText, statusText));

            CommandOutput = sb.ToString().TrimEnd();
        }

        /// <summary>
        /// 应答帧试算：贴一帧读写器的真实应答，看本软件会怎么拆它、校验对不对、
        /// 是不是标签帧、能解出什么。现场定「帧格式」与「标签应答解析」两组参数就靠它。
        /// </summary>
        private void TryFrame()
        {
            SyncDraft();
            FrameFormatSettings format = _draft.Reader.Frame;
            ReaderCommandSet cmds = _draft.Reader.Commands;

            byte[] bytes;
            if (!HexTemplate.TryParseBytes(_frameInput, out bytes) || bytes.Length == 0)
            {
                FrameOutput = Loc.T("请先贴一帧十六进制数据，如 A0 04 01 74 10 D7（空格可有可无，一次一帧）。");
                return;
            }

            StringBuilder sb = new StringBuilder();

            if (bytes.Length > ReaderFrame.MaxFrameLength)
            {
                FrameOutput = Loc.F("贴了 {0} 字节，超过单帧上限。一次只贴一帧。", bytes.Length);
                return;
            }

            if (bytes.Length < format.MinFrameLength)
            {
                FrameOutput = Loc.F("只有 {0} 字节。按当前帧格式，一帧至少 {1} 字节（{2}）。",
                    bytes.Length, format.MinFrameLength, DescribeLayout(format));
                return;
            }

            if (format.HasHeader && !format.HeaderSet.Contains(bytes[0]))
            {
                sb.AppendLine(Loc.F("帧头 {0} 不在当前帧格式认的帧头里。", bytes[0].ToString("X2")));
                sb.AppendLine(Loc.F("认的帧头：{0}（请求帧头 + 应答帧头）。",
                    ReaderFrame.ToHex(new List<byte>(format.HeaderSet).ToArray())));
                sb.AppendLine(Loc.T("如果是另一种读写器的帧，改「帧格式」里的帧头 / 应答帧头。"));
                FrameOutput = sb.ToString().TrimEnd();
                return;
            }

            int total = ReaderFrame.TotalLength(bytes[format.LengthIndex], format);
            if (total != bytes.Length)
            {
                sb.AppendLine(Loc.F("长度对不上：LEN 字节是 {0}，按当前「长度口径 {1}」整帧应为 {2} 字节，实际贴了 {3} 字节。",
                    bytes[format.LengthIndex], format.LengthOffset, total, bytes.Length));
                if (total < 0 || total > bytes.Length)
                {
                    FrameOutput = sb.ToString().TrimEnd() + "\r\n" + Loc.T("多半是「长度口径」不对，或者这一帧不完整。");
                    return;
                }
            }

            ReaderFrame frame = ReaderFrame.Parse(bytes, format);
            if (frame == null)
            {
                FrameOutput = sb.ToString().TrimEnd() + "\r\n" + Loc.T("按当前帧格式拆不开这一帧，检查帧头、长度口径与「含设备地址」。");
                return;
            }

            sb.AppendLine(DescribeFrame(bytes, format));

            IFrameChecksum algo = format.CreateChecksum();
            bool ok = frame.VerifyChecksum(format, algo);
            if (algo.IsNone)
            {
                sb.AppendLine(Loc.T("校验：当前算法是「不校验」，没有验。"));
            }
            else if (ok)
            {
                sb.AppendLine(Loc.F("校验：正确（{0}{1}，从第 {2} 个字节起算）。",
                    SettingLabels.Label(format.ChecksumAlgorithm),
                    algo.Size == 2 ? Loc.T("，两字节") : "",
                    format.ChecksumStart));
            }
            else
            {
                int body = bytes.Length - algo.Size - format.ChecksumStart;
                byte[] expect = body >= 0
                    ? algo.Compute(bytes, format.ChecksumStart, body)
                    : new byte[0];
                sb.AppendLine(Loc.F("校验：不对。帧里是 {0}，按「{1}、从第 {2} 个字节起算」应为 {3}。",
                    ReaderFrame.ToHex(frame.Checksum), SettingLabels.Label(format.ChecksumAlgorithm),
                    format.ChecksumStart, ReaderFrame.ToHex(expect)));
                sb.AppendLine(Loc.T("换「校验算法」或「校验起始字节」再试，直到这里显示正确。"));
            }

            int inventory = cmds.GetCommandCode(cmds.Inventory);
            int fast = cmds.GetCommandCode(cmds.FastInventory);
            InventoryReplyKind kind = TagReplyParser.Classify(frame, format, _draft.Reader.TagReply, inventory, fast);

            sb.AppendLine(Loc.F("应答类型：{0}", DescribeKind(kind, frame, format)));

            if (kind == InventoryReplyKind.Tag)
            {
                TagReply tag;
                string error;
                if (TagReplyParser.TryParseTag(frame, _draft.Reader.TagReply, 0, out tag, out error))
                {
                    sb.AppendLine(Loc.F("EPC = {0}（{1} 字节）", tag.Epc, tag.Epc.Length / 2));
                    sb.AppendLine(Loc.F("天线 = {0}", tag.Antenna));
                    sb.AppendLine(Loc.F("信号 = {0}",
                        tag.RssiDbm == TagReply.RssiUnknown ? Loc.T("（应答里没有）") : tag.RssiDbm + " dBm"));
                }
                else
                {
                    sb.AppendLine(Loc.F("标签解析失败：{0}", error));
                    sb.AppendLine(Loc.T("改「标签应答解析」组里的数字再试。"));
                }
            }

            FrameOutput = sb.ToString().TrimEnd();
        }

        private static string DescribeKind(InventoryReplyKind kind, ReaderFrame frame, FrameFormatSettings format)
        {
            switch (kind)
            {
                case InventoryReplyKind.Tag: return Loc.T("标签帧");
                case InventoryReplyKind.End: return Loc.T("盘存结束帧");
                case InventoryReplyKind.Error:
                    return Loc.F("错误码帧 —— {0}", ReaderErrorCode.Describe(frame.StatusCode));
                case InventoryReplyKind.NotInventory:
                    return Loc.T("普通命令应答 —— ")
                        + (frame.IsSuccess(format) ? Loc.T("成功") : Loc.F("失败：{0}", ReaderErrorCode.Describe(frame.StatusCode)));
                default:
                    return Loc.T("认不出（不是盘存命令的应答）—— ")
                        + (frame.IsSuccess(format)
                            ? Loc.F("状态码 {0}", frame.StatusCode.ToString("X2"))
                            : Loc.F("失败：{0}", ReaderErrorCode.Describe(frame.StatusCode)));
            }
        }

        /// <summary>逐段标出一帧里每个字段的含义。</summary>
        private static string DescribeFrame(byte[] frame, FrameFormatSettings format)
        {
            List<string> parts = new List<string>();

            if (format.HasHeader)
                parts.Add(Loc.F("帧头 {0}", frame[0].ToString("X2")));

            int lengthIndex = format.LengthIndex;
            int total = ReaderFrame.TotalLength(frame[lengthIndex], format);
            parts.Add(Loc.F("长度 {0}（{1} 字节）", frame[lengthIndex].ToString("X2"), total));

            if (format.HasAddress)
                parts.Add(Loc.F("地址 {0}", frame[format.AddressIndex].ToString("X2")));

            parts.Add(Loc.F("命令 {0}", frame[format.CommandIndex].ToString("X2")));

            int dataLength = frame.Length - format.PrefixLength - format.ChecksumSize;
            parts.Add(dataLength > 0
                ? Loc.F("数据 {0}", HexTemplate.ToCompactHex(frame, format.PrefixLength, dataLength))
                : Loc.T("数据 （无）"));

            if (format.ChecksumSize > 0)
                parts.Add(Loc.F("校验 {0}", HexTemplate.ToCompactHex(frame, frame.Length - format.ChecksumSize, format.ChecksumSize)));

            return string.Join(" | ", parts.ToArray());
        }

        private static string DescribeLayout(FrameFormatSettings format)
        {
            string s = format.HasHeader ? Loc.T("帧头 + ") : "";
            s += Loc.T("长度");
            if (format.HasAddress) s += Loc.T(" + 地址");
            s += Loc.T(" + 命令");
            if (format.ChecksumSize > 0) s += Loc.T(" + 校验");
            return s;
        }

        private void SyncDraft()
        {
            for (int i = 0; i < _all.Count; i++) _all[i].Def.Set(_draft, _all[i].RawValue);
        }

        /// <summary>
        /// 试算用的工位名称：先按工位号找**第一个已映射天线口的逐口名**（`1_1号站`），
        /// 与现场真实记录同源；该工位号还没有天线映射时才落回站级名（`1号站`）。
        /// <para>
        /// 为什么不能只取站级名：客户《天线逐口确认表》的「工位名称」是逐口的，
        /// 真实记录里 `{stationName}` 打出去的是 `1_1号站`；试算要是显示 `1号站`，
        /// 会让人误以为现场报文和试算不一致。
        /// </para>
        /// </summary>
        private string FindStationName(string stationId)
        {
            if (string.IsNullOrEmpty(stationId)) return "";

            List<ReaderConfig> devices = _draft.Reader == null ? null : _draft.Reader.Devices;
            if (devices != null)
            {
                for (int d = 0; d < devices.Count; d++)
                {
                    ReaderConfig reader = devices[d];
                    if (reader == null || reader.Antennas == null) continue;

                    for (int a = 0; a < reader.Antennas.Count; a++)
                    {
                        AntennaMapping m = reader.Antennas[a];
                        if (m == null) continue;
                        if (!string.Equals(m.StationId, stationId, StringComparison.Ordinal)) continue;

                        string name = (m.StationName ?? "").Trim();
                        if (name.Length > 0) return name;
                    }
                }
            }

            List<Station> stations = _draft.Stations;
            if (stations != null)
            {
                string baseId = StationIdFormat.BaseOf(stationId);
                for (int i = 0; i < stations.Count; i++)
                {
                    Station s = stations[i];
                    if (s != null && string.Equals(s.StationId, baseId, StringComparison.Ordinal))
                        return s.DisplayName ?? "";
                }
            }
            return "";
        }

        /// <summary>填入示例：让人不用先找真实数据就能看到每个试算长什么样。</summary>
        private void FillExample(string which)
        {
            if (which == null) return;

            switch (which)
            {
                case "epc":
                    EpcInput = "E20034120133FE0001533435";
                    TryEpc();
                    break;

                case "message":
                    MsgCarrier = "1351";
                    MsgStation = "4106_1";
                    MsgReply = "REC@X1351&4106_1:OK";
                    TryMessage();
                    break;

                case "command":
                    CmdTemplate = "74 {ant}";
                    CmdAddress = _draft.Reader.Address.ToString(CultureInfo.InvariantCulture);
                    CmdAnt = "0";
                    TryCommand();
                    break;

                case "frame":
                    FrameInput = "A0 13 01 8B 01 30 00 E2 00 34 12 01 33 FE 00 01 53 34 35 4F 2A";
                    TryFrame();
                    break;
            }
        }
    }
}
