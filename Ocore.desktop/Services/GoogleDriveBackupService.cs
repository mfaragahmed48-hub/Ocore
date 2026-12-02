using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Ocore.desktop.Data;

namespace Ocore.desktop.Services
{
    public sealed class GoogleDriveBackupFile
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string CreatedTime { get; set; }
        public long Size { get; set; }
    }

    public sealed class GoogleDriveBackupUploadResult
    {
        public GoogleDriveBackupFile UploadedFile { get; set; }
        public string SyncFolderPath { get; set; }
        public bool SyncPending { get; set; }
    }

    public sealed class GoogleDriveBackupService
    {
        private const string BackupPrefix = "OCORE_Drive_";
        private readonly SemaphoreSlim operationSemaphore =
            new SemaphoreSlim(1, 1);

        public async Task<GoogleDriveBackupUploadResult> UploadBackupAsync(
            string localBackupPath,
            CancellationToken cancellationToken,
            int retentionCount = 3)
        {
            if (retentionCount < 1 || retentionCount > 100)
                throw new ArgumentOutOfRangeException(
                    "retentionCount",
                    "عدد نسخ Google Drive يجب أن يكون من 1 إلى 100.");

            if (string.IsNullOrWhiteSpace(localBackupPath))
                throw new ArgumentException("يرجى تحديد ملف النسخة الاحتياطية.");

            string sourcePath = Path.GetFullPath(localBackupPath);

            if (!File.Exists(sourcePath))
                throw new FileNotFoundException(
                    "ملف النسخة الاحتياطية غير موجود.",
                    sourcePath);

            if (!string.Equals(
                Path.GetExtension(sourcePath),
                ".db",
                StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "لا يمكن حفظ ملف غير مخصص لقاعدة بيانات Ocore.");
            }

            var sourceInfo = new FileInfo(sourcePath);
            if (sourceInfo.Length <= 0)
                throw new InvalidOperationException(
                    "ملف النسخة الاحتياطية فارغ ولا يمكن حفظه.");

            new DatabaseBackupService().ValidateBackupForCloudUpload(sourcePath);

            await operationSemaphore.WaitAsync(cancellationToken)
                .ConfigureAwait(false);

            string temporaryPath = null;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                string syncFolder = GoogleDriveSyncFolderSettingsService.GetBackupFolder();
                Directory.CreateDirectory(syncFolder);

                string destinationName = BackupPrefix + Path.GetFileName(sourcePath);
                string destinationPath = Path.Combine(syncFolder, destinationName);

                if (File.Exists(destinationPath))
                {
                    if (!FilesMatch(sourcePath, destinationPath))
                    {
                        string nameWithoutExtension =
                            Path.GetFileNameWithoutExtension(destinationName);

                        destinationName = nameWithoutExtension + "_" +
                            DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".db";

                        destinationPath = Path.Combine(syncFolder, destinationName);
                    }
                    else
                    {
                        return CreateUploadResult(destinationPath, syncFolder);
                    }
                }

                temporaryPath = destinationPath + "." +
                    Guid.NewGuid().ToString("N") + ".tmp";

                using (var input = new FileStream(
                    sourcePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    1024 * 1024,
                    true))
                using (var output = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    1024 * 1024,
                    true))
                {
                    await input.CopyToAsync(
                        output,
                        1024 * 1024,
                        cancellationToken).ConfigureAwait(false);

                    await output.FlushAsync(cancellationToken)
                        .ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (!File.Exists(temporaryPath) ||
                    new FileInfo(temporaryPath).Length != sourceInfo.Length)
                {
                    throw new IOException(
                        "لم يكتمل نسخ ملف النسخة الاحتياطية إلى مجلد Google Drive.");
                }

                new DatabaseBackupService().ValidateBackupForCloudUpload(
                    temporaryPath);

                File.Move(temporaryPath, destinationPath);
                temporaryPath = null;

                // Keep only the configured number of cloud-sync backups.
                // Cleanup runs only after the new backup has been fully copied and validated.
                DeleteOldBackups(syncFolder, destinationPath, retentionCount);

                return CreateUploadResult(destinationPath, syncFolder);
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(temporaryPath))
                {
                    try
                    {
                        if (File.Exists(temporaryPath))
                            File.Delete(temporaryPath);
                    }
                    catch
                    {
                    }
                }

                operationSemaphore.Release();
            }
        }

        public Task<List<GoogleDriveBackupFile>> ListBackupsAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string syncFolder = GoogleDriveSyncFolderSettingsService.GetBackupFolder();

            if (!Directory.Exists(syncFolder))
                return Task.FromResult(new List<GoogleDriveBackupFile>());

            var files = Directory.GetFiles(
                    syncFolder,
                    BackupPrefix + "*.db",
                    SearchOption.TopDirectoryOnly)
                .Select(path =>
                {
                    var info = new FileInfo(path);

                    return new GoogleDriveBackupFile
                    {
                        Id = info.FullName,
                        Name = info.Name,
                        CreatedTime = info.LastWriteTimeUtc.ToString("o"),
                        Size = info.Length
                    };
                })
                .OrderByDescending(file => file.CreatedTime)
                .ToList();

            return Task.FromResult(files);
        }

        public async Task<string> DownloadBackupAsync(
            string fileId,
            string destinationPath,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(fileId))
                throw new ArgumentException("يرجى تحديد النسخة الموجودة في مجلد Google Drive.");

            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentException("يرجى تحديد مكان حفظ النسخة.");

            string syncFolder = Path.GetFullPath(
                GoogleDriveSyncFolderSettingsService.GetBackupFolder())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            string sourcePath = Path.GetFullPath(fileId);
            string allowedPrefix = syncFolder + Path.DirectorySeparatorChar;

            if (!sourcePath.StartsWith(
                allowedPrefix,
                StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(sourcePath).StartsWith(
                    BackupPrefix,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(
                    Path.GetExtension(sourcePath),
                    ".db",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "الملف المحدد ليس نسخة Ocore داخل مجلد النسخ المتزامن.");
            }

            if (!File.Exists(sourcePath))
                throw new FileNotFoundException(
                    "النسخة غير متاحة محليًا. تأكد من اتصال Google Drive for desktop بالإنترنت واكتمال تنزيل الملف.",
                    sourcePath);

            string fullDestinationPath = Path.GetFullPath(destinationPath);

            if (string.Equals(
                sourcePath,
                fullDestinationPath,
                StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "لا يمكن استعادة النسخة فوق الملف المصدر نفسه.");
            }

            string destinationDirectory =
                Path.GetDirectoryName(fullDestinationPath);

            if (!string.IsNullOrWhiteSpace(destinationDirectory))
                Directory.CreateDirectory(destinationDirectory);

            string temporaryPath = fullDestinationPath + ".download";

            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);

                using (var input = new FileStream(
                    sourcePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    1024 * 1024,
                    true))
                using (var output = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    1024 * 1024,
                    true))
                {
                    await input.CopyToAsync(
                        output,
                        1024 * 1024,
                        cancellationToken).ConfigureAwait(false);

                    await output.FlushAsync(cancellationToken)
                        .ConfigureAwait(false);
                }

                var downloadedInfo = new FileInfo(temporaryPath);
                if (!downloadedInfo.Exists || downloadedInfo.Length <= 0)
                    throw new InvalidOperationException(
                        "الملف الذي تم نسخه من Google Drive فارغ أو غير مكتمل.");

                new DatabaseBackupService().ValidateBackupForCloudUpload(
                    temporaryPath);

                if (File.Exists(fullDestinationPath))
                    File.Delete(fullDestinationPath);

                File.Move(temporaryPath, fullDestinationPath);
                return fullDestinationPath;
            }
            catch
            {
                try
                {
                    if (File.Exists(temporaryPath))
                        File.Delete(temporaryPath);
                }
                catch
                {
                }

                throw;
            }
        }

        private static void DeleteOldBackups(
            string syncFolder,
            string newestBackupPath,
            int retentionCount)
        {
            var olderBackups = Directory.GetFiles(
                    syncFolder,
                    BackupPrefix + "*.db",
                    SearchOption.TopDirectoryOnly)
                .Where(path => !string.Equals(
                    Path.GetFullPath(path),
                    Path.GetFullPath(newestBackupPath),
                    StringComparison.OrdinalIgnoreCase))
                .Select(path => new FileInfo(path))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .Skip(retentionCount - 1)
                .ToList();

            foreach (var oldBackup in olderBackups)
            {
                try
                {
                    oldBackup.Delete();
                }
                catch (Exception exception)
                {
                    throw new IOException(
                        "تم إنشاء النسخة الاحتياطية الجديدة بنجاح، لكن تعذر حذف النسخة الأقدم: " +
                        oldBackup.Name,
                        exception);
                }
            }
        }

        private static GoogleDriveBackupUploadResult CreateUploadResult(
            string destinationPath,
            string syncFolder)
        {
            var info = new FileInfo(destinationPath);

            return new GoogleDriveBackupUploadResult
            {
                UploadedFile = new GoogleDriveBackupFile
                {
                    Id = info.FullName,
                    Name = info.Name,
                    CreatedTime = info.LastWriteTimeUtc.ToString("o"),
                    Size = info.Length
                },
                SyncFolderPath = syncFolder,
                SyncPending = true
            };
        }

        private static bool FilesMatch(string firstPath, string secondPath)
        {
            var firstInfo = new FileInfo(firstPath);
            var secondInfo = new FileInfo(secondPath);

            if (!firstInfo.Exists || !secondInfo.Exists ||
                firstInfo.Length != secondInfo.Length)
                return false;

            using (SHA256 sha = SHA256.Create())
            using (FileStream first = File.OpenRead(firstPath))
            using (FileStream second = File.OpenRead(secondPath))
            {
                byte[] firstHash = sha.ComputeHash(first);

                using (SHA256 secondSha = SHA256.Create())
                {
                    byte[] secondHash = secondSha.ComputeHash(second);

                    if (firstHash.Length != secondHash.Length)
                        return false;

                    for (int i = 0; i < firstHash.Length; i++)
                    {
                        if (firstHash[i] != secondHash[i])
                            return false;
                    }
                }
            }

            return true;
        }
    }
}