using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace CfxSetup.ViewModels
{
    /// <summary>
    /// ViewModel 的共同基底。畫面會訂閱 PropertyChanged，屬性改變時自動更新顯示，
    /// 所以 ViewModel 不需要知道畫面上有哪些控制項。
    /// </summary>
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected void Raise([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        /// <summary>值有改變才更新並通知，回傳是否真的改變。</summary>
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;
            field = value;
            Raise(name);
            return true;
        }
    }

    /// <summary>讓按鈕可以綁定到一個方法；canExecute 回傳 false 時按鈕自動停用。</summary>
    public sealed class RelayCommand : ICommand
    {
        private readonly Action _execute;
        private readonly Func<bool> _canExecute;

        public RelayCommand(Action execute, Func<bool>? canExecute = null)
        {
            _execute = execute;
            _canExecute = canExecute ?? (() => true);
        }

        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter = null) => _canExecute();
        public void Execute(object? parameter = null)
        {
            if (_canExecute())
                _execute();
        }
        public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
