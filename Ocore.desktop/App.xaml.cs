
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Ocore.desktop.Data;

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

                // إذا كان البرنامج مفتوحًا بالفعل،
                // نرسل رابط العودة إلى النسخة المفتوحة.
                if (!ownsMutex)
                {
                    if (e.Args != null && e.Args.Length > 0)
                    {
                        ForwardCallbackToRunningInstance(e.Args[0]);
                    }

                    Shutdown();
                    return;
                }

                // تسجيل رابط Ocore داخل Windows.
                RegisterOAuthProtocol();

                // تشغيل مستمع استقبال الرابط من النسخ الأخرى.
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

                // استقبال الرابط إذا تم تشغيل البرنامج من رابط مباشرة.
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
                    StringComparison.OrdinalIgnoreCase);
        }

        private void HandleOAuthCallback(string callbackUrl)
        {
            if (!IsValidOAuthCallback(callbackUrl))
            {
                MessageBox.Show(
                    "رابط العودة غير صحيح.",
                    "O CORE",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            if (mainWindow != null)
            {
                if (mainWindow.WindowState == WindowState.Minimized)
                    mainWindow.WindowState = WindowState.Normal;

                mainWindow.Activate();
            }

            // سيتم تفعيل تبادل رمز التحقق في المرحلة التالية.
            // لا نقبل أو نحفظ أي رموز وصول في هذه المرحلة.
            MessageBox.Show(
                "تم استقبال رابط العودة إلى Ocore بنجاح.\n\n" +
                "استقبال رمز التحقق وتسجيل الدخول السحابي " +
                "سيتم تفعيله في الخطوة التالية.",
                "O CORE - رابط العودة",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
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
                    // يتوقف المستمع عند إغلاق البرنامج.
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
            ownsMutex = false;

            if (applicationMutex != null)
            {
                if (ownsMutex)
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
