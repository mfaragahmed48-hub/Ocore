
using System;
using System.IO;
using System.Text;

namespace Ocore.desktop.Data
{
    public static class BackupLocationSettingsService
    {
        private static string SettingsFolder
        {
            get
            {
                return Path.Combine(
                    DatabaseManager.GetStorageRootPath(),
                    "Settings");
            }
        }

        private static string SettingsFile
        {
            get
            {
                return Path.Combine(
                    SettingsFolder,
                    "BackupLocation.txt");
            }
        }

        public static string GetBackupFolder()
        {
            if (!File.Exists(SettingsFile))
            {
                return Path.Combine(
                    DatabaseManager.GetStorageRootPath(),
                    "Backups");
            }

            string savedPath = File.ReadAllText(
                SettingsFile,
                Encoding.UTF8).Trim();

            if (string.IsNullOrWhiteSpace(savedPath))
            {
                throw new InvalidOperationException(
                    "مسار النسخ الاحتياطي المحفوظ فارغ.");
            }

            return Path.GetFullPath(savedPath);
        }

        public static void SaveBackupFolder(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                throw new ArgumentException(
                    "يرجى تحديد مجلد النسخ الاحتياطي.");
            }

            string fullPath = Path.GetFullPath(folderPath.Trim());

            Directory.CreateDirectory(fullPath);

            string testFile = Path.Combine(
                fullPath,
                ".ocore_backup_test_" +
                Guid.NewGuid().ToString("N") +
                ".tmp");

            try
            {
                File.WriteAllText(testFile, "OCORE");
                File.Delete(testFile);
            }
            catch
            {
                try
                {
                    if (File.Exists(testFile))
                        File.Delete(testFile);
                }
                catch
                {
                }

                throw new UnauthorizedAccessException(
                    "لا يمكن الكتابة في المجلد المحدد. " +
                    "اختر مجلدًا آخر أو تحقق من صلاحيات القرص.");
            }

            Directory.CreateDirectory(SettingsFolder);

            string temporaryFile = SettingsFile + ".tmp";

            File.WriteAllText(
                temporaryFile,
                fullPath,
                Encoding.UTF8);

            if (File.Exists(SettingsFile))
            {
                File.Replace(
                    temporaryFile,
                    SettingsFile,
                    null);
            }
            else
            {
                File.Move(
                    temporaryFile,
                    SettingsFile);
            }
        }

        public static bool HasCustomBackupFolder()
        {
            return File.Exists(SettingsFile);
        }

        public static void ResetToDefault()
        {
            if (File.Exists(SettingsFile))
                File.Delete(SettingsFile);
        }
    }
}
