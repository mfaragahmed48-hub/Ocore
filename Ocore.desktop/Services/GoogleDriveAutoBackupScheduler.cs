using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Ocore.desktop.Data;

namespace Ocore.desktop.Services
{
    public sealed class GoogleDriveAutoBackupSettings
    {
        public bool Enabled { get; set; }
        public int IntervalMinutes { get; set; }
        public DateTime? LastSuccessfulBackupUtc { get; set; }
        public string PendingBackupPath { get; set; }
        public string LastRetentionWarning { get; set; }
    }

    public sealed class GoogleDriveAutoBackupScheduler : IDisposable
    {
        private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);
        private readonly SemaphoreSlim executionLock = new SemaphoreSlim(1, 1);
        private readonly Timer timer;
        private DateTime nextAttemptUtc = DateTime.MinValue;
        private bool disposed;

        public GoogleDriveAutoBackupScheduler()
        {
            timer = new Timer(OnTimer, null, Timeout.Infinite, Timeout.Infinite);
        }

        private static string SettingsFilePath
        {
            get
            {
                string folder = Path.Combine(
                    DatabaseManager.GetStorageRootPath(), "Settings");
                Directory.CreateDirectory(folder);
                return Path.Combine(folder, "GoogleDriveAutoBackup.settings");
            }
        }

        public static GoogleDriveAutoBackupSettings LoadSettings()
        {
            var settings = new GoogleDriveAutoBackupSettings
            {
                Enabled = true,
                IntervalMinutes = 60,
                LastSuccessfulBackupUtc = null,
                PendingBackupPath = null,
                LastRetentionWarning = null
            };

            try
            {
                if (!File.Exists(SettingsFilePath))
                    return settings;

                string[] values = File.ReadAllLines(SettingsFilePath);
                bool enabled;
                int interval;
                long ticks;

                if (values.Length > 0 &&
                    bool.TryParse(values[0], out enabled))
                    settings.Enabled = enabled;

                if (values.Length > 1 &&
                    int.TryParse(values[1], NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out interval) &&
                    interval >= 1 && interval <= 10080)
                    settings.IntervalMinutes = interval;

                if (values.Length > 2 &&
                    long.TryParse(values[2], NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out ticks) &&
                    ticks > 0 && ticks <= DateTime.MaxValue.Ticks)
                    settings.LastSuccessfulBackupUtc =
                        new DateTime(ticks, DateTimeKind.Utc);

                if (values.Length > 3 &&
                    !string.IsNullOrWhiteSpace(values[3]))
                    settings.PendingBackupPath = values[3];

                if (values.Length > 4 &&
                    !string.IsNullOrWhiteSpace(values[4]))
                    settings.LastRetentionWarning = values[4];
            }
            catch
            {
                // Use safe defaults if the local settings file is unreadable.
            }

            return settings;
        }

        public static void SaveSettings(
            bool enabled,
            int intervalMinutes)
        {
            if (intervalMinutes < 1 || intervalMinutes > 10080)
                throw new ArgumentOutOfRangeException(
                    "intervalMinutes",
                    "مدة النسخ يجب أن تكون من دقيقة واحدة إلى 7 أيام.");

            GoogleDriveAutoBackupSettings current = LoadSettings();
            WriteSettings(new GoogleDriveAutoBackupSettings
            {
                Enabled = enabled,
                IntervalMinutes = intervalMinutes,
                LastSuccessfulBackupUtc = current.LastSuccessfulBackupUtc,
                PendingBackupPath = current.PendingBackupPath,
                LastRetentionWarning = current.LastRetentionWarning
            });
        }

        private static void SavePendingBackupPath(string backupPath)
        {
            GoogleDriveAutoBackupSettings current = LoadSettings();
            current.PendingBackupPath = backupPath;
            WriteSettings(current);
        }

        private static void CompleteBackup(string retentionWarning)
        {
            GoogleDriveAutoBackupSettings current = LoadSettings();
            current.LastSuccessfulBackupUtc = DateTime.UtcNow;
            current.PendingBackupPath = null;
            current.LastRetentionWarning =
                string.IsNullOrWhiteSpace(retentionWarning)
                    ? null
                    : retentionWarning.Replace("\r", " ").Replace("\n", " ");
            WriteSettings(current);
        }

