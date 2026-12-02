using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace RFIDPostPro.App.ViewModels
{
    /// <summary>
    /// VM 基类：属性变更通知 + 跨线程 UI 封送 + 简单命令。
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
    /// </summary>
    public abstract class ViewModelBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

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
                    d.BeginInvoke(action, DispatcherPriority.Background);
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
