
using Microsoft.Win32;
using Ocore.desktop.Data;
using Ocore.desktop.Models;
using Ocore.desktop.Services;
using System;
using System.Data.SQLite;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace Ocore.desktop.Views
{
    public partial class SettingsWindow : Window
    {
        private readonly int currentUserId;
        private readonly PharmacySettingsService settingsService;
        private readonly DatabaseManager databaseManager;
        private SupabaseAuthService cloudAuthService;
        private CloudPharmacyService cloudPharmacyService;
        private readonly SupabaseProjectSettingsService cloudProjectSettingsService;

        private string selectedLogoPath = "";
        private bool cloudOperationInProgress;

        public SettingsWindow(int userId)
        {
            InitializeComponent();

            currentUserId = userId;

            settingsService = new PharmacySettingsService();
            databaseManager = new DatabaseManager();

            cloudProjectSettingsService =
                new SupabaseProjectSettingsService();

            LoadSettings();
            ConfigureDatabaseLocationSection();
            ConfigureClearButton();
            ConfigureDrugCatalogImportButton();
            ConfigureCloudAccountSection();
            SelectBackupFolderButton.Click += SelectBackupFolderButton_Click;
            ConfigureAutoBackupSettings();
        }

        // التحقق من أن المستخدم مدير النظام وحسابه نشط
        private bool IsCurrentUserManager()
        {
            try
            {
                string sql = @"
SELECT Role, IsActive
FROM Users
WHERE Id = @UserId
LIMIT 1;";

                using (var connection = databaseManager.GetConnection())
                {
                    connection.Open();

                    using (var command = new SQLiteCommand(sql, connection))
                    {
                        command.Parameters.AddWithValue(
                            "@UserId", currentUserId);

                        using (var reader = command.ExecuteReader())
                        {
                            if (!reader.Read())
                                return false;

                            string role = reader["Role"].ToString();

                            bool isActive =
                                Convert.ToInt32(reader["IsActive"]) == 1;

                            return isActive &&
                                   string.Equals(
                                       role,
                                       "Manager",
                                       StringComparison.OrdinalIgnoreCase);
                        }
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        // قسم الحساب السحابي بالكامل متاح لمدير النظام فقط.
        private void ConfigureCloudAccountSection()
        {
            bool isManager = IsCurrentUserManager();

            CloudAccountSection.Visibility =
                isManager ? Visibility.Visible : Visibility.Collapsed;

            if (!isManager)
                return;

            InitializeCloudServices();
            LoadCloudAccountStatus();
        }

        // تحميل إعدادات مشروع Supabase الخاصة بهذا المستخدم.
        private void InitializeCloudServices()
        {
            cloudAuthService = null;
            cloudPharmacyService = null;

            try
            {
                SupabaseProjectSettings projectSettings =
                    cloudProjectSettingsService.Load();

                if (projectSettings == null)
                    return;

                cloudAuthService = new SupabaseAuthService(
                    projectSettings.ProjectUrl,
                    projectSettings.PublishableKey);

                cloudPharmacyService = new CloudPharmacyService(
                    projectSettings.ProjectUrl,
                    projectSettings.PublishableKey,
                    cloudAuthService,
                    settingsService);
            }
            catch (Exception ex)
            {
                CloudAccountStatusText.Text =
                    "تعذر تحميل إعدادات مشروع Supabase: " + ex.Message;
            }
        }

        // فتح نافذة إعداد مشروع Supabase ثم إعادة تحميل الإعدادات.
        private void CloudProjectSetupButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (!IsCurrentUserManager())
            {
                MessageBox.Show(
                    "إعداد مشروع Supabase متاح لمدير النظام فقط.",
                    "صلاحيات غير كافية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var setupWindow = new CloudProjectSetupWindow
            {
                Owner = this
            };

            setupWindow.ShowDialog();

            InitializeCloudServices();
            LoadCloudAccountStatus();
        }

        // تغيير مكان قاعدة البيانات متاح لمدير النظام فقط.
        private void ConfigureDatabaseLocationSection()
        {
            bool isManager = IsCurrentUserManager();

            DatabaseLocationSection.Visibility =
                isManager ? Visibility.Visible : Visibility.Collapsed;

            if (isManager)
                LoadDatabaseLocation();
        }

        private void LoadDatabaseLocation()
        {
            try
            {
                DatabasePathText.Text =
                    DatabaseLocationSettingsService.GetDatabasePath();
            }
            catch (Exception ex)
            {
                DatabasePathText.Text =
                    "تعذر قراءة مكان قاعدة البيانات: " + ex.Message;
            }
        }

        private void ChangeDatabaseLocationButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (!IsCurrentUserManager())
            {
                MessageBox.Show(
                    "تغيير مكان قاعدة البيانات متاح لمدير النظام فقط.",
                    "صلاحيات غير كافية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                DatabaseLocationSection.Visibility = Visibility.Collapsed;
                return;
            }

            string currentPath;

            try
            {
                currentPath = DatabaseLocationSettingsService.GetDatabasePath();
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "قراءة مكان قاعدة البيانات",
                    ex);
                return;
            }

            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description =
                    "اختر المجلد الجديد الذي تريد حفظ قاعدة بيانات O CORE داخله.";

                dialog.ShowNewFolderButton = true;

                string currentFolder = Path.GetDirectoryName(currentPath);

                if (Directory.Exists(currentFolder))
                    dialog.SelectedPath = currentFolder;

                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK ||
                    string.IsNullOrWhiteSpace(dialog.SelectedPath))
                {
                    return;
                }

                string selectedFolder =
                    Path.GetFullPath(dialog.SelectedPath);

                string expectedPath = Path.Combine(
                    selectedFolder,
                    "OCORE.db");

                if (string.Equals(
                    Path.GetFullPath(currentPath),
                    Path.GetFullPath(expectedPath),
                    StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(
                        "قاعدة البيانات موجودة بالفعل في هذا المجلد.",
                        "مكان قاعدة البيانات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                if (File.Exists(expectedPath))
                {
                    MessageBox.Show(
                        "يوجد بالفعل ملف OCORE.db في المجلد المختار.\n\n" +
                        "اختر مجلدًا آخر حتى لا يتم استبدال أي بيانات موجودة.",
                        "المجلد يحتوي على قاعدة بيانات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                MessageBoxResult confirmation =
                    MessageBox.Show(
                        "سيتم نسخ قاعدة البيانات الحالية بكل بيانات الصيدلية إلى:\n\n" +
                        expectedPath + "\n\n" +
                        "سيتم التحقق من سلامة النسخة قبل اعتماد المكان الجديد.\n" +
                        "سيظل الملف الأصلي في مكانه كنسخة أمان ولن يتم حذفه.\n\n" +
                        "بعد نجاح العملية سيُغلق البرنامج، ويجب فتحه مرة أخرى.\n\n" +
                        "هل تريد المتابعة؟",
                        "تأكيد تغيير مكان قاعدة البيانات",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question,
                        MessageBoxResult.No);

                if (confirmation != MessageBoxResult.Yes)
                    return;

                ChangeDatabaseLocationButton.IsEnabled = false;

                try
                {
                    string newPath =
                        DatabaseLocationSettingsService.ChangeDatabaseLocation(
                            selectedFolder);

                    MessageBox.Show(
                        "تم نسخ قاعدة البيانات والتحقق من سلامتها واعتماد المكان الجديد بنجاح.\n\n" +
                        "المكان الجديد:\n" + newPath + "\n\n" +
                        "سيتم إغلاق البرنامج الآن. افتحه مرة أخرى للمتابعة.\n" +
                        "النسخة الأصلية ما زالت محفوظة في مكانها القديم.",
                        "تم تغيير مكان قاعدة البيانات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);

                    Application.Current.Shutdown();
                }
                catch (Exception ex)
                {
                    ChangeDatabaseLocationButton.IsEnabled = true;

                    Ocore.desktop.ErrorDialog.Show(
                        "تغيير مكان قاعدة البيانات",
                        ex);
                }
            }
        }

        // إظهار زر التنظيف للمدير فقط
        private void ConfigureClearButton()
        {
            ClearTestDataButton.Visibility =
                IsCurrentUserManager()
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }

        // إظهار زر استيراد دليل الأدوية للمدير فقط
        private void ConfigureDrugCatalogImportButton()
        {
            ImportDrugCatalogButton.Visibility =
                IsCurrentUserManager()
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }

        private void LoadSettings()
        {
            try
            {
                PharmacySettings settings =
                    settingsService.GetSettings(currentUserId);

                if (settings == null)
                    return;

                PharmacyNameTextBox.Text =
                    settings.PharmacyName;

                AddressTextBox.Text =
                    settings.Address;

                PhoneTextBox.Text =
                    settings.Phone;

                ManagerNameTextBox.Text =
                    settings.ManagerName;

                DefaultDeliveryFeeTextBox.Text =
                    settings.DefaultDeliveryFee.ToString(
                        "0.##",
                        System.Globalization.CultureInfo.CurrentCulture);

                selectedLogoPath =
                    settings.LogoPath ?? "";

                LoadLogoPreview();
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "تحميل إعدادات الصيدلية",
                    ex);
            }
        }

        // اختيار صورة الشعار
        private void ChooseLogoButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            try
            {
                OpenFileDialog dialog = new OpenFileDialog
                {
                    Title = "اختيار شعار الصيدلية",
                    Filter =
                        "ملفات الصور|*.png;*.jpg;*.jpeg;*.bmp|" +
                        "PNG|*.png|" +
                        "JPEG|*.jpg;*.jpeg|" +
                        "Bitmap|*.bmp",

                    CheckFileExists = true,
                    Multiselect = false
                };

                if (dialog.ShowDialog() == true)
                {
                    selectedLogoPath = dialog.FileName;
                    LoadLogoPreview();
                }
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "اختيار شعار الصيدلية",
                    ex);
            }
        }

        // عرض معاينة الشعار
        private void LoadLogoPreview()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(selectedLogoPath) ||
                    !File.Exists(selectedLogoPath))
                {
                    LogoPreviewImage.Source = null;
                    LogoPathText.Text = "لم يتم اختيار شعار بعد";
                    return;
                }

                BitmapImage bitmap = new BitmapImage();

                bitmap.BeginInit();

                bitmap.UriSource = new Uri(
                    selectedLogoPath,
                    UriKind.Absolute);

                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 300;

                bitmap.EndInit();
                bitmap.Freeze();

                LogoPreviewImage.Source = bitmap;
                LogoPathText.Text = selectedLogoPath;
            }
            catch (Exception ex)
            {
                LogoPreviewImage.Source = null;
                LogoPathText.Text = "تعذر عرض صورة الشعار";

                MessageBox.Show(
                    "تعذر تحميل صورة الشعار:\n" + ex.Message,
                    "O CORE",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }


        private void SelectBackupFolderButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (!IsCurrentUserManager())
                return;

            try
            {
                string currentFolder =
                    BackupLocationSettingsService.GetBackupFolder();

                using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dialog.Description =
                        "اختر المجلد الذي تريد حفظ النسخ الاحتياطية اليومية داخله.";
                    dialog.ShowNewFolderButton = true;

                    if (!string.IsNullOrWhiteSpace(currentFolder) &&
                        Directory.Exists(currentFolder))
                        dialog.SelectedPath = currentFolder;

                    if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                        return;

                    BackupLocationSettingsService.SaveBackupFolder(
                        dialog.SelectedPath);

                    BackupFolderPathTextBox.Text =
                        BackupLocationSettingsService.GetBackupFolder();

                    AutoBackupStatusText.Text =
                        "تم حفظ مجلد النسخ اليومية: " +
                        BackupFolderPathTextBox.Text;
                    AutoBackupStatusText.Foreground =
                        System.Windows.Media.Brushes.DarkGreen;
                }
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "اختيار مجلد النسخ الاحتياطية اليومية",
                    ex);
            }
        }

        private void ConfigureAutoBackupSettings()
        {
            bool isManager = IsCurrentUserManager();
            GoogleDriveAutoBackupSection.Visibility =
                isManager ? Visibility.Visible : Visibility.Collapsed;

            if (!isManager)
                return;

            GoogleDriveAutoBackupSettings settings =
                GoogleDriveAutoBackupScheduler.LoadSettings();

            AutoBackupEnabledCheckBox.IsChecked = settings.Enabled;
            AutoBackupRetentionCountTextBox.Text =
                settings.RetentionCount.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
            BackupFolderPathTextBox.Text =
                BackupLocationSettingsService.GetBackupFolder();

            string lastBackupText =
                settings.LastSavedToDriveFolderUtc.HasValue
                    ? "آخر نسخة احتياطية تلقائية: " +
                      settings.LastSavedToDriveFolderUtc.Value.ToLocalTime()
                          .ToString("yyyy/MM/dd hh:mm tt",
                              System.Globalization.CultureInfo.CurrentCulture)
                    : "لم يتم تسجيل نسخة احتياطية تلقائية حتى الآن.";

            AutoBackupStatusText.Text = lastBackupText;

            if (!string.IsNullOrWhiteSpace(settings.LastSyncNote))
                AutoBackupStatusText.Text += "\n" + settings.LastSyncNote;

            AutoBackupStatusText.Foreground =
                System.Windows.Media.Brushes.DarkSlateGray;

            if (settings.IntervalMinutes >= 1440 &&
                settings.IntervalMinutes % 1440 == 0)
            {
                AutoBackupIntervalTextBox.Text =
                    (settings.IntervalMinutes / 1440).ToString();
                AutoBackupIntervalUnitComboBox.SelectedIndex = 2;
            }
            else if (settings.IntervalMinutes >= 60 &&
                     settings.IntervalMinutes % 60 == 0)
            {
                AutoBackupIntervalTextBox.Text =
                    (settings.IntervalMinutes / 60).ToString();
                AutoBackupIntervalUnitComboBox.SelectedIndex = 1;
            }
            else
            {
                AutoBackupIntervalTextBox.Text =
                    settings.IntervalMinutes.ToString();
                AutoBackupIntervalUnitComboBox.SelectedIndex = 0;
            }
        }

        private void SaveAutoBackupSettings()
        {
            if (!IsCurrentUserManager())
                return;

            int value;
            if (!int.TryParse(
                AutoBackupIntervalTextBox.Text,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.CurrentCulture,
                out value) || value <= 0)
            {
                throw new InvalidOperationException(
                    "أدخل مدة صحيحة للنسخ الاحتياطي التلقائي.");
            }

            var selectedUnit =
                AutoBackupIntervalUnitComboBox.SelectedItem as ComboBoxItem;

            int multiplier = selectedUnit == null
                ? 1
                : Convert.ToInt32(selectedUnit.Tag);

            int intervalMinutes = checked(value * multiplier);

            if (intervalMinutes < 1 || intervalMinutes > 10080)
            {
                throw new InvalidOperationException(
                    "مدة النسخ يجب أن تكون من دقيقة واحدة إلى 7 أيام.");
            }

            if (intervalMinutes < 1 || intervalMinutes > 525600)
            {
                throw new InvalidOperationException(
                    "مدة النسخ يجب أن تكون من دقيقة واحدة إلى 365 يومًا.");
            }

            int retentionCount;
            if (!int.TryParse(
                AutoBackupRetentionCountTextBox.Text,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out retentionCount) ||
                retentionCount < 1 ||
                retentionCount > 100)
            {
                throw new InvalidOperationException(
                    "عدد النسخ المحتفظ بها يجب أن يكون من 1 إلى 100.");
            }

            BackupLocationSettingsService.SaveBackupFolder(
                BackupFolderPathTextBox.Text);

            GoogleDriveAutoBackupScheduler.SaveSettings(
                AutoBackupEnabledCheckBox.IsChecked == true,
                intervalMinutes,
                retentionCount);
        }

        private void SaveSettingsButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            try
            {
                PharmacySettings settings =
                    settingsService.GetSettings(currentUserId);

                if (settings == null)
                    settings = new PharmacySettings();

                settings.PharmacyName =
                    PharmacyNameTextBox.Text;

                settings.Address =
                    AddressTextBox.Text;

                settings.Phone =
                    PhoneTextBox.Text;

                settings.ManagerName =
                    ManagerNameTextBox.Text;

                double defaultDeliveryFee;

                if (!double.TryParse(
                    DefaultDeliveryFeeTextBox.Text,
                    System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.CurrentCulture,
                    out defaultDeliveryFee) ||
                    double.IsNaN(defaultDeliveryFee) ||
                    double.IsInfinity(defaultDeliveryFee) ||
                    defaultDeliveryFee < 0)
                {
                    MessageBox.Show(
                        "أدخل رسوم توصيل صحيحة (صفر أو أكثر).",
                        "إعدادات التوصيل",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    DefaultDeliveryFeeTextBox.Focus();
                    return;
                }

                settings.DefaultDeliveryFee = defaultDeliveryFee;

                settings.LogoPath =
                    selectedLogoPath;

                settingsService.SaveSettings(
                    currentUserId,
                    settings);

                SaveAutoBackupSettings();

                MessageBox.Show(
                    "تم حفظ إعدادات الصيدلية والشعار بنجاح.",
                    "O CORE",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(
                    ex.Message,
                    "صلاحيات غير كافية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "حفظ إعدادات الصيدلية",
                    ex);
            }
        }

        // استيراد دليل الأدوية من ملف CSV
        private void ImportDrugCatalogButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            try
            {
                if (!IsCurrentUserManager())
                {
                    MessageBox.Show(
                        "استيراد دليل الأدوية متاح لمدير النظام فقط.",
                        "صلاحيات غير كافية",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    ImportDrugCatalogButton.Visibility =
                        Visibility.Collapsed;

                    return;
                }

                OpenFileDialog dialog = new OpenFileDialog
                {
                    Title = "اختيار ملف دليل الأدوية",
                    Filter = "ملفات CSV (*.csv)|*.csv",
                    CheckFileExists = true,
                    Multiselect = false
                };

                if (dialog.ShowDialog() != true)
                    return;

                MessageBoxResult confirmation =
                    MessageBox.Show(
                        "سيتم استيراد بيانات الأدوية من الملف المحدد إلى دليل الأدوية.\n\n" +
                        "لن تتم إضافة هذه الأدوية إلى المخزون أو إنشاء أصناف قابلة للبيع تلقائيًا.\n\n" +
                        "هل تريد بدء الاستيراد؟",
                        "تأكيد استيراد دليل الأدوية",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question,
                        MessageBoxResult.No);

                if (confirmation != MessageBoxResult.Yes)
                    return;

                ImportDrugCatalogButton.IsEnabled = false;

                DrugCatalogImportStatusText.Text =
                    "جارٍ قراءة الملف واستيراد بيانات الأدوية...";

                DrugCatalogImportStatusText.Foreground =
                    System.Windows.Media.Brushes.DarkBlue;

                DrugCatalogImportStatusText.UpdateLayout();

                DrugCatalogImportService importService =
                    new DrugCatalogImportService();

                DrugCatalogImportService.ImportResult result =
                    importService.ImportCsv(dialog.FileName);

                DrugCatalogImportStatusText.Text =
                    "اكتمل الاستيراد.\n" +
                    "إجمالي السجلات المقروءة: " + result.Total + "\n" +
                    "السجلات المستوردة: " + result.Imported + "\n" +
                    "السجلات المتخطاة أو المكررة: " + result.Skipped;

                DrugCatalogImportStatusText.Foreground =
                    System.Windows.Media.Brushes.DarkGreen;

                MessageBox.Show(
                    "تم الانتهاء من استيراد دليل الأدوية.\n\n" +
                    "إجمالي السجلات: " + result.Total + "\n" +
                    "تم استيراد: " + result.Imported + "\n" +
                    "تم تخطي: " + result.Skipped,
                    "نتيجة استيراد دليل الأدوية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                DrugCatalogImportStatusText.Text =
                    "فشل استيراد دليل الأدوية: " + ex.Message;

                DrugCatalogImportStatusText.Foreground =
                    System.Windows.Media.Brushes.DarkRed;

                Ocore.desktop.ErrorDialog.Show(
                    "استيراد دليل الأدوية",
                    ex);
            }
            finally
            {
                ImportDrugCatalogButton.IsEnabled = true;
            }
        }

        // تحميل حالة الحساب السحابي
        private void LoadCloudAccountStatus()
        {
            if (cloudAuthService == null)
            {
                CloudAccountStatusText.Text =
                    "لم يتم إعداد مشروع Supabase لهذا المستخدم بعد. اضغط «إعداد مشروع Supabase» لإدخال رابط مشروعك والمفتاح العام. يمكنك استخدام الصيدلية محليًا دون إعداد السحابة.";

                CloudSignUpButton.IsEnabled = false;
                CloudSignInButton.IsEnabled = false;
                CloudSignOutButton.IsEnabled = false;

                CloudLinkPharmacyButton.Visibility =
                    Visibility.Collapsed;

                CloudLinkPharmacyButton.IsEnabled = false;
                return;
            }

            CloudSignUpButton.IsEnabled = !cloudOperationInProgress;
            CloudSignInButton.IsEnabled = !cloudOperationInProgress;
            CloudSignOutButton.IsEnabled = !cloudOperationInProgress;

            SupabaseOwnerSession session =
                cloudAuthService.LoadSession();

            if (session == null)
            {
                CloudAccountStatusText.Text =
                    "لا يوجد حساب سحابي مسجل على هذا الجهاز.";

                CloudSignUpButton.Visibility = Visibility.Visible;
                CloudSignInButton.Visibility = Visibility.Visible;
                CloudSignOutButton.Visibility = Visibility.Collapsed;

                CloudLinkPharmacyButton.Visibility =
                    Visibility.Collapsed;

                CloudLinkPharmacyButton.IsEnabled = false;
            }
            else
            {
                CloudAccountStatusText.Text =
                    "الحساب السحابي متصل.\n" +
                    "البريد الإلكتروني: " +
                    (session.email ?? "غير متاح");

                CloudSignUpButton.Visibility = Visibility.Collapsed;
                CloudSignInButton.Visibility = Visibility.Collapsed;
                CloudSignOutButton.Visibility = Visibility.Visible;

                CloudLinkPharmacyButton.Visibility =
                    IsCurrentUserManager()
                        ? Visibility.Visible
                        : Visibility.Collapsed;

                CloudLinkPharmacyButton.IsEnabled =
                    IsCurrentUserManager() &&
                    !cloudOperationInProgress &&
                    cloudPharmacyService != null;

                if (!string.IsNullOrWhiteSpace(session.email))
                    CloudEmailTextBox.Text = session.email;
            }
        }

        // التحقق من صلاحية المدير قبل عمليات الحساب السحابي
        private bool CanManageCloudAccount()
        {
            if (!IsCurrentUserManager())
            {
                MessageBox.Show(
                    "إدارة الحساب السحابي متاحة لمدير النظام فقط.",
                    "صلاحيات غير كافية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return false;
            }

            if (cloudAuthService == null)
            {
                MessageBox.Show(
                    "لم يتم إعداد مشروع Supabase. اضغط زر «إعداد مشروع Supabase» أولًا.",
                    "إعدادات الحساب السحابي",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return false;
            }

            return true;
        }

        // منع تنفيذ أكثر من عملية سحابية في نفس الوقت
        private void SetCloudOperationState(bool isBusy)
        {
            cloudOperationInProgress = isBusy;

            CloudEmailTextBox.IsEnabled = !isBusy;
            CloudPasswordBox.IsEnabled = !isBusy;

            CloudSignUpButton.IsEnabled = !isBusy;
            CloudSignInButton.IsEnabled = !isBusy;
            CloudSignOutButton.IsEnabled = !isBusy;

            CloudLinkPharmacyButton.IsEnabled =
                !isBusy &&
                cloudPharmacyService != null &&
                IsCurrentUserManager() &&
                cloudAuthService != null &&
                cloudAuthService.LoadSession() != null;

            if (isBusy)
            {
                CloudAccountMessageText.Text =
                    "جارٍ تنفيذ العملية، يرجى الانتظار...";

                CloudAccountMessageText.Foreground =
                    System.Windows.Media.Brushes.DarkBlue;
            }
        }

        // إنشاء حساب سحابي جديد
        private async void CloudSignUpButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (cloudOperationInProgress ||
                !CanManageCloudAccount())
                return;

            string email = CloudEmailTextBox.Text.Trim();
            string password = CloudPasswordBox.Password;

            if (string.IsNullOrWhiteSpace(email) ||
                string.IsNullOrWhiteSpace(password))
            {
                MessageBox.Show(
                    "أدخل البريد الإلكتروني وكلمة المرور.",
                    "بيانات الحساب",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            if (password.Length < 10)
            {
                MessageBox.Show(
                    "يجب أن تتكون كلمة المرور من 10 أحرف على الأقل.",
                    "كلمة المرور",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            try
            {
                SetCloudOperationState(true);

                await cloudAuthService.SignUpAsync(
                    email,
                    password);

                SupabaseOwnerSession session =
                    cloudAuthService.LoadSession();

                if (session != null)
                {
                    CloudAccountMessageText.Text =
                        "تم إنشاء الحساب السحابي وتسجيل الدخول بنجاح.";

                    CloudAccountMessageText.Foreground =
                        System.Windows.Media.Brushes.DarkGreen;

                    LoadCloudAccountStatus();
                }
                else
                {
                    CloudAccountMessageText.Text =
                        "تم إرسال رسالة تأكيد إلى بريدك الإلكتروني.\n" +
                        "افتح الرسالة واضغط رابط التأكيد لإكمال التسجيل وربط الحساب بالبرنامج.";

                    CloudAccountMessageText.Foreground =
                        System.Windows.Media.Brushes.DarkBlue;
                }
            }
            catch (Exception ex)
            {
                CloudAccountMessageText.Text =
                    "تعذر إنشاء الحساب: " + ex.Message;

                CloudAccountMessageText.Foreground =
                    System.Windows.Media.Brushes.DarkRed;
            }
            finally
            {
                SetCloudOperationState(false);
            }
        }

        // تسجيل الدخول إلى الحساب السحابي
        private async void CloudSignInButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (cloudOperationInProgress ||
                !CanManageCloudAccount())
                return;

            string email = CloudEmailTextBox.Text.Trim();
            string password = CloudPasswordBox.Password;

            if (string.IsNullOrWhiteSpace(email) ||
                string.IsNullOrWhiteSpace(password))
            {
                MessageBox.Show(
                    "أدخل البريد الإلكتروني وكلمة المرور.",
                    "بيانات الحساب",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            try
            {
                SetCloudOperationState(true);

                await cloudAuthService.SignInAsync(
                    email,
                    password);

                LoadCloudAccountStatus();

                CloudAccountMessageText.Text =
                    "تم تسجيل الدخول إلى الحساب السحابي بنجاح.";

                CloudAccountMessageText.Foreground =
                    System.Windows.Media.Brushes.DarkGreen;

                CloudPasswordBox.Clear();
            }
            catch (Exception ex)
            {
                CloudAccountMessageText.Text =
                    "تعذر تسجيل الدخول: " + ex.Message;

                CloudAccountMessageText.Foreground =
                    System.Windows.Media.Brushes.DarkRed;
            }
            finally
            {
                SetCloudOperationState(false);
            }
        }

        // تسجيل الخروج من الحساب السحابي
        private async void CloudSignOutButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (cloudOperationInProgress ||
                !CanManageCloudAccount())
                return;

            MessageBoxResult confirmation =
                MessageBox.Show(
                    "هل تريد تسجيل الخروج من الحساب السحابي على هذا الجهاز؟\n\n" +
                    "لن يتم حذف بيانات الصيدلية المحلية.",
                    "تأكيد تسجيل الخروج",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.No);

            if (confirmation != MessageBoxResult.Yes)
                return;

            try
            {
                SetCloudOperationState(true);

                await cloudAuthService.SignOutAsync();

                LoadCloudAccountStatus();

                CloudPasswordBox.Clear();

                CloudAccountMessageText.Text =
                    "تم تسجيل الخروج من الحساب السحابي. بيانات الصيدلية المحلية لم تتأثر.";

                CloudAccountMessageText.Foreground =
                    System.Windows.Media.Brushes.DarkGreen;
            }
            catch (Exception ex)
            {
                CloudAccountMessageText.Text =
                    "تعذر إكمال تسجيل الخروج: " + ex.Message;

                CloudAccountMessageText.Foreground =
                    System.Windows.Media.Brushes.DarkRed;
            }
            finally
            {
                SetCloudOperationState(false);
            }
        }

        // ربط الصيدلية المحلية بالحساب السحابي
        private async void CloudLinkPharmacyButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            if (cloudOperationInProgress ||
                !CanManageCloudAccount())
                return;

            if (cloudPharmacyService == null)
            {
                MessageBox.Show(
                    "خدمة ربط الصيدلية غير مهيأة. راجع إعدادات Supabase.",
                    "ربط الصيدلية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            PharmacySettings settings =
                settingsService.GetSettings(currentUserId);

            string pharmacyName =
                (settings == null ? null : settings.PharmacyName);

            pharmacyName = (pharmacyName ?? string.Empty).Trim();

            if (pharmacyName.Length < 2 ||
                pharmacyName.Length > 160)
            {
                MessageBox.Show(
                    "احفظ اسم الصيدلية أولًا من إعدادات الصيدلية.\n" +
                    "يجب أن يكون الاسم بين حرفين و160 حرفًا.",
                    "اسم الصيدلية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            SupabaseOwnerSession session =
                cloudAuthService.LoadSession();

            if (session == null)
            {
                MessageBox.Show(
                    "سجّل الدخول إلى الحساب السحابي أولًا.",
                    "الحساب السحابي",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            MessageBoxResult confirmation =
                MessageBox.Show(
                    "سيتم ربط الصيدلية التالية بالحساب السحابي:\n\n" +
                    "اسم الصيدلية: " + pharmacyName + "\n" +
                    "البريد الإلكتروني: " +
                    (session.email ?? "غير متاح") +
                    "\n\n" +
                    "لن يتم رفع المخزون أو الفواتير أو بيانات العملاء.\n" +
                    "ستظل بيانات البرنامج المحلية كما هي.\n\n" +
                    "هل تريد المتابعة؟",
                    "تأكيد ربط الصيدلية",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.No);

            if (confirmation != MessageBoxResult.Yes)
                return;

            try
            {
                SetCloudOperationState(true);

                string result =
                    await cloudPharmacyService.LinkPharmacyAsync(
                        currentUserId);

                CloudAccountMessageText.Text = result;

                CloudAccountMessageText.Foreground =
                    System.Windows.Media.Brushes.DarkGreen;

                MessageBox.Show(
                    result,
                    "نتيجة ربط الصيدلية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                CloudAccountMessageText.Text =
                    "تعذر ربط الصيدلية: " + ex.Message;

                CloudAccountMessageText.Foreground =
                    System.Windows.Media.Brushes.DarkRed;

                Ocore.desktop.ErrorDialog.Show(
                    "ربط الصيدلية بالحساب السحابي",
                    ex);
            }
            finally
            {
                SetCloudOperationState(false);
                LoadCloudAccountStatus();
            }
        }

        // تنفيذ إعادة ضبط البيانات التجريبية
        private void ClearTestDataButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            try
            {
                if (!IsCurrentUserManager())
                {
                    MessageBox.Show(
                        "هذه العملية متاحة لمدير النظام فقط.",
                        "صلاحيات غير كافية",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    ClearTestDataButton.Visibility =
                        Visibility.Collapsed;

                    return;
                }

                MessageBoxResult firstConfirmation =
                    MessageBox.Show(
                        "تحذير: ستتم إعادة قاعدة بيانات البرنامج إلى حالة فارغة تمامًا.\n\n" +
                        "سيتم حذف:\n" +
                        "• جميع حسابات المستخدمين، بما فيها حساب المدير الحالي.\n" +
                        "• جميع الأصناف والباركود والتصنيفات.\n" +
                        "• جميع الموردين والعملاء.\n" +
                        "• جميع التشغيلات وكميات المخزون.\n" +
                        "• جميع فواتير البيع والشراء والمرتجعات.\n" +
                        "• جميع الحركات والسجلات التشغيلية وسجل العمليات.\n\n" +
                        "سيتم تصفير إعدادات الصيدلية العامة.\n\n" +
                        "سيتم الاحتفاظ بتعريفات الأدوار والصلاحيات وإعدادات الطباعة والطابعات كما هي.\n\n" +
                        "سيتم إنشاء نسخة احتياطية تلقائيًا قبل الحذف.\n\n" +
                        "بعد إعادة تشغيل البرنامج ستظهر شاشة إنشاء حساب مدير جديد.\n\n" +
                        "هل تريد المتابعة؟",
                        "تحذير - إعادة ضبط قاعدة البيانات بالكامل",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning,
                        MessageBoxResult.No);

                if (firstConfirmation != MessageBoxResult.Yes)
                    return;

                MessageBoxResult finalConfirmation =
                    MessageBox.Show(
                        "هذا هو التأكيد النهائي.\n\n" +
                        "سيتم حذف حسابك الحالي وجميع البيانات التشغيلية.\n" +
                        "لن يمكن التراجع عن الحذف من داخل البرنامج.\n\n" +
                        "تأكد من وجود النسخة الاحتياطية قبل المتابعة.\n\n" +
                        "هل أنت متأكد تمامًا من إعادة ضبط قاعدة البيانات؟",
                        "التأكيد النهائي لإعادة الضبط",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Stop,
                        MessageBoxResult.No);

                if (finalConfirmation != MessageBoxResult.Yes)
                    return;

                ClearTestDataButton.IsEnabled = false;

                string result = databaseManager.ClearTestData();

                bool succeeded =
                    !string.IsNullOrWhiteSpace(result) &&
                    result.StartsWith(
                        "تم تنظيف",
                        StringComparison.Ordinal);

                if (succeeded)
                {
                    MessageBox.Show(
                        result,
                        "O CORE - إعادة ضبط البيانات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else
                {
                    Ocore.desktop.ErrorDialog.Show(
                        "إعادة ضبط قاعدة البيانات",
                        result);
                }

                if (succeeded)
                {
                    MessageBox.Show(
                        "تمت إعادة ضبط قاعدة البيانات.\n\n" +
                        "تم الاحتفاظ بإعدادات الطباعة والطابعات وتعريفات الأدوار والصلاحيات.\n\n" +
                        "أغلق البرنامج وأعد تشغيله لإنشاء حساب المدير الجديد من شاشة التسجيل الأولى.",
                        "اكتملت إعادة ضبط البيانات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                Ocore.desktop.ErrorDialog.Show(
                    "إعادة ضبط قاعدة البيانات",
                    ex);
            }
            finally
            {
                ClearTestDataButton.IsEnabled = true;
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
