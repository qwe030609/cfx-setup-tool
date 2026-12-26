using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using CfxSetup.ViewModels;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace CfxSetup.App
{
    public sealed class WpfDialogs : IDialogs
    {
        private const string JsonFilter = "JSON (*.json)|*.json";
        private readonly Localizer _loc;

        public WpfDialogs(Localizer loc) => _loc = loc;

        public IReadOnlyList<string> OpenJsonFiles()
        {
            var dialog = new OpenFileDialog { Filter = JsonFilter, Multiselect = true };
            return dialog.ShowDialog() == true ? dialog.FileNames : Array.Empty<string>();
        }

        public string? OpenJsonFile()
        {
            var dialog = new OpenFileDialog { Filter = JsonFilter };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        public string? SaveJsonFile(string suggestedName) => SaveFile(JsonFilter, suggestedName);
        public string? SaveTextFile(string suggestedName) => SaveFile("Text (*.txt)|*.txt", suggestedName);

        private static string? SaveFile(string filter, string suggestedName)
        {
            var dialog = new SaveFileDialog { Filter = filter, FileName = suggestedName };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        public string? PickFolder(string current)
        {
            using var dialog = new WinForms.FolderBrowserDialog();
            if (Directory.Exists(current))
                dialog.SelectedPath = current;
            return dialog.ShowDialog() == WinForms.DialogResult.OK ? dialog.SelectedPath : null;
        }

        public string? AskPassword(string message)
        {
            var window = new PasswordWindow(_loc["app_title"], message, _loc["ok"], _loc["sie_cancel"]) { Owner = Application.Current.MainWindow };
            return window.ShowDialog() == true ? window.Password : null;
        }

        public void Copy(string text)
        {
            try
            {
                var window = new WindowInteropHelper(Application.Current.MainWindow!).Handle;
                string? usedBy = ClipboardText.Set(text, window);
                if (usedBy != null)
                    ShowError(_loc.Format("copy_busy", usedBy.Length > 0 ? usedBy : "?"));
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                ShowError(ex.Message);
            }
        }

        public IDisposable ShowGuide(GuideViewModel guide)
        {
            var window = new GuideWindow(guide);
            window.Begin();
            return window;
        }

        public bool Confirm(string message) =>
            Show(message, MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;

        public void ShowError(string message) => Show(message, MessageBoxButton.OK, MessageBoxImage.Error);
        public void ShowInfo(string message) => Show(message, MessageBoxButton.OK, MessageBoxImage.Information);

        private MessageBoxResult Show(string message, MessageBoxButton buttons, MessageBoxImage image) =>
            MessageBox.Show(message, _loc["app_title"], buttons, image);
    }
}
