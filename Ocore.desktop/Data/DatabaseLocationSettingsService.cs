
using System;
using System.Data.SQLite;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Ocore.desktop.Data
{
    public static class DatabaseLocationSettingsService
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
                    "DatabaseLocation.txt");
            }
        }

        private static string LegacyDatabasePath
        {
            get
            {
                return Path.Combine(
                    DatabaseManager.GetStorageRootPath(),
                    "Data",
                    "OCORE.db");
            }
        }

        public static string GetDatabasePath()
        {
            if (!File.Exists(SettingsFile))
            {
                throw new InvalidOperationException(
                    "لم يتم تحديد مكان قاعدة البيانات بعد.");
            }

            string savedPath = File.ReadAllText(
                SettingsFile,
                Encoding.UTF8).Trim();

            if (string.IsNullOrWhiteSpace(savedPath))
            {
                throw new InvalidOperationException(
                    "مسار قاعدة البيانات المحفوظ فارغ.");
            }

            return Path.GetFullPath(savedPath);
        }

        public static bool EnsureConfigured()
        {
            if (File.Exists(SettingsFile))
            {
                string configuredPath = GetDatabasePath();

                if (!File.Exists(configuredPath))
                {
                    throw new FileNotFoundException(
                        "قاعدة البيانات المحددة غير موجودة. " +
                        "لن ينشئ البرنامج قاعدة جديدة حتى لا تفقد بياناتك.",
                        configuredPath);
                }

                ValidateDatabase(configuredPath);
                return true;
            }

            string selectedFolder;

            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description =
                    "اختر المجلد الذي تريد حفظ قاعدة بيانات O CORE داخله.";

                dialog.ShowNewFolderButton = true;

                string legacyFolder =
                    Path.GetDirectoryName(LegacyDatabasePath);

                if (Directory.Exists(legacyFolder))
                    dialog.SelectedPath = legacyFolder;

                if (dialog.ShowDialog() != DialogResult.OK ||
                    string.IsNullOrWhiteSpace(dialog.SelectedPath))
                {
                    return false;
                }

                selectedFolder = Path.GetFullPath(
                    dialog.SelectedPath);
            }

            Directory.CreateDirectory(selectedFolder);

            TestFolderAccess(selectedFolder);

            string destinationPath = Path.Combine(
                selectedFolder,
                "OCORE.db");

            string legacyPath = LegacyDatabasePath;

            if (File.Exists(legacyPath))
            {
                if (string.Equals(
                    Path.GetFullPath(legacyPath),
                    Path.GetFullPath(destinationPath),
                    StringComparison.OrdinalIgnoreCase))
                {
                    ValidateDatabase(legacyPath);
                }
                else if (File.Exists(destinationPath))
                {
                    ValidateDatabase(destinationPath);
                }
                else
                {
                    CreateDatabaseSnapshot(
                        legacyPath,
                        destinationPath);

                    ValidateDatabase(destinationPath);
                }
            }
            else if (File.Exists(destinationPath))
            {
                ValidateDatabase(destinationPath);
            }

            SaveDatabasePath(destinationPath);

            return true;
        }

        // نقل نسخة سليمة من قاعدة البيانات الحالية إلى مجلد جديد ثم اعتماد المسار الجديد.
        // نحتفظ بالملف الأصلي كنسخة أمان ولا نستبدله أو نحذفه.
        public static string ChangeDatabaseLocation(string selectedFolder)
        {
            if (string.IsNullOrWhiteSpace(selectedFolder))
            {
                throw new ArgumentException(
                    "يجب اختيار مجلد صالح لقاعدة البيانات.",
                    nameof(selectedFolder));
            }

            string sourcePath = GetDatabasePath();

            if (!File.Exists(sourcePath))
            {
                throw new FileNotFoundException(
                    "قاعدة البيانات الحالية غير موجودة، لذلك لم يتم تغيير مكانها.",
                    sourcePath);
            }

            ValidateDatabase(sourcePath);

            string destinationFolder = Path.GetFullPath(selectedFolder);
            Directory.CreateDirectory(destinationFolder);
            TestFolderAccess(destinationFolder);

            string destinationPath = Path.Combine(
                destinationFolder,
                "OCORE.db");

            if (string.Equals(
                Path.GetFullPath(sourcePath),
                Path.GetFullPath(destinationPath),
                StringComparison.OrdinalIgnoreCase))
            {
                return sourcePath;
            }

            if (File.Exists(destinationPath))
            {
                throw new IOException(
                    "يوجد بالفعل ملف OCORE.db في المجلد المختار. " +
                    "اختر مجلدًا آخر حتى لا يتم استبدال أي بيانات موجودة.");
            }

            CreateDatabaseSnapshot(sourcePath, destinationPath);
            ValidateDatabase(destinationPath);

            // لا نعتمد المسار الجديد إلا بعد نجاح النسخ والتحقق من سلامة القاعدة.
            SaveDatabasePath(destinationPath);

            return destinationPath;
        }

        private static void TestFolderAccess(string folderPath)
        {
            string testFile = Path.Combine(
                folderPath,
                ".ocore_database_test_" +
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
        }

        private static void CreateDatabaseSnapshot(
            string sourcePath,
            string destinationPath)
        {
            if (!File.Exists(sourcePath))
            {
                throw new FileNotFoundException(
                    "قاعدة البيانات الأصلية غير موجودة.",
                    sourcePath);
            }

            if (File.Exists(destinationPath))
            {
                throw new IOException(
                    "ملف قاعدة البيانات موجود بالفعل في المكان المختار.");
            }

            SQLiteConnection.CreateFile(destinationPath);

            try
            {
                using (var source = new SQLiteConnection(
                    "Data Source=" + sourcePath +
                    ";Version=3;Pooling=False;"))
                using (var destination = new SQLiteConnection(
                    "Data Source=" + destinationPath +
                    ";Version=3;Pooling=False;"))
                {
                    source.Open();
                    destination.Open();

                    source.BackupDatabase(
                        destination,
                        "main",
                        "main",
                        -1,
                        null,
                        0);
                }

                ValidateDatabase(destinationPath);
            }
            catch
            {
                try
                {
                    if (File.Exists(destinationPath))
                        File.Delete(destinationPath);
                }
                catch
                {
                }

                throw;
            }
        }

        private static void ValidateDatabase(string databasePath)
        {
            if (!File.Exists(databasePath) ||
                new FileInfo(databasePath).Length == 0)
            {
                throw new InvalidDataException(
                    "ملف قاعدة البيانات غير موجود أو فارغ.");
            }

            using (var connection = new SQLiteConnection(
                "Data Source=" + databasePath +
                ";Version=3;Pooling=False;"))
            {
                connection.Open();

                using (var command = new SQLiteCommand(
                    "PRAGMA integrity_check;",
                    connection))
                {
                    string result = Convert.ToString(
                        command.ExecuteScalar());

                    if (!string.Equals(
                        result,
                        "ok",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            "فشل التحقق من سلامة قاعدة البيانات: " +
                            result);
                    }
                }
            }
        }

        private static void SaveDatabasePath(string databasePath)
        {
            Directory.CreateDirectory(SettingsFolder);

            string temporaryFile = SettingsFile + ".tmp";

            File.WriteAllText(
                temporaryFile,
                Path.GetFullPath(databasePath),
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
    }
}
