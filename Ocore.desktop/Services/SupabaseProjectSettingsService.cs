
using System;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;

namespace Ocore.desktop.Services
{
    public sealed class SupabaseProjectSettingsService
    {
        private readonly string settingsPath;

        public SupabaseProjectSettingsService()
        {
            string folder = Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "Ocore",
                "Cloud");

            Directory.CreateDirectory(folder);

            settingsPath = Path.Combine(
                folder,
                "supabase-project.bin");
        }

        public bool IsConfigured()
        {
            return File.Exists(settingsPath);
        }

        public SupabaseProjectSettings Load()
        {
            if (!File.Exists(settingsPath))
                return null;

            try
            {
                byte[] encrypted = File.ReadAllBytes(settingsPath);

                byte[] clear = ProtectedData.Unprotect(
                    encrypted,
                    null,
                    DataProtectionScope.CurrentUser);

                using (var stream = new MemoryStream(clear))
                {
                    var serializer =
                        new DataContractJsonSerializer(
                            typeof(SupabaseProjectSettings));

                    var settings =
                        (SupabaseProjectSettings)
                        serializer.ReadObject(stream);

                    Validate(settings);

                    return settings;
                }
            }
            catch (CryptographicException)
            {
                throw new InvalidOperationException(
                    "تعذر فك حماية إعدادات السحابة لهذا المستخدم.");
            }
            catch (SerializationException)
            {
                throw new InvalidOperationException(
                    "ملف إعدادات السحابة تالف.");
            }
        }

        public void Save(
            string projectUrl,
            string publishableKey)
        {
            var settings = new SupabaseProjectSettings
            {
                ProjectUrl = NormalizeProjectUrl(projectUrl),
                PublishableKey = (publishableKey ?? string.Empty).Trim(),
                SavedAtUtc = DateTime.UtcNow
            };

            Validate(settings);

            byte[] clear;

            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(
                    typeof(SupabaseProjectSettings))
                    .WriteObject(stream, settings);

                clear = stream.ToArray();
            }

            byte[] encrypted = ProtectedData.Protect(
                clear,
                null,
                DataProtectionScope.CurrentUser);

            string tempPath = settingsPath + ".tmp";

            try
            {
                File.WriteAllBytes(tempPath, encrypted);

                if (File.Exists(settingsPath))
                {
                    File.Replace(tempPath, settingsPath, null);
                }
                else
                {
                    File.Move(tempPath, settingsPath);
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }

        public void Delete()
        {
            if (File.Exists(settingsPath))
                File.Delete(settingsPath);
        }

        public static string NormalizeProjectUrl(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException(
                    "أدخل رابط مشروع Supabase.");

            string normalized = value.Trim().TrimEnd('/');

            Uri uri;

            if (!Uri.TryCreate(
                normalized,
                UriKind.Absolute,
                out uri))
            {
                throw new ArgumentException(
                    "رابط مشروع Supabase غير صالح.");
            }

            if (uri.Scheme != Uri.UriSchemeHttps ||
                string.IsNullOrWhiteSpace(uri.Host) ||
                !string.IsNullOrEmpty(uri.UserInfo) ||
                !string.IsNullOrEmpty(uri.Query) ||
                !string.IsNullOrEmpty(uri.Fragment) ||
                uri.AbsolutePath != "/")
            {
                throw new ArgumentException(
                    "يجب إدخال رابط المشروع الأساسي باستخدام HTTPS فقط.");
            }

            return uri.GetLeftPart(UriPartial.Authority);
        }

        private static void Validate(
            SupabaseProjectSettings settings)
        {
            if (settings == null)
                throw new InvalidOperationException(
                    "إعدادات السحابة غير موجودة.");

            settings.ProjectUrl =
                NormalizeProjectUrl(settings.ProjectUrl);

            if (string.IsNullOrWhiteSpace(
                settings.PublishableKey))
            {
                throw new InvalidOperationException(
                    "مفتاح Supabase غير موجود.");
            }

            if (settings.PublishableKey.Length > 4096)
            {
                throw new InvalidOperationException(
                    "مفتاح Supabase غير صالح.");
            }
        }
    }

    [DataContract]
    public sealed class SupabaseProjectSettings
    {
        [DataMember]
        public string ProjectUrl { get; set; }

        [DataMember]
        public string PublishableKey { get; set; }

        [DataMember]
        public DateTime SavedAtUtc { get; set; }
    }
}
