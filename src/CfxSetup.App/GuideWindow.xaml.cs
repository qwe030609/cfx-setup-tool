using System;
using System.Windows;
using CfxSetup.ViewModels;

namespace CfxSetup.App
{
    /// <summary>執行引導時浮在機台程式上方的小視窗；主視窗會先縮小，結束後還原。</summary>
    public partial class GuideWindow : Window, IDisposable
    {
        private readonly GuideViewModel _guide;
        private bool _finished;

        public GuideWindow(GuideViewModel guide)
        {
            InitializeComponent();
            _guide = guide;
            DataContext = guide;
            Left = SystemParameters.WorkArea.Right - Width - 20;
            Top = SystemParameters.WorkArea.Top + 80;
            Closing += (_, e) =>
            {
                // 使用者直接關閉視窗等於停止；真正關閉由流程結束時進行
                if (_finished)
                    return;
                e.Cancel = true;
                _guide.Stop();
            };
        }

        public void Begin()
        {
            Application.Current.MainWindow!.WindowState = WindowState.Minimized;
            Show();
        }

        public void Dispose()
        {
            _finished = true;
            Close();
            Application.Current.MainWindow!.WindowState = WindowState.Normal;
            Application.Current.MainWindow!.Activate();
        }
    }
}
