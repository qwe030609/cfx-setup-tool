using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using CfxSetup.Automation;
using CfxSetup.Core;
using CfxSetup.ViewModels;

namespace CfxSetup.App
{
    public partial class App : Application
    {
        private static readonly string BaseFolder = AppDomain.CurrentDomain.BaseDirectory;
        private static readonly StorageFolders Folders = new StorageFolders(BaseFolder, StorageFolders.IsNetwork(BaseFolder),
            Environment.MachineName, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

        private AppSettings _settings = new AppSettings();
        private MainViewModel? _main;
        private IntPtr _mainHandle;

        public App() => CrashReport.Register();   // 最先執行，才能攔到後續載入元件的錯誤

        /// <summary>
        /// 程式的組裝點：在這裡建立所有物件，再從建構子傳給需要的人（依賴注入）。
        /// 其他類別都不自己 new 服務，所以測試時可以換成假的。
        /// </summary>
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            DownloadMark.RemoveFromOwnFiles(BaseFolder);

            _settings = AppSettings.Load(Folders.SettingsPath);
            var loc = Localizer.Load(Path.Combine(BaseFolder, "lang"));
            loc.Language = _settings.Language;

            var dialogs = new WpfDialogs(loc);
            var store = new SieStore(Path.Combine(BaseFolder, "sie_config.json"));
            try
            {
                store.Load();
                if (store.Current.IsTampered)
                    dialogs.ShowError(loc.Format(Issue.Error(IssueCodes.ReleaseTampered, "sie_config.json")));
            }
            catch (CfxFileException ex)
            {
                dialogs.ShowError(loc.Format(ex.Issue));
            }

            var recipes = new RecipeStore(Path.Combine(BaseFolder, "recipes"));
            var generate = new GenerateViewModel(store, dialogs, loc, recipes)
            {
                // 預設放在工具資料夾內，整包複製到機台時設定檔會一起帶過去
                OutputFolder = Directory.Exists(_settings.OutputFolder) ? _settings.OutputFolder : Path.Combine(BaseFolder, "configs"),
            };
            var connector = new FlaUiConnector();
            var scanner = new FlaUiWindowScanner();
            var labels = FieldLabels.Empty;
            try
            {
                labels = FieldLabels.Load(Path.Combine(BaseFolder, "field_labels.json"));
            }
            catch (CfxFileException ex)
            {
                dialogs.ShowError(loc.Format(ex.Issue));
            }
            var access = new AccessControl(Path.Combine(BaseFolder, "t1b_password.json"));
            _main = new MainViewModel(loc, generate, new SieLinesViewModel(store, dialogs, loc, Environment.UserName + "@" + Environment.MachineName, access),
                new RunViewModel(recipes, connector, new WindowsProgramHost(), dialogs, loc,
                    LocalNames, Folders.LogFolders, guided: new GuidedInput(() => _mainHandle)),
                new TemplateViewModel(store, dialogs, loc, Environment.MachineName),
                new BuilderViewModel(scanner, connector, recipes, dialogs, loc, labels, new ClickRecorder()),
                new ScanViewModel(scanner, dialogs, loc), dialogs, access);
            MainWindow = new MainWindow { DataContext = _main };
            MainWindow.Show();
            _mainHandle = new System.Windows.Interop.WindowInteropHelper(MainWindow).Handle;
        }

        /// <summary>這台電腦的名稱與所有 IPv4 位址。</summary>
        private static IReadOnlyCollection<string> LocalNames()
        {
            var names = new List<string> { Environment.MachineName, Dns.GetHostName() };
            names.AddRange(NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address.ToString()));
            return names;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_main != null)
            {
                _settings.Language = _main.Loc.Language;
                _settings.OutputFolder = _main.Generate.OutputFolder;
                try
                {
                    _settings.Save(Folders.SettingsPath);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // 偏好存不起來不影響已完成的工作，下次使用預設值
                }
            }
            base.OnExit(e);
        }
    }
}
