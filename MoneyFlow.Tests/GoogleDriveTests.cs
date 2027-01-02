using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MoneyFlow.Infrastructure;

namespace MoneyFlow.Tests;

// No network or user configuration. The handler supplies synthetic Drive v3 responses.
public sealed class GoogleDriveTests
{
    const string Name = "mf-v1-72e4-100b";
    const string Id = "id_1-X";
    const string Marker = "synthetic-private";
    const string Upload = "https://www.googleapis.com/upload/drive/v3/files";
    static readonly byte[] Sample = [1, 10, 255, 0, 82, 89, 199];

    sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!;
            Assert.Equal("www.googleapis.com", url.Host);
            Assert.Equal("https", url.Scheme);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(Marker, request.Headers.Authorization?.Parameter);
            Assert.DoesNotContain(Marker, url.AbsoluteUri);
            Assert.True(request.Headers.CacheControl?.NoStore);
            return send(request);
        }
    }

    static GoogleDrive Drive(HttpClient http) => new(_ => Task.FromResult(Marker), http);

    [Fact]
    public async Task ActualTransportAndCloudCodecAgreeOnFirstSaveLaterRevisionsAndRecovery()
    {
        // Use the real transport, serializer, encryption and ledger together.
        // The only replacement is the final HTTP handler.
        var files = new Dictionary<string,(string Name,byte[] Data)>();
        var allocated = 0;
        using var client = new HttpClient(new Handler(async request =>
        {
            var url = request.RequestUri!;
            if (url.AbsolutePath.EndsWith("/generateIds"))
                return Json(new { ids = new[] { "id_" + ++allocated } });
            if (request.Method == HttpMethod.Post)
            {
                var parts = Assert.IsType<MultipartContent>(request.Content).ToArray();
                using var meta = JsonDocument.Parse(await parts[0].ReadAsByteArrayAsync());
                var id = meta.RootElement.GetProperty("id").GetString()!;
                var name = meta.RootElement.GetProperty("name").GetString()!;
                Assert.Equal("appDataFolder",meta.RootElement.GetProperty("parents")[0].GetString());
                var data = (await parts[1].ReadAsByteArrayAsync()).ToArray();
                Assert.True(data.AsSpan().IndexOf(Encoding.UTF8.GetBytes("synthetic-savings")) < 0);
                files.Add(id,(name,data));
                return Json(FileRow(id,name,body:data));
            }
            if (url.AbsolutePath.EndsWith("/files"))
                return Json(new { files = files.Select(p=>FileRow(p.Key,p.Value.Name,body:p.Value.Data)).ToArray() });
            var file = url.Segments.Last();
            var stored = files[file];
            return url.Query.Contains("alt=media")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(stored.Data) }
                : Json(FileRow(file,stored.Name,body:stored.Data));
        }));
        using var session = new CloudWorkspace(Drive(client),"person");
        using var ledger = await session.OpenAsync("sample passphrase",default);
        ledger.CommitCloud = bytes=>session.SaveAsync(bytes,default).GetAwaiter().GetResult();
        var p = ledger.CreateProfile("synthetic-savings",false);
        ledger.CreateAccount(new("Wallet",MoneyFlow.Domain.AccountKind.Wallet,p,Created:DateTime.Today),123_456);
        Assert.Equal(3,files.Count);
        using var second = new CloudWorkspace(Drive(client),"person");
        using var restored = await second.OpenExistingAsync(session.RecoveryKey,default);
        Assert.Equal(123_456,Assert.Single(restored.Accounts()).Balance);
        Assert.Equal("synthetic-savings",Assert.Single(restored.Profiles()).Name);
    }

    static HttpResponseMessage Json(object body, int status = 200) => new((HttpStatusCode)status)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
    };

    static object FileRow(string id = Id, string name = Name, string space = "appDataFolder",
        byte[]? body = null, long? length = null)
    {
        body ??= Sample;
        return new
        {
            id, name, spaces = new[] { space }, createdTime = "2026-06-16T01:02:03.456Z",
            size = (length ?? body.LongLength).ToString(System.Globalization.CultureInfo.InvariantCulture),
            sha256Checksum = Convert.ToHexStringLower(SHA256.HashData(body))
        };
    }

    static async Task Fails(DriveFailure expected, Func<Task> operation)
    {
        var error = await Assert.ThrowsAsync<DriveException>(operation);
        Assert.Equal(expected,error.Failure);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(Marker,error.ToString());
    }

    [Fact]
    public async Task RequestsOnlyTheAppDataSpaceAndPaginatesWithoutMixingApps()
    {
        int count = 0;
        using var client = new HttpClient(new Handler(request =>
        {
            var url = request.RequestUri!;
            Assert.Equal(HttpMethod.Get, request.Method);
            count++;
            if (count == 1)
            {
                Assert.Equal("/drive/v3/files/generateIds",url.AbsolutePath);
                Assert.Contains("space=appDataFolder",url.Query);
                return Task.FromResult(Json(new { ids = new[] { Id } }));
            }
            Assert.Equal("/drive/v3/files",url.AbsolutePath);
            Assert.Contains("spaces=appDataFolder",url.Query);
            Assert.Contains("name contains 'mf-v1-'",Uri.UnescapeDataString(url.Query));
            if (count == 2)
                return Task.FromResult(Json(new { nextPageToken = "x&y=z+/a", files = new[]
                {
                    FileRow(), FileRow("2", "ef-v1-01"), FileRow("3","mf-v2-02")
                }}));
            Assert.Contains("pageToken=x%26y%3Dz%2B%2Fa",url.Query);
            return Task.FromResult(Json(new { files = new[] { FileRow(),FileRow("4", "mf-v1-06") } }));
        }));
        var drive = Drive(client);
        Assert.Equal(Id,await drive.GenerateIdAsync(default));
        var rows = await drive.ListAsync(default);
        Assert.Equal(3,count);
        Assert.Equal(new[] { Id,"4" },rows.Select(f=>f.Id));
        Assert.Equal(Sample.LongLength,rows[0].Size);
        Assert.Equal(TimeSpan.Zero,rows[0].Created.Offset);
    }

    [Theory]
    [InlineData("partial", DriveFailure.Conflict)]
    [InlineData("inconsistent", DriveFailure.Conflict)]
    [InlineData("cycle", DriveFailure.Other)]
    [InlineData("missing", DriveFailure.Other)]
    public async Task NeverAcceptsIncompleteListings(string kind, DriveFailure failure)
    {
        int requests = 0;
        using var client = new HttpClient(new Handler(_ =>
        {
            Assert.True(++requests <= 2);
            return Task.FromResult(kind switch
            {
                "partial" => Json(new { incompleteSearch=true,files=Array.Empty<object>() }),
                "inconsistent" => Json(new { files=new[] { FileRow(),FileRow(name:"mf-v1-a") } }),
                "cycle" => Json(new { files=Array.Empty<object>(),nextPageToken="loop" }),
                _ => Json(new { message = Marker })
            });
        }));
        await Fails(failure,()=>Drive(client).ListAsync(default));
    }

    [Fact]
    public async Task QuotaReadsWholeAccountUsageAndSupportsNoFixedLimit()
    {
        int calls = 0;
        using var client = new HttpClient(new Handler(request =>
        {
            Assert.Equal("/drive/v3/about",request.RequestUri?.AbsolutePath);
            Assert.Contains("storageQuota",request.RequestUri!.Query);
            return Task.FromResult(++calls==1 ?
                Json(new { storageQuota = new { usage="6000000000",limit="9000000000" } }) :
                Json(new { storageQuota = new { usage="123" } }));
        }));
        Assert.Equal(new CloudQuota(6_000_000_000,9_000_000_000),await Drive(client).QuotaAsync(default));
        Assert.Equal(new CloudQuota(123,null),await Drive(client).QuotaAsync(default));
    }

    [Fact]
    public async Task LostResponseThenDuplicateCreateVerifiesSameIdAndEncryptedBytes()
    {
        int posts = 0, reads = 0;
        using var client = new HttpClient(new Handler(async request =>
        {
            if(request.Method == HttpMethod.Post)
            {
                Assert.Contains("uploadType=multipart",request.RequestUri!.Query);
                var parts = Assert.IsType<MultipartContent>(request.Content).ToArray();
                Assert.Equal(2,parts.Length);
                using var meta = JsonDocument.Parse(await parts[0].ReadAsByteArrayAsync());
                Assert.Equal(Name,meta.RootElement.GetProperty("name").GetString());
                Assert.Equal(Id,meta.RootElement.GetProperty("id").GetString());
                Assert.Equal("appDataFolder",meta.RootElement.GetProperty("parents").EnumerateArray().Single().GetString());
                Assert.Equal(Sample,await parts[1].ReadAsByteArrayAsync());
                if (++posts == 1) throw new HttpRequestException(Marker);
                return Json(new { message = Marker },409);
            }
            Assert.Equal(HttpMethod.Get,request.Method);
            Assert.Equal("/drive/v3/files/"+Id,request.RequestUri!.AbsolutePath);
            reads++;
            return Json(FileRow());
        }));
        var drive = Drive(client);
        await Fails(DriveFailure.Offline,()=>drive.CreateAsync(Id,Name,Sample,default));
        await drive.CreateAsync(Id,Name,Sample,default);
        Assert.Equal((2,1),(posts,reads));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AcknowledgementForOtherBytesNeverCountsAsSaved(bool duplicate)
    {
        var different = Sample.Reverse().ToArray();
        using var client = new HttpClient(new Handler(request =>
            Task.FromResult(request.Method == HttpMethod.Post && duplicate
                ? Json(new { },409) : Json(FileRow(body:different)))));
        await Fails(DriveFailure.Conflict,()=>Drive(client).CreateAsync(Id,Name,Sample,default));
    }

    [Fact]
    public async Task LargeUploadContinuesAtTheAcknowledgedByte()
    {
        byte[] data = new byte[8 * 1024 * 1024 + 211];
        data[^1] = 0xA7;
        int calls = 0;
        using var client = new HttpClient(new Handler(async request =>
        {
            if (++calls == 1)
            {
                Assert.Equal(HttpMethod.Post,request.Method);
                Assert.Contains("uploadType=resumable",request.RequestUri!.Query);
                Assert.Contains("appDataFolder",await request.Content!.ReadAsStringAsync());
                var init = new HttpResponseMessage(HttpStatusCode.OK);
                init.Headers.Location = new Uri(Upload+"?uploadType=resumable&upload_id=sample");
                return init;
            }
            Assert.Equal(HttpMethod.Put,request.Method);
            var range = request.Content!.Headers.ContentRange!;
            Assert.Equal(data.LongLength,range.Length);
            if (calls == 2)
            {
                Assert.Equal(0L,range.From);
                Assert.Equal(8_388_607L,range.To);
                var pending = new HttpResponseMessage((HttpStatusCode)308);
                Assert.True(pending.Headers.TryAddWithoutValidation("Range","bytes=0-8126463"));
                return pending;
            }
            Assert.Equal(8_126_464L,range.From);
            Assert.Equal(data.LongLength-1,range.To);
            Assert.Equal(data[8_126_464..],await request.Content.ReadAsByteArrayAsync());
            return Json(FileRow(body:data));
        }));
        await Drive(client).CreateAsync(Id,Name,data,default);
        Assert.Equal(3,calls);
    }

    [Theory]
    [InlineData("https://example.com/upload/drive/v3/files")]
    [InlineData("http://www.googleapis.com/upload/drive/v3/files")]
    [InlineData("https://www.googleapis.com/drive/v3/files")]
    public async Task ResumableUploadsKeepCredentialsAndDataOnTheDriveUploadEndpoint(string destination)
    {
        int calls = 0;
        using var client = new HttpClient(new Handler(_ =>
        {
            Assert.Equal(1,++calls);
            var init = new HttpResponseMessage(HttpStatusCode.OK);
            init.Headers.Location = new Uri(destination);
            return Task.FromResult(init);
        }));
        await Fails(DriveFailure.Other,()=>Drive(client).CreateAsync(Id,Name,new byte[5_000_001],default));
    }

    [Theory]
    [InlineData("ef-v1-72e4-100b","appDataFolder")]
    [InlineData("mf-v2-72e4-100b","appDataFolder")]
    [InlineData(Name,"drive")]
    public async Task OtherNamesOrSpacesAreNeverDownloadedOrDeleted(string name,string space)
    {
        int calls = 0;
        using var client = new HttpClient(new Handler(request =>
        {
            calls++;
            Assert.Equal(HttpMethod.Get,request.Method);
            Assert.DoesNotContain("alt=media",request.RequestUri!.Query);
            return Task.FromResult(Json(FileRow(name:name,space:space)));
        }));
        var drive = Drive(client);
        await Fails(DriveFailure.Conflict,()=>drive.DeleteAsync(Id,default));
        await Fails(DriveFailure.Conflict,()=>drive.DownloadAsync(Id,default));
        await Fails(DriveFailure.Other,()=>drive.CreateAsync(Id,"ef-v1-001",Sample,default));
        await Fails(DriveFailure.Other,()=>drive.DownloadAsync("../other",default));
        Assert.Equal(2,calls);
    }

    [Fact]
    public async Task ReadsOnlyVerifiedBytesAndDeletesOnlyTheSpecifiedSnapshot()
    {
        int downloads = 0, deletes = 0;
        using var client = new HttpClient(new Handler(request =>
        {
            var uri = request.RequestUri!;
            Assert.Equal("/drive/v3/files/"+Id,uri.AbsolutePath);
            if (request.Method == HttpMethod.Delete)
            {
                deletes++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            if (uri.Query == "?alt=media")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(++downloads == 1 ? Sample : Sample.Reverse().ToArray())
                });
            return Task.FromResult(Json(FileRow()));
        }));
        var drive = Drive(client);
        Assert.Equal(Sample,await drive.DownloadAsync(Id,default));
        await Fails(DriveFailure.Conflict,()=>drive.DownloadAsync(Id,default));
        await drive.DeleteAsync(Id,default);
        Assert.Equal((2,1),(downloads,deletes));
    }

    [Theory]
    [InlineData(401,"authError",DriveFailure.Authorization)]
    [InlineData(403,"insufficientPermissions",DriveFailure.Authorization)]
    [InlineData(403,"storageQuotaExceeded",DriveFailure.Quota)]
    [InlineData(403,"userRateLimitExceeded",DriveFailure.Quota)]
    [InlineData(429,"rateLimitExceeded",DriveFailure.Quota)]
    [InlineData(503,"backendError",DriveFailure.Offline)]
    [InlineData(409,"conflict",DriveFailure.Conflict)]
    [InlineData(400,"badRequest",DriveFailure.Other)]
    public async Task MapsDriveErrorsWithoutDisclosingRemoteMessages(int code,string reason,DriveFailure expected)
    {
        using var client = new HttpClient(new Handler(_ => Task.FromResult(
            Json(new { error = new { message=Marker,errors=new[] { new { reason } } } },code))));
        await Fails(expected,()=>Drive(client).ListAsync(default));
    }

    [Fact]
    public async Task ExpiredIdentityOrCancelledRequestNeverReachesDrive()
    {
        using var client = new HttpClient(new Handler(_ => throw new Exception("Unexpected request")));
        var drive = new GoogleDrive(_=>throw new InvalidOperationException(Marker),client);
        await Fails(DriveFailure.Authorization,()=>drive.QuotaAsync(default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>Drive(client).ListAsync(new CancellationToken(true)));
    }
}
