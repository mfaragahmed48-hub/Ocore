
using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Ocore.desktop.Services;

namespace Ocore.desktop.Views
{
    public partial class CloudProjectSetupWindow : Window
    {
        private static readonly HttpClient Http = CreateHttpClient();

        private readonly SupabaseProjectSettingsService settingsService;

        public CloudProjectSetupWindow()
        {
            InitializeComponent();

            settingsService = new SupabaseProjectSettingsService();

            LoadExistingSettings();
        }

        private static HttpClient CreateHttpClient()
        {
            ServicePointManager.SecurityProtocol =
                SecurityProtocolType.Tls12;

            return new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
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
                    "توجد إعدادات محفوظة. يمكنك اختبار الاتصال أو تعديلها.";

                StatusText.Foreground = Brushes.DarkGreen;
            }
            catch (Exception ex)
            {
                StatusText.Text =
                    "تعذر قراءة الإعدادات المحفوظة: " + ex.Message;
            }
        }

        private async void TestConnectionButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            string projectUrl;
            string publishableKey;

            try
            {
                projectUrl =
                    SupabaseProjectSettingsService.NormalizeProjectUrl(
                        ProjectUrlBox.Text);

                publishableKey =
                    (PublishableKeyBox.Password ?? string.Empty).Trim();

                if (string.IsNullOrWhiteSpace(publishableKey))
                {
                    StatusText.Text = "أدخل Publishable Key أولًا.";
                    StatusText.Foreground = Brushes.DarkRed;
                    PublishableKeyBox.Focus();
                    return;
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = ex.Message;
                StatusText.Foreground = Brushes.DarkRed;
                return;
            }

            TestConnectionButton.IsEnabled = false;
            SaveButton.IsEnabled = false;

            StatusText.Text =
                "جارٍ اختبار الاتصال بمشروع Supabase...";

            StatusText.Foreground = Brushes.DarkBlue;

            try
            {
                string endpoint =
                    projectUrl + "/auth/v1/settings";

                using (var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    endpoint))
                {
                    request.Headers.TryAddWithoutValidation(
                        "apikey",
                        publishableKey);

                    using (HttpResponseMessage response =
                        await Http.SendAsync(request))
                    {
                        if (response.IsSuccessStatusCode)
                        {
                            StatusText.Text =
                                "نجح الاتصال بمشروع Supabase. " +
                                "الرابط والمفتاح العام يعملان.";

                            StatusText.Foreground =
                                Brushes.DarkGreen;
                        }
                        else
                        {
                            StatusText.Text =
                                "تعذر التحقق من الاتصال. " +
                                "استجابة الخادم: HTTP " +
                                ((int)response.StatusCode).ToString() +
                                ". راجع Project URL وPublishable Key.";

                            StatusText.Foreground =
                                Brushes.DarkRed;
                        }
                    }
                }
            }
            catch (TaskCanceledException)
            {
                StatusText.Text =
                    "انتهت مهلة الاتصال. تحقق من الإنترنت ثم حاول مرة أخرى.";

                StatusText.Foreground = Brushes.DarkRed;
            }
            catch (HttpRequestException)
            {
                StatusText.Text =
                    "تعذر الوصول إلى مشروع Supabase. " +
                    "تحقق من الإنترنت ورابط المشروع.";

                StatusText.Foreground = Brushes.DarkRed;
            }
            catch (Exception ex)
            {
                StatusText.Text =
                    "حدث خطأ أثناء اختبار الاتصال: " + ex.Message;

                StatusText.Foreground = Brushes.DarkRed;
            }
            finally
            {
                TestConnectionButton.IsEnabled = true;
                SaveButton.IsEnabled = true;
            }
        }

        private void SaveButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            string projectUrl = ProjectUrlBox.Text.Trim();
            string publishableKey =
                PublishableKeyBox.Password.Trim();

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

                StatusText.Foreground = Brushes.DarkGreen;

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
                StatusText.Foreground = Brushes.DarkRed;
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
