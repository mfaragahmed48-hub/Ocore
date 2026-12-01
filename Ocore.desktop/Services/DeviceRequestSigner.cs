
using System;
using System.IO;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;

namespace Ocore.desktop.Services
{
    public sealed class DeviceRequestSigner
    {
        private readonly string statePath;

        public DeviceRequestSigner()
        {
            string folder = Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "Ocore",
                "Device");

            statePath = Path.Combine(folder, "enrollment.bin");
        }

        public DeviceRequestHeaders CreateHeaders(
            HttpMethod method,
            Uri requestUri,
            string pharmacyId,
            byte[] body)
        {
            if (method == null)
                throw new ArgumentNullException(nameof(method));

            if (requestUri == null || !requestUri.IsAbsoluteUri ||
                requestUri.Scheme != Uri.UriSchemeHttps)
                throw new ArgumentException(
                    "يجب استخدام عنوان HTTPS صالح.");

            Guid pharmacyGuid;
            if (!Guid.TryParse(pharmacyId, out pharmacyGuid))
                throw new ArgumentException(
                    "معرّف الصيدلية غير صالح.");

            if (body == null)
                body = new byte[0];

            if (body.Length > 1024 * 1024)
                throw new ArgumentException(
                    "حجم الطلب يتجاوز الحد المسموح.");

            DeviceState state = LoadState();

            if (state == null ||
                string.IsNullOrWhiteSpace(state.installation_id) ||
                string.IsNullOrWhiteSpace(state.pharmacy_id) ||
                string.IsNullOrWhiteSpace(state.device_secret))
            {
                throw new InvalidOperationException(
                    "يجب اعتماد هذا الجهاز أولًا.");
            }

            if (!string.Equals(
                state.pharmacy_id,
                pharmacyGuid.ToString("D"),
                StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "الجهاز غير مرتبط بهذه الصيدلية.");
            }

            byte[] secret;

            try
            {
                secret = Convert.FromBase64String(
                    state.device_secret);
            }
            catch (FormatException)
            {
                throw new InvalidOperationException(
                    "مفتاح الجهاز المحلي غير صالح.");
            }

            if (secret.Length != 32)
                throw new InvalidOperationException(
                    "طول مفتاح الجهاز غير صالح.");

            string timestamp = DateTimeOffset.UtcNow
                .ToUnixTimeSeconds()
                .ToString(
                    System.Globalization.CultureInfo.InvariantCulture);

            byte[] nonceBytes = new byte[32];

            using (var random = new RNGCryptoServiceProvider())
            {
                random.GetBytes(nonceBytes);
            }

            string nonce = Base64UrlEncode(nonceBytes);

            string bodyHash;

            using (SHA256 sha256 = SHA256.Create())
            {
                bodyHash = ToHex(sha256.ComputeHash(body));
            }

            string canonical = string.Join("\n", new[]
            {
                method.Method.ToUpperInvariant(),
                requestUri.AbsolutePath,
                pharmacyGuid.ToString("D").ToLowerInvariant(),
                Guid.Parse(state.installation_id)
                    .ToString("D").ToLowerInvariant(),
                timestamp,
                nonce,
                bodyHash
            });

            byte[] signature;

            using (var hmac = new HMACSHA256(secret))
            {
                signature = hmac.ComputeHash(
                    Encoding.UTF8.GetBytes(canonical));
            }

            return new DeviceRequestHeaders
            {
                PharmacyId = pharmacyGuid.ToString("D"),
                InstallationId = state.installation_id,
                Timestamp = timestamp,
                Nonce = nonce,
                Signature = Base64UrlEncode(signature)
            };
        }

        private DeviceState LoadState()
        {
            if (!File.Exists(statePath))
                return null;

            try
            {
                byte[] encrypted = File.ReadAllBytes(statePath);

                byte[] clear = ProtectedData.Unprotect(
                    encrypted,
                    null,
                    DataProtectionScope.CurrentUser);

                using (var stream = new MemoryStream(clear))
                {
                    return (DeviceState)
                        new DataContractJsonSerializer(
                            typeof(DeviceState))
                        .ReadObject(stream);
                }
            }
            catch (CryptographicException)
            {
                throw new InvalidOperationException(
                    "تعذر فك حماية ملف اعتماد الجهاز.");
            }
            catch (SerializationException)
            {
                throw new InvalidOperationException(
                    "ملف اعتماد الجهاز تالف.");
            }
        }

        private static string Base64UrlEncode(byte[] value)
        {
            return Convert.ToBase64String(value)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        private static string ToHex(byte[] value)
        {
            var builder = new StringBuilder(value.Length * 2);

            foreach (byte b in value)
                builder.Append(b.ToString("x2"));

            return builder.ToString();
        }

        [DataContract]
        private sealed class DeviceState
        {
            [DataMember]
            public string installation_id { get; set; }

            [DataMember]
            public string pharmacy_id { get; set; }

            [DataMember]
            public string device_secret { get; set; }
        }
    }

    public sealed class DeviceRequestHeaders
    {
        public string PharmacyId { get; set; }

        public string InstallationId { get; set; }

        public string Timestamp { get; set; }

        public string Nonce { get; set; }

        public string Signature { get; set; }
    }
}
