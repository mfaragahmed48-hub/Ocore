
using System;
using System.Windows;
using Ocore.desktop.Services;

namespace Ocore.desktop.Views
{
    public partial class CloudProjectSetupWindow : Window
    {
        private readonly SupabaseProjectSettingsService settingsService;

        public CloudProjectSetupWindow()
        {
            InitializeComponent();

            settingsService = new SupabaseProjectSettingsService();

            LoadExistingSettings();
        }

        private void LoadExistingSettings()
        {
            try
            {
                SupabaseProjectSettings settings =
                    settingsService.Load();

                if (settings == null)
                    return;

                ProjectUrlBox.Text = settings.ProjectUrl;
                PublishableKeyBox.Password =
                    settings.PublishableKey;

                StatusText.Text =
                    "توجد إعدادات محفوظة. يمكنك تعديلها ثم الحفظ.";
                StatusText.Foreground =
                    System.Windows.Media.Brushes.DarkGreen;
            }
            catch (Exception ex)
            {
                StatusText.Text =
                    "تعذر قراءة الإعدادات المحفوظة: " + ex.Message;
            }
        }

        private void SaveButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            string projectUrl = ProjectUrlBox.Text.Trim();
            string publishableKey = PublishableKeyBox.Password.Trim();

            if (string.IsNullOrWhiteSpace(projectUrl))
            {
                StatusText.Text = "أدخل Project URL.";
                ProjectUrlBox.Focus();
                return;
            }

            if (string.IsNullOrWhiteSpace(publishableKey))
            {
                StatusText.Text = "أدخل Publishable Key.";
                PublishableKeyBox.Focus();
                return;
            }

            try
            {
                SaveButton.IsEnabled = false;

                settingsService.Save(
                    projectUrl,
                    publishableKey);

                StatusText.Foreground =
                    System.Windows.Media.Brushes.DarkGreen;

                StatusText.Text =
                    "تم حفظ إعدادات مشروع Supabase بنجاح.";

                MessageBox.Show(
                    "تم حفظ إعدادات السحابة على هذا الجهاز بصورة مشفرة.",
                    "O CORE",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                StatusText.Foreground =
                    System.Windows.Media.Brushes.DarkRed;

                StatusText.Text = ex.Message;
            }
            finally
            {
                SaveButton.IsEnabled = true;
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
