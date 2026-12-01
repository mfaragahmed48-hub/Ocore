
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
    public sealed class SupabaseAuthService
    {
        private static readonly HttpClient Http = CreateHttpClient();

        private readonly string projectUrl;
        private readonly string publishableKey;
        private readonly string sessionDirectory;
        private readonly string sessionFile;

        public SupabaseAuthService(
            string projectUrl,
            string publishableKey)
        {
            if (string.IsNullOrWhiteSpace(projectUrl))
                throw new ArgumentException("Supabase URL is required.");

            if (string.IsNullOrWhiteSpace(publishableKey))
                throw new ArgumentException("Supabase publishable key is required.");

            this.projectUrl = projectUrl.TrimEnd('/');
            this.publishableKey = publishableKey.Trim();

            sessionDirectory = Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "Ocore",
                "Supabase");

            sessionFile = Path.Combine(
                sessionDirectory,
                "owner-session.bin");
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

        public async Task<SupabaseAuthResult> SignInAsync(
            string email,
            string password)
        {
            ValidateCredentials(email, password);

            var request = new SupabaseSignInRequest
            {
                email = email.Trim(),
                password = password
            };

            SupabaseAuthResult result =
                await SendAuthRequestAsync<SupabaseAuthResult>(
                    "/auth/v1/token?grant_type=password",
                    request);

            if (result == null ||
                string.IsNullOrWhiteSpace(result.access_token))
            {
                throw new SupabaseAuthException(
                    "لم يتم استلام جلسة تسجيل دخول صالحة.");
            }

            SaveSession(result, email.Trim());

            return result;
        }

        public async Task<SupabaseAuthResult> SignUpAsync(
            string email,
            string password)
        {
            ValidateCredentials(email, password);

            var request = new SupabaseSignInRequest
            {
                email = email.Trim(),
                password = password
            };

            SupabaseAuthResult result =
                await SendAuthRequestAsync<SupabaseAuthResult>(
                    "/auth/v1/signup",
                    request);

            if (result != null &&
                !string.IsNullOrWhiteSpace(result.access_token))
            {
                SaveSession(result, email.Trim());
            }

            return result;
        }

        public SupabaseOwnerSession LoadSession()
        {
            if (!File.Exists(sessionFile))
                return null;

            try
            {
                byte[] encrypted = File.ReadAllBytes(sessionFile);

                byte[] decrypted = ProtectedData.Unprotect(
                    encrypted,
                    null,
                    DataProtectionScope.CurrentUser);

                return Deserialize<SupabaseOwnerSession>(decrypted);
            }
            catch (CryptographicException)
            {
                DeleteLocalSession();
                return null;
            }
            catch (IOException)
            {
                return null;
            }
            catch (SerializationException)
            {
                DeleteLocalSession();
                return null;
            }
        }

        public void DeleteLocalSession()
        {
            if (File.Exists(sessionFile))
                File.Delete(sessionFile);
        }

        public async Task<SupabaseOwnerSession> GetValidSessionAsync()
        {
            SupabaseOwnerSession session = LoadSession();

            if (session == null)
                return null;

            if (string.IsNullOrWhiteSpace(session.refresh_token))
                return null;

            if (DateTimeOffset.UtcNow < session.expires_at)
                return session;

            SupabaseAuthResult refreshed =
                await RefreshSessionAsync(session.refresh_token);

            return new SupabaseOwnerSession
            {
                access_token = refreshed.access_token,
                refresh_token = refreshed.refresh_token,
                token_type = refreshed.token_type,
                email = refreshed.user != null
                    ? refreshed.user.email
                    : session.email,
                user_id = refreshed.user != null
                    ? refreshed.user.id
                    : session.user_id,
                expires_at = CalculateExpiry(refreshed.expires_in)
            };
        }

        public async Task<SupabaseAuthResult> RefreshSessionAsync(
            string refreshToken)
        {
            if (string.IsNullOrWhiteSpace(refreshToken))
                throw new ArgumentException("Refresh token is required.");

            var request = new SupabaseRefreshRequest
            {
                refresh_token = refreshToken
            };

            SupabaseAuthResult result =
                await SendAuthRequestAsync<SupabaseAuthResult>(
                    "/auth/v1/token?grant_type=refresh_token",
                    request);

            if (result == null ||
                string.IsNullOrWhiteSpace(result.access_token) ||
                string.IsNullOrWhiteSpace(result.refresh_token))
            {
                throw new SupabaseAuthException(
                    "تعذر تجديد جلسة تسجيل الدخول.");
            }

            string email = result.user != null
                ? result.user.email
                : null;

            SaveSession(result, email);

            return result;
        }

        public async Task SignOutAsync()
        {
            SupabaseOwnerSession session = LoadSession();

            if (session == null)
            {
                DeleteLocalSession();
                return;
            }

            try
            {
                using (var request = new HttpRequestMessage(
                    HttpMethod.Post,
                    projectUrl + "/auth/v1/logout"))
                {
                    request.Headers.Add("apikey", publishableKey);
                    request.Headers.Add(
                        "Authorization",
                        "Bearer " + session.access_token);

                    using (HttpResponseMessage response =
                        await Http.SendAsync(request))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string error =
                                await response.Content.ReadAsStringAsync();

                            throw CreateAuthException(
                                response.StatusCode,
                                error);
                        }
                    }
                }
            }
            finally
            {
                DeleteLocalSession();
            }
        }

        private async Task<T> SendAuthRequestAsync<T>(
            string endpoint,
            object body)
        {
            byte[] json = Serialize(body);

            using (var request = new HttpRequestMessage(
                HttpMethod.Post,
                projectUrl + endpoint))
            {
                request.Headers.Add("apikey", publishableKey);

                request.Content = new ByteArrayContent(json);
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
                        throw CreateAuthException(
                            response.StatusCode,
                            responseBody);
                    }

                    if (string.IsNullOrWhiteSpace(responseBody))
                        return default(T);

                    return Deserialize<T>(
                        Encoding.UTF8.GetBytes(responseBody));
                }
            }
        }

        private void SaveSession(
            SupabaseAuthResult result,
            string email)
        {
            if (result == null ||
                string.IsNullOrWhiteSpace(result.access_token) ||
                string.IsNullOrWhiteSpace(result.refresh_token))
            {
                throw new SupabaseAuthException(
                    "بيانات جلسة Supabase غير مكتملة.");
            }

            var session = new SupabaseOwnerSession
            {
                access_token = result.access_token,
                refresh_token = result.refresh_token,
                token_type = result.token_type,
                email = result.user != null &&
                        !string.IsNullOrWhiteSpace(result.user.email)
                    ? result.user.email
                    : email,
                user_id = result.user != null
                    ? result.user.id
                    : null,
                expires_at = CalculateExpiry(result.expires_in)
            };

            byte[] serialized = Serialize(session);

            byte[] encrypted = ProtectedData.Protect(
                serialized,
                null,
                DataProtectionScope.CurrentUser);

            Directory.CreateDirectory(sessionDirectory);

            string temporaryFile = sessionFile + ".tmp";
            string backupFile = sessionFile + ".bak";

            File.WriteAllBytes(temporaryFile, encrypted);

            try
            {
                if (File.Exists(sessionFile))
                {
                    if (File.Exists(backupFile))
                        File.Delete(backupFile);

                    File.Replace(
                        temporaryFile,
                        sessionFile,
                        backupFile);

                    if (File.Exists(backupFile))
                        File.Delete(backupFile);
                }
                else
                {
                    File.Move(temporaryFile, sessionFile);
                }
            }
            catch
            {
                if (File.Exists(temporaryFile))
                    File.Delete(temporaryFile);

                if (!File.Exists(sessionFile) &&
                    File.Exists(backupFile))
                {
                    File.Move(backupFile, sessionFile);
                }

                throw;
            }
        }

        private static DateTimeOffset CalculateExpiry(
            long expiresIn)
        {
            if (expiresIn <= 0)
                expiresIn = 3600;

            return DateTimeOffset.UtcNow.AddSeconds(
                Math.Max(1, expiresIn - 60));
        }

        private static void ValidateCredentials(
            string email,
            string password)
        {
            if (string.IsNullOrWhiteSpace(email))
                throw new ArgumentException("البريد الإلكتروني مطلوب.");

            if (string.IsNullOrWhiteSpace(password))
                throw new ArgumentException("كلمة المرور مطلوبة.");
        }

        private static byte[] Serialize<T>(T value)
        {
            var serializer = new DataContractJsonSerializer(
                typeof(T));

            using (var stream = new MemoryStream())
            {
                serializer.WriteObject(stream, value);
                return stream.ToArray();
            }
        }

        private static T Deserialize<T>(byte[] data)
        {
            var serializer = new DataContractJsonSerializer(
                typeof(T));

            using (var stream = new MemoryStream(data))
            {
                return (T)serializer.ReadObject(stream);
            }
        }

        private static SupabaseAuthException CreateAuthException(
            HttpStatusCode statusCode,
            string responseBody)
        {
            string message = "حدث خطأ أثناء الاتصال بخدمة Supabase.";

            try
            {
                SupabaseErrorResponse error =
                    Deserialize<SupabaseErrorResponse>(
                        Encoding.UTF8.GetBytes(responseBody));

                if (!string.IsNullOrWhiteSpace(error.msg))
                    message = error.msg;
                else if (!string.IsNullOrWhiteSpace(error.message))
                    message = error.message;
                else if (!string.IsNullOrWhiteSpace(error.error_description))
                    message = error.error_description;
                else if (!string.IsNullOrWhiteSpace(error.error))
                    message = error.error;
            }
            catch
            {
                // Keep the safe generic message.
            }

            return new SupabaseAuthException(
                message,
                statusCode);
        }
    }

    [DataContract]
    public class SupabaseOwnerSession
    {
        [DataMember]
        public string access_token { get; set; }

        [DataMember]
        public string refresh_token { get; set; }

        [DataMember]
        public string token_type { get; set; }

        [DataMember]
        public string email { get; set; }

        [DataMember]
        public string user_id { get; set; }

        [DataMember]
        public DateTimeOffset expires_at { get; set; }
    }

    [DataContract]
    public class SupabaseAuthResult
    {
        [DataMember]
        public string access_token { get; set; }

        [DataMember]
        public string refresh_token { get; set; }

        [DataMember]
        public string token_type { get; set; }

        [DataMember]
        public long expires_in { get; set; }

        [DataMember]
        public SupabaseAuthUser user { get; set; }
    }

    [DataContract]
    public class SupabaseAuthUser
    {
        [DataMember]
        public string id { get; set; }

        [DataMember]
        public string email { get; set; }
    }

    [DataContract]
    internal class SupabaseSignInRequest
    {
        [DataMember]
        public string email { get; set; }

        [DataMember]
        public string password { get; set; }
    }

    [DataContract]
    internal class SupabaseRefreshRequest
    {
        [DataMember]
        public string refresh_token { get; set; }
    }

    [DataContract]
    internal class SupabaseErrorResponse
    {
        [DataMember]
        public string msg { get; set; }

        [DataMember]
        public string message { get; set; }

        [DataMember]
        public string error { get; set; }

        [DataMember]
        public string error_description { get; set; }
    }

    public class SupabaseAuthException : Exception
    {
        public HttpStatusCode? StatusCode { get; private set; }

        public SupabaseAuthException(string message)
            : base(message)
        {
        }

        public SupabaseAuthException(
            string message,
            HttpStatusCode statusCode)
            : base(message)
        {
            StatusCode = statusCode;
        }
    }
}
