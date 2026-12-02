using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Ocore.desktop.Data;

namespace Ocore.desktop.Services
{
    [DataContract]
    public sealed class GoogleDriveStoredToken
    {
        [DataMember(Name = "access_token")]
        public string AccessToken { get; set; }

        [DataMember(Name = "refresh_token")]
        public string RefreshToken { get; set; }

        [DataMember(Name = "expires_at_utc")]
        public DateTime ExpiresAtUtc { get; set; }
    }

    [DataContract]
    internal sealed class GoogleOAuthClientFile
    {
        [DataMember(Name = "installed")]
        public GoogleOAuthClientConfiguration Installed { get; set; }
    }

    [DataContract]
    internal sealed class GoogleOAuthClientConfiguration
    {
        [DataMember(Name = "client_id")]
        public string ClientId { get; set; }

        [DataMember(Name = "client_secret")]
        public string ClientSecret { get; set; }
    }

    [DataContract]
    internal sealed class GoogleOAuthTokenResponse
    {
        [DataMember(Name = "access_token")]
        public string AccessToken { get; set; }

        [DataMember(Name = "refresh_token")]
        public string RefreshToken { get; set; }

        [DataMember(Name = "expires_in")]
        public int ExpiresIn { get; set; }

        [DataMember(Name = "token_type")]
        public string TokenType { get; set; }

        [DataMember(Name = "scope")]
        public string Scope { get; set; }

        [DataMember(Name = "error")]
        public string Error { get; set; }

        [DataMember(Name = "error_description")]
        public string ErrorDescription { get; set; }
    }

    public sealed class GoogleDriveOAuthService
    {
        private const string DriveScope =
            "https://www.googleapis.com/auth/drive.file";

        private const string AuthorizationEndpoint =
            "https://accounts.google.com/o/oauth2/v2/auth";

        private const string TokenEndpoint =
            "https://oauth2.googleapis.com/token";

        private const string RevocationEndpoint =
            "https://oauth2.googleapis.com/revoke";

        private static readonly HttpClient HttpClient = new HttpClient();

        private readonly GoogleDriveTokenStore tokenStore =
            new GoogleDriveTokenStore();

        private readonly GoogleDriveOAuthClientStore clientConfigurationStore =
            new GoogleDriveOAuthClientStore();

        private readonly SemaphoreSlim tokenRefreshSemaphore =
            new SemaphoreSlim(1, 1);

        public bool IsConnected
        {
            get { return tokenStore.Exists && clientConfigurationStore.Exists; }
        }

        public bool HasClientConfiguration
        {
            get { return clientConfigurationStore.Exists; }
        }

        public bool HasStoredConnection
        {
            get { return tokenStore.Exists; }
        }

