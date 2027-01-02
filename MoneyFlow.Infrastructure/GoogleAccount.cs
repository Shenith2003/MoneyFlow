using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

[assembly: InternalsVisibleTo("MoneyFlow.Tests")]

namespace MoneyFlow.Infrastructure;

public sealed record GoogleIdentity(string Subject, string Email)
{
    public override string ToString() => nameof(GoogleIdentity);
}

/// <summary>Google installed-application authorization. Tokens are audience-bound to the
/// configured desktop client. The identity comes directly from Google's TLS userinfo
/// endpoint, never from an unvalidated ID token or a browser-supplied email.</summary>
public sealed class GoogleAccount
{
    const string DriveScope = "https://www.googleapis.com/auth/drive.appdata";
    const string Authorization = "https://accounts.google.com/o/oauth2/v2/auth";
    const string Token = "https://oauth2.googleapis.com/token";
    const string UserInfo = "https://openidconnect.googleapis.com/v1/userinfo";
    const string Revocation = "https://oauth2.googleapis.com/revoke";
    const string BadClient = "Select the MoneyFlow Google Desktop OAuth client JSON file.";
    const string Reconnect = "Google sign-in is unavailable. Disconnect and reconnect your Google account.";
    const string Mismatch = "The Google account changed. Reopen the matching cloud workspace.";
    const string Permissions = "Allow only Google account identity, email and MoneyFlow application data access.";
    const int MaximumBytes = 65536;
    static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false, MaxDepth = 12 };
    static readonly HttpClient Transport = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, CheckCertificateRevocationList = true
    }) { Timeout = TimeSpan.FromSeconds(35), MaxResponseContentBufferSize = MaximumBytes };
    readonly string folder, clientPath, sessionPath;
    readonly HttpClient http;
    readonly Action<Uri> launch;
    readonly TimeProvider clock;
    readonly SemaphoreSlim gate = new(1,1);
    GoogleIdentity? identity;
    string? access;
    DateTimeOffset refreshAt;
    byte[]? sessionDigest;

    sealed class Client
    {
        public required string Id { get; init; }
        public required string Secret { get; init; }
    }
    sealed class Session
    {
        public required string Id { get; init; }
        public required string Subject { get; init; }
        public required string Refresh { get; init; }
    }

    public GoogleAccount(string settingsFolder) : this(settingsFolder,Transport,OpenBrowser,TimeProvider.System) { }

    internal GoogleAccount(string settingsFolder, HttpClient http, Action<Uri> launch, TimeProvider clock)
    {
        folder = Path.GetFullPath(settingsFolder);
        clientPath = Path.Combine(folder,"moneyflow.google-client.dpapi");
        sessionPath = Path.Combine(folder,"moneyflow.google-session.dpapi");
        this.http = http;
        this.launch = launch;
        this.clock = clock;
    }

    public bool Configured => File.Exists(clientPath);
    public bool Connected => File.Exists(sessionPath);

    // Only the explicit file selection is read. OAuth endpoints are fixed here,
    // regardless of any URIs contained in the selected configuration.
    public void Configure(string path)
    {
        if (!gate.Wait(0)) throw new InvalidOperationException("Finish Google sign-in first.");
        try
        {
            if (Connected) throw new InvalidOperationException("Disconnect before changing Google clients.");
            byte[] bytes = ReadFile(path,BadClient);
            try
            {
                using var document = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0),Strict);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("installed",out var installed) ||
                    root.TryGetProperty("web",out _) || installed.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException(BadClient);
                var id = Text(installed,"client_id");
                var secret = Text(installed,"client_secret");
                if (!id.EndsWith(".apps.googleusercontent.com",StringComparison.Ordinal) ||
                    !id.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_') ||
                    !id.Contains('-') || !Valid(secret)) throw new InvalidOperationException(BadClient);
                Store(clientPath,new Client { Id=id, Secret=secret },overwrite:true);
            }
            catch (JsonException) { throw new InvalidOperationException(BadClient); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        finally { gate.Release(); }
    }

    public Task<GoogleIdentity> ConnectAsync(CancellationToken ct) => SignInAsync(null,ct);

    public Task<GoogleIdentity> ReconnectAsync(string expectedSubject,CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedSubject);
        return SignInAsync(expectedSubject,ct);
    }

    async Task<GoogleIdentity> SignInAsync(string? expectedSubject,CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = Load<Client>(clientPath,BadClient);
            Session? previous=null;
            if (Connected)
            {
                if(expectedSubject==null) throw new InvalidOperationException("Disconnect before changing Google accounts.");
                previous=Load<Session>(sessionPath,Reconnect);
                if(previous.Id!=client.Id || previous.Subject!=expectedSubject) throw new InvalidOperationException(Mismatch);
            }
            var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            var state = Base64Url(RandomNumberGenerator.GetBytes(32));
            using var listener = new TcpListener(IPAddress.Loopback,0) { ExclusiveAddressUse = true };
            listener.Start(8);
            string redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
            using var request = new FormUrlEncodedContent(new Dictionary<string,string>
            {
                ["client_id"]=client.Id, ["redirect_uri"]=redirect, ["response_type"]="code",
                ["scope"]="openid email "+DriveScope, ["access_type"]="offline",
                ["prompt"]="select_account consent", ["state"]=state,
                ["code_challenge"]=challenge, ["code_challenge_method"]="S256"
            });
            var url = new Uri(Authorization+"?"+await request.ReadAsStringAsync(ct).ConfigureAwait(false));
            using var expiry = CancellationTokenSource.CreateLinkedTokenSource(ct);
            expiry.CancelAfter(TimeSpan.FromMinutes(3));
            ct.ThrowIfCancellationRequested();
            launch(url);
            string code;
            try { code = await ListenAsync(listener,state,new Uri(redirect).Authority,expiry.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { throw new InvalidOperationException("Google sign-in timed out. Try again."); }
            listener.Stop();
            return await ExchangeAsync(client,new()
            {
                ["grant_type"]="authorization_code", ["code"]=code, ["code_verifier"]=verifier, ["redirect_uri"]=redirect
            },previous,ct,expectedSubject).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async Task<GoogleIdentity> ResumeAsync(CancellationToken ct) =>
        (await CurrentAsync(null,ct).ConfigureAwait(false)).Identity;

    public async Task<string> AccessTokenAsync(CancellationToken ct) =>
        (await CurrentAsync(null,ct).ConfigureAwait(false)).Token;

    // The Drive adapter binds this delegate to one subject for its entire lifetime.
    public async Task<string> GetAccessTokenAsync(string expectedSubject, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(expectedSubject)) throw new InvalidOperationException(Mismatch);
        return (await CurrentAsync(expectedSubject,ct).ConfigureAwait(false)).Token;
    }

    async Task<(GoogleIdentity Identity,string Token)> CurrentAsync(string? expectedSubject,CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var bytes = ReadFile(sessionPath,Reconnect);
            if (identity != null && access != null && clock.GetUtcNow() < refreshAt &&
                sessionDigest != null && SHA256.HashData(bytes).AsSpan().SequenceEqual(sessionDigest))
            {
                if (expectedSubject != null && identity.Subject != expectedSubject) throw new InvalidOperationException(Mismatch);
                return (identity,access);
            }
            Clear();
            var session = Unwrap<Session>(sessionPath,bytes,Reconnect);
            var client = Load<Client>(clientPath,BadClient);
            if (session.Id != client.Id || !Valid(session.Refresh) ||
                expectedSubject != null && expectedSubject != session.Subject)
                throw new InvalidOperationException(Mismatch);
            var verified = await ExchangeAsync(client,new()
            {
                ["grant_type"]="refresh_token", ["refresh_token"]=session.Refresh
            },session,ct).ConfigureAwait(false);
            return (verified,access!);
        }
        finally { gate.Release(); }
    }

    async Task<GoogleIdentity> ExchangeAsync(Client client,Dictionary<string,string> form,Session? old,CancellationToken ct,string? expectedSubject=null)
    {
        form["client_id"] = client.Id;
        form["client_secret"] = client.Secret;
        using var post = new HttpRequestMessage(HttpMethod.Post,Token) { Content = new FormUrlEncodedContent(form) };
        using var grant = await RequestAsync(post,ct).ConfigureAwait(false);
        var response = grant.RootElement;
        var bearer = Text(response,"access_token");
        var refresh = Text(response,"refresh_token");
        if (refresh.Length == 0 && old != null && expectedSubject==null) refresh = old.Refresh;
        if (!Valid(bearer) || !Valid(refresh) || !Text(response,"token_type").Equals("Bearer",StringComparison.OrdinalIgnoreCase) ||
            !response.TryGetProperty("expires_in",out var lifetime) || lifetime.ValueKind != JsonValueKind.Number ||
            !lifetime.TryGetInt32(out var seconds) || seconds <= 60)
            throw new InvalidOperationException(Reconnect);
        if (old == null || expectedSubject!=null || response.TryGetProperty("scope",out _))
        {
            var scopes = Text(response,"scope").Split(' ',StringSplitOptions.RemoveEmptyEntries)
                .Select(s=>s=="https://www.googleapis.com/auth/userinfo.email" ? "email" : s).ToHashSet(StringComparer.Ordinal);
            if (!scopes.SetEquals(["openid","email",DriveScope])) throw new InvalidOperationException(Permissions);
        }
        using var request = new HttpRequestMessage(HttpMethod.Get,UserInfo);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",bearer);
        using var user = await RequestAsync(request,ct).ConfigureAwait(false);
        var info = user.RootElement;
        var subject = Text(info,"sub");
        var email = Text(info,"email");
        if (!Valid(subject) || subject.Length > 255 || !Valid(email) || !email.Contains('@') ||
            !info.TryGetProperty("email_verified",out var verified) || verified.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException(Reconnect);
        if (old != null && old.Subject != subject || expectedSubject!=null && subject!=expectedSubject)
            throw new InvalidOperationException(Mismatch);
        ct.ThrowIfCancellationRequested();
        if (old == null || refresh != old.Refresh)
            Store(sessionPath,new Session { Id=client.Id,Subject=subject,Refresh=refresh },overwrite:old!=null);
        sessionDigest = SHA256.HashData(ReadFile(sessionPath,Reconnect));
        access = bearer;
        refreshAt = clock.GetUtcNow().AddSeconds(Math.Min(seconds,3600)-60);
        return identity = new(subject,email);
    }

    void Clear()
    {
        identity = null;
        access = null;
        sessionDigest = null;
        refreshAt = default;
    }

    public async Task DisconnectAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Clear();
            if (!Connected) return;
            const string message = "Signed out locally. Google revocation could not be confirmed. Review your Google account connections.";
            Session? old = null;
            try { old = Load<Session>(sessionPath,Reconnect); }
            catch (InvalidOperationException) { }
            if(old!=null && Valid(old.Subject))new DriveUnlock(folder,old.Subject).Forget();
            File.Delete(sessionPath);
            if (old == null || !Valid(old.Refresh)) throw new InvalidOperationException(message);
            // Use a form body so the token cannot appear in a URL, browser history or proxy query logs.
            using var request = new HttpRequestMessage(HttpMethod.Post,Revocation)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string,string> { ["token"]=old.Refresh })
            };
            try
            {
                using var response = await http.SendAsync(request,ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException(message);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
            { throw new InvalidOperationException(message); }
        }
        finally { gate.Release(); }
    }

    async Task<JsonDocument> RequestAsync(HttpRequestMessage request,CancellationToken ct)
    {
        try
        {
            using var response = await http.SendAsync(request,ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                throw new HttpRequestException();
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException(Reconnect);
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            return await JsonDocument.ParseAsync(stream,Strict,ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        { throw new HttpRequestException("Google sign-in could not reach Google. Check the network and try again."); }
        catch (JsonException) { throw new InvalidOperationException(Reconnect); }
    }

    static string Text(JsonElement root,string field) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(field,out var v) && v.ValueKind == JsonValueKind.String
        ? v.GetString()! : "";

    static bool Valid(string value) => !string.IsNullOrWhiteSpace(value) &&
        value.All(c=>!char.IsControl(c) && !char.IsWhiteSpace(c));

    static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+','-').Replace('/','_');

    static byte[] ReadFile(string path,string error)
    {
        try
        {
            using var file = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if (file.Length is <= 0 or > MaximumBytes) throw new InvalidOperationException(error);
            byte[] bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new InvalidOperationException(error); }
    }

    static byte[] Purpose(string path) => Encoding.UTF8.GetBytes("MoneyFlow/Google/v1/"+Path.GetFileName(path));

    static T Load<T>(string path,string error) where T:class => Unwrap<T>(path,ReadFile(path,error),error);

    static T Unwrap<T>(string path,byte[] bytes,string error) where T:class
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        try
        {
            var plain = ProtectedData.Unprotect(bytes,Purpose(path),DataProtectionScope.CurrentUser);
            try { return JsonSerializer.Deserialize<T>(plain) ?? throw new InvalidOperationException(error); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception ex) when (ex is JsonException or CryptographicException)
        { throw new InvalidOperationException(error); }
    }

    void Store<T>(string path,T value,bool overwrite)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Directory.CreateDirectory(folder);
        var plain = JsonSerializer.SerializeToUtf8Bytes(value);
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(plain,Purpose(path),DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        if (encrypted.Length > MaximumBytes) throw new InvalidOperationException(Reconnect);
        string tmp = path+"."+Guid.NewGuid().ToString("N")+".new";
        try
        {
            using (var output = File.Open(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                output.Write(encrypted);
                output.Flush(true);
            }
            File.Move(tmp,path,overwrite);
        }
        finally { File.Delete(tmp); }
    }

    static void OpenBrowser(Uri url)
    {
        try { Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute=true })?.Dispose(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        { throw new InvalidOperationException("Could not open the default browser for Google sign-in."); }
    }

    static async Task<string> ListenAsync(TcpListener listener,string state,string host,CancellationToken ct)
    {
        while (true)
        {
            using var socket = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(4));
            Dictionary<string,string>? query;
            try
            {
                using var stream = socket.GetStream();
                query = await ReadCallbackAsync(stream,host,limit.Token).ConfigureAwait(false);
                if (query == null || query.GetValueOrDefault("state") != state ||
                    query.TryGetValue("iss",out var issuer) && issuer != "https://accounts.google.com" ||
                    query.ContainsKey("code") == query.ContainsKey("error"))
                {
                    await ReplyAsync(stream,false,limit.Token).ConfigureAwait(false);
                    continue;
                }
                await ReplyAsync(stream,true,limit.Token).ConfigureAwait(false);
            }
            catch (IOException) { continue; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { continue; }
            if (!query.TryGetValue("code",out var code) || !Valid(code))
                throw new InvalidOperationException("Google sign-in was cancelled or permission was denied.");
            return code;
        }
    }

    static async Task<Dictionary<string,string>?> ReadCallbackAsync(NetworkStream stream,string host,CancellationToken ct)
    {
        var bytes = new byte[16384];
        int size = 0;
        while (size < bytes.Length)
        {
            int read = await stream.ReadAsync(bytes.AsMemory(size),ct).ConfigureAwait(false);
            if (read == 0) return null;
            size += read;
            int end = bytes.AsSpan(0,size).IndexOf("\r\n\r\n"u8);
            if (end < 0) continue;
            var lines = Encoding.ASCII.GetString(bytes,0,end).Split("\r\n");
            var parts = lines[0].Split(' ');
            if (parts.Length != 3 || parts[0] != "GET" || !parts[1].StartsWith("/?",StringComparison.Ordinal) ||
                parts[2] != "HTTP/1.1") return null;
            var hosts = lines.Skip(1).Where(s=>s.StartsWith("Host:",StringComparison.OrdinalIgnoreCase)).ToArray();
            if (hosts.Length != 1 || hosts[0][5..].Trim() != host) return null;
            var result = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (string pair in parts[1][2..].Split('&'))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0 || !result.TryAdd(WebUtility.UrlDecode(pair[..eq]),WebUtility.UrlDecode(pair[(eq+1)..])))
                    return null;
            }
            return result;
        }
        return null;
    }

    static Task ReplyAsync(NetworkStream stream,bool accepted,CancellationToken ct)
    {
        string body = accepted
            ? "Return to MoneyFlow to see the result. You can close this tab.\nප්‍රතිඵලය බැලීමට MoneyFlow වෙත යන්න. මෙම ටැබය වසා දැමිය හැකිය."
            : "This sign-in request was not accepted.";
        string status = accepted ? "200 OK" : "400 Bad Request";
        var packet = Encoding.UTF8.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\n"+
            "Connection: close\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'none'; frame-ancestors 'none'\r\n"+
            "Referrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n"+
            $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}");
        return stream.WriteAsync(packet.AsMemory(),ct).AsTask();
    }
}
