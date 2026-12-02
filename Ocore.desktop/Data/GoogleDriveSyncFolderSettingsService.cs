using System;
using System.IO;
using System.Text;

namespace Ocore.desktop.Data
{
    public static class GoogleDriveSyncFolderSettingsService
    {
        private static string SettingsFile
        {
            get
            {
                string settingsFolder = Path.Combine(
                    DatabaseManager.GetStorageRootPath(),
                    "Settings");

                Directory.CreateDirectory(settingsFolder);
                return Path.Combine(settingsFolder, "GoogleDriveSyncFolder.txt");
            }
        }

        public static string GetConfiguredRootFolder()
        {
            if (!File.Exists(SettingsFile))
                return null;

            string path = File.ReadAllText(SettingsFile, Encoding.UTF8).Trim();
            return string.IsNullOrWhiteSpace(path)
                ? null
                : Path.GetFullPath(path);
        }

        public static string GetBackupFolder()
        {
            string rootFolder = GetConfiguredRootFolder();

            if (string.IsNullOrWhiteSpace(rootFolder))
                throw new InvalidOperationException(
                    "لم يتم اختيار مجلد My Drive بعد. افتح إعدادات Google Drive واختر مجلد My Drive.");

            if (!Directory.Exists(rootFolder))
                throw new DirectoryNotFoundException(
                    "مجلد Google Drive المحفوظ غير متاح. تأكد من تشغيل Google Drive for desktop أو اختر المجلد مرة أخرى.");

            return Path.Combine(rootFolder, "Ocore Backups");
        }

        public static bool IsConfigured
        {
            get
            {
                try
                {
                    string rootFolder = GetConfiguredRootFolder();
                    return !string.IsNullOrWhiteSpace(rootFolder) &&
                           Directory.Exists(rootFolder) &&
                           Directory.Exists(Path.Combine(rootFolder, "Ocore Backups"));
                }
                catch
                {
                    return false;
                }
            }
        }

        public static void SaveMyDriveFolder(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                throw new ArgumentException("يرجى اختيار مجلد My Drive.");

            string fullPath = Path.GetFullPath(folderPath.Trim());

            if (!Directory.Exists(fullPath))
                throw new DirectoryNotFoundException(
                    "المجلد المحدد غير موجود. افتح Google Drive for desktop واختر مجلد My Drive.");

            string backupFolder = Path.Combine(fullPath, "Ocore Backups");
            Directory.CreateDirectory(backupFolder);

            string testFile = Path.Combine(
                backupFolder,
                ".ocore_sync_test_" + Guid.NewGuid().ToString("N") + ".tmp");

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
                    "لا يستطيع Ocore الكتابة في المجلد المحدد. اختر مجلدًا آخر داخل My Drive وتحقق من الصلاحيات.");
            }

            string settingsFile = SettingsFile;
            string temporaryFile = settingsFile + ".tmp";

            File.WriteAllText(temporaryFile, fullPath, Encoding.UTF8);

            if (File.Exists(settingsFile))
                File.Replace(temporaryFile, settingsFile, null);
            else
                File.Move(temporaryFile, settingsFile);
        }

        public static void Reset()
        {
            if (File.Exists(SettingsFile))
                File.Delete(SettingsFile);
        }
    }
}