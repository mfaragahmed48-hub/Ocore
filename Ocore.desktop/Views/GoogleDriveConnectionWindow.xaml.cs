using System;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using Ocore.desktop.Services;

namespace Ocore.desktop.Views
{
    public partial class GoogleDriveConnectionWindow : Window
    {
        private readonly GoogleDriveOAuthService oauthService;
        private CancellationTokenSource connectionCancellation;

        public GoogleDriveConnectionWindow()
        {
            InitializeComponent();

            oauthService = new GoogleDriveOAuthService();
            RefreshConnectionStatus();
        }

        private void RefreshConnectionStatus()
        {
            try
            {
                bool connected = oauthService.IsConnected;

                ConnectionStatusText.Text = connected
                    ? "حساب Google Drive مربوط بهذا البرنامج."
                    : oauthService.HasClientCredentials
                        ? "تم إعداد بيانات اعتماد Google محليًا. لم يتم ربط الحساب بعد."
                        : "لم يتم استيراد ملف بيانات اعتماد Google ولم يتم ربط الحساب بعد.";

                ConnectionStatusText.Foreground = connected
                    ? System.Windows.Media.Brushes.DarkGreen
                    : System.Windows.Media.Brushes.DarkSlateGray;

                DisconnectButton.IsEnabled = connected;
            }
            catch (Exception ex)
            {
                ConnectionStatusText.Text =
                    "تعذر قراءة بيانات الاتصال المحفوظة: " + ex.Message;

                DisconnectButton.IsEnabled = false;
            }
        }

        private void ImportCredentialsButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "اختر ملف بيانات اعتماد Google Desktop",
                Filter = "Google OAuth JSON (*.json)|*.json|All files (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };

            if (dialog.ShowDialog(this) != true)
                return;

            try
            {
                oauthService.ImportClientCredentials(dialog.FileName);

                OperationStatusText.Text =
                    "تم التحقق من ملف Google وحفظ بيانات الاعتماد مشفرة محليًا على هذا الجهاز.";

                MessageBox.Show(
                    "تم إعداد بيانات اعتماد Google بنجاح. يمكنك الآن ربط الحساب.",
                    "O CORE",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                RefreshConnectionStatus();
            }
            catch (Exception ex)
            {
                OperationStatusText.Text =
                    "تعذر استيراد ملف Google: " + ex.Message;

                Ocore.desktop.ErrorDialog.Show(
                    "إعداد بيانات اعتماد Google",
                    ex);
            }
        }

        private async void ConnectButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (connectionCancellation != null)
                return;

            connectionCancellation = new CancellationTokenSource();
            SetBusy(true);

            try
            {
                OperationStatusText.Text =
                    "سيتم فتح متصفح الإنترنت لإتمام موافقة Google. لا تغلق هذه النافذة حتى تعود إلى البرنامج.";

                await oauthService.ConnectAsync(
                    connectionCancellation.Token);

                OperationStatusText.Text =
                    "تم ربط Google Drive وحفظ بيانات الاتصال بشكل مشفر على هذا الجهاز.";

                RefreshConnectionStatus();

                MessageBox.Show(
                    "تم ربط حساب Google Drive بنجاح.",
                    "O CORE",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (OperationCanceledException)
            {
                OperationStatusText.Text =
                    "تم إلغاء عملية الربط.";
            }
            catch (Exception ex)
            {
                OperationStatusText.Text =
                    "تعذر ربط Google Drive: " + ex.Message;

                Ocore.desktop.ErrorDialog.Show(
                    "ربط Google Drive",
                    ex);
            }
            finally
            {
                connectionCancellation.Dispose();
                connectionCancellation = null;
                SetBusy(false);
                RefreshConnectionStatus();
            }
        }

        private async void DisconnectButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            MessageBoxResult answer = MessageBox.Show(
                "هل تريد فصل حساب Google Drive عن هذه الصيدلية؟",
                "تأكيد فصل الحساب",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (answer != MessageBoxResult.Yes)
                return;

            SetBusy(true);

            try
            {
                await oauthService.DisconnectAsync(
                    CancellationToken.None);

                OperationStatusText.Text =
                    "تم فصل الحساب وإلغاء صلاحية Ocore لدى Google.";

                RefreshConnectionStatus();
            }
            catch (Exception ex)
            {
                OperationStatusText.Text =
                    "تعذر فصل الحساب: " + ex.Message;

                Ocore.desktop.ErrorDialog.Show(
                    "فصل Google Drive",
                    ex);
            }
            finally
            {
                SetBusy(false);
                RefreshConnectionStatus();
            }
        }

        private void SetBusy(bool busy)
        {
            ImportCredentialsButton.IsEnabled = !busy;
            ConnectButton.IsEnabled = !busy;
            DisconnectButton.IsEnabled =
                !busy && oauthService.IsConnected;
        }

        private void CloseButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            if (connectionCancellation != null)
                connectionCancellation.Cancel();

            base.OnClosed(e);
        }
    }
}