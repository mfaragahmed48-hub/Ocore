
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

        private const string RedirectUri = "ocore://auth/callback";
        private const int PkceValidityHours = 24;

        private readonly string projectUrl;
        private readonly string publishableKey;
        private readonly string sessionDirectory;
        private readonly string sessionFile;
        private readonly string pendingPkceFile;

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

            string projectFolder = GetProjectFolderName(
                this.projectUrl);

            sessionDirectory = Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "Ocore",
                "Supabase",
                projectFolder);

            sessionFile = Path.Combine(
                sessionDirectory,
                "owner-session.bin");

            pendingPkceFile = Path.Combine(
                sessionDirectory,
                "pending-pkce.bin");
        }

        // إنشاء مجلد مستقل لكل مشروع Supabase.
        // يعتمد على عنوان المشروع وليس المفتاح حتى يمكن تغيير المفتاح
        // دون فقدان جلسة الحساب الخاصة بالمشروع نفسه.
        private static string GetProjectFolderName(string url)
        {
            Uri uri;

            if (!Uri.TryCreate(
                url,
                UriKind.Absolute,
                out uri) ||
                uri.Scheme != Uri.UriSchemeHttps ||
                string.IsNullOrWhiteSpace(uri.Host))
            {
                throw new ArgumentException(
                    "Supabase project URL is invalid.");
            }

            string normalizedUrl =
                uri.GetLeftPart(UriPartial.Authority)
                   .TrimEnd('/')
                   .ToLowerInvariant();

            byte[] input = Encoding.UTF8.GetBytes(normalizedUrl);
            byte[] hash;

            using (SHA256 sha256 = SHA256.Create())
            {
                hash = sha256.ComputeHash(input);
            }

            var builder = new StringBuilder(hash.Length * 2);

            foreach (byte value in hash)
            {
                builder.Append(value.ToString("x2"));
            }

            return builder.ToString();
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
                string.IsNullOrWhiteSpace(result.access_token) ||
                string.IsNullOrWhiteSpace(result.refresh_token))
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

            string verifier = GenerateRandomToken(32);
            string challenge = GenerateCodeChallenge(verifier);
            string state = GenerateRandomToken(32);

            SavePendingPkce(verifier, state);

            var request = new SupabaseSignUpRequest
            {
                email = email.Trim(),
                password = password
            };

            string redirectWithState =
                RedirectUri + "?state=" +
                Uri.EscapeDataString(state);

            string endpoint =
                "/auth/v1/signup?redirect_to=" +
                Uri.EscapeDataString(redirectWithState) +
                "&code_challenge=" +
                Uri.EscapeDataString(challenge) +
                "&code_challenge_method=s256";

            try
            {
                SupabaseAuthResult result =
                    await SendAuthRequestAsync<SupabaseAuthResult>(
                        endpoint,
                        request);

                if (result != null &&
                    !string.IsNullOrWhiteSpace(result.access_token) &&
                    !string.IsNullOrWhiteSpace(result.refresh_token))
                {
                    SaveSession(result, email.Trim());
                    DeletePendingPkce();
                }

                return result;
            }
            catch
            {
                DeletePendingPkce();
                throw;
            }
        }

        public async Task<SupabaseAuthResult> ExchangeCodeForSessionAsync(
            string authCode,
            string returnedState)
        {
            if (string.IsNullOrWhiteSpace(authCode) ||
                authCode.Length > 4096)
            {
                throw new SupabaseAuthException(
                    "رمز التحقق غير صالح.");
            }

            if (string.IsNullOrWhiteSpace(returnedState) ||
                returnedState.Length > 256)
            {
                throw new SupabaseAuthException(
                    "بيانات التحقق من العودة غير صالحة.");
            }

            PendingPkceData pending = LoadPendingPkce();

            if (pending == null ||
                string.IsNullOrWhiteSpace(pending.code_verifier) ||
                string.IsNullOrWhiteSpace(pending.state))
            {
                throw new SupabaseAuthException(
                    "لم يتم العثور على بيانات عملية التحقق المحلية. " +
                    "يرجى بدء التسجيل من جديد.");
            }

            if (pending.expires_at_utc <= DateTimeOffset.UtcNow)
            {
                DeletePendingPkce();

                throw new SupabaseAuthException(
                    "انتهت صلاحية عملية التسجيل. يرجى بدء التسجيل من جديد.");
            }

            if (!FixedTimeEquals(pending.state, returnedState))
            {
                throw new SupabaseAuthException(
                    "فشل التحقق الأمني من رابط العودة.");
            }

            DeletePendingPkce();

            var request = new SupabasePkceExchangeRequest
            {
                auth_code = authCode,
                code_verifier = pending.code_verifier
            };

            SupabaseAuthResult result =
                await SendAuthRequestAsync<SupabaseAuthResult>(
                    "/auth/v1/token?grant_type=pkce",
                    request);

            if (result == null ||
                string.IsNullOrWhiteSpace(result.access_token) ||
                string.IsNullOrWhiteSpace(result.refresh_token))
            {
                throw new SupabaseAuthException(
                    "لم يتم استلام جلسة صالحة بعد تأكيد البريد.");
            }

            string email = result.user != null
                ? result.user.email
                : null;

            SaveSession(result, email);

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
            catch (SerializationException)
            {
                DeleteLocalSession();
                return null;
            }
            catch (IOException)
            {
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
                throw new ArgumentException(
                    "Refresh token is required.");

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

        private static string GenerateRandomToken(int byteCount)
        {
            byte[] randomBytes = new byte[byteCount];

            using (var generator = new RNGCryptoServiceProvider())
            {
                generator.GetBytes(randomBytes);
            }

            return Base64UrlEncode(randomBytes);
        }

        private static string GenerateCodeChallenge(string verifier)
        {
            byte[] verifierBytes =
                Encoding.ASCII.GetBytes(verifier);

            using (SHA256 sha256 = SHA256.Create())
            {
                byte[] hash = sha256.ComputeHash(verifierBytes);
                return Base64UrlEncode(hash);
            }
        }

        private static string Base64UrlEncode(byte[] value)
        {
            return Convert.ToBase64String(value)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        private static bool FixedTimeEquals(
            string first,
            string second)
        {
            if (first == null || second == null)
                return false;

            byte[] firstBytes = Encoding.UTF8.GetBytes(first);
            byte[] secondBytes = Encoding.UTF8.GetBytes(second);

            int difference = firstBytes.Length ^ secondBytes.Length;
            int maxLength = Math.Max(
                firstBytes.Length,
                secondBytes.Length);

            for (int i = 0; i < maxLength; i++)
            {
                byte a = i < firstBytes.Length
                    ? firstBytes[i]
                    : (byte)0;

                byte b = i < secondBytes.Length
                    ? secondBytes[i]
                    : (byte)0;

                difference |= a ^ b;
            }

            return difference == 0;
        }

        private void SavePendingPkce(
            string verifier,
            string state)
        {
            var pending = new PendingPkceData
            {
                code_verifier = verifier,
                state = state,
                expires_at_utc = DateTimeOffset.UtcNow.AddHours(
                    PkceValidityHours)
            };

            byte[] serialized = Serialize(pending);

            byte[] encrypted = ProtectedData.Protect(
                serialized,
                null,
                DataProtectionScope.CurrentUser);

            Directory.CreateDirectory(sessionDirectory);

            string temporaryFile = pendingPkceFile + ".tmp";

            File.WriteAllBytes(temporaryFile, encrypted);

            try
            {
                if (File.Exists(pendingPkceFile))
                {
                    File.Replace(
                        temporaryFile,
                        pendingPkceFile,
                        null);
                }
                else
                {
                    File.Move(temporaryFile, pendingPkceFile);
                }
            }
            catch
            {
                if (File.Exists(temporaryFile))
                    File.Delete(temporaryFile);

                throw;
            }
        }

        private PendingPkceData LoadPendingPkce()
        {
            if (!File.Exists(pendingPkceFile))
                return null;

            try
            {
                byte[] encrypted =
                    File.ReadAllBytes(pendingPkceFile);

                byte[] decrypted = ProtectedData.Unprotect(
                    encrypted,
                    null,
                    DataProtectionScope.CurrentUser);

                return Deserialize<PendingPkceData>(decrypted);
            }
            catch (CryptographicException)
            {
                DeletePendingPkce();
                return null;
            }
            catch (SerializationException)
            {
                DeletePendingPkce();
                return null;
            }
            catch (IOException)
            {
                return null;
            }
        }

        private void DeletePendingPkce()
        {
            if (File.Exists(pendingPkceFile))
                File.Delete(pendingPkceFile);

            string temporaryFile = pendingPkceFile + ".tmp";

            if (File.Exists(temporaryFile))
                File.Delete(temporaryFile);
        }

        private static DateTimeOffset CalculateExpiry(long expiresIn)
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
                throw new ArgumentException(
                    "البريد الإلكتروني مطلوب.");

            if (string.IsNullOrWhiteSpace(password))
                throw new ArgumentException(
                    "كلمة المرور مطلوبة.");
        }

        private static byte[] Serialize<T>(T value)
        {
            if (value == null)
                throw new ArgumentNullException("value");

            var serializer = new DataContractJsonSerializer(
                value.GetType());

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
            string message =
                "حدث خطأ أثناء الاتصال بخدمة Supabase.";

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
                // الاحتفاظ برسالة الخطأ العامة.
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
    internal class SupabaseSignUpRequest
    {
        [DataMember]
        public string email { get; set; }

        [DataMember]
        public string password { get; set; }
    }

    [DataContract]
    internal class SupabasePkceExchangeRequest
    {
        [DataMember]
        public string auth_code { get; set; }

        [DataMember]
        public string code_verifier { get; set; }
    }

    [DataContract]
    internal class PendingPkceData
    {
        [DataMember]
        public string code_verifier { get; set; }

        [DataMember]
        public string state { get; set; }

        [DataMember]
        public DateTimeOffset expires_at_utc { get; set; }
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
