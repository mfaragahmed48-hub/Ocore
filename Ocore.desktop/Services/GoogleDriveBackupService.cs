using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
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
        public int DeletedOldFiles { get; set; }
        public bool RetentionCompleted { get; set; }
        public string RetentionWarning { get; set; }
    }

    public sealed class GoogleDriveBackupService
    {
        private const string DriveApiBase =
            "https://www.googleapis.com/drive/v3";

        private const string UploadApiBase =
            "https://www.googleapis.com/upload/drive/v3";

        private const string BackupFolderName = "Ocore Backups";
        private const string BackupMarkerKey = "ocoreBackup";
        private const string BackupMarkerValue = "true";
        private const int MaximumCloudBackupCount = 3;

        private static readonly HttpClient HttpClient = CreateHttpClient();

        private readonly GoogleDriveOAuthService oauthService;
        private readonly SemaphoreSlim operationSemaphore =
            new SemaphoreSlim(1, 1);

        public GoogleDriveBackupService()
            : this(new GoogleDriveOAuthService())
        {
        }

        public GoogleDriveBackupService(
            GoogleDriveOAuthService oauthService)
        {
            if (oauthService == null)
                throw new ArgumentNullException("oauthService");

            this.oauthService = oauthService;
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient();
            client.Timeout = TimeSpan.FromMinutes(10);
            return client;
        }

        public async Task<GoogleDriveBackupUploadResult> UploadBackupAsync(
            string localBackupPath,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(localBackupPath))
                throw new ArgumentException("يرجى تحديد ملف النسخة الاحتياطية.");

            string fullPath = Path.GetFullPath(localBackupPath);

            if (!File.Exists(fullPath))
                throw new FileNotFoundException(
                    "ملف النسخة الاحتياطية غير موجود.",
                    fullPath);

            if (!string.Equals(
                Path.GetExtension(fullPath),
                ".db",
                StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "لا يمكن رفع ملف غير مخصص لقاعدة بيانات Ocore.");
            }

            FileInfo localFile = new FileInfo(fullPath);

            if (localFile.Length <= 0)
                throw new InvalidOperationException(
                    "ملف النسخة الاحتياطية فارغ ولا يمكن رفعه.");

            // لا ترفع أي ملف قبل فحص سلامة SQLite وتوافق إصدار قاعدة البيانات.
            var databaseBackupService = new DatabaseBackupService();
            databaseBackupService.ValidateBackupForCloudUpload(fullPath);

            await operationSemaphore.WaitAsync(cancellationToken)
                .ConfigureAwait(false);

            try
            {
                string accessToken =
                    await oauthService.GetValidAccessTokenAsync(
                        cancellationToken).ConfigureAwait(false);

                string folderId =
                    await EnsureBackupFolderAsync(
                        accessToken,
                        cancellationToken).ConfigureAwait(false);

                // استخدم اسمًا ثابتًا مشتقًا من الملف المحلي حتى يمكن التعرف
                // على الرفع الذي اكتمل في Google ولم يصل تأكيده إلى البرنامج.
                string driveFileName =
                    "OCORE_Drive_" + Path.GetFileName(fullPath);

                List<GoogleDriveBackupFile> existingBackups =
                    await ListBackupsInFolderAsync(
                        accessToken,
                        folderId,
                        cancellationToken,
                        true).ConfigureAwait(false);

                List<GoogleDriveBackupFile> sameNameBackups =
                    existingBackups
                        .Where(file => string.Equals(
                            file.Name,
                            driveFileName,
                            StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(GetCreatedTimeUtc)
                        .ToList();

                GoogleDriveBackupFile uploadedFile;

                if (sameNameBackups.Count > 0)
                {
                    uploadedFile = sameNameBackups[0];

                    if (uploadedFile.Size != localFile.Length)
                    {
                        throw new InvalidOperationException(
                            "توجد نسخة على Google Drive بالاسم نفسه لكن حجمها مختلف. أوقف Ocore الرفع لتجنب استبدال أو تكرار ملف غير مطابق.");
                    }
                }
                else
                {
                    uploadedFile = await UploadResumableAsync(
                        accessToken,
                        folderId,
                        fullPath,
                        driveFileName,
                        cancellationToken).ConfigureAwait(false);
                }

                if (uploadedFile == null ||
                    string.IsNullOrWhiteSpace(uploadedFile.Id))
                {
                    throw new InvalidOperationException(
                        "لم تؤكد Google إنشاء ملف النسخة الاحتياطية.");
                }

                var result = new GoogleDriveBackupUploadResult
                {
                    UploadedFile = uploadedFile,
                    RetentionCompleted = false
                };

                // لا تبدأ عملية الحذف إلا بعد تأكيد نجاح رفع النسخة الجديدة.
                try
                {
                    List<GoogleDriveBackupFile> backups =
                        await ListBackupsInFolderAsync(
                            accessToken,
                            folderId,
                            cancellationToken,
                            true).ConfigureAwait(false);

                    List<GoogleDriveBackupFile> orderedBackups =
                        backups
                            .OrderByDescending(GetCreatedTimeUtc)
                            .ToList();

                    foreach (GoogleDriveBackupFile oldBackup
                        in orderedBackups.Skip(MaximumCloudBackupCount))
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        if (string.Equals(
                            oldBackup.Id,
                            uploadedFile.Id,
                            StringComparison.Ordinal))
                        {
                            continue;
                        }

                        await DeleteFileAsync(
                            accessToken,
                            oldBackup.Id,
                            cancellationToken).ConfigureAwait(false);

                        result.DeletedOldFiles++;
                    }

                    result.RetentionCompleted = true;
                }
                catch (OperationCanceledException)
                {
                    // لا نخفي الإلغاء؛ النسخة الجديدة تظل موجودة ولا نحذفها.
                    throw;
                }
                catch (Exception ex)
                {
                    // نجاح الرفع لا يتحول إلى فشل بسبب تعذر تنظيف النسخ القديمة.
                    result.RetentionWarning =
                        "تم رفع النسخة الجديدة بنجاح، لكن تعذر إكمال تنظيف النسخ القديمة: " +
                        ex.Message;
                }

                return result;
            }
            finally
            {
                operationSemaphore.Release();
            }
        }

        public async Task<string> DownloadBackupAsync(
            string fileId,
            string destinationPath,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(fileId))
                throw new ArgumentException("يرجى تحديد النسخة الموجودة على Google Drive.");

            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentException("يرجى تحديد مكان حفظ النسخة.");

            string fullPath = Path.GetFullPath(destinationPath);
            string temporaryPath = fullPath + ".download";

            string accessToken =
                await oauthService.GetValidAccessTokenAsync(
                    cancellationToken).ConfigureAwait(false);

            string metadataUrl = DriveApiBase +
                "/files/" + Uri.EscapeDataString(fileId) +
                "?fields=id,name,mimeType,size,appProperties";

            GoogleDriveFileMetadata metadata;

            using (var request = new HttpRequestMessage(
                HttpMethod.Get,
                metadataUrl))
            {
                request.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", accessToken);

                using (HttpResponseMessage response =
                    await HttpClient.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        cancellationToken).ConfigureAwait(false))
                {
                    string responseText =
                        await response.Content.ReadAsStringAsync()
                            .ConfigureAwait(false);

                    EnsureSuccess(response, responseText, "التحقق من النسخة على Google Drive");
                    metadata = Deserialize<GoogleDriveFileMetadata>(responseText);
                }
            }

            // القائمة لا تعرض إلا ملفات Ocore_Drive_ داخل مجلد النسخ،
            // لذلك لا نعتمد على appProperties وحدها؛ فقد لا تكون موجودة
            // في بعض النسخ القديمة أو الملفات التي أُنشئت قبل إضافة العلامة.
            if (metadata == null ||
                !string.Equals(metadata.Id, fileId, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(metadata.Name) ||
                !metadata.Name.StartsWith(
                    "OCORE_Drive_",
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(
                    Path.GetExtension(metadata.Name),
                    ".db",
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(
                    metadata.MimeType,
                    "application/x-sqlite3",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "تعذر اعتماد الملف كنسخة Ocore. يجب أن يكون اسمه بادئة OCORE_Drive_ وامتداده .db ونوعه application/x-sqlite3.");
            }

            string downloadUrl = DriveApiBase +
                "/files/" + Uri.EscapeDataString(fileId) +
                "?alt=media";

            try
            {
                string directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrWhiteSpace(directory))
                    Directory.CreateDirectory(directory);

                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);

                using (var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    downloadUrl))
                {
                    request.Headers.Authorization =
                        new AuthenticationHeaderValue("Bearer", accessToken);

                    using (HttpResponseMessage response =
                        await HttpClient.SendAsync(
                            request,
                            HttpCompletionOption.ResponseHeadersRead,
                            cancellationToken).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string responseText =
                                await response.Content.ReadAsStringAsync()
                                    .ConfigureAwait(false);

                            EnsureSuccess(response, responseText, "تنزيل النسخة من Google Drive");
                        }

                        using (Stream input = await response.Content.ReadAsStreamAsync()
                            .ConfigureAwait(false))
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
                    }
                }

                var downloadedInfo = new FileInfo(temporaryPath);
                if (!downloadedInfo.Exists ||
                    downloadedInfo.Length <= 0 ||
                    (metadata.Size > 0 && downloadedInfo.Length != metadata.Size))
                {
                    throw new InvalidOperationException(
                        "حجم الملف الذي تم تنزيله لا يطابق حجم النسخة المسجلة على Google Drive.");
                }

                if (File.Exists(fullPath))
                    File.Delete(fullPath);

                File.Move(temporaryPath, fullPath);
                return fullPath;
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

        public async Task<List<GoogleDriveBackupFile>> ListBackupsAsync(
            CancellationToken cancellationToken)
        {
            string accessToken =
                await oauthService.GetValidAccessTokenAsync(
                    cancellationToken).ConfigureAwait(false);

            string query =
                "name = '" + BackupFolderName +
                "' and mimeType = 'application/vnd.google-apps.folder'" +
                " and trashed = false";

            string url = DriveApiBase +
                "/files?q=" + Uri.EscapeDataString(query) +
                "&pageSize=100&fields=files(id,name,mimeType)";

            var folderIds = new List<string>();

            using (var request = new HttpRequestMessage(
                HttpMethod.Get,
                url))
            {
                request.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", accessToken);

                using (HttpResponseMessage response =
                    await HttpClient.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        cancellationToken).ConfigureAwait(false))
                {
                    string responseText =
                        await response.Content.ReadAsStringAsync()
                            .ConfigureAwait(false);

                    EnsureSuccess(response, responseText, "البحث عن مجلدات النسخ");

                    GoogleDriveFileListResponse folders =
                        Deserialize<GoogleDriveFileListResponse>(responseText);

                    if (folders != null && folders.Files != null)
                    {
                        foreach (GoogleDriveFileMetadata folder in folders.Files)
                        {
                            if (folder != null &&
                                !string.IsNullOrWhiteSpace(folder.Id) &&
                                !folderIds.Contains(folder.Id))
                            {
                                folderIds.Add(folder.Id);
                            }
                        }
                    }
                }
            }

            var allBackups = new Dictionary<string, GoogleDriveBackupFile>();

            foreach (string folderId in folderIds)
            {
                cancellationToken.ThrowIfCancellationRequested();

                List<GoogleDriveBackupFile> folderBackups =
                    await ListBackupsInFolderAsync(
                        accessToken,
                        folderId,
                        cancellationToken,
                        false).ConfigureAwait(false);

                foreach (GoogleDriveBackupFile backup in folderBackups)
                {
                    if (backup != null &&
                        !string.IsNullOrWhiteSpace(backup.Id) &&
                        !allBackups.ContainsKey(backup.Id))
                    {
                        allBackups.Add(backup.Id, backup);
                    }
                }
            }

            return allBackups.Values
                .OrderByDescending(GetCreatedTimeUtc)
                .ToList();
        }

        private async Task<string> EnsureBackupFolderAsync(
            string accessToken,
            CancellationToken cancellationToken)
        {
            string query =
                "name = '" + BackupFolderName +
                "' and mimeType = 'application/vnd.google-apps.folder'" +
                " and trashed = false";

            string url = DriveApiBase +
                "/files?q=" + Uri.EscapeDataString(query) +
                "&pageSize=100&fields=files(id,name,mimeType,appProperties)";

            using (var request = new HttpRequestMessage(
                HttpMethod.Get,
                url))
            {
                request.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", accessToken);

                using (HttpResponseMessage response =
                    await HttpClient.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        cancellationToken).ConfigureAwait(false))
                {
                    string responseText =
                        await response.Content.ReadAsStringAsync()
                            .ConfigureAwait(false);

                    EnsureSuccess(response, responseText, "البحث عن مجلد النسخ");

                    GoogleDriveFileListResponse list =
                        Deserialize<GoogleDriveFileListResponse>(responseText);

                    GoogleDriveFileMetadata existing =
                        list == null || list.Files == null
                            ? null
                            : list.Files.FirstOrDefault(
                                file =>
                                    !string.IsNullOrWhiteSpace(file.Id) &&
                                    file.AppProperties != null &&
                                    file.AppProperties.ContainsKey(BackupMarkerKey) &&
                                    file.AppProperties[BackupMarkerKey] == BackupMarkerValue);

                    if (existing != null)
                        return existing.Id;
                }
            }

            var metadata = new GoogleDriveFileMetadata
            {
                Name = BackupFolderName,
                MimeType = "application/vnd.google-apps.folder",
                AppProperties = new Dictionary<string, string>
                {
                    { BackupMarkerKey, BackupMarkerValue },
                    { "ocoreBackupFolder", "true" }
                }
            };

            string json = Serialize(metadata);

            using (var request = new HttpRequestMessage(
                HttpMethod.Post,
                DriveApiBase + "/files?fields=id,name,mimeType,appProperties"))
            {
                request.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", accessToken);

                request.Content = new StringContent(
                    json,
                    Encoding.UTF8,
                    "application/json");

                using (HttpResponseMessage response =
                    await HttpClient.SendAsync(
                        request,
                        cancellationToken).ConfigureAwait(false))
                {
                    string responseText =
                        await response.Content.ReadAsStringAsync()
                            .ConfigureAwait(false);

                    EnsureSuccess(response, responseText, "إنشاء مجلد النسخ");

                    GoogleDriveFileMetadata created =
                        Deserialize<GoogleDriveFileMetadata>(responseText);

                    if (created == null ||
                        string.IsNullOrWhiteSpace(created.Id) ||
                        created.AppProperties == null ||
                        !created.AppProperties.ContainsKey(BackupMarkerKey) ||
                        created.AppProperties[BackupMarkerKey] != BackupMarkerValue)
                    {
                        throw new InvalidOperationException(
                            "تعذر التحقق من ملكية مجلد النسخ الذي أنشأه Ocore؛ تم إيقاف الرفع لحماية ملفات Google Drive الأخرى.");
                    }

                    return created.Id;
                }
            }
        }

        private async Task<GoogleDriveBackupFile> UploadResumableAsync(
            string accessToken,
            string folderId,
            string localPath,
            string driveFileName,
            CancellationToken cancellationToken)
        {
            FileInfo fileInfo = new FileInfo(localPath);

            var metadata = new GoogleDriveFileMetadata
            {
                Name = driveFileName,
                MimeType = "application/x-sqlite3",
                Parents = new List<string> { folderId },
                AppProperties = new Dictionary<string, string>
                {
                    { BackupMarkerKey, BackupMarkerValue },
                    { "ocoreBackupVersion", "1" }
                }
            };

            string url = UploadApiBase +
                "/files?uploadType=resumable&fields=id,name,createdTime,appProperties";

            string uploadUrl;

            using (var request = new HttpRequestMessage(
                HttpMethod.Post,
                url))
            {
                request.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", accessToken);

                request.Headers.TryAddWithoutValidation(
                    "X-Upload-Content-Type",
                    "application/x-sqlite3");

                request.Headers.TryAddWithoutValidation(
                    "X-Upload-Content-Length",
                    fileInfo.Length.ToString(
                        System.Globalization.CultureInfo.InvariantCulture));

                request.Content = new StringContent(
                    Serialize(metadata),
                    Encoding.UTF8,
                    "application/json");

                using (HttpResponseMessage response =
                    await HttpClient.SendAsync(
                        request,
                        cancellationToken).ConfigureAwait(false))
                {
                    string responseText =
                        await response.Content.ReadAsStringAsync()
                            .ConfigureAwait(false);

                    EnsureSuccess(response, responseText, "بدء رفع النسخة");

                    Uri location;

                    if (response.Headers.Location == null)
                    {
                        throw new InvalidOperationException(
                            "لم تُرجع Google رابط جلسة رفع النسخة الاحتياطية.");
                    }

                    location = response.Headers.Location;
                    uploadUrl = location.IsAbsoluteUri
                        ? location.AbsoluteUri
                        : new Uri(new Uri(url), location).AbsoluteUri;
                }
            }

            using (var fileStream = new FileStream(
                localPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                1024 * 1024,
                true))
            using (var request = new HttpRequestMessage(
                HttpMethod.Put,
                uploadUrl))
            {
                request.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", accessToken);

                request.Content = new StreamContent(fileStream, 1024 * 1024);
                request.Content.Headers.ContentType =
                    new MediaTypeHeaderValue("application/x-sqlite3");

                request.Content.Headers.ContentLength = fileStream.Length;
                request.Content.Headers.ContentRange =
                    new ContentRangeHeaderValue(
                        0,
                        fileStream.Length - 1,
                        fileStream.Length);

                using (HttpResponseMessage response =
                    await HttpClient.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        cancellationToken).ConfigureAwait(false))
                {
                    string responseText =
                        await response.Content.ReadAsStringAsync()
                            .ConfigureAwait(false);

                    EnsureSuccess(response, responseText, "إكمال رفع النسخة");

                    GoogleDriveFileMetadata uploaded =
                        Deserialize<GoogleDriveFileMetadata>(responseText);

                    if (uploaded == null || string.IsNullOrWhiteSpace(uploaded.Id))
                        throw new InvalidOperationException(
                            "لم تُرجع Google بيانات النسخة المرفوعة.");

                    return new GoogleDriveBackupFile
                    {
                        Id = uploaded.Id,
                        Name = uploaded.Name,
                        CreatedTime = uploaded.CreatedTime,
                        Size = uploaded.Size
                    };
                }
            }
        }

        private async Task<List<GoogleDriveBackupFile>>
            ListBackupsInFolderAsync(
                string accessToken,
                string folderId,
                CancellationToken cancellationToken,
                bool requireOcoreOwnership)
        {
            var allFiles = new List<GoogleDriveBackupFile>();
            string pageToken = null;

            do
            {
                string query =
                    "'" + folderId + "' in parents" +
                    " and trashed = false";

                string url = DriveApiBase +
                    "/files?q=" + Uri.EscapeDataString(query) +
                    "&pageSize=1000" +
                    "&orderBy=createdTime desc" +
                    "&fields=nextPageToken,files(id,name,createdTime,size,appProperties)";

                if (!string.IsNullOrWhiteSpace(pageToken))
                {
                    url += "&pageToken=" +
                        Uri.EscapeDataString(pageToken);
                }

                using (var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    url))
                {
                    request.Headers.Authorization =
                        new AuthenticationHeaderValue("Bearer", accessToken);

                    using (HttpResponseMessage response =
                        await HttpClient.SendAsync(
                            request,
                            HttpCompletionOption.ResponseHeadersRead,
                            cancellationToken).ConfigureAwait(false))
                    {
                        string responseText =
                            await response.Content.ReadAsStringAsync()
                                .ConfigureAwait(false);

                        EnsureSuccess(response, responseText, "قراءة النسخ الاحتياطية");

                        GoogleDriveFileListResponse page =
                            Deserialize<GoogleDriveFileListResponse>(responseText);

                        if (page != null && page.Files != null)
                        {
                            foreach (GoogleDriveFileMetadata file in page.Files)
                            {
                                // المجلد مخصص لنسخ Ocore؛ استخدم اسم الملف بدل الاعتماد على appProperties وحدها.
                                if (file == null ||
                                    string.IsNullOrWhiteSpace(file.Id) ||
                                    string.IsNullOrWhiteSpace(file.Name) ||
                                    !file.Name.StartsWith(
                                        "OCORE_Drive_",
                                        StringComparison.OrdinalIgnoreCase) ||
                                    !string.Equals(
                                        Path.GetExtension(file.Name),
                                        ".db",
                                        StringComparison.OrdinalIgnoreCase) ||
                                    (requireOcoreOwnership &&
                                        (file.AppProperties == null ||
                                         !file.AppProperties.ContainsKey(BackupMarkerKey) ||
                                         file.AppProperties[BackupMarkerKey] != BackupMarkerValue)))
                                {
                                    continue;
                                }

                                allFiles.Add(new GoogleDriveBackupFile
                                {
                                    Id = file.Id,
                                    Name = file.Name,
                                    CreatedTime = file.CreatedTime,
                                    Size = file.Size
                                });
                            }
                        }

                        pageToken = page == null ? null : page.NextPageToken;
                    }
                }
            }
            while (!string.IsNullOrWhiteSpace(pageToken));

            return allFiles;
        }

        private async Task DeleteFileAsync(
            string accessToken,
            string fileId,
            CancellationToken cancellationToken)
        {
            string url = DriveApiBase +
                "/files/" + Uri.EscapeDataString(fileId);

            using (var request = new HttpRequestMessage(
                HttpMethod.Delete,
                url))
            {
                request.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", accessToken);

                using (HttpResponseMessage response =
                    await HttpClient.SendAsync(
                        request,
                        cancellationToken).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode &&
                        (int)response.StatusCode != 404)
                    {
                        string responseText =
                            await response.Content.ReadAsStringAsync()
                                .ConfigureAwait(false);

                        EnsureSuccess(
                            response,
                            responseText,
                            "حذف نسخة احتياطية قديمة");
                    }
                }
            }
        }

        private static DateTime GetCreatedTimeUtc(
            GoogleDriveBackupFile file)
        {
            DateTimeOffset parsed;

            if (file != null &&
                DateTimeOffset.TryParse(
                    file.CreatedTime,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal,
                    out parsed))
            {
                return parsed.UtcDateTime;
            }

            return DateTime.MinValue;
        }

        private static void EnsureSuccess(
            HttpResponseMessage response,
            string responseText,
            string operation)
        {
            if (response.IsSuccessStatusCode)
                return;

            string details = responseText;

            if (string.IsNullOrWhiteSpace(details))
                details = response.ReasonPhrase;

            if (details != null && details.Length > 1200)
                details = details.Substring(0, 1200);

            throw new InvalidOperationException(
                "تعذر " + operation +
                ". رمز الاستجابة: " + (int)response.StatusCode +
                ". التفاصيل: " + details);
        }

        private static string Serialize<T>(T value)
        {
            using (var stream = new MemoryStream())
            {
                var settings = new DataContractJsonSerializerSettings
                {
                    UseSimpleDictionaryFormat = true
                };

                var serializer = new DataContractJsonSerializer(
                    typeof(T),
                    settings);
                serializer.WriteObject(stream, value);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static T Deserialize<T>(string json)
            where T : class
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            using (var stream = new MemoryStream(
                Encoding.UTF8.GetBytes(json)))
            {
                var settings = new DataContractJsonSerializerSettings
                {
                    UseSimpleDictionaryFormat = true
                };

                var serializer = new DataContractJsonSerializer(
                    typeof(T),
                    settings);
                return serializer.ReadObject(stream) as T;
            }
        }

        [DataContract]
        private sealed class GoogleDriveFileMetadata
        {
            [DataMember(Name = "id", EmitDefaultValue = false)]
            public string Id { get; set; }

            [DataMember(Name = "name", EmitDefaultValue = false)]
            public string Name { get; set; }

            [DataMember(Name = "mimeType", EmitDefaultValue = false)]
            public string MimeType { get; set; }

            [DataMember(Name = "parents", EmitDefaultValue = false)]
            public List<string> Parents { get; set; }

            [DataMember(Name = "appProperties", EmitDefaultValue = false)]
            public Dictionary<string, string> AppProperties { get; set; }

            [DataMember(Name = "createdTime", EmitDefaultValue = false)]
            public string CreatedTime { get; set; }

            [DataMember(Name = "size", EmitDefaultValue = false)]
            public long Size { get; set; }
        }

        [DataContract]
        private sealed class GoogleDriveFileListResponse
        {
            [DataMember(Name = "files")]
            public List<GoogleDriveFileMetadata> Files { get; set; }

            [DataMember(Name = "nextPageToken")]
            public string NextPageToken { get; set; }
        }
    }
}