        public void ImportClientConfiguration(string jsonFilePath)
        {
            if (string.IsNullOrWhiteSpace(jsonFilePath) || !File.Exists(jsonFilePath))
                throw new FileNotFoundException("لم يتم العثور على ملف إعدادات Google OAuth المحدد.");

            GoogleOAuthClientFile clientFile;
            using (var stream = File.OpenRead(jsonFilePath))
            {
                var serializer = new DataContractJsonSerializer(typeof(GoogleOAuthClientFile));
                clientFile = serializer.ReadObject(stream) as GoogleOAuthClientFile;
            }

            GoogleOAuthClientConfiguration imported = clientFile == null
                ? null
                : clientFile.Installed;

            if (imported == null)
                throw new InvalidOperationException(
                    "ملف JSON غير صحيح. اختر ملف OAuth من نوع Desktop app ويحتوي على قسم installed.");

            if (string.IsNullOrWhiteSpace(imported.ClientId) ||
                !imported.ClientId.EndsWith(".apps.googleusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(imported.ClientSecret))
            {
                throw new InvalidOperationException(
                    "ملف JSON لا يحتوي على Client ID وClient Secret صالحين لتطبيق Desktop.");
            }

            GoogleOAuthClientConfiguration previous = clientConfigurationStore.Load();
            if (tokenStore.Exists && (previous == null || !string.Equals(
                previous.ClientId, imported.ClientId, StringComparison.Ordinal)))
            {
                // رموز OAuth مرتبطة بعميل Google الذي أنشأها؛ لا نحتفظ بها عند تبديل العميل.
                tokenStore.Delete();
            }

            clientConfigurationStore.Save(imported);
        }

        public GoogleDriveStoredToken GetStoredToken()
        {
            return tokenStore.Load();
        }


        // إرجاع رمز وصول صالح وتجديده تلقائيًا عند اقتراب انتهائه.
        public async Task<string> GetValidAccessTokenAsync(
            CancellationToken cancellationToken)
        {
            await tokenRefreshSemaphore.WaitAsync(cancellationToken)
                .ConfigureAwait(false);

            try
            {
                GoogleOAuthClientConfiguration oauthConfig = clientConfigurationStore.Load();
                if (oauthConfig == null)
                    throw new InvalidOperationException(
                        "استورد أولًا ملف JSON الخاص بتطبيق Google Cloud من إعدادات Google Drive.");

                GoogleDriveStoredToken token = tokenStore.Load();

                if (token == null ||
                    string.IsNullOrWhiteSpace(token.RefreshToken))
                {
                    throw new InvalidOperationException(
                        "حساب Google Drive غير مربوط. أعد ربط الحساب من إعدادات البرنامج.");
                }

                if (!string.IsNullOrWhiteSpace(token.AccessToken) &&
                    token.ExpiresAtUtc > DateTime.UtcNow.AddMinutes(2))
                {
                    return token.AccessToken;
                }

                var values = new Dictionary<string, string>
                {
                    { "client_id", oauthConfig.ClientId },
                    { "client_secret", oauthConfig.ClientSecret },
                    { "refresh_token", token.RefreshToken },
                    { "grant_type", "refresh_token" }
                };

                using (var content = new FormUrlEncodedContent(values))
                using (HttpResponseMessage response =
                    await HttpClient.PostAsync(
                        TokenEndpoint,
                        content,
                        cancellationToken).ConfigureAwait(false))
                {
                    string responseText =
                        await response.Content.ReadAsStringAsync()
                            .ConfigureAwait(false);

                    GoogleOAuthTokenResponse tokenResponse = null;

                    try
                    {
                        using (var stream = new MemoryStream(
                            Encoding.UTF8.GetBytes(responseText)))
                        {
                            var serializer =
                                new DataContractJsonSerializer(
                                    typeof(GoogleOAuthTokenResponse));

                            tokenResponse = serializer.ReadObject(stream)
                                as GoogleOAuthTokenResponse;
                        }
                    }
                    catch (SerializationException)
                    {
                        // سيتم عرض حالة HTTP إذا تعذر تحليل رد Google.
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        string googleError = tokenResponse == null
                            ? null
                            : tokenResponse.Error;

                        string googleDescription = tokenResponse == null
                            ? null
                            : tokenResponse.ErrorDescription;

                        var message = new StringBuilder(
                            "تعذر تجديد اتصال Google Drive. رمز الاستجابة: ");

                        message.Append((int)response.StatusCode);

                        if (!string.IsNullOrWhiteSpace(googleError))
                        {
                            message.Append(". رمز خطأ Google: ");
                            message.Append(googleError);
                        }

                        if (!string.IsNullOrWhiteSpace(googleDescription))
                        {
                            message.Append(". تفاصيل Google: ");
                            message.Append(googleDescription);
                        }

                        throw new InvalidOperationException(message.ToString());
                    }

                    if (tokenResponse == null ||
                        string.IsNullOrWhiteSpace(tokenResponse.AccessToken))
                    {
                        throw new InvalidOperationException(
                            "لم تُرجع Google رمز وصول صالحًا عند تجديد الاتصال.");
                    }

                    token.AccessToken = tokenResponse.AccessToken;

                    // قد لا ترسل Google refresh_token في رد التجديد؛
                    // لذلك نحتفظ بالرمز المحفوظ ما لم يصل رمز بديل.
                    if (!string.IsNullOrWhiteSpace(tokenResponse.RefreshToken))
                    {
                        token.RefreshToken = tokenResponse.RefreshToken;
                    }

                    token.ExpiresAtUtc = DateTime.UtcNow.AddSeconds(
                        Math.Max(60, tokenResponse.ExpiresIn - 60));

                    tokenStore.Save(token);

                    return token.AccessToken;
                }
            }
            finally
            {
                tokenRefreshSemaphore.Release();
            }
        }

        public async Task ConnectAsync(
            CancellationToken cancellationToken)
        {
            GoogleOAuthClientConfiguration oauthConfig = clientConfigurationStore.Load();
            if (oauthConfig == null)
                throw new InvalidOperationException(
                    "استورد أولًا ملف JSON الخاص بتطبيق Google Cloud من إعدادات Google Drive.");

            string verifier = CreateRandomBase64Url(32);
            string challenge = CreateCodeChallenge(verifier);
            string state = CreateRandomBase64Url(32);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            TcpClient client = null;

            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                string redirectUri =
                    "http://127.0.0.1:" + port.ToString(
                        System.Globalization.CultureInfo.InvariantCulture);

                string authorizationUrl = BuildAuthorizationUrl(
                    oauthConfig.ClientId,
                    redirectUri,
                    challenge,
                    state);

                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = authorizationUrl,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        "تعذر فتح متصفح الإنترنت لربط Google Drive.",
                        ex);
                }

                Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync();
                Task timeoutTask = Task.Delay(
                    TimeSpan.FromMinutes(5),
                    cancellationToken);

                Task completed = await Task.WhenAny(
                    acceptTask,
                    timeoutTask).ConfigureAwait(false);

                if (completed != acceptTask)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    throw new TimeoutException(
                        "انتهت مهلة ربط Google Drive. حاول مرة أخرى.");
                }

