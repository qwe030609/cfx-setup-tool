using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CfxSetup.ViewModels;

namespace CfxSetup.App
{
    // 畫面只負責顯示，所有邏輯都在 ViewModel
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            // 執行到一半關閉，機台可能停在已斷線的狀態，所以要先停止或等它完成
            Closing += (_, e) => e.Cancel = DataContext is MainViewModel { Run: { IsBusy: true } };
        }
    }

    public partial class GenerateView : UserControl
    {
        public GenerateView() => InitializeComponent();
    }

    public partial class SieLinesView : UserControl
    {
        public SieLinesView() => InitializeComponent();

        // 表格預設只有左鍵會選取；右鍵選單要作用在滑鼠所在的那一列
        private void SelectRow(object sender, MouseButtonEventArgs e) => ((DataGridRow)sender).IsSelected = true;

        // 右鍵選單關閉時會把焦點還給表格，所以等它關閉後再移動
        private void FocusLineBox(object sender, RoutedEventArgs e) =>
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => LineBox.Focus()));

        private void EditRow(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left)
                return;
            ((SieLinesViewModel)DataContext).EditCommand.Execute();
            e.Handled = true;
        }
    }

    public partial class RunView : UserControl
    {
        public RunView() => InitializeComponent();
    }

    public partial class TemplateView : UserControl
    {
        public TemplateView() => InitializeComponent();
    }

    public partial class BuilderView : UserControl
    {
        public BuilderView() => InitializeComponent();
    }

    public partial class ScanView : UserControl
    {
        public ScanView() => InitializeComponent();
    }

    /// <summary>讓 DataGrid 欄位標題等不在視覺樹中的元素，也能取得 DataContext。</summary>
    public sealed class BindingProxy : Freezable
    {
        public static readonly DependencyProperty DataProperty =
            DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy));

        public object Data
        {
            get => GetValue(DataProperty);
            set => SetValue(DataProperty, value);
        }

        protected override Freezable CreateInstanceCore() => new BindingProxy();
    }
}
