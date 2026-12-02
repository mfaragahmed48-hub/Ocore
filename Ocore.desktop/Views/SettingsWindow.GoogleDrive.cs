using Ocore.desktop.Data;
using Ocore.desktop.Services;
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ocore.desktop.Views
{
    public partial class SettingsWindow : Window
    {
        private void SettingsWindow_GoogleDriveLoaded(
            object sender,
            RoutedEventArgs e)
        {
            bool isManager = IsCurrentUserManager();

            GoogleDriveBackupSection.Visibility =
                isManager
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            if (isManager)
                ConfigureGoogleDriveAutoBackupSettings();
        }

        private void ConfigureGoogleDriveAutoBackupSettings()
        {
            GoogleDriveAutoBackupSettings settings =
                GoogleDriveAutoBackupScheduler.LoadSettings();

            GoogleDriveAutoBackupEnabledCheckBox.IsChecked =
                settings.Enabled;

            GoogleDriveAutoBackupRetentionCountTextBox.Text =
                settings.RetentionCount.ToString(
                    CultureInfo.InvariantCulture);

            if (settings.IntervalMinutes >= 1440 &&
                settings.IntervalMinutes % 1440 == 0)
            {
                GoogleDriveAutoBackupIntervalTextBox.Text =
                    (settings.IntervalMinutes / 1440).ToString(
                        CultureInfo.InvariantCulture);
                GoogleDriveAutoBackupIntervalUnitComboBox.SelectedIndex = 2;
            }
            else if (settings.IntervalMinutes >= 60 &&
                     settings.IntervalMinutes % 60 == 0)
            {
                GoogleDriveAutoBackupIntervalTextBox.Text =
                    (settings.IntervalMinutes / 60).ToString(
                        CultureInfo.InvariantCulture);
                GoogleDriveAutoBackupIntervalUnitComboBox.SelectedIndex = 1;
            }
            else
            {
                GoogleDriveAutoBackupIntervalTextBox.Text =
                    settings.IntervalMinutes.ToString(
                        CultureInfo.InvariantCulture);
                GoogleDriveAutoBackupIntervalUnitComboBox.SelectedIndex = 0;
            }

            string statusText =
                settings.LastSavedToDriveFolderUtc.HasValue
                    ? "آخر نسخة حُفظت في مجلد Google Drive: " +
                      settings.LastSavedToDriveFolderUtc.Value.ToLocalTime()
                          .ToString(
                              "yyyy/MM/dd hh:mm tt",
                              CultureInfo.CurrentCulture)
                    : "لم يتم حفظ نسخة تلقائية في مجلد Google Drive حتى الآن.";

            if (!string.IsNullOrWhiteSpace(settings.LastSyncNote))
                statusText += Environment.NewLine + settings.LastSyncNote;

            if (!GoogleDriveSyncFolderSettingsService.IsConfigured)
            {
                statusText += Environment.NewLine +
                    "لم يتم إعداد مجلد Google Drive أو أنه غير متاح. اختر مجلد My Drive لتفعيل النسخ السحابي.";
            }

            GoogleDriveAutoBackupStatusText.Text = statusText;
            GoogleDriveAutoBackupStatusText.Foreground =
                Brushes.DarkSlateGray;
        }

        private void SaveGoogleDriveAutoBackupSettings()
        {
            if (!IsCurrentUserManager())
                return;

            int value;
            if (!int.TryParse(
                GoogleDriveAutoBackupIntervalTextBox.Text,
                NumberStyles.Integer,
                CultureInfo.CurrentCulture,
                out value) ||
                value <= 0)
            {
                throw new InvalidOperationException(
                    "أدخل مدة صحيحة للنسخ الاحتياطي إلى Google Drive.");
            }

            ComboBoxItem selectedUnit =
                GoogleDriveAutoBackupIntervalUnitComboBox.SelectedItem
                    as ComboBoxItem;

            int multiplier = selectedUnit == null
                ? 1
                : Convert.ToInt32(
                    selectedUnit.Tag,
                    CultureInfo.InvariantCulture);

            int intervalMinutes;
            try
            {
                intervalMinutes = checked(value * multiplier);
            }
            catch (OverflowException)
            {
                throw new InvalidOperationException(
                    "مدة النسخ إلى Google Drive أكبر من الحد المسموح.");
            }

            if (intervalMinutes < 1 || intervalMinutes > 525600)
            {
                throw new InvalidOperationException(
                    "مدة النسخ إلى Google Drive يجب أن تكون من دقيقة واحدة إلى 365 يومًا.");
            }

            int retentionCount;
            if (!int.TryParse(
                GoogleDriveAutoBackupRetentionCountTextBox.Text,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out retentionCount) ||
                retentionCount < 1 ||
                retentionCount > 100)
            {
                throw new InvalidOperationException(
                    "عدد النسخ السحابية المحتفظ بها يجب أن يكون من 1 إلى 100.");
            }

            GoogleDriveAutoBackupScheduler.SaveSettings(
                GoogleDriveAutoBackupEnabledCheckBox.IsChecked == true,
                intervalMinutes,
                retentionCount);
        }

        private void GoogleDriveSettingsButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (!IsCurrentUserManager())
            {
                MessageBox.Show(
                    "إعدادات Google Drive متاحة لمدير النظام فقط.",
                    "صلاحيات غير كافية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            var window = new GoogleDriveConnectionWindow
            {
                Owner = this
            };

            window.ShowDialog();

            ConfigureGoogleDriveAutoBackupSettings();
        }
    }
}