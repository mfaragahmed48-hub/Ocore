
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;

namespace Ocore.desktop.Services
{
    public sealed class DeviceAuthenticationService
    {
        private static readonly HttpClient Http = CreateHttpClient();

        private readonly string projectUrl;
        private readonly string publishableKey;
        private readonly DeviceRequestSigner signer;

        public DeviceAuthenticationService(
            string projectUrl,
            string publishableKey)
        {
            if (string.IsNullOrWhiteSpace(projectUrl))
                throw new ArgumentException("Supabase URL is required.");

            if (string.IsNullOrWhiteSpace(publishableKey))
                throw new ArgumentException("Supabase key is required.");

            this.projectUrl = projectUrl.TrimEnd('/');
            this.publishableKey = publishableKey.Trim();

            signer = new DeviceRequestSigner();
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

        public async Task<DeviceAuthenticationResult> AuthenticateAsync(
            string pharmacyId,
            byte[] body)
        {
            if (string.IsNullOrWhiteSpace(pharmacyId))
                throw new ArgumentException(
                    "معرّف الصيدلية مطلوب.");

            if (body == null)
                body = new byte[0];

            if (body.Length > 1024 * 1024)
                throw new ArgumentException(
                    "حجم الطلب يتجاوز الحد المسموح.");

            Uri requestUri = new Uri(
                projectUrl + "/functions/v1/ocore-device-auth");

            DeviceRequestHeaders signedHeaders =
                signer.CreateHeaders(
                    HttpMethod.Post,
                    requestUri,
                    pharmacyId,
                    body);

            using (var request = new HttpRequestMessage(
                HttpMethod.Post,
                requestUri))
            {
                request.Headers.Add("apikey", publishableKey);

                request.Headers.Add(
                    "X-Ocore-Pharmacy-Id",
                    signedHeaders.PharmacyId);

                request.Headers.Add(
                    "X-Ocore-Installation-Id",
                    signedHeaders.InstallationId);

                request.Headers.Add(
                    "X-Ocore-Timestamp",
                    signedHeaders.Timestamp);

                request.Headers.Add(
                    "X-Ocore-Nonce",
                    signedHeaders.Nonce);

                request.Headers.Add(
                    "X-Ocore-Signature",
                    signedHeaders.Signature);

                request.Content = new ByteArrayContent(body);

                request.Content.Headers.ContentType =
                    new System.Net.Http.Headers.MediaTypeHeaderValue(
                        "application/json");

                using (HttpResponseMessage response =
                    await Http.SendAsync(request))
                {
                    string responseBody =
                        await response.Content.ReadAsStringAsync();

                    if (!response.IsSuccessStatusCode)
                    {
                        throw new InvalidOperationException(
                            "فشل التحقق من هوية الجهاز. HTTP " +
                            (int)response.StatusCode +
                            "\n" + responseBody);
                    }

                    DeviceAuthenticationResponse result =
                        Deserialize<DeviceAuthenticationResponse>(
                            responseBody);

                    if (result == null ||
                        !result.authenticated ||
                        !string.Equals(
                            result.pharmacy_id,
                            signedHeaders.PharmacyId,
                            StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(
                            result.installation_id,
                            signedHeaders.InstallationId,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            "استجابة مصادقة الجهاز غير صالحة.");
                    }

                    return new DeviceAuthenticationResult(
                        result.pharmacy_id,
                        result.installation_id,
                        result.timestamp);
                }
            }
        }

        private static T Deserialize<T>(string json)
        {
            using (var stream = new MemoryStream(
                Encoding.UTF8.GetBytes(json)))
            {
                return (T)new DataContractJsonSerializer(
                    typeof(T)).ReadObject(stream);
            }
        }
    }

    [DataContract]
    internal sealed class DeviceAuthenticationResponse
    {
        [DataMember]
        public bool authenticated { get; set; }

        [DataMember]
        public string pharmacy_id { get; set; }

        [DataMember]
        public string installation_id { get; set; }

        [DataMember]
        public long timestamp { get; set; }
    }

    public sealed class DeviceAuthenticationResult
    {
        public string PharmacyId { get; private set; }

        public string InstallationId { get; private set; }

        public long Timestamp { get; private set; }

        public DeviceAuthenticationResult(
            string pharmacyId,
            string installationId,
            long timestamp)
        {
            PharmacyId = pharmacyId;
            InstallationId = installationId;
            Timestamp = timestamp;
        }
    }
}
