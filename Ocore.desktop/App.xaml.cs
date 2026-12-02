
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Ocore.desktop.Data;
using Ocore.desktop.Services;

namespace Ocore.desktop
{
    public partial class App : Application
    {
        private const string ProtocolName = "ocore";
        private const string PipeName = "Ocore.Desktop.Auth.Callback";
        private const string MutexName = @"Local\Ocore.Desktop.SingleInstance";

        private static Mutex applicationMutex;
        private static bool ownsMutex;

        private MainWindow mainWindow;
        private LocalAutoBackupScheduler localAutoBackupScheduler;
        private GoogleDriveAutoBackupScheduler autoGoogleDriveBackupScheduler;
        private bool callbackProcessing;

        public App()
        {
            DispatcherUnhandledException += App_DispatcherUnhandledException;
        }

        private void App_DispatcherUnhandledException(
            object sender,
            System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
        {
            ErrorDialog.Show("خطأ غير متوقع في البرنامج", e.Exception);
            e.Handled = true;
        }

        private void Application_Startup(
            object sender,
            StartupEventArgs e)
        {
            try
            {
                bool createdNew;

                applicationMutex = new Mutex(
                    true,
                    MutexName,
                    out createdNew);

                ownsMutex = createdNew;

                if (!ownsMutex)
                {
                    if (e.Args != null && e.Args.Length > 0)
                    {
                        ForwardCallbackToRunningInstance(e.Args[0]);
                    }

                    Shutdown();
                    return;
                }

                // تحديد قاعدة البيانات والتحقق منها قبل إنشاء أي خدمة تعتمد عليها.
                // عند الإلغاء يتم إيقاف التشغيل دون إنشاء قاعدة بيانات جديدة.
                if (!DatabaseLocationSettingsService.EnsureConfigured())
                {
                    Shutdown();
                    return;
                }

                RegisterOAuthProtocol();
                StartPipeServer();

                var backupService = new DatabaseBackupService();

                if (backupService.HasPendingRestore())
                {
                    string result = backupService.ApplyPendingRestore();

                    MessageBox.Show(
                        result,
                        "O CORE - استعادة قاعدة البيانات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }

                mainWindow = new MainWindow();

                MainWindow = mainWindow;
                mainWindow.Show();

                // تشغيل النسخ المحلية ونسخ Google Drive كجدولين مستقلين.
                localAutoBackupScheduler = new LocalAutoBackupScheduler();
                localAutoBackupScheduler.Start();

                autoGoogleDriveBackupScheduler =
                    new GoogleDriveAutoBackupScheduler();
                autoGoogleDriveBackupScheduler.Start();

                if (e.Args != null && e.Args.Length > 0)
                {
                    HandleOAuthCallback(e.Args[0]);
                }
            }
            catch (Exception ex)
            {
                ErrorDialog.Show(
                    "تعذر بدء تشغيل البرنامج أو استعادة البيانات",
                    ex);

                Shutdown();
            }
        }

        private static void RegisterOAuthProtocol()
        {
            string executablePath =
                Process.GetCurrentProcess().MainModule.FileName;

            using (RegistryKey protocolKey =
                Registry.CurrentUser.CreateSubKey(
                    @"Software\Classes\" + ProtocolName))
            {
                if (protocolKey == null)
                    throw new InvalidOperationException(
                        "تعذر تسجيل رابط Ocore في Windows.");

                protocolKey.SetValue(
                    "",
                    "URL:Ocore Authentication Protocol");

                protocolKey.SetValue(
                    "URL Protocol",
                    "");

                using (RegistryKey commandKey =
                    protocolKey.CreateSubKey(
                        @"shell\open\command"))
                {
                    if (commandKey == null)
                        throw new InvalidOperationException(
                            "تعذر إعداد أمر تشغيل رابط Ocore.");

                    commandKey.SetValue(
                        "",
                        "\"" + executablePath + "\" \"%1\"");
                }
            }
        }

        private static bool IsValidOAuthCallback(string callbackUrl)
        {
            if (string.IsNullOrWhiteSpace(callbackUrl))
                return false;

            Uri uri;

            if (!Uri.TryCreate(
                callbackUrl,
                UriKind.Absolute,
                out uri))
            {
                return false;
            }

            return
                string.Equals(
                    uri.Scheme,
                    ProtocolName,
                    StringComparison.OrdinalIgnoreCase)
                &&
                string.Equals(
                    uri.Host,
                    "auth",
                    StringComparison.OrdinalIgnoreCase)
                &&
                string.Equals(
                    uri.AbsolutePath,
                    "/callback",
                    StringComparison.OrdinalIgnoreCase)
                &&
                string.IsNullOrEmpty(uri.UserInfo)
                &&
                string.IsNullOrEmpty(uri.Fragment);
        }

        private async void HandleOAuthCallback(string callbackUrl)
        {
            if (callbackProcessing)
                return;

            if (!IsValidOAuthCallback(callbackUrl))
            {
                MessageBox.Show(
                    "رابط العودة غير صحيح.",
                    "O CORE",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            callbackProcessing = true;

            try
            {
                ActivateMainWindow();

                Dictionary<string, string> parameters =
                    ParseCallbackQuery(new Uri(callbackUrl).Query);

                string authError;
                if (parameters.TryGetValue("error_description", out authError) ||
                    parameters.TryGetValue("error", out authError))
                {
                    MessageBox.Show(
                        string.IsNullOrWhiteSpace(authError)
                            ? "لم تكتمل عملية التحقق من البريد الإلكتروني."
                            : authError,
                        "O CORE - تعذر التحقق",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                string authCode;
                string returnedState;

                if (!parameters.TryGetValue("code", out authCode) ||
                    !parameters.TryGetValue("state", out returnedState))
                {
                    throw new SupabaseAuthException(
                        "رابط العودة لا يحتوي على بيانات التحقق المطلوبة.");
                }

                if (string.IsNullOrWhiteSpace(authCode) ||
                    string.IsNullOrWhiteSpace(returnedState))
                {
                    throw new SupabaseAuthException(
                        "رمز التحقق أو بيانات الحالة غير صالحة.");
                }

                // تحميل إعدادات مشروع Supabase الذي اختاره مدير الصيدلية.
                var projectSettingsService =
                    new SupabaseProjectSettingsService();

                SupabaseProjectSettings projectSettings =
                    projectSettingsService.Load();

                if (projectSettings == null ||
                    string.IsNullOrWhiteSpace(projectSettings.ProjectUrl) ||
                    string.IsNullOrWhiteSpace(projectSettings.PublishableKey))
                {
                    throw new InvalidOperationException(
                        "لم يتم إعداد مشروع Supabase على هذا الجهاز. " +
                        "افتح إعدادات الصيدلية وأدخل بيانات مشروعك أولًا.");
                }

                var authService = new SupabaseAuthService(
                    projectSettings.ProjectUrl,
                    projectSettings.PublishableKey);

                SupabaseAuthResult result =
                    await authService.ExchangeCodeForSessionAsync(
                        authCode,
                        returnedState);

                if (result == null ||
                    string.IsNullOrWhiteSpace(result.access_token) ||
                    string.IsNullOrWhiteSpace(result.refresh_token))
                {
                    throw new SupabaseAuthException(
                        "لم يتم إنشاء جلسة سحابية صالحة.");
                }

                MessageBox.Show(
                    "تم تأكيد البريد الإلكتروني وربط الحساب السحابي بنجاح.",
                    "O CORE - تأكيد الحساب",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (SupabaseAuthException ex)
            {
                MessageBox.Show(
                    ex.Message,
                    "O CORE - التحقق من الحساب",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                ErrorDialog.Show(
                    "إكمال تسجيل الدخول السحابي",
                    ex);
            }
            finally
            {
                callbackProcessing = false;
            }
        }

        private static Dictionary<string, string> ParseCallbackQuery(
            string query)
        {
            var parameters = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(query))
                return parameters;

            string rawQuery = query.StartsWith("?")
                ? query.Substring(1)
                : query;

            if (rawQuery.Length > 8192)
                throw new SupabaseAuthException(
                    "رابط العودة أكبر من الحجم المسموح.");

            string[] pairs = rawQuery.Split('&');

            foreach (string pair in pairs)
            {
                if (string.IsNullOrWhiteSpace(pair))
                    continue;

                int separator = pair.IndexOf('=');

                string rawKey = separator >= 0
                    ? pair.Substring(0, separator)
                    : pair;

                string rawValue = separator >= 0
                    ? pair.Substring(separator + 1)
                    : string.Empty;

                string key = DecodeQueryValue(rawKey);
                string value = DecodeQueryValue(rawValue);

                if (string.IsNullOrWhiteSpace(key))
                    throw new SupabaseAuthException(
                        "رابط العودة يحتوي على معامل غير صالح.");

                if (key.Length > 100 || value.Length > 4096)
                    throw new SupabaseAuthException(
                        "بيانات رابط العودة غير صالحة.");

                if (parameters.ContainsKey(key))
                    throw new SupabaseAuthException(
                        "رابط العودة يحتوي على معاملات مكررة.");

                parameters.Add(key, value);
            }

            return parameters;
        }

        private static string DecodeQueryValue(string value)
        {
            try
            {
                return Uri.UnescapeDataString(
                    (value ?? string.Empty).Replace("+", " "));
            }
            catch (UriFormatException)
            {
                throw new SupabaseAuthException(
                    "رابط العودة يحتوي على ترميز غير صالح.");
            }
        }

        private void ActivateMainWindow()
        {
            if (mainWindow == null)
                return;

            if (mainWindow.WindowState == WindowState.Minimized)
                mainWindow.WindowState = WindowState.Normal;

            mainWindow.Activate();
        }

        private void StartPipeServer()
        {
            Thread serverThread = new Thread(PipeServerLoop);
            serverThread.IsBackground = true;
            serverThread.Name = "Ocore OAuth Callback Listener";
            serverThread.Start();
        }

        private void PipeServerLoop()
        {
            while (ownsMutex)
            {
                try
                {
                    using (var pipeServer = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.None))
                    {
                        pipeServer.WaitForConnection();

                        using (var reader = new StreamReader(pipeServer))
                        {
                            string callbackUrl = reader.ReadLine();

                            if (!string.IsNullOrWhiteSpace(callbackUrl))
                            {
                                Dispatcher.BeginInvoke(
                                    new Action(() =>
                                        HandleOAuthCallback(callbackUrl)));
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    if (!ownsMutex)
                        break;
                }
            }
        }

        private static void ForwardCallbackToRunningInstance(
            string callbackUrl)
        {
            if (!IsValidOAuthCallback(callbackUrl))
                return;

            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    using (var pipeClient = new NamedPipeClientStream(
                        ".",
                        PipeName,
                        PipeDirection.Out))
                    {
                        pipeClient.Connect(1000);

                        using (var writer = new StreamWriter(pipeClient))
                        {
                            writer.WriteLine(callbackUrl);
                            writer.Flush();
                        }

                        return;
                    }
                }
                catch (TimeoutException)
                {
                    Thread.Sleep(300);
                }
                catch (IOException)
                {
                    Thread.Sleep(300);
                }
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (ownsMutex && applicationMutex != null)
            {
                try
                {
                    applicationMutex.ReleaseMutex();
                }
                catch
                {
                    // تجاهل خطأ تحرير Mutex أثناء الإغلاق.
                }
            }

            ownsMutex = false;

            if (localAutoBackupScheduler != null)
            {
                localAutoBackupScheduler.Dispose();
                localAutoBackupScheduler = null;
            }

            if (autoGoogleDriveBackupScheduler != null)
            {
                autoGoogleDriveBackupScheduler.Dispose();
                autoGoogleDriveBackupScheduler = null;
            }

            if (applicationMutex != null)
            {
                applicationMutex.Dispose();
                applicationMutex = null;
            }

            base.OnExit(e);
        }
    }

    public static class ErrorDialog
    {
        public static void Show(string context, Exception exception)
        {
            string details =
                "O CORE - تفاصيل الخطأ\r\n" +
                "العملية: " + context + "\r\n" +
                "التاريخ والوقت: " +
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                "\r\n\r\n" +
                (exception == null
                    ? "لا توجد تفاصيل إضافية."
                    : exception.ToString());

            Show(context, details);
        }

        public static void Show(string context, string details)
        {
            var window = new Window
            {
                Title = "O CORE - حدث خطأ",
                Width = 720,
                Height = 470,
                MinWidth = 520,
                MinHeight = 320,
                WindowStartupLocation =
                    WindowStartupLocation.CenterScreen,
                FlowDirection = FlowDirection.RightToLeft,
                ResizeMode = ResizeMode.CanResize,
                Background = Brushes.White,
                ShowInTaskbar = true
            };

            var root = new DockPanel
            {
                Margin = new Thickness(18),
                LastChildFill = true
            };

            var header = new TextBlock
            {
                Text = "حدث خطأ أثناء تنفيذ: " + context,
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.DarkRed,
                Margin = new Thickness(0, 0, 0, 12),
                TextWrapping = TextWrapping.Wrap
            };

            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 12, 0, 0)
            };

            var copyButton = new Button
            {
                Content = "نسخ الخطأ",
                MinWidth = 120,
                Height = 36,
                Padding = new Thickness(14, 4, 14, 4),
                FontWeight = FontWeights.Bold
            };

            copyButton.Click += (sender, args) =>
            {
                try
                {
                    Clipboard.SetText(details ?? string.Empty);
                    copyButton.Content = "تم النسخ";
                }
                catch
                {
                    copyButton.Content = "تعذر النسخ";
                }
            };

            var closeButton = new Button
            {
                Content = "إغلاق",
                MinWidth = 90,
                Height = 36,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(14, 4, 14, 4)
            };

            closeButton.Click += (sender, args) => window.Close();

            footer.Children.Add(copyButton);
            footer.Children.Add(closeButton);

            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            var detailsBox = new TextBox
            {
                Text = details ?? string.Empty,
                IsReadOnly = true,
                AcceptsReturn = true,
                AcceptsTab = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility =
                    ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility =
                    ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Thickness(10),
                Background =
                    new SolidColorBrush(Color.FromRgb(248, 248, 248))
            };

            root.Children.Add(detailsBox);
            window.Content = root;
            window.ShowDialog();
        }
    }
}
