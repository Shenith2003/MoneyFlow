using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

// Browser callbacks travel only to an ephemeral loopback port. All Google
// requests are handled in-process with synthetic OAuth responses.
public sealed class GoogleAccountTests : IDisposable
{
    const string Scope = "https://www.googleapis.com/auth/drive.appdata";
    const string FakeClient = "123-synthetic.apps.googleusercontent.com";
    const string Subject = "test-subject-001";
    const string ConsentCode = "sample/123+=A";
    readonly string secret = Guid.NewGuid().ToString("N");
    readonly string refresh = Guid.NewGuid().ToString("N");
    readonly string bearer = Guid.NewGuid().ToString("N");
    readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("MoneyFlow-Auth-");
    readonly CancellationTokenSource limit = new(TimeSpan.FromSeconds(45));
    readonly HttpClient http;
    readonly TestClock clock = new();
    Task callback = Task.CompletedTask;
    Dictionary<string,string> authorization = [];
    int initial, renewal, revoke;
    string reportedSubject = Subject;
    bool verified = true;
    string grant = "openid https://www.googleapis.com/auth/userinfo.email "+Scope;
    bool offline, deny, partial, refuseRevocation, invalidGrant;

    public GoogleAccountTests() => http = new(new Handler(RespondAsync));

    [Fact]
    public async Task ReauthorizationOnlyReplacesThePinnedAccountAfterFullConsent()
    {
        var ct=limit.Token;
        var client=Configured();
        var id=await client.ConnectAsync(ct);
        await callback;
        reportedSubject="other";
        await Assert.ThrowsAsync<InvalidOperationException>(()=>client.ReconnectAsync(id.Subject,ct));
        await callback;
        reportedSubject=id.Subject;
        Assert.Equal(id,await Account().ResumeAsync(ct));
        partial=true;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>client.ReconnectAsync(id.Subject,ct));
        await callback;
        partial=false;
        Assert.Equal(id,await client.ReconnectAsync(id.Subject,ct));
        await callback;
        Assert.Equal(id,await Account().ResumeAsync(ct));
    }
    public void Dispose()
    {
        http.Dispose();
        limit.Dispose();
        folder.Delete(true);
    }

    GoogleAccount Account() => new(folder.FullName,http,Launch,clock);
    string Settings(string json)
    {
        var file = Path.Combine(folder.FullName,"desktop.json");
        File.WriteAllText(file,json);
        return file;
    }

    GoogleAccount Configured()
    {
        var client = Account();
        string file = Settings(JsonSerializer.Serialize(new
        {
            installed = new { client_id=FakeClient,client_secret=secret,token_uri="https://ignored.invalid/" }
        }));
        client.Configure(file);
        File.Delete(file);
        return client;
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"web\":{}}")]
    [InlineData("{\"installed\":{\"client_id\":\"not-google\",\"client_secret\":\"test\"}}")]
    [InlineData("{\"installed\":{},\"installed\":{}}")]
    [InlineData("malformed")]
    public void ConfigurationRequiresUnambiguousDesktopCredentials(string json)
    {
        var client = Account();
        Assert.Throws<InvalidOperationException>(()=>client.Configure(Settings(json)));
        Assert.False(client.Configured);
        Assert.False(client.Connected);
    }

    [Fact]
    public async Task SignInUsesPkceValidatesTheCallbackProtectsTokensAndCanResume()
    {
        var ct = limit.Token;
        var client = Configured();
        Assert.True(client.Configured);
        Assert.False(client.Connected);
        var id = await client.ConnectAsync(ct);
        await callback;
        Assert.Equal(Subject,id.Subject);
        Assert.Equal("synthetic@example.invalid",id.Email);
        Assert.DoesNotContain(id.Email,id.ToString());
        Assert.True(client.Connected);
        Assert.Throws<InvalidOperationException>(()=>client.Configure("unused"));
        Assert.Equal(bearer,await client.GetAccessTokenAsync(id.Subject,ct));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>client.GetAccessTokenAsync("other",ct));
        Assert.Equal((1,0),(initial,renewal));
        var files = folder.GetFiles();
        Assert.Equal(2,files.Length);
        foreach (var file in files)
        {
            Assert.Equal(".dpapi",file.Extension);
            string contents = Encoding.UTF8.GetString(File.ReadAllBytes(file.FullName));
            foreach (var item in new[]{ FakeClient,secret,refresh,bearer,id.Email,Subject })
                Assert.DoesNotContain(item,contents);
        }

        var second = Account();
        Assert.Equal(id,await second.ResumeAsync(ct));
        Assert.Equal(1,renewal);
        clock.Now = clock.Now.AddHours(2);
        await Task.WhenAll(Enumerable.Range(0,6).Select(_=>second.GetAccessTokenAsync(id.Subject,ct)));
        Assert.Equal(2,renewal);
        await second.DisconnectAsync(ct);
        Assert.Equal(1,revoke);
        Assert.False(second.Connected);
        Assert.True(second.Configured);
        Assert.Single(folder.GetFiles());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>client.AccessTokenAsync(ct));
    }

    [Fact]
    public async Task LongLivedGrantRefreshesAfterAWeekAndRestartWithoutInteractiveConsent()
    {
        var ct = limit.Token;
        var client = Configured();
        var id = await client.ConnectAsync(ct);
        await callback;

        clock.Now = clock.Now.AddDays(8);
        Assert.Equal(bearer,await client.GetAccessTokenAsync(id.Subject,ct));
        Assert.Equal((1,1,0),(initial,renewal,revoke));

        clock.Now = clock.Now.AddDays(27);
        var restarted = new GoogleAccount(folder.FullName,http,_=>Assert.Fail("Unexpected sign-in"),clock);
        Assert.Equal(id,await restarted.ResumeAsync(ct));
        Assert.Equal(bearer,await restarted.GetAccessTokenAsync(id.Subject,ct));
        Assert.Equal((1,2,0),(initial,renewal,revoke));

        // Google can still revoke a production grant. Never return a stale bearer on rejection.
        clock.Now = clock.Now.AddHours(2);
        invalidGrant = true;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(()=>restarted.GetAccessTokenAsync(id.Subject,ct));
        Assert.Contains("reconnect",error.Message);
        Assert.DoesNotContain(refresh,error.ToString());
        Assert.Equal((1,3,0),(initial,renewal,revoke));
    }

    [Fact]
    public async Task ChangingIdentityOnRefreshNeverGrantsCrossAccountAccess()
    {
        var ct = limit.Token;
        var client = Configured();
        var id = await client.ConnectAsync(ct);
        await callback;
        reportedSubject = "unrelated-google-sub";
        clock.Now = clock.Now.AddHours(2);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>client.GetAccessTokenAsync(id.Subject,ct));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Account().ResumeAsync(ct));
        Assert.Equal(2,renewal);
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("unverified")]
    [InlineData("excess")]
    [InlineData("missing")]
    [InlineData("incomplete")]
    public async Task UnsuccessfulConsentLeavesNoSavedToken(string reason)
    {
        var client = Configured();
        deny = reason=="denied";
        verified = reason!="unverified";
        partial = reason=="incomplete";
        if (reason=="excess") grant += " https://www.googleapis.com/auth/drive";
        if (reason=="missing") grant = "openid email";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(()=>client.ConnectAsync(limit.Token));
        await callback;
        Assert.False(client.Connected);
        Assert.Single(folder.GetFiles());
        Assert.DoesNotContain(secret,error.ToString());
        Assert.DoesNotContain(refresh,error.ToString());
        Assert.DoesNotContain(bearer,error.ToString());
        Assert.DoesNotContain(ConsentCode,error.ToString());
        Assert.Equal(deny?0:1,initial);
    }

    [Fact]
    public async Task OfflineRefreshCanRetryAndFailedRevocationStillErasesTheLocalSession()
    {
        var client = Configured();
        await client.ConnectAsync(limit.Token);
        await callback;
        offline = true;
        var error = await Assert.ThrowsAsync<HttpRequestException>(()=>Account().ResumeAsync(limit.Token));
        Assert.DoesNotContain(secret,error.ToString());
        Assert.True(client.Connected);
        offline = false;
        Assert.Equal(Subject,(await Account().ResumeAsync(limit.Token)).Subject);
        refuseRevocation = true;
        var warning = await Assert.ThrowsAsync<InvalidOperationException>(()=>client.DisconnectAsync(limit.Token));
        Assert.Contains("locally",warning.Message);
        Assert.DoesNotContain(refresh,warning.ToString());
        Assert.False(client.Connected);
        Assert.Single(folder.GetFiles());
    }

    [Fact]
    public async Task CancellationClosesListenerAndNeverWritesSession()
    {
        using var stop = new CancellationTokenSource();
        var client = new GoogleAccount(folder.FullName,http,_=>stop.Cancel(),clock);
        Configured();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>client.ConnectAsync(stop.Token));
        Assert.False(client.Connected);
        Assert.Single(folder.GetFiles());
    }

    static Dictionary<string,string> Parse(string input) => input.TrimStart('?').Split('&')
        .Select(s=>s.Split('=',2)).ToDictionary(p=>WebUtility.UrlDecode(p[0]),p=>WebUtility.UrlDecode(p[1]));

    void Launch(Uri url)
    {
        Assert.Equal("https://accounts.google.com/o/oauth2/v2/auth",url.GetLeftPart(UriPartial.Path));
        authorization = Parse(url.Query);
        Assert.Equal("S256",authorization["code_challenge_method"]);
        Assert.Equal("code",authorization["response_type"]);
        Assert.Equal("openid email "+Scope,authorization["scope"]);
        Assert.Equal("offline",authorization["access_type"]);
        Assert.Equal(FakeClient,authorization["client_id"]);
        Assert.DoesNotContain(secret,url.AbsoluteUri);
        Assert.False(authorization.ContainsKey("code_verifier"));
        Assert.True(authorization["state"].Length>=43);
        var redirect = new Uri(authorization["redirect_uri"]);
        Assert.Equal("127.0.0.1",redirect.Host);
        Assert.Equal("http",redirect.Scheme);
        Assert.True(redirect.Port>0);
        callback = BrowserAsync(redirect);
    }

    async Task BrowserAsync(Uri redirect)
    {
        using var local = new HttpClient(new HttpClientHandler { UseProxy=false,AllowAutoRedirect=false });
        string state = authorization["state"];
        foreach (string query in new[] { "?code=discard&state=unrelated", $"?code=discard&state={state}&state={state}" })
        {
            using var bad = await local.GetAsync(new Uri(redirect,query),limit.Token);
            Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
        }
        string action = deny ? "error=access_denied" : "code="+Uri.EscapeDataString(ConsentCode);
        using var result = await local.GetAsync(new Uri(redirect,"?state="+state+"&"+action),limit.Token);
        Assert.Equal(HttpStatusCode.OK,result.StatusCode);
        Assert.True(result.Headers.CacheControl?.NoStore);
        string body = await result.Content.ReadAsStringAsync(limit.Token);
        Assert.DoesNotContain(ConsentCode,body);
        Assert.DoesNotContain(state,body);
    }

    async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request,CancellationToken token)
    {
        if (offline) throw new HttpRequestException("diagnostic "+secret);
        switch (request.RequestUri!.AbsoluteUri)
        {
            case "https://oauth2.googleapis.com/token":
                Assert.Equal(HttpMethod.Post,request.Method);
                var fields = Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal(FakeClient,fields["client_id"]);
                Assert.Equal(secret,fields["client_secret"]);
                var result = new Dictionary<string,object>
                {
                    ["access_token"]=bearer,["expires_in"]=3600,["token_type"]="Bearer",["scope"]=grant
                };
                if (fields["grant_type"]=="authorization_code")
                {
                    initial++;
                    Assert.Equal(ConsentCode,fields["code"]);
                    Assert.Equal(authorization["redirect_uri"],fields["redirect_uri"]);
                    var hash = SHA256.HashData(Encoding.ASCII.GetBytes(fields["code_verifier"]));
                    var challenge = Convert.ToBase64String(hash).TrimEnd('=').Replace('+','-').Replace('/','_');
                    Assert.Equal(authorization["code_challenge"],challenge);
                    if (!partial) result["refresh_token"] = refresh;
                }
                else
                {
                    renewal++;
                    Assert.Equal("refresh_token",fields["grant_type"]);
                    Assert.Equal(refresh,fields["refresh_token"]);
                    if (invalidGrant)
                        return new(HttpStatusCode.BadRequest)
                        {
                            Content = new StringContent("{\"error\":\"invalid_grant\"}",Encoding.UTF8,"application/json")
                        };
                }
                return Json(result);
            case "https://openidconnect.googleapis.com/v1/userinfo":
                Assert.Equal(HttpMethod.Get,request.Method);
                Assert.Equal(new AuthenticationHeaderValue("Bearer",bearer),request.Headers.Authorization);
                return Json(new { sub=reportedSubject,email="synthetic@example.invalid",email_verified=verified });
            case "https://oauth2.googleapis.com/revoke":
                revoke++;
                Assert.Equal(HttpMethod.Post,request.Method);
                Assert.Equal(refresh,Parse(await request.Content!.ReadAsStringAsync(token))["token"]);
                return new(refuseRevocation ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
            default: throw new InvalidOperationException("Unexpected endpoint.");
        }
    }

    static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json")
    };

    sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct) => respond(request,ct);
    }

    sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
