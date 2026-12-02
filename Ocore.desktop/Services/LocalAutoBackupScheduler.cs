using Ocore.desktop.Data;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Ocore.desktop.Services
{
    public sealed class LocalAutoBackupSettings
    {
        public bool Enabled { get; set; }
        public int IntervalMinutes { get; set; }
        public int RetentionCount { get; set; }
        public DateTime? LastBackupUtc { get; set; }
        public string PendingBackupPath { get; set; }
        public string LastBackupNote { get; set; }
    }

    public sealed class LocalAutoBackupScheduler : IDisposable
    {
        private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);
        private readonly SemaphoreSlim executionLock = new SemaphoreSlim(1, 1);
        private readonly Timer timer;
        private DateTime nextAttemptUtc = DateTime.MinValue;
        private bool disposed;

        public LocalAutoBackupScheduler()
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
                return Path.Combine(folder, "LocalAutoBackup.settings");
            }
        }

        private static string LegacySettingsFilePath
        {
            get
            {
                return Path.Combine(
                    DatabaseManager.GetStorageRootPath(),
                    "Settings",
                    "GoogleDriveAutoBackup.settings");
            }
        }

        public static LocalAutoBackupSettings LoadSettings()
        {
            var settings = new LocalAutoBackupSettings
            {
                Enabled = true,
                IntervalMinutes = 1440,
                RetentionCount = 7,
                LastBackupUtc = null,
                PendingBackupPath = null,
                LastBackupNote = null
            };

            try
            {
                if (!File.Exists(SettingsFilePath))
                {
                    LoadLegacySettings(settings);
                    WriteSettings(settings);
                    return settings;
                }

                ReadSettingsFile(SettingsFilePath, settings);
            }
            catch
            {
                // Keep safe defaults if the settings file is unreadable.
            }

            return settings;
        }

        private static void LoadLegacySettings(LocalAutoBackupSettings settings)
        {
            if (!File.Exists(LegacySettingsFilePath))
                return;

            try
            {
                string[] values = File.ReadAllLines(LegacySettingsFilePath);
                bool enabled;
                int interval;
                int retention;
                long ticks;

                if (values.Length > 0 &&
                    bool.TryParse(values[0], out enabled))
                    settings.Enabled = enabled;

                if (values.Length > 1 &&
                    int.TryParse(values[1], NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out interval) &&
                    interval >= 1 && interval <= 525600)
                    settings.IntervalMinutes = interval;

                if (values.Length > 2 &&
                    long.TryParse(values[2], NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out ticks) &&
                    ticks > 0 && ticks <= DateTime.MaxValue.Ticks)
                    settings.LastBackupUtc = new DateTime(ticks, DateTimeKind.Utc);

                if (values.Length > 3 && !string.IsNullOrWhiteSpace(values[3]) &&
                    File.Exists(values[3]))
                    settings.PendingBackupPath = values[3];

                if (values.Length > 4 && !string.IsNullOrWhiteSpace(values[4]))
                    settings.LastBackupNote = values[4];

                if (values.Length > 5 &&
                    int.TryParse(values[5], NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out retention) &&
                    retention >= 1 && retention <= 100)
                    settings.RetentionCount = retention;
            }
            catch
            {
                // A damaged legacy file must not prevent the application from starting.
            }
        }

        private static void ReadSettingsFile(
            string path,
            LocalAutoBackupSettings settings)
        {
            string[] values = File.ReadAllLines(path);
            bool enabled;
            int interval;
            int retention;
            long ticks;

            if (values.Length > 0 &&
                bool.TryParse(values[0], out enabled))
                settings.Enabled = enabled;

            if (values.Length > 1 &&
                int.TryParse(values[1], NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out interval) &&
                interval >= 1 && interval <= 525600)
                settings.IntervalMinutes = interval;

            if (values.Length > 2 &&
                long.TryParse(values[2], NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out ticks) &&
                ticks > 0 && ticks <= DateTime.MaxValue.Ticks)
                settings.LastBackupUtc = new DateTime(ticks, DateTimeKind.Utc);

            if (values.Length > 3 && !string.IsNullOrWhiteSpace(values[3]))
                settings.PendingBackupPath = values[3];

            if (values.Length > 4 && !string.IsNullOrWhiteSpace(values[4]))
                settings.LastBackupNote = values[4];

            if (values.Length > 5 &&
                int.TryParse(values[5], NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out retention) &&
                retention >= 1 && retention <= 100)
                settings.RetentionCount = retention;
        }

        public static void SaveSettings(
            bool enabled,
            int intervalMinutes,
            int retentionCount)
        {
            if (intervalMinutes < 1 || intervalMinutes > 525600)
                throw new ArgumentOutOfRangeException(
                    "intervalMinutes",
                    "مدة النسخ المحلي يجب أن تكون من دقيقة واحدة إلى 365 يومًا.");

            if (retentionCount < 1 || retentionCount > 100)
                throw new ArgumentOutOfRangeException(
                    "retentionCount",
                    "عدد النسخ المحلية يجب أن يكون من 1 إلى 100.");

            LocalAutoBackupSettings current = LoadSettings();
            current.Enabled = enabled;
            current.IntervalMinutes = intervalMinutes;
            current.RetentionCount = retentionCount;
            WriteSettings(current);
        }

        private static void SavePendingBackupPath(string backupPath)
        {
            LocalAutoBackupSettings current = LoadSettings();
            current.PendingBackupPath = backupPath;
            WriteSettings(current);
        }

        private static void CompleteBackup()
        {
            LocalAutoBackupSettings current = LoadSettings();
            current.LastBackupUtc = DateTime.UtcNow;
            current.PendingBackupPath = null;
            current.LastBackupNote = "تم إنشاء النسخة الاحتياطية المحلية بنجاح.";
            WriteSettings(current);
        }

        private static void WriteSettings(LocalAutoBackupSettings settings)
        {
            string path = SettingsFilePath;
            string temporaryPath = path + ".tmp";

            string[] values =
            {
                settings.Enabled.ToString(CultureInfo.InvariantCulture),
                settings.IntervalMinutes.ToString(CultureInfo.InvariantCulture),
                settings.LastBackupUtc.HasValue
                    ? settings.LastBackupUtc.Value.Ticks.ToString(CultureInfo.InvariantCulture)
                    : "0",
                settings.PendingBackupPath ?? string.Empty,
                settings.LastBackupNote ?? string.Empty,
                settings.RetentionCount.ToString(CultureInfo.InvariantCulture)
            };

            File.WriteAllLines(temporaryPath, values);

            if (File.Exists(path))
                File.Replace(temporaryPath, path, null);
            else
                File.Move(temporaryPath, path);
        }

        private static void DeleteOldLocalBackups(
            string backupFolder,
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
                        "تم إنشاء النسخة المحلية الجديدة، لكن تعذر حذف النسخة الأقدم: " +
                        oldBackup.Name,
                        exception);
                }
            }
        }

        public void Start()
        {
            if (disposed)
                throw new ObjectDisposedException("LocalAutoBackupScheduler");

            timer.Change(TimeSpan.Zero, TimeSpan.FromMinutes(1));
        }

        private void OnTimer(object state)
        {
            if (!disposed)
                Task.Run(() => RunIfDueAsync());
        }

        private async Task RunIfDueAsync()
        {
            if (!await executionLock.WaitAsync(0).ConfigureAwait(false))
                return;

            try
            {
                LocalAutoBackupSettings settings = LoadSettings();

                if (!settings.Enabled || DateTime.UtcNow < nextAttemptUtc)
                    return;

                DateTime now = DateTime.UtcNow;
                if (settings.LastBackupUtc.HasValue &&
                    now - settings.LastBackupUtc.Value <
                    TimeSpan.FromMinutes(settings.IntervalMinutes))
                    return;

                string backupPath = settings.PendingBackupPath;

                if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
                {
                    string backupFolder = BackupLocationSettingsService.GetBackupFolder();
                    Directory.CreateDirectory(backupFolder);

                    string fileName = "OCORE_Daily_Auto_" +
                        DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) +
                        ".db";
                    backupPath = Path.Combine(backupFolder, fileName);

                    string exportResult =
                        new DatabaseBackupService().ExportDatabase(backupPath);

                    if (string.IsNullOrWhiteSpace(exportResult) ||
                        !exportResult.StartsWith("تم تصدير", StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(
                            string.IsNullOrWhiteSpace(exportResult)
                                ? "تعذر إنشاء النسخة المحلية التلقائية."
                                : exportResult);
                    }

                    SavePendingBackupPath(backupPath);
                }

                DeleteOldLocalBackups(
                    Path.GetDirectoryName(backupPath),
                    settings.RetentionCount);

                CompleteBackup();
                nextAttemptUtc = DateTime.MinValue;
            }
            catch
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