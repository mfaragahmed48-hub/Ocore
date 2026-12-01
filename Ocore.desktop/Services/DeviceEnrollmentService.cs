
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Ocore.desktop.Services
{
    public sealed class DeviceEnrollmentService
    {
        private static readonly HttpClient Http = CreateHttpClient();
        private readonly string projectUrl;
        private readonly string publishableKey;
        private readonly string statePath;
        private readonly SupabaseAuthService authService;

        public DeviceEnrollmentService(
            string projectUrl,
            string publishableKey,
            SupabaseAuthService authService)
        {
            if (string.IsNullOrWhiteSpace(projectUrl))
                throw new ArgumentException("Supabase URL is required.");

            if (string.IsNullOrWhiteSpace(publishableKey))
                throw new ArgumentException("Supabase key is required.");

            this.projectUrl = projectUrl.TrimEnd('/');
            this.publishableKey = publishableKey;
            this.authService = authService ??
                throw new ArgumentNullException(nameof(authService));

            string folder = Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "Ocore", "Device");

            Directory.CreateDirectory(folder);
            statePath = Path.Combine(folder, "enrollment.bin");
        }

        private static HttpClient CreateHttpClient()
        {
            ServicePointManager.SecurityProtocol =
                SecurityProtocolType.Tls12;

            return new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
        }

        public async Task<DeviceEnrollmentResult> EnrollAsync(
            string pharmacyId)
        {
            Guid pharmacyGuid;

            if (!Guid.TryParse(pharmacyId, out pharmacyGuid))
                throw new ArgumentException("معرّف الصيدلية غير صالح.");

            SupabaseOwnerSession session =
                await authService.GetValidSessionAsync();

            if (session == null ||
                string.IsNullOrWhiteSpace(session.access_token) ||
                string.IsNullOrWhiteSpace(session.user_id))
            {
                throw new InvalidOperationException(
                    "سجّل الدخول إلى الحساب السحابي أولًا.");
            }

            DeviceEnrollmentState state = LoadState();

            if (state == null)
            {
                state = new DeviceEnrollmentState
                {
                    installation_id = Guid.NewGuid().ToString("D"),
                    pharmacy_id = pharmacyGuid.ToString("D")
                };

                SaveState(state);
            }
            else if (!string.Equals(
                state.pharmacy_id,
                pharmacyGuid.ToString("D"),
                StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "هذا الجهاز مرتبط محليًا بصيدلية أخرى.");
            }

            if (!string.IsNullOrWhiteSpace(state.device_secret))
            {
                return new DeviceEnrollmentResult(
                    state.installation_id, true);
            }

            var payload = new EnrollmentRequest
            {
                pharmacy_id = pharmacyGuid.ToString("D"),
                installation_id = state.installation_id
            };

            using (var request = new HttpRequestMessage(
                HttpMethod.Post,
                projectUrl + "/functions/v1/ocore-device-enroll"))
            {
                request.Headers.Add("apikey", publishableKey);
                request.Headers.Add(
                    "Authorization",
                    "Bearer " + session.access_token);

                request.Content =
                    new ByteArrayContent(Serialize(payload));

                request.Content.Headers.ContentType =
                    new System.Net.Http.Headers.MediaTypeHeaderValue(
                        "application/json");

                using (HttpResponseMessage response =
                    await Http.SendAsync(request))
                {
                    string body =
                        await response.Content.ReadAsStringAsync();

                    if (!response.IsSuccessStatusCode)
                    {
                        throw new InvalidOperationException(
                            "اعتماد الجهاز لم يكتمل. HTTP " +
                            (int)response.StatusCode + "\n" + body);
                    }

                    EnrollmentResponse result =
                        Deserialize<EnrollmentResponse>(body);

                    if (result == null ||
                        string.IsNullOrWhiteSpace(result.device_secret) ||
                        !string.Equals(
                            result.installation_id,
                            state.installation_id,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            "استجابة اعتماد الجهاز غير صالحة.");
                    }

                    state.device_secret = result.device_secret;
                    SaveState(state);

                    return new DeviceEnrollmentResult(
                        state.installation_id, false);
                }
            }
        }

        public bool IsEnrolled()
        {
            DeviceEnrollmentState state = LoadState();

            return state != null &&
                !string.IsNullOrWhiteSpace(state.installation_id) &&
                !string.IsNullOrWhiteSpace(state.pharmacy_id) &&
                !string.IsNullOrWhiteSpace(state.device_secret);
        }

        private DeviceEnrollmentState LoadState()
        {
            if (!File.Exists(statePath))
                return null;

            try
            {
                byte[] clear = ProtectedData.Unprotect(
                    File.ReadAllBytes(statePath),
                    null,
                    DataProtectionScope.CurrentUser);

                using (var stream = new MemoryStream(clear))
                {
                    return (DeviceEnrollmentState)
                        new DataContractJsonSerializer(
                            typeof(DeviceEnrollmentState))
                        .ReadObject(stream);
                }
            }
            catch (CryptographicException)
            {
                throw new InvalidOperationException(
                    "تعذر فك حماية ملف الجهاز. لم يتم حذفه.");
            }
            catch (SerializationException)
            {
                throw new InvalidOperationException(
                    "ملف اعتماد الجهاز تالف.");
            }
        }

        private void SaveState(DeviceEnrollmentState state)
        {
            byte[] clear = Serialize(state);

            byte[] encrypted = ProtectedData.Protect(
                clear,
                null,
                DataProtectionScope.CurrentUser);

            string temp = statePath + ".tmp";

            File.WriteAllBytes(temp, encrypted);

            if (File.Exists(statePath))
                File.Replace(temp, statePath, null);
            else
                File.Move(temp, statePath);
        }

        private static byte[] Serialize<T>(T value)
        {
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T))
                    .WriteObject(stream, value);

                return stream.ToArray();
            }
        }

        private static T Deserialize<T>(string json)
        {
            using (var stream = new MemoryStream(
                Encoding.UTF8.GetBytes(json)))
            {
                return (T)new DataContractJsonSerializer(typeof(T))
                    .ReadObject(stream);
            }
        }

        [DataContract]
        private sealed class EnrollmentRequest
        {
            [DataMember]
            public string pharmacy_id { get; set; }

            [DataMember]
            public string installation_id { get; set; }
        }

        [DataContract]
        private sealed class EnrollmentResponse
        {
            [DataMember]
            public string installation_id { get; set; }

            [DataMember]
            public string device_secret { get; set; }
        }

        [DataContract]
        private sealed class DeviceEnrollmentState
        {
            [DataMember]
            public string installation_id { get; set; }

            [DataMember]
            public string pharmacy_id { get; set; }

            [DataMember]
            public string device_secret { get; set; }
        }
    }

    public sealed class DeviceEnrollmentResult
    {
        public string InstallationId { get; private set; }

        public bool WasAlreadyEnrolled { get; private set; }

        public DeviceEnrollmentResult(
            string installationId,
            bool wasAlreadyEnrolled)
        {
            InstallationId = installationId;
            WasAlreadyEnrolled = wasAlreadyEnrolled;
        }
    }
}
