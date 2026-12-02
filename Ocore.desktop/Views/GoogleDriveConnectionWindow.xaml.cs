using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Ocore.desktop.Data;

namespace Ocore.desktop.Views
{
    public partial class GoogleDriveConnectionWindow : Window
    {
        public GoogleDriveConnectionWindow()
        {
            InitializeComponent();
            RefreshConnectionStatus();
        }

        private void RefreshConnectionStatus()
        {
            try
            {
                bool configured = GoogleDriveSyncFolderSettingsService.IsConfigured;
                SyncFolderPathText.Text = configured
                    ? GoogleDriveSyncFolderSettingsService.GetBackupFolder()
                    : "لم يتم تحديد مجلد My Drive بعد.";

                ConnectionStatusText.Text = configured
                    ? "تم إعداد مجلد النسخ الاحتياطي. سيقوم Google Drive for desktop بمزامنة الملفات الموجودة بداخله."
                    : "لم يتم إعداد مجلد Google Drive على هذا الجهاز.";

                ConnectionStatusText.Foreground = configured
                    ? System.Windows.Media.Brushes.DarkGreen
                    : System.Windows.Media.Brushes.DarkSlateGray;

                OpenDriveFolderButton.IsEnabled = configured;
            }
            catch (Exception ex)
            {
                ConnectionStatusText.Text =
                    "تعذر قراءة إعدادات مجلد Google Drive: " + ex.Message;
                OpenDriveFolderButton.IsEnabled = false;
            }
        }

        private void ChooseDriveFolderButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            try
            {
                string currentFolder =
                    GoogleDriveSyncFolderSettingsService.GetConfiguredRootFolder();

                using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dialog.Description =
                        "اختر مجلد My Drive أو مجلدًا بداخله من Google Drive for desktop.";
                    dialog.ShowNewFolderButton = false;

                    if (!string.IsNullOrWhiteSpace(currentFolder) &&
                        Directory.Exists(currentFolder))
                    {
                        dialog.SelectedPath = currentFolder;
                    }

                    if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                        return;

                    GoogleDriveSyncFolderSettingsService.SaveMyDriveFolder(
                        dialog.SelectedPath);

                    OperationStatusText.Text =
                        "تم حفظ مسار مجلد النسخ. سيحفظ Ocore النسخ داخله، وسيتولى Google Drive for desktop مزامنتها.";
                    RefreshConnectionStatus();
                }
            }
            catch (Exception ex)
            {
                OperationStatusText.Text =
                    "تعذر إعداد مجلد Google Drive: " + ex.Message;

                Ocore.desktop.ErrorDialog.Show(
                    "إعداد مجلد Google Drive",
                    ex);
            }
        }

        private void OpenDriveFolderButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            try
            {
                string folder =
                    GoogleDriveSyncFolderSettingsService.GetBackupFolder();

                if (!Directory.Exists(folder))
                    Directory.CreateDirectory(folder);

                Process.Start(new ProcessStartInfo
                {
                    FileName = folder,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "فتح مجلد النسخ الاحتياطي",
                    ex);
            }
        }

        private void CloseButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            Close();
        }
    }
}