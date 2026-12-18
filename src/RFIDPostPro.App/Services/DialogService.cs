using System;
using System.Windows;
using RFIDPostPro.App.ViewModels;
using RFIDPostPro.App.Views;

namespace RFIDPostPro.App.Services
{
    /// <summary>
    /// 弹窗服务：VM 不直接 new Window（MVVM 分层的硬要求）。
    ///
    /// <para>
    /// 【为什么要这层】<br/>
    /// VM 里 <c>new SomeWindow()</c> 会让 VM 依赖 WPF 窗体，单元测试就跑不起来，
    /// 且窗体与 VM 形成双向依赖。这里用一个静态服务类把"开窗"收口，
    /// VM 只调 <c>DialogService.ShowXxx(vm)</c>，完全不知道窗体类型。
    /// </para>
    ///
    /// <para>
    /// 【Owner 的处理】<br/>
    /// 所有弹窗都把 Owner 设为当前主窗——这样弹窗会跟随主窗最小化、
    /// 居中在主窗上，且不会跑到主窗后面去（现场"弹窗找不到了"的经典原因）。
    /// </para>
    ///
    /// <para>
    /// 【线程】必须在 UI 线程调用（VM 命令天然在 UI 线程）。
    /// </para>
    /// </summary>
    public static class DialogService
    {
        /// <summary>
        /// 通用消息框。
        /// <para>
        /// 【为什么不用系统 MessageBox】首轮目检发现系统框是纯白原生样式，
        /// 与深色主题完全割裂（现场会误以为是别的软件弹的）。改走自绘
        /// <see cref="MessageDialog"/>，圆角与主题色跟随方案 E。
        /// </para>
        /// </summary>
        public static void ShowMessage(string title, string message)
        {
            ShowMessage(title, message, MessageBoxImage.Information);
        }

        /// <summary>带语义图标的消息框（信息 / 警告 / 错误）。</summary>
        public static void ShowMessage(string title, string message, MessageBoxImage icon)
        {
            MessageDialog.Show(title, message, icon, GetOwner());
        }

        /// <summary>
        /// 危险操作二次确认（设计稿 dlg-confirm-clear）。
        /// 返回 true = 用户确认。
        /// </summary>
        public static bool? ShowConfirmClear(string title, string message)
        {
            ConfirmDialogViewModel vm = new ConfirmDialogViewModel(title, message);
            ConfirmDialog dialog = new ConfirmDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            return dialog.ShowDialog();
        }

        /// <summary>添加/编辑读写器弹窗。</summary>
        public static bool? ShowDeviceEditor(DeviceEditorViewModel vm)
        {
            if (vm == null) return false;

            DeviceEditorDialog dialog = new DeviceEditorDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            return dialog.ShowDialog();
        }

        /// <summary>批量建线弹窗（返回 true = 用户点了生成）。</summary>
        public static bool? ShowBatchBuild(BatchBuildViewModel vm)
        {
            if (vm == null) return false;

            BatchBuildDialog dialog = new BatchBuildDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            return dialog.ShowDialog();
        }

        /// <summary>设备详情弹窗。</summary>
        public static bool? ShowDeviceDetail(DeviceDetailViewModel vm)
        {
            if (vm == null) return false;

            DeviceDetailDialog dialog = new DeviceDetailDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            try
            {
                return dialog.ShowDialog();
            }
            finally
            {
                // 弹窗关闭后必须退订宿主事件，否则每次开详情都留一个 VM 在事件链上
                vm.Dispose();
            }
        }

        /// <summary>
        /// 读取明细弹窗（总览 KPI / 工位行数字点开）。
        /// 只读预览，无返回值；数据由调用方整理成快照传入。
        /// </summary>
        public static void ShowReadDetail(ReadDetailDialogViewModel vm)
        {
            if (vm == null) return;

            ReadDetailDialog dialog = new ReadDetailDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            dialog.ShowDialog();
        }

        /// <summary>导出数据弹窗（返回 true = 确认导出）。</summary>
        public static bool? ShowExportDialog(int recordCount)
        {
            ExportDialogViewModel vm = new ExportDialogViewModel(recordCount);
            ExportDialog dialog = new ExportDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            return dialog.ShowDialog();
        }