                client = await acceptTask.ConfigureAwait(false);

                if (client.Client.RemoteEndPoint is IPEndPoint remote &&
                    !IPAddress.IsLoopback(remote.Address))
                {
                    await WriteBrowserResponseAsync(
                        client,
                        false).ConfigureAwait(false);

                    throw new InvalidOperationException(
                        "تم رفض طلب العودة لأنه لم يصدر من الجهاز نفسه.");
                }

                string requestTarget = await ReadCallbackRequestAsync(
                    client).ConfigureAwait(false);

                Dictionary<string, string> parameters =
                    ParseQueryString(requestTarget);

                string returnedState;
                if (!parameters.TryGetValue("state", out returnedState) ||
                    !FixedTimeEquals(state, returnedState))
                {
                    await WriteBrowserResponseAsync(
                        client,
                        false).ConfigureAwait(false);

                    throw new InvalidOperationException(
                        "فشل التحقق الأمني من طلب ربط Google Drive.");
                }

                string oauthError;
                if (parameters.TryGetValue("error", out oauthError))
                {
                    await WriteBrowserResponseAsync(
                        client,
                        false).ConfigureAwait(false);

                    throw new InvalidOperationException(
                        "لم تكتمل موافقة Google على ربط Drive: " +
                        oauthError);
                }

                string authorizationCode;
                if (!parameters.TryGetValue(
                    "code",
                    out authorizationCode) ||
                    string.IsNullOrWhiteSpace(authorizationCode))
                {
                    await WriteBrowserResponseAsync(
                        client,
                        false).ConfigureAwait(false);

                    throw new InvalidOperationException(
                        "لم يستلم البرنامج رمز التفويض من Google.");
                }

