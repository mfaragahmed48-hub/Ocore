
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Threading;
using Microsoft.Win32;
using Ocore.desktop.Data;
using Ocore.desktop.Services;

namespace Ocore.desktop.Views
{
    public partial class BackupManagementWindow : Window
    {
        private readonly DatabaseBackupService backupService;
        private bool restorePrepared = false;

        public BackupManagementWindow()
        {
            InitializeComponent();

            backupService = new DatabaseBackupService();

            RestoreBackupButton.IsEnabled = false;

            RefreshBackupsButton.Click += RefreshBackupsButton_Click;
            UploadDriveBackupButton.Click += UploadDriveBackupButton_Click;
            LoadDriveBackupsButton.Click += LoadDriveBackupsButton_Click;
            RestoreBackupButton.Click += RestoreBackupButton_Click;
            ExportDataButton.Click += ExportDataButton_Click;
            ImportDataButton.Click += ImportDataButton_Click;
            CloseButton.Click += CloseButton_Click;

            BackupsGrid.SelectionChanged += BackupsGrid_SelectionChanged;
            BackupsGrid.PreviewMouseLeftButtonDown +=
                BackupsGrid_PreviewMouseLeftButtonDown;

            LoadBackups();
        }

        private async void UploadDriveBackupButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (restorePrepared)
                return;

            var oauthService = new GoogleDriveOAuthService();