        /// <summary>
        /// 选择保存路径（报文流导出等"直接写文件"的场景）。
        /// 返回 null = 用户取消。
        /// <para>
        /// 【为什么不用系统原生样式】这里只是选路径，系统 SaveFileDialog 是
        /// 标准资源管理器窗口，与主题无关，不需要自绘；项目里的"自绘弹窗"
        /// 只针对会长期显示的业务弹窗（消息/确认/编辑）。
        /// </para>
        /// </summary>
        public static string ShowSaveFile(string title, string filter, string defaultFileName,
                                          string initialDirectory = null)
        {
            Microsoft.Win32.SaveFileDialog dialog = new Microsoft.Win32.SaveFileDialog();
            dialog.Title = title;
            dialog.Filter = filter;
            dialog.FileName = defaultFileName;
            dialog.AddExtension = true;
            dialog.OverwritePrompt = true;

            if (!string.IsNullOrEmpty(initialDirectory))
                dialog.InitialDirectory = initialDirectory;

            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        /// <summary>
        /// 选择打开路径（导入项目档案等"读文件"的场景）。返回 null = 用户取消。
        /// </summary>
        public static string ShowOpenFile(string title, string filter, string initialDirectory = null)
        {
            Microsoft.Win32.OpenFileDialog dialog = new Microsoft.Win32.OpenFileDialog();
            dialog.Title = title;
            dialog.Filter = filter;
            dialog.CheckFileExists = true;
            dialog.Multiselect = false;

            if (!string.IsNullOrEmpty(initialDirectory))
                dialog.InitialDirectory = initialDirectory;

            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        /// <summary>
        /// 软件激活弹窗（返回 true = 本次打开期间激活成功过）。
        /// <para>
        /// 【为什么要回传结果】设置页那张授权卡要即时刷新状态与设备码，
        /// 用户在弹窗里激活成功后关窗，卡片必须立刻从"试用中"变成"已激活"，
        /// 不能让人以为"没生效"再点一次。
        /// </para>
        /// </summary>
        public static bool? ShowActivate(Action onActivated)
        {
            ActivateViewModel vm = new ActivateViewModel(onActivated);
            ActivateDialog dialog = new ActivateDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            return dialog.ShowDialog();
        }

        /// <summary>MES 服务器弹窗（设计稿 dlg-mes）。</summary>
        public static bool? ShowMes(SettingsViewModel vm)
        {
            if (vm == null) return false;

            MesDialog dialog = new MesDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            return dialog.ShowDialog();
        }

        /// <summary>
        /// MES 自测弹窗（发一帧看回包）。
        /// <para>
        /// 【为什么单开弹窗而不做进 MesDialog】自测是排障动作（独立连接发一帧、不保存配置），
        /// 混进"MES 服务器"设置弹窗会让人误以为改参数就是改配置；独立弹窗打开即带当前配置，
        /// 点一下就能给结论，现场不用记入口。
        /// </para>
        /// </summary>
        public static bool? ShowMesSelfTest(MesSelfTestViewModel vm)
        {
            if (vm == null) return false;

            MesSelfTestDialog dialog = new MesSelfTestDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            return dialog.ShowDialog();
        }

        /// <summary>日志与数据弹窗（设计稿 dlg-logsdata）。</summary>
        public static bool? ShowLogsData(SettingsViewModel vm)
        {
            if (vm == null) return false;

            LogsDataDialog dialog = new LogsDataDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            return dialog.ShowDialog();
        }

        /// <summary>
        /// 界面与语言弹窗（显示语言 + 主题）。
        /// <para>语言与主题都是即时生效项，所以这个弹窗没有"保存"按钮。</para>
        /// </summary>
        public static bool? ShowAppearance(SettingsViewModel vm)
        {
            if (vm == null) return false;

            AppearanceDialog dialog = new AppearanceDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            return dialog.ShowDialog();
        }

        /// <summary>关于软件弹窗（设计稿 dlg-about）。</summary>
        public static bool? ShowAbout(MainViewModel vm)
        {
            if (vm == null) return false;

            AboutDialog dialog = new AboutDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            return dialog.ShowDialog();
        }

        // =====================================================================
        // 账号（登录 / 账号中心 / 用户管理）
        // =====================================================================

        /// <summary>
        /// 登录弹窗。返回 true = 登录成功，<paramref name="user"/> 为命中的账号。
        /// <para>
        /// 【为什么用 out 而不是返回值】弹窗的 DialogResult 只有 true/false/null 三态，
        /// 登录成功还要把"登录的是谁"带回 MainViewModel（顶栏要显示账号名与角色），
        /// 所以结果通过 out 参数带出；取消/关闭时 user 为 null。
        /// </para>
        /// <para>
        /// <paramref name="history"/> 由主程序装配（data/login-history.json），
        /// 登录框用它回填上次账号、展示历史账号下拉；传 null 时退化为纯手输，
        /// 不阻塞登录（工具/测试场景不必造历史文件）。
        /// </para>
        /// </summary>
        public static bool? ShowLogin(Infrastructure.Security.UserAccountStore store,
                                      Infrastructure.Security.LoginHistoryStore history,
                                      out Domain.Entities.UserAccount user)
        {
            user = null;
            if (store == null) return false;

            LoginViewModel vm = new LoginViewModel(store, history);
            LoginDialog dialog = new LoginDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            bool? result = dialog.ShowDialog();
            if (result == true) user = vm.LoggedInUser;
            return result;
        }

        /// <summary>
        /// 修改密码弹窗（顶栏账号菜单 → 修改密码）。
        /// 返回 true = 本次打开期间改密成功过。
        /// </summary>
        public static bool? ShowChangePassword(Infrastructure.Security.UserAccountStore store,
                                               Domain.Entities.UserAccount user)
        {
            if (store == null || user == null) return false;

            ChangePasswordViewModel vm = new ChangePasswordViewModel(store, user);
            ChangePasswordDialog dialog = new ChangePasswordDialog();
            dialog.DataContext = vm;

            Window owner = GetOwner();
            if (owner != null) dialog.Owner = owner;

            return dialog.ShowDialog();
        }

        /// <summary>
        /// 用户管理弹窗（仅 dev 可进；入口在顶栏账号下拉菜单）。
        /// <paramref name="ownerDialog"/> 为调用方指定的宿主窗，保证弹窗叠在它上面而不是主窗。
        /// </summary>
        public static bool? ShowUserManager(Infrastructure.Security.UserAccountStore store,
                                            Window ownerDialog = null)
        {
            if (store == null) return false;

            UserManagerViewModel vm = new UserManagerViewModel(store);
            UserManagerDialog dialog = new UserManagerDialog();
            dialog.DataContext = vm;

            Window owner = ownerDialog ?? GetOwner();
            if (owner != null) dialog.Owner = owner;

            return dialog.ShowDialog();
        }

        /// <summary>取当前主窗作为弹窗 Owner。</summary>
        private static Window GetOwner()
        {
            Application app = Application.Current;
            if (app == null) return null;
            return app.MainWindow;
        }
    }
}
