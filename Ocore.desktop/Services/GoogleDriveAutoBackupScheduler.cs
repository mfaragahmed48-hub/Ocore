using Ocore.desktop.Data;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Ocore.desktop.Services
{
    public sealed class GoogleDriveAutoBackupSettings
    {
        public bool Enabled { get; set; }
        public int IntervalMinutes { get; set; }
        public int RetentionCount { get; set; }
        public DateTime? LastSavedToDriveFolderUtc { get; set; }
        public string PendingBackupPath { get; set; }
        public string LastSyncNote { get; set; }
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
                IntervalMinutes = 1440,
                RetentionCount = 7,
                LastSavedToDriveFolderUtc = null,
                PendingBackupPath = null,
                LastSyncNote = null
            };

            try
            {
                if (!File.Exists(SettingsFilePath))
                    return settings;

                string[] values = File.ReadAllLines(SettingsFilePath);
                bool enabled;
                int interval;
                int retentionCount;
                long ticks;

                if (values.Length > 0 &&
                    bool.TryParse(values[0], out enabled))
                    settings.Enabled = enabled;

                if (values.Length > 1 &&
                    int.TryParse(values[1], NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out interval) &&
                    interval >= 1 && interval <= 525600)
                    settings.IntervalMinutes = interval == 60 ? 1440 : interval;

                if (values.Length > 2 &&
                    long.TryParse(values[2], NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out ticks) &&
                    ticks > 0 && ticks <= DateTime.MaxValue.Ticks)
                    settings.LastSavedToDriveFolderUtc =
                        new DateTime(ticks, DateTimeKind.Utc);

                if (values.Length > 3 &&
                    !string.IsNullOrWhiteSpace(values[3]))
                    settings.PendingBackupPath = values[3];

                if (values.Length > 4 &&
                    !string.IsNullOrWhiteSpace(values[4]))
                    settings.LastSyncNote = values[4];

                // Older settings files have no sixth line; retain the default of 7.
                if (values.Length > 5 &&
                    int.TryParse(values[5], NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out retentionCount) &&
                    retentionCount >= 1 && retentionCount <= 100)
                    settings.RetentionCount = retentionCount;
            }
            catch
            {
                // Use safe defaults if the local settings file is unreadable.
            }

            return settings;
        }

        public static void SaveSettings(
            bool enabled,
            int intervalMinutes,
            int retentionCount)
        {
            if (intervalMinutes < 1 || intervalMinutes > 525600)
                throw new ArgumentOutOfRangeException(
                    "intervalMinutes",
                    "مدة النسخ يجب أن تكون من دقيقة واحدة إلى 365 يومًا.");

            if (retentionCount < 1 || retentionCount > 100)
                throw new ArgumentOutOfRangeException(
                    "retentionCount",
                    "عدد النسخ المحلية يجب أن يكون من 1 إلى 100.");

            GoogleDriveAutoBackupSettings current = LoadSettings();
            WriteSettings(new GoogleDriveAutoBackupSettings
            {
                Enabled = enabled,
                IntervalMinutes = intervalMinutes,
                RetentionCount = retentionCount,
                LastSavedToDriveFolderUtc = current.LastSavedToDriveFolderUtc,
                PendingBackupPath = current.PendingBackupPath,
                LastSyncNote = current.LastSyncNote
            });
        }

        private static void SavePendingBackupPath(string backupPath)
        {
            GoogleDriveAutoBackupSettings current = LoadSettings();
            current.PendingBackupPath = backupPath;
            WriteSettings(current);
        }

        private static void CompleteBackup(string syncNote)
        {
            GoogleDriveAutoBackupSettings current = LoadSettings();
            current.LastSavedToDriveFolderUtc = DateTime.UtcNow;
            current.PendingBackupPath = null;
            current.LastSyncNote =
                string.IsNullOrWhiteSpace(syncNote)
                    ? null
                    : syncNote.Replace("\r", " ").Replace("\n", " ");
            WriteSettings(current);
        }

        private static void DeleteOldLocalBackups(
            string backupFolder,
            string newestBackupPath,
            int retentionCount)
        {
            if (string.IsNullOrWhiteSpace(backupFolder) ||
                !Directory.Exists(backupFolder))
                return;

            var oldBackups = Directory.GetFiles(
                    backupFolder,
                    "OCORE_Daily_Auto_*.db",
                    SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .Skip(retentionCount)
                .ToList();

            foreach (var oldBackup in oldBackups)
            {
                try
                {
                    oldBackup.Delete();
                }
                catch (Exception exception)
                {
                    throw new IOException(
                        "تم إنشاء النسخة المحلية الجديدة، لكن تعذر حذف النسخة المحلية الأقدم: " +
                        oldBackup.Name,
                        exception);
                }
            }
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
                settings.LastSavedToDriveFolderUtc.HasValue
                    ? settings.LastSavedToDriveFolderUtc.Value.Ticks.ToString(
                        CultureInfo.InvariantCulture)
                    : "0",
                settings.PendingBackupPath ?? string.Empty,
                settings.LastSyncNote ?? string.Empty,
                settings.RetentionCount.ToString(CultureInfo.InvariantCulture)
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
                if (settings.LastSavedToDriveFolderUtc.HasValue &&
                    now - settings.LastSavedToDriveFolderUtc.Value <
                    TimeSpan.FromMinutes(settings.IntervalMinutes))
                    return;

                string localBackupPath = settings.PendingBackupPath;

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

                // Keep the newest configured number of local automatic backups.
                // Cleanup runs only after the new backup has been created successfully.
                DeleteOldLocalBackups(
                    Path.GetDirectoryName(localBackupPath),
                    localBackupPath,
                    settings.RetentionCount);

                // النسخة المحلية اليومية مستقلة عن إعداد Google Drive.
                // إذا لم يتم إعداد Drive، نكمل دورة النسخ المحلية ولا نكرر نفس الملف.
                if (!GoogleDriveSyncFolderSettingsService.IsConfigured)
                {
                    CompleteBackup(
                        "تم حفظ النسخة الاحتياطية محليًا بنجاح. لم يتم إعداد Google Drive للمزامنة.");

                    nextAttemptUtc = DateTime.MinValue;
                    return;
                }

                await new GoogleDriveBackupService().UploadBackupAsync(
                    localBackupPath,
                    CancellationToken.None).ConfigureAwait(false);

                CompleteBackup(
                    "تم حفظ النسخة محليًا ونسخها إلى مجلد Drive المتزامن. تحقق من اكتمال الرفع السحابي من أيقونة Google Drive.");

                nextAttemptUtc = DateTime.MinValue;
            }
            catch (Exception)
            {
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