                try
                {
                    GoogleOAuthTokenResponse tokenResponse =
                        await ExchangeAuthorizationCodeAsync(
                            authorizationCode,
                            verifier,
                            redirectUri,
                            oauthConfig,
                            cancellationToken).ConfigureAwait(false);

                    if (tokenResponse == null ||
                        string.IsNullOrWhiteSpace(tokenResponse.AccessToken) ||
                        string.IsNullOrWhiteSpace(tokenResponse.RefreshToken))
                    {
                        throw new InvalidOperationException(
                            "لم تُرجع Google بيانات التفويض اللازمة للاتصال الدائم.");
                    }

                    var storedToken = new GoogleDriveStoredToken
                    {
                        AccessToken = tokenResponse.AccessToken,
                        RefreshToken = tokenResponse.RefreshToken,
                        ExpiresAtUtc = DateTime.UtcNow.AddSeconds(
                            Math.Max(60, tokenResponse.ExpiresIn - 60))
                    };

                    tokenStore.Save(storedToken);

                    await WriteBrowserResponseAsync(
                        client,
                        true).ConfigureAwait(false);
                }
                catch
                {
                    await WriteBrowserResponseAsync(
                        client,
                        false).ConfigureAwait(false);

                    throw;
                }
            }
            finally
            {
                if (client != null)
                    client.Dispose();

                listener.Stop();
            }
        }

        public async Task DisconnectAsync(CancellationToken cancellationToken)
        {
            GoogleDriveStoredToken token = tokenStore.Load();

            if (token == null)
                return;

            if (!string.IsNullOrWhiteSpace(token.RefreshToken))
            {
                using (var content = new FormUrlEncodedContent(
                    new[]
                    {
                        new KeyValuePair<string, string>(
                            "token",
                            token.RefreshToken)
                    }))
                using (HttpResponseMessage response =
                    await HttpClient.PostAsync(
                        RevocationEndpoint,
                        content,
                        cancellationToken).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new InvalidOperationException(
                            "تعذر إلغاء صلاحية Google Drive. لم يتم حذف بيانات الاتصال المحلية.");
                    }
                }
            }

            tokenStore.Delete();
        }

        private static string BuildAuthorizationUrl(
            string clientId,
            string redirectUri,
            string challenge,
            string state)
        {
            var values = new Dictionary<string, string>
            {
                { "client_id", clientId },
                { "redirect_uri", redirectUri },
                { "response_type", "code" },
                { "scope", DriveScope },
                { "code_challenge", challenge },
                { "code_challenge_method", "S256" },
                { "state", state },
                { "access_type", "offline" },
                { "prompt", "consent" }
            };

            var query = new StringBuilder();

            foreach (KeyValuePair<string, string> item in values)
            {
                if (query.Length > 0)
                    query.Append("&");

                query.Append(Uri.EscapeDataString(item.Key));
                query.Append("=");
                query.Append(Uri.EscapeDataString(item.Value));
            }

            return AuthorizationEndpoint + "?" + query;
        }

        private static async Task<string> ReadCallbackRequestAsync(
            TcpClient client)
        {
            NetworkStream stream = client.GetStream();

            using (var reader = new StreamReader(
                stream,
                Encoding.ASCII,
                false,
                1024,
                true))
            {
                string requestLine = await reader.ReadLineAsync()
                    .ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(requestLine))
                    throw new InvalidOperationException(
                        "طلب العودة من المتصفح غير صالح.");

                string header;
                do
                {
                    header = await reader.ReadLineAsync()
                        .ConfigureAwait(false);
                }
                while (!string.IsNullOrEmpty(header));

                string[] parts = requestLine.Split(' ');

                if (parts.Length < 2 ||
                    !string.Equals(
                        parts[0],
                        "GET",
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "طريقة طلب العودة من المتصفح غير مدعومة.");
                }

                return parts[1];
            }
        }

        private static async Task WriteBrowserResponseAsync(
            TcpClient client,
            bool succeeded)
        {
            string html = succeeded
                ? "<html><head><meta charset='utf-8'></head><body style='font-family:Arial;text-align:center;margin-top:80px'><h2>تم ربط Google Drive بنجاح</h2><p>يمكنك العودة الآن إلى برنامج Ocore وإغلاق هذه الصفحة.</p></body></html>"
                : "<html><head><meta charset='utf-8'></head><body style='font-family:Arial;text-align:center;margin-top:80px'><h2>لم تكتمل عملية الربط</h2><p>ارجع إلى برنامج Ocore لمعرفة التفاصيل وحاول مرة أخرى.</p></body></html>";

            byte[] body = Encoding.UTF8.GetBytes(html);
            byte[] header = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: text/html; charset=utf-8\r\n" +
                "Content-Length: " + body.Length.ToString(
                    System.Globalization.CultureInfo.InvariantCulture) + "\r\n" +
                "Connection: close\r\n\r\n");

            NetworkStream stream = client.GetStream();

            await stream.WriteAsync(
                header,
                0,
                header.Length).ConfigureAwait(false);

            await stream.WriteAsync(
                body,
                0,
                body.Length).ConfigureAwait(false);

            await stream.FlushAsync().ConfigureAwait(false);
        }

        private static Dictionary<string, string> ParseQueryString(
            string requestTarget)
        {
            var result = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);

            Uri callbackUri = new Uri(
                "http://127.0.0.1" + requestTarget);

            string query = callbackUri.Query.TrimStart('?');

            foreach (string pair in query.Split('&'))
            {
                if (string.IsNullOrWhiteSpace(pair))
                    continue;

                int separator = pair.IndexOf('=');

                string key = separator >= 0
                    ? pair.Substring(0, separator)
                    : pair;

                string value = separator >= 0
                    ? pair.Substring(separator + 1)
                    : "";

                key = Uri.UnescapeDataString(key.Replace("+", " "));
                value = Uri.UnescapeDataString(value.Replace("+", " "));

                result[key] = value;
            }

            return result;
        }

        private static string CreateRandomBase64Url(int byteCount)
        {
            byte[] bytes = new byte[byteCount];

            using (RandomNumberGenerator generator =
                RandomNumberGenerator.Create())
            {
                generator.GetBytes(bytes);
            }

            return Convert.ToBase64String(bytes)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        private static string CreateCodeChallenge(string verifier)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(verifier);

            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);

                return Convert.ToBase64String(hash)
                    .TrimEnd('=')
                    .Replace('+', '-')
                    .Replace('/', '_');
            }
        }

        private static bool FixedTimeEquals(string left, string right)
        {
            if (left == null || right == null)
                return false;

            byte[] leftBytes = Encoding.UTF8.GetBytes(left);
            byte[] rightBytes = Encoding.UTF8.GetBytes(right);

            if (leftBytes.Length != rightBytes.Length)
                return false;

            int difference = 0;

            for (int i = 0; i < leftBytes.Length; i++)
                difference |= leftBytes[i] ^ rightBytes[i];

            return difference == 0;
        }

        private static async Task<GoogleOAuthTokenResponse>
            ExchangeAuthorizationCodeAsync(
                string authorizationCode,
                string verifier,
                string redirectUri,
                GoogleOAuthClientConfiguration oauthConfig,
                CancellationToken cancellationToken)
        {
            var values = new Dictionary<string, string>
            {
                { "client_id", oauthConfig.ClientId },
                { "client_secret", oauthConfig.ClientSecret },
                { "code", authorizationCode },
                { "code_verifier", verifier },
                { "grant_type", "authorization_code" },
                { "redirect_uri", redirectUri }
            };

            using (var content = new FormUrlEncodedContent(values))
            using (HttpResponseMessage response =
                await HttpClient.PostAsync(
                    TokenEndpoint,
                    content,
                    cancellationToken).ConfigureAwait(false))
            {
                string responseText = await response.Content.ReadAsStringAsync()
                    .ConfigureAwait(false);

                GoogleOAuthTokenResponse tokenResponse = null;

                try
                {
                    using (var stream = new MemoryStream(
                        Encoding.UTF8.GetBytes(responseText)))
                    {
                        var serializer =
                            new DataContractJsonSerializer(
                                typeof(GoogleOAuthTokenResponse));

                        tokenResponse = serializer.ReadObject(stream)
                            as GoogleOAuthTokenResponse;
                    }
                }
                catch (SerializationException)
                {
                    // Keep the HTTP status as the fallback diagnostic.
                }

                if (!response.IsSuccessStatusCode)
                {
                    string googleError = tokenResponse == null
                        ? null
                        : tokenResponse.Error;

                    string googleDescription = tokenResponse == null
                        ? null
                        : tokenResponse.ErrorDescription;

                    var message = new StringBuilder(
                        "رفضت Google إكمال ربط الحساب. رمز الاستجابة: ");

                    message.Append((int)response.StatusCode);

                    if (!string.IsNullOrWhiteSpace(googleError))
                    {
                        message.Append(". رمز خطأ Google: ");
                        message.Append(googleError);
                    }

                    if (!string.IsNullOrWhiteSpace(googleDescription))
                    {
                        message.Append(". تفاصيل Google: ");
                        message.Append(googleDescription);
                    }

                    throw new InvalidOperationException(message.ToString());
                }

                return tokenResponse;
            }
        }
    }


    internal sealed class GoogleDriveOAuthClientStore
    {
        private static readonly byte[] Entropy =
            Encoding.UTF8.GetBytes("OCORE_GOOGLE_OAUTH_CLIENT_V1");

        private string FilePath
        {
            get
            {
                string databasePath = Path.GetFullPath(
                    DatabaseLocationSettingsService.GetDatabasePath());
                byte[] pathBytes = Encoding.UTF8.GetBytes(
                    databasePath.ToUpperInvariant());
                string databaseKey;

                using (SHA256 sha256 = SHA256.Create())
                {
                    byte[] hash = sha256.ComputeHash(pathBytes);
                    databaseKey = BitConverter.ToString(hash)
                        .Replace("-", string.Empty);
                }

                return Path.Combine(
                    DatabaseManager.GetStorageRootPath(),
                    "Settings",
                    "GoogleDrive",
                    databaseKey,
                    "GoogleOAuthClient.bin");
            }
        }

        public bool Exists
        {
            get { return File.Exists(FilePath); }
        }

        public GoogleOAuthClientConfiguration Load()
        {
            if (!File.Exists(FilePath))
                return null;

            byte[] encrypted = File.ReadAllBytes(FilePath);
            byte[] clear = ProtectedData.Unprotect(
                encrypted, Entropy, DataProtectionScope.CurrentUser);

            using (var stream = new MemoryStream(clear))
            {
                var serializer = new DataContractJsonSerializer(
                    typeof(GoogleOAuthClientConfiguration));
                return serializer.ReadObject(stream) as GoogleOAuthClientConfiguration;
            }
        }

        public void Save(GoogleOAuthClientConfiguration configuration)
        {
            if (configuration == null ||
                string.IsNullOrWhiteSpace(configuration.ClientId) ||
                string.IsNullOrWhiteSpace(configuration.ClientSecret))
                throw new ArgumentException("بيانات عميل Google OAuth غير مكتملة.");

            string folder = Path.GetDirectoryName(FilePath);
            Directory.CreateDirectory(folder);

            byte[] clear;
            using (var stream = new MemoryStream())
            {
                var serializer = new DataContractJsonSerializer(
                    typeof(GoogleOAuthClientConfiguration));
                serializer.WriteObject(stream, configuration);
                clear = stream.ToArray();
            }

            byte[] encrypted = ProtectedData.Protect(
                clear, Entropy, DataProtectionScope.CurrentUser);
            string temporaryPath = FilePath + "." +
                Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                File.WriteAllBytes(temporaryPath, encrypted);
                if (File.Exists(FilePath))
                    File.Replace(temporaryPath, FilePath, null);
                else
                    File.Move(temporaryPath, FilePath);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
        }
    }

    internal sealed class GoogleDriveTokenStore
    {
        private static readonly byte[] Entropy =
            Encoding.UTF8.GetBytes("OCORE_GOOGLE_DRIVE_TOKEN_V1");

        private string TokenFilePath
        {
            get
            {
                // اربط ملف التوكن بقاعدة البيانات الحالية، وليس بمجلد التثبيت
                // المشترك، حتى يظل لكل صيدلية اتصال Google مستقل.
                string databasePath = Path.GetFullPath(
                    DatabaseLocationSettingsService.GetDatabasePath());

                byte[] pathBytes = Encoding.UTF8.GetBytes(
                    databasePath.ToUpperInvariant());

                string databaseKey;

                using (SHA256 sha256 = SHA256.Create())
                {
                    byte[] hash = sha256.ComputeHash(pathBytes);
                    databaseKey = BitConverter.ToString(hash)
                        .Replace("-", string.Empty);
                }

                return Path.Combine(
                    DatabaseManager.GetStorageRootPath(),
                    "Settings",
                    "GoogleDrive",
                    databaseKey,
                    "GoogleDriveToken.bin");
            }
        }

        // المسار القديم يُستخدم لترحيل الاتصال الحالي مرة واحدة دون فقدانه.
        private string LegacyTokenFilePath
        {
            get
            {
                return Path.Combine(
                    DatabaseManager.GetStorageRootPath(),
                    "Settings",
                    "GoogleDriveToken.bin");
            }
        }

        private void MigrateLegacyTokenIfNeeded()
        {
            string destinationPath = TokenFilePath;

            if (File.Exists(destinationPath) ||
                !File.Exists(LegacyTokenFilePath))
            {
                return;
            }

            string folder = Path.GetDirectoryName(destinationPath);
            Directory.CreateDirectory(folder);

            // النقل داخل نفس مجلد التخزين المحلي، ولا يفك تشفير بيانات DPAPI.
            if (!File.Exists(destinationPath))
            {
                File.Move(LegacyTokenFilePath, destinationPath);
            }
        }

        public bool Exists
        {
            get
            {
                MigrateLegacyTokenIfNeeded();
                return File.Exists(TokenFilePath);
            }
        }

        public GoogleDriveStoredToken Load()
        {
            MigrateLegacyTokenIfNeeded();

            if (!File.Exists(TokenFilePath))
                return null;

            byte[] encrypted = File.ReadAllBytes(TokenFilePath);

            byte[] clear = ProtectedData.Unprotect(
                encrypted,
                Entropy,
                DataProtectionScope.CurrentUser);

            using (var stream = new MemoryStream(clear))
            {
                var serializer =
                    new DataContractJsonSerializer(
                        typeof(GoogleDriveStoredToken));

                return serializer.ReadObject(stream)
                    as GoogleDriveStoredToken;
            }
        }

        public void Save(GoogleDriveStoredToken token)
        {
            MigrateLegacyTokenIfNeeded();

            if (token == null ||
                string.IsNullOrWhiteSpace(token.AccessToken) ||
                string.IsNullOrWhiteSpace(token.RefreshToken))
            {
                throw new ArgumentException(
                    "بيانات اتصال Google Drive غير مكتملة.");
            }

            string folder = Path.GetDirectoryName(TokenFilePath);
            Directory.CreateDirectory(folder);

            byte[] clear;

            using (var stream = new MemoryStream())
            {
                var serializer =
                    new DataContractJsonSerializer(
                        typeof(GoogleDriveStoredToken));

                serializer.WriteObject(stream, token);
                clear = stream.ToArray();
            }

            byte[] encrypted = ProtectedData.Protect(
                clear,
                Entropy,
                DataProtectionScope.CurrentUser);

            string temporaryPath =
                TokenFilePath + "." +
                Guid.NewGuid().ToString("N") +
                ".tmp";

            try
            {
                File.WriteAllBytes(temporaryPath, encrypted);

                if (File.Exists(TokenFilePath))
                {
                    File.Replace(
                        temporaryPath,
                        TokenFilePath,
                        null);
                }
                else
                {
                    File.Move(
                        temporaryPath,
                        TokenFilePath);
                }
            }
            finally
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
        }

        public void Delete()
        {
            MigrateLegacyTokenIfNeeded();

            if (File.Exists(TokenFilePath))
                File.Delete(TokenFilePath);
        }
    }

}