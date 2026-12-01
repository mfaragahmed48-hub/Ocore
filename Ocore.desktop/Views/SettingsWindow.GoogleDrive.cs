using System.Windows;

namespace Ocore.desktop.Views
{
    public partial class SettingsWindow : Window
    {
        private void SettingsWindow_GoogleDriveLoaded(
            object sender,
            RoutedEventArgs e)
        {
            GoogleDriveBackupSection.Visibility =
                IsCurrentUserManager()
                    ? Visibility.Visible
                    : Visibility.Collapsed;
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
        }
    }
}