using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using RFIDPostPro.Domain.Localization;

namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// VM 基类：属性变更通知 + 跨线程 UI 封送 + 简单命令 + 语言切换自动刷新。
    ///
    /// <para>
    /// 【为什么不引 CommunityToolkit.Mvvm】<br/>
    /// Docs/03 §7 推荐它，但它是 netstandard2.0 包 + 源生成器，在 net472 老式
    /// 工程里需要额外的分析器配置。本项目 VM 数量不多（8 个），
    /// 手写 INotifyPropertyChanged 的样板完全可控，少一个依赖就少一个现场问题。
    /// </para>
    ///
    /// <para>
    /// 【UiInvoke 的重要性】<br/>
    /// 所有业务事件都在后台线程触发，VM 更新 <c>ObservableCollection</c>
    /// 必须回 UI 线程，否则抛 <c>InvalidOperationException</c>
    /// （"该类型的 CollectionView 不支持从不同于 Dispatcher 线程的线程更改其 SourceCollection"）。
    /// 统一走 <see cref="UiInvoke"/>，不要各处自己 Dispatcher.Invoke——
    /// 那样容易漏判 HasShutdownStarted，退出时会抛 ObjectDisposedException。
    /// </para>
    ///
    /// <para>
    /// 【语言切换为什么能自动刷新】<br/>
    /// XAML 里的静态文案走 <c>{loc:Loc}</c>（DynamicResource，换字典自动重取）；
    /// 但 VM 里拼出来的文案（"3 台设备断线"这类带数据的句子）存在字段里，
    /// 换语言后必须重新算一遍。基类订阅 <see cref="LocCore.LanguageChanged"/>，
    /// 收到通知就对<b>所有公开属性</b>发一次 PropertyChanged——
    /// 不用每个 VM 手写"刷新哪些属性"，新增属性自动覆盖。
    /// </para>
    /// </summary>
    public abstract class ViewModelBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>
        /// 构造时订阅语言切换通知（子类构造末尾必须调一次，见 <see cref="EnableLanguageRefresh"/>）。
        /// </summary>
        protected ViewModelBase()
        {
            EnableLanguageRefresh();
        }

        /// <summary>
        /// 订阅语言切换 → 全属性刷新。
        /// <para>
        /// 用弱引用不可行（VM 生命周期由主窗持有，与进程同寿），直接订阅即可；
        /// VM 数量固定（十几个），不会泄漏。
        /// </para>
        /// </summary>
        private void EnableLanguageRefresh()
        {
            LocCore.LanguageChanged += OnLanguageChanged;
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            // 换语言发生在 UI 线程（设置页点选），但保险起见仍走封送
            UiInvoke(RaiseAllPublicProperties);
        }

        /// <summary>
        /// 对所有公开可读属性发一次变更通知。
        /// <para>
        /// 反射只在换语言这一拍执行（不是每帧），十几个 VM × 几十个属性完全可接受；
        /// 比每个 VM 手写一份"要刷新的属性名清单"可靠得多——新增属性不会漏。
        /// </para>
        /// </summary>
        protected void RaiseAllPublicProperties()
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler == null) return;

            System.Reflection.PropertyInfo[] properties =
                GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

            for (int i = 0; i < properties.Length; i++)
            {
                System.Reflection.PropertyInfo p = properties[i];
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;

                try { handler(this, new PropertyChangedEventArgs(p.Name)); }
                catch { }
            }
        }

        /// <summary>触发属性变更通知。</summary>
        protected void Raise([CallerMemberName] string propertyName = null)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler == null) return;

            try { handler(this, new PropertyChangedEventArgs(propertyName)); }
            catch { }
        }

        /// <summary>批量通知（改了多个关联属性时省几次事件）。</summary>
        protected void RaiseAll(params string[] propertyNames)
        {
            if (propertyNames == null) return;
            for (int i = 0; i < propertyNames.Length; i++)
                Raise(propertyNames[i]);
        }

        /// <summary>设值并在变化时通知。</summary>
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(propertyName);
            return true;
        }

        /// <summary>
        /// 把动作封送到 UI 线程执行（后台线程调）。
        /// 应用正在关闭时静默丢弃（避免退出竞态抛异常）。
        /// </summary>
        protected static void UiInvoke(Action action)
        {
            if (action == null) return;

            Application app = Application.Current;
            if (app == null) return;

            Dispatcher d = app.Dispatcher;
            if (d == null || d.HasShutdownStarted || d.HasShutdownFinished) return;

            try
            {
                if (d.CheckAccess())
                    action();
                else
                    // DataBind 高于 Render：后台事件（读到标签 / MES 回包）封送到 UI 后
                    // 赶在下一帧渲染前更新绑定。Background 会排在渲染、输入之后，
                    // 界面繁忙时会把「显示载体号」往后拖（v1.0.14 调整）。
                    d.BeginInvoke(action, DispatcherPriority.DataBind);
            }
            catch { }
        }
    }

    /// <summary>
    /// 简单命令实现（避免为每个按钮写一个 ICommand 类）。
    /// </summary>
    public class RelayCommand : ICommand
    {
        private readonly Action<object> _execute;
        private readonly Func<object, bool> _canExecute;

        public RelayCommand(Action execute, Func<bool> canExecute = null)
            : this(_ => execute(), canExecute == null ? (Func<object, bool>)null : _ => canExecute())
        { }

        public RelayCommand(Action<object> execute, Func<object, bool> canExecute = null)
        {
            if (execute == null) throw new ArgumentNullException(nameof(execute));
            _execute = execute;
            _canExecute = canExecute;
        }

        public event EventHandler CanExecuteChanged
        {
            add { CommandManager.RequerySuggested += value; }
            remove { CommandManager.RequerySuggested -= value; }
        }

        public bool CanExecute(object parameter)
        {
            return _canExecute == null || _canExecute(parameter);
        }

        public void Execute(object parameter)
        {
            _execute(parameter);
        }

        /// <summary>手动触发重查（改完状态后立即刷新按钮可用性）。</summary>
        public void RaiseCanExecuteChanged()
        {
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
