
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;
using Ocore.desktop.Models;

namespace Ocore.desktop.Services
{
    public class CloudPharmacyService
    {
        private static readonly HttpClient Http = CreateHttpClient();

        private readonly string projectUrl;
        private readonly string publishableKey;
        private readonly SupabaseAuthService authService;
        private readonly PharmacySettingsService settingsService;

        public CloudPharmacyService(
            string supabaseUrl,
            string publishableKey,
            SupabaseAuthService authService,
            PharmacySettingsService settingsService)
        {
            if (string.IsNullOrWhiteSpace(supabaseUrl))
                throw new ArgumentException("Supabase URL is required.");

            if (string.IsNullOrWhiteSpace(publishableKey))
                throw new ArgumentException("Supabase key is required.");

            this.projectUrl = supabaseUrl.TrimEnd('/');
            this.publishableKey = publishableKey;
            this.authService = authService ??
                throw new ArgumentNullException(nameof(authService));
            this.settingsService = settingsService ??
                throw new ArgumentNullException(nameof(settingsService));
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

        public async Task<string> LinkPharmacyAsync(int localUserId)
        {
            PharmacySettings settings =
                settingsService.GetSettings(localUserId);

            string pharmacyName =
                (settings == null ? null : settings.PharmacyName);

            pharmacyName = (pharmacyName ?? string.Empty).Trim();

            if (pharmacyName.Length < 2 || pharmacyName.Length > 160)
            {
                throw new InvalidOperationException(
                    "اسم الصيدلية المحفوظ يجب أن يكون بين حرفين و160 حرفًا.");
            }

            SupabaseOwnerSession session =
                await authService.GetValidSessionAsync();

            if (session == null ||
                string.IsNullOrWhiteSpace(session.access_token) ||
                string.IsNullOrWhiteSpace(session.user_id))
            {
                throw new InvalidOperationException(
                    "جلسة الحساب السحابي غير صالحة. سجّل الدخول مرة أخرى.");
            }

            string existingPharmacyId =
                await FindExistingPharmacyAsync(session);

            if (!string.IsNullOrWhiteSpace(existingPharmacyId))
            {
                return
                    "هذا الحساب مرتبط بالفعل بصيدلية.\n" +
                    "معرّف الصيدلية: " + existingPharmacyId;
            }

            string pharmacyId =
                await CreatePharmacyAsync(session, pharmacyName);

            if (string.IsNullOrWhiteSpace(pharmacyId))
            {
                throw new InvalidOperationException(
                    "لم تُرجع قاعدة البيانات معرّف الصيدلية بعد الإنشاء.");
            }

            return
                "تم ربط الصيدلية بالحساب السحابي بنجاح.\n" +
                "اسم الصيدلية: " + pharmacyName + "\n" +
                "معرّف الصيدلية: " + pharmacyId;
        }

        private async Task<string> FindExistingPharmacyAsync(
            SupabaseOwnerSession session)
        {
            string endpoint =
                projectUrl +
                "/rest/v1/ocore_pharmacy_members" +
                "?select=pharmacy_id" +
                "&user_id=eq." +
                Uri.EscapeDataString(session.user_id) +
                "&limit=1";

            using (var request = CreateRequest(
                HttpMethod.Get,
                endpoint,
                session.access_token))
            using (HttpResponseMessage response =
                await Http.SendAsync(request))
            {
                string body =
                    await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                {
                    throw CreateRequestException(
                        "التحقق من ربط الحساب",
                        response.StatusCode,
                        body);
                }

                var rows =
                    Deserialize<List<CloudMembershipRow>>(body);

                if (rows == null || rows.Count == 0)
                    return null;

                return rows[0].pharmacy_id;
            }
        }

        private async Task<string> CreatePharmacyAsync(
            SupabaseOwnerSession session,
            string pharmacyName)
        {
            var payload = new CreatePharmacyRequest
            {
                p_pharmacy_name = pharmacyName
            };

            string endpoint =
                projectUrl +
                "/rest/v1/rpc/ocore_create_pharmacy";

            byte[] json = Serialize(payload);

            using (var request = CreateRequest(
                HttpMethod.Post,
                endpoint,
                session.access_token))
            {
                request.Content = new ByteArrayContent(json);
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
                        throw CreateRequestException(
                            "إنشاء وربط الصيدلية",
                            response.StatusCode,
                            body);
                    }

                    return Deserialize<string>(body);
                }
            }
        }

        private HttpRequestMessage CreateRequest(
            HttpMethod method,
            string endpoint,
            string accessToken)
        {
            var request = new HttpRequestMessage(method, endpoint);

            request.Headers.Add("apikey", publishableKey);
            request.Headers.Add(
                "Authorization",
                "Bearer " + accessToken);

            return request;
        }

        private static byte[] Serialize<T>(T value)
        {
            var serializer =
                new DataContractJsonSerializer(typeof(T));

            using (var stream = new System.IO.MemoryStream())
            {
                serializer.WriteObject(stream, value);
                return stream.ToArray();
            }
        }

        private static T Deserialize<T>(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return default(T);

            var serializer =
                new DataContractJsonSerializer(typeof(T));

            using (var stream = new System.IO.MemoryStream(
                Encoding.UTF8.GetBytes(json)))
            {
                return (T)serializer.ReadObject(stream);
            }
        }

        private static Exception CreateRequestException(
            string operation,
            HttpStatusCode statusCode,
            string responseBody)
        {
            return new InvalidOperationException(
                operation + " لم تكتمل.\n" +
                "HTTP: " + (int)statusCode + "\n" +
                "تفاصيل الخادم: " + responseBody);
        }

        [DataContract]
        private class CreatePharmacyRequest
        {
            [DataMember]
            public string p_pharmacy_name { get; set; }
        }

        [DataContract]
        private class CloudMembershipRow
        {
            [DataMember]
            public string pharmacy_id { get; set; }
        }
    }
}