            if (!oauthService.IsConnected)
            {
                MessageBox.Show(
                    "حساب Google Drive غير متصل. اربط الحساب من إعدادات البرنامج أولاً.",
                    "O CORE - Google Drive",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            string localBackupPath = null;

            try
            {
                UploadDriveBackupButton.IsEnabled = false;
                BackupStatusText.Text =
                    "جارٍ إنشاء نسخة محلية وفحص سلامتها قبل الرفع إلى Google Drive...";

                string backupFolder =
                    BackupLocationSettingsService.GetBackupFolder();

                Directory.CreateDirectory(backupFolder);

                string backupFileName =
                    "OCORE_Daily_Drive_" +
                    DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") +
                    ".db";

                localBackupPath = Path.Combine(
                    backupFolder,
                    backupFileName);

                string exportResult =
                    backupService.ExportDatabase(localBackupPath);

                if (!exportResult.StartsWith(
                    "تم تصدير قاعدة البيانات كاملة بنجاح.",
                    StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(exportResult);
                }

                BackupStatusText.Text =
                    "تم إنشاء النسخة المحلية وفحصها. جارٍ رفعها إلى Google Drive...";

                var driveBackupService = new GoogleDriveBackupService();

                GoogleDriveBackupUploadResult uploadResult =
                    await driveBackupService.UploadBackupAsync(
                        localBackupPath,
                        CancellationToken.None);

                LoadBackups();

                string successMessage =
                    "تم رفع النسخة الاحتياطية إلى Google Drive بنجاح.\n\n" +
                    "اسم النسخة: " + uploadResult.UploadedFile.Name + "\n" +
                    "النسخة المحلية محفوظة في:\n" + localBackupPath;

                if (!uploadResult.RetentionCompleted &&
                    !string.IsNullOrWhiteSpace(uploadResult.RetentionWarning))
                {
                    successMessage +=
                        "\n\nتنبيه: " + uploadResult.RetentionWarning;
                }
                else
                {
                    successMessage +=
                        "\n\nتم تطبيق سياسة الاحتفاظ بآخر 7 نسخ على Google Drive.";
                }

                BackupStatusText.Text = successMessage;

                MessageBox.Show(
                    successMessage,
                    "O CORE - Google Drive",
                    MessageBoxButton.OK,
                    uploadResult.RetentionCompleted
                        ? MessageBoxImage.Information
                        : MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                string localNote =
                    !string.IsNullOrWhiteSpace(localBackupPath) &&
                    File.Exists(localBackupPath)
                        ? "\n\nالنسخة المحلية ما زالت محفوظة هنا:\n" +
                          localBackupPath
                        : string.Empty;

                BackupStatusText.Text =
                    "تعذر إكمال الرفع إلى Google Drive: " +
                    ex.Message + localNote;

                Ocore.desktop.ErrorDialog.Show(
                    "النسخ الاحتياطي إلى Google Drive",
                    ex);
            }
            finally
            {
                UploadDriveBackupButton.IsEnabled = !restorePrepared;
            }
        }

        private void LoadBackups()
        {
            try
            {
                BackupsGrid.UnselectAll();
                BackupsGrid.SelectedItem = null;
                RestoreBackupButton.IsEnabled = false;

                var backups = backupService.GetAvailableBackups();

                var backupItems = backups
                    .Select(path =>
                    {
                        var fileInfo = new FileInfo(path);

                        string backupType;

                        if (fileInfo.Name.StartsWith(
                            "OCORE_Daily_",
                            StringComparison.OrdinalIgnoreCase))
                        {
                            backupType = "نسخة يومية";
                        }
                        else if (fileInfo.Name.StartsWith(
                            "OCORE_Backup_Before_Update_",
                            StringComparison.OrdinalIgnoreCase))
                        {
                            backupType = "قبل تحديث";
                        }
                        else if (fileInfo.Name.StartsWith(
                            "OCORE_Backup_Before_Clear_",
                            StringComparison.OrdinalIgnoreCase))
                        {
                            backupType = "قبل إعادة ضبط البيانات";
                        }
                        else if (fileInfo.Name.StartsWith(
                            "OCORE_Before_Restore_",
                            StringComparison.OrdinalIgnoreCase))
                        {
                            backupType = "نسخة أمان";
                        }
                        else
                        {
                            backupType = "نسخة احتياطية";
                        }

                        return new
                        {
                            IsDrive = false,
                            DriveFileId = (string)null,
                            FilePath = path,
                            FileName = fileInfo.Name,
                            CreationDate = fileInfo.LastWriteTime.ToString(
                                "yyyy/MM/dd  hh:mm tt"),
                            FileSize = FormatFileSize(fileInfo.Length),
                            BackupType = backupType
                        };
                    })
                    .OrderByDescending(
                        item => new FileInfo(item.FilePath).LastWriteTime)
                    .ToList();

                BackupsGrid.ItemsSource = backupItems;

                BackupStatusText.Text =
                    backupItems.Count == 0
                    ? "لا توجد نسخ احتياطية محلية حاليًا. يمكنك عرض نسخ Google Drive."
                    : "عدد النسخ الاحتياطية المحلية: " + backupItems.Count;
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("تحميل النسخ الاحتياطية", ex);
            }
        }

        private async void LoadDriveBackupsButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (restorePrepared)
                return;

            if (!new GoogleDriveOAuthService().IsConnected)
            {
                MessageBox.Show(
                    "حساب Google Drive غير متصل. اربط الحساب من إعدادات البرنامج أولاً.",
                    "O CORE - Google Drive",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            try
            {
                LoadDriveBackupsButton.IsEnabled = false;
                RestoreBackupButton.IsEnabled = false;
                BackupStatusText.Text = "جارٍ تحميل قائمة النسخ الاحتياطية من Google Drive...";

                var driveService = new GoogleDriveBackupService();
                var driveBackups = await driveService.ListBackupsAsync(
                    CancellationToken.None);

                var items = new List<object>();

                foreach (var item in driveBackups)
                {
                    DateTimeOffset created;
                    string createdText = DateTimeOffset.TryParse(
                        item.CreatedTime,
                        out created)
                        ? created.LocalDateTime.ToString("yyyy/MM/dd  hh:mm tt")
                        : "غير معروف";

                    items.Add(new
                    {
                        IsDrive = true,
                        DriveFileId = item.Id,
                        FilePath = (string)null,
                        FileName = item.Name,
                        CreationDate = createdText,
                        FileSize = FormatFileSize(item.Size),
                        BackupType = "Google Drive"
                    });
                }

                BackupsGrid.ItemsSource = items;
                BackupsGrid.UnselectAll();
                BackupsGrid.SelectedItem = null;

                BackupStatusText.Text = items.Count == 0
                    ? "لا توجد نسخ Ocore على Google Drive."
                    : "عدد النسخ الموجودة على Google Drive: " + items.Count +
                      ". اختر نسخة ثم اضغط استعادة النسخة المحددة.";
            }
            catch (Exception ex)
            {
                BackupStatusText.Text =
                    "تعذر تحميل نسخ Google Drive: " + ex.Message;
                Ocore.desktop.ErrorDialog.Show(
                    "تحميل نسخ Google Drive",
                    ex);
            }
            finally
            {
                LoadDriveBackupsButton.IsEnabled = !restorePrepared;
            }
        }

        private string FormatFileSize(long bytes)
        {
            if (bytes < 1024)
                return bytes + " بايت";

            if (bytes < 1024 * 1024)
            {
                return (bytes / 1024.0).ToString("0.00") +
                       " كيلوبايت";
            }

            return (bytes / (1024.0 * 1024.0)).ToString("0.00") +
                   " ميجابايت";
        }

        private void BackupsGrid_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            dynamic selectedBackup = BackupsGrid.SelectedItem;

            if (selectedBackup == null)
            {
                BackupStatusText.Text =
                    "اختر نسخة احتياطية من الجدول لعرض تفاصيلها.";

                RestoreBackupButton.IsEnabled = false;
                return;
            }

            RestoreBackupButton.IsEnabled = !restorePrepared;

            BackupStatusText.Text =
                "النسخة المحددة: " + selectedBackup.FileName;
        }

        // إلغاء التحديد عند الضغط خارج صفوف البيانات
        private void BackupsGrid_PreviewMouseLeftButtonDown(
            object sender,
            MouseButtonEventArgs e)
        {
            DependencyObject source =
                e.OriginalSource as DependencyObject;

            while (source != null && !(source is DataGridRow))
            {
                source = VisualTreeHelper.GetParent(source);
            }

            if (source == null)
            {
                BackupsGrid.UnselectAll();
                BackupsGrid.SelectedItem = null;
            }
        }

        private void RefreshBackupsButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (restorePrepared)
                return;

            LoadBackups();
        }

        // تصدير قاعدة البيانات كاملة إلى مكان خارجي
        private void ExportDataButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (restorePrepared)
                return;

            try
            {
                var dialog = new SaveFileDialog
                {
                    Title = "تصدير قاعدة بيانات O CORE",
                    Filter = "SQLite Database (*.db)|*.db",
                    DefaultExt = ".db",
                    AddExtension = true,
                    FileName =
                        "OCORE_Export_" +
                        DateTime.Now.ToString("yyyyMMdd_HHmmss") +
                        ".db",
                    OverwritePrompt = true
                };

                if (dialog.ShowDialog(this) != true)
                    return;

                ExportDataButton.IsEnabled = false;

                string result = backupService.ExportDatabase(
                    dialog.FileName);

                bool succeeded = result.StartsWith(
                    "تم تصدير قاعدة البيانات كاملة بنجاح.",
                    StringComparison.OrdinalIgnoreCase);

                if (succeeded)
                {
                    MessageBox.Show(
                        result,
                        "O CORE - تم التصدير",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else
                {
                    Ocore.desktop.ErrorDialog.Show("تصدير قاعدة البيانات", result);
                }

                if (succeeded)
                {
                    BackupStatusText.Text =
                        "تم تصدير قاعدة البيانات بنجاح إلى:\n" +
                        dialog.FileName;
                }
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("تصدير البيانات", ex);
            }
            finally
            {
                ExportDataButton.IsEnabled = !restorePrepared;
            }
        }

        // استرداد قاعدة بيانات من ملف خارجي
        private void ImportDataButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (restorePrepared)
                return;

            try
            {
                var dialog = new OpenFileDialog
                {
                    Title = "اختيار قاعدة بيانات خارجية للاسترداد",
                    Filter = "SQLite Database (*.db)|*.db",
                    DefaultExt = ".db",
                    CheckFileExists = true,
                    Multiselect = false
                };

                if (dialog.ShowDialog(this) != true)
                    return;

                string selectedFile = dialog.FileName;

                MessageBoxResult confirmation = MessageBox.Show(
                    "أنت على وشك تجهيز استرداد قاعدة بيانات كاملة.\n\n" +
                    "الملف المختار:\n" +
                    Path.GetFileName(selectedFile) +
                    "\n\n" +
                    "سيتم استبدال البيانات الحالية بالكامل عند إغلاق " +
                    "البرنامج وفتحه مرة أخرى.\n\n" +
                    "سيتم إنشاء نسخة أمان من البيانات الحالية قبل الاستبدال.\n\n" +
                    "هل تريد المتابعة؟",
                    "تأكيد استرداد قاعدة بيانات خارجية",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (confirmation != MessageBoxResult.Yes)
                    return;

                ImportDataButton.IsEnabled = false;

                string result =
                    backupService.PrepareRestoreExternal(selectedFile);

                bool succeeded = result.StartsWith(
                    "تم تجهيز قاعدة البيانات للاستعادة بنجاح.",
                    StringComparison.OrdinalIgnoreCase);

                if (succeeded)
                {
                    MessageBox.Show(
                        result,
                        "O CORE - تجهيز الاستعادة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else
                {
                    Ocore.desktop.ErrorDialog.Show("استرداد قاعدة بيانات خارجية", result);
                }

                if (succeeded)
                {
                    LockRestoreActions();

                    BackupStatusText.Text =
                        "تم تجهيز الاستعادة الخارجية. " +
                        "أغلق البرنامج وافتحه مرة أخرى لإتمام العملية.";
                }
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("استرداد قاعدة البيانات الخارجية", ex);
            }
            finally
            {
                ImportDataButton.IsEnabled = !restorePrepared;
            }
        }

        // استعادة نسخة من النسخ الداخلية
        private async void RestoreBackupButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (restorePrepared)
                return;

            dynamic selectedBackup = BackupsGrid.SelectedItem;

            if (selectedBackup == null)
            {
                RestoreBackupButton.IsEnabled = false;

                MessageBox.Show(
                    "يرجى اختيار نسخة احتياطية أولاً.",
                    "O CORE",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            string fileName = selectedBackup.FileName;
            bool isDriveBackup = selectedBackup.IsDrive;
            string driveFileId = isDriveBackup
                ? (string)selectedBackup.DriveFileId
                : null;
            string localFilePath = isDriveBackup
                ? null
                : (string)selectedBackup.FilePath;

            MessageBoxResult confirmation = MessageBox.Show(
                "هل أنت متأكد من تجهيز استعادة النسخة التالية؟\n\n" +
                fileName +
                "\n\nلن تتغير قاعدة البيانات الحالية الآن، ولكن سيتم " +
                "استبدالها عند إغلاق البرنامج وفتحه مرة أخرى.",
                "تأكيد استعادة النسخة الاحتياطية",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirmation != MessageBoxResult.Yes)
                return;

            try
            {
                RestoreBackupButton.IsEnabled = false;
                string result;

                if (isDriveBackup)
                {
                    BackupStatusText.Text =
                        "جارٍ تنزيل النسخة من Google Drive وفحصها...";

                    string backupFolder =
                        BackupLocationSettingsService.GetBackupFolder();

                    Directory.CreateDirectory(backupFolder);

                    string downloadedPath = Path.Combine(
                        backupFolder,
                        "OCORE_Drive_Restore_" +
                        DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") +
                        ".db");

                    var driveService = new GoogleDriveBackupService();

                    await driveService.DownloadBackupAsync(
                        driveFileId,
                        downloadedPath,
                        CancellationToken.None);

                    result = backupService.PrepareRestoreExternal(
                        downloadedPath);
                }
                else
                {
                    result = backupService.PrepareRestore(localFilePath);
                }

                bool succeeded = result.StartsWith(
                    "تم تجهيز قاعدة البيانات للاستعادة بنجاح.",
                    StringComparison.OrdinalIgnoreCase);

                if (succeeded)
                {
                    MessageBox.Show(
                        result,
                        "O CORE - تجهيز الاستعادة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else
                {
                    Ocore.desktop.ErrorDialog.Show("استعادة النسخة الاحتياطية", result);
                }

                if (succeeded)
                {
                    LockRestoreActions();

                    BackupStatusText.Text =
                        "تم تجهيز الاستعادة. أغلق البرنامج وافتحه مرة أخرى لإتمام العملية.";
                }
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show("تجهيز استعادة النسخة الاحتياطية", ex);
            }
            finally
            {
                RestoreBackupButton.IsEnabled =
                    BackupsGrid.SelectedItem != null && !restorePrepared;
            }
        }

        // قفل جميع عمليات البيانات بعد تجهيز الاستعادة
        private void LockRestoreActions()
        {
            restorePrepared = true;

            RestoreBackupButton.IsEnabled = false;
            RefreshBackupsButton.IsEnabled = false;
            LoadDriveBackupsButton.IsEnabled = false;
            UploadDriveBackupButton.IsEnabled = false;
            ExportDataButton.IsEnabled = false;
            ImportDataButton.IsEnabled = false;
        }

        private void CloseButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            Close();
        }
    }
}