        private static void WriteSettings(
            GoogleDriveAutoBackupSettings settings)
        {
            string path = SettingsFilePath;
            string temporaryPath = path + ".tmp";

            string[] values =
            {
                settings.Enabled.ToString(CultureInfo.InvariantCulture),
                settings.IntervalMinutes.ToString(CultureInfo.InvariantCulture),
                settings.LastSuccessfulBackupUtc.HasValue
                    ? settings.LastSuccessfulBackupUtc.Value.Ticks.ToString(
                        CultureInfo.InvariantCulture)
                    : "0",
                settings.PendingBackupPath ?? string.Empty,
                settings.LastRetentionWarning ?? string.Empty
            };

            File.WriteAllLines(temporaryPath, values);

            if (File.Exists(path))
                File.Replace(temporaryPath, path, null);
            else
                File.Move(temporaryPath, path);
        }

        public void Start()
        {
            if (disposed)
                throw new ObjectDisposedException(
                    "GoogleDriveAutoBackupScheduler");

            timer.Change(TimeSpan.Zero, TimeSpan.FromMinutes(1));
        }

        private void OnTimer(object state)
        {
            if (disposed)
                return;

            Task.Run(() => RunIfDueAsync());
        }

        private async Task RunIfDueAsync()
        {
            if (!await executionLock.WaitAsync(0).ConfigureAwait(false))
                return;

            try
            {
                GoogleDriveAutoBackupSettings settings = LoadSettings();

                if (!settings.Enabled ||
                    DateTime.UtcNow < nextAttemptUtc)
                    return;

                DateTime now = DateTime.UtcNow;
                if (settings.LastSuccessfulBackupUtc.HasValue &&
                    now - settings.LastSuccessfulBackupUtc.Value <
                    TimeSpan.FromMinutes(settings.IntervalMinutes))
                    return;

                string localBackupPath = settings.PendingBackupPath;

                // أعد استخدام نفس اللقطة عند إعادة المحاولة؛ لا تنشئ ملفًا
                // جديدًا إذا كان رفع المحاولة السابقة قد اكتمل دون وصول التأكيد.
                if (string.IsNullOrWhiteSpace(localBackupPath) ||
                    !File.Exists(localBackupPath))
                {
                    string backupFolder =
                        BackupLocationSettingsService.GetBackupFolder();
                    Directory.CreateDirectory(backupFolder);

                    string fileName =
                        "OCORE_Daily_Auto_" +
                        DateTime.Now.ToString(
                            "yyyyMMdd_HHmmss_fff",
                            CultureInfo.InvariantCulture) + ".db";

                    localBackupPath = Path.Combine(backupFolder, fileName);

                    var databaseBackupService = new DatabaseBackupService();
                    string exportResult =
                        databaseBackupService.ExportDatabase(localBackupPath);

                    if (string.IsNullOrWhiteSpace(exportResult) ||
                        !exportResult.StartsWith(
                            "تم تصدير",
                            StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(
                            string.IsNullOrWhiteSpace(exportResult)
                                ? "تعذر إنشاء النسخة المحلية التلقائية."
                                : exportResult);
                    }

                    SavePendingBackupPath(localBackupPath);
                }

                // أنشئ واحفظ اللقطة المحلية في موعدها حتى عند غياب الاتصال.
                // اتركها معلقة ثم ارفع نفس الملف عند عودة Google Drive.
                if (!new GoogleDriveOAuthService().IsConnected)
                    return;

                GoogleDriveBackupUploadResult uploadResult =
                    await new GoogleDriveBackupService().UploadBackupAsync(
                        localBackupPath,
                        CancellationToken.None).ConfigureAwait(false);

                string retentionWarning =
                    uploadResult.RetentionCompleted
                        ? null
                        : uploadResult.RetentionWarning ??
                          "تم رفع النسخة، لكن لم يتم تأكيد اكتمال سياسة الاحتفاظ بآخر 3 نسخ.";

                // نجاح الرفع مستقل عن نجاح تنظيف النسخ القديمة.
                // نحفظ وقت النجاح ونزيل اللقطة المعلقة حتى لو فشل التنظيف.
                CompleteBackup(retentionWarning);
                nextAttemptUtc = DateTime.MinValue;
            }
            catch (Exception)
            {
                // A failed attempt never updates the last-success timestamp
                // and never deletes older Drive backups. Retry after five minutes.
                nextAttemptUtc = DateTime.UtcNow.Add(RetryDelay);
            }
            finally
            {
                executionLock.Release();
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            timer.Dispose();
        }
    }
}