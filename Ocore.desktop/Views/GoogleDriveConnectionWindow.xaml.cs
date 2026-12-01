using System;
using System.Threading;
using System.Windows;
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
                    : "لم يتم ربط حساب Google Drive حتى الآن.";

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

                string clientSecret = ClientSecretPasswordBox.Password;

                if (string.IsNullOrWhiteSpace(clientSecret))
                    clientSecret = oauthService.GetSavedClientSecret();

                if (string.IsNullOrWhiteSpace(clientSecret))
                {
                    throw new InvalidOperationException(
                        "أدخل Client Secret في الحقل المخصص ثم اضغط ربط حساب Google.");
                }

                await oauthService.ConnectAsync(
                    clientSecret,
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
                ClientSecretPasswordBox.Password = string.Empty;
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