using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace MoneyFlow.Infrastructure;

public record CloudFile(string Id, string Name, long Size, DateTimeOffset Created);
public record CloudQuota(long Used, long? Limit);

public interface ICloudDrive
{
    Task<string> GenerateIdAsync(CancellationToken ct);
    Task<IReadOnlyList<CloudFile>> ListAsync(CancellationToken ct);
    Task CreateAsync(string id, string name, byte[] content, CancellationToken ct);
    Task<byte[]> DownloadAsync(string id, CancellationToken ct);
    Task DeleteAsync(string id, CancellationToken ct);
    Task<CloudQuota> QuotaAsync(CancellationToken ct);
}

public enum DriveFailure { Quota, Offline, Authorization, Conflict, Other }

public sealed class DriveException(DriveFailure failure) : Exception(failure switch
{
    DriveFailure.Quota => "Google Drive storage or request quota reached.",
    DriveFailure.Offline => "Cannot reach Google Drive. Check your connection and try again.",
    DriveFailure.Authorization => "Reconnect your Google account and grant access to app data.",
    DriveFailure.Conflict => "The Google Drive snapshot changed. Check for conflicts before saving.",
    _ => "Google Drive could not verify the operation."
})
{
    public DriveFailure Failure { get; } = failure;
}

/// <summary>Drive v3 appDataFolder only. Bind accessToken to one Google subject.
/// The caller keeps a generated ID and the exact encrypted bytes until verified.</summary>
public sealed class GoogleDrive(Func<CancellationToken, Task<string>> accessToken, HttpClient? client = null) : ICloudDrive
{
    const string Api = "https://www.googleapis.com/drive/v3/";
    const string Upload = "https://www.googleapis.com/upload/drive/v3/files";
    const string Space = "appDataFolder";
    const string Prefix = "mf-v1-";
    const string Binary = "application/octet-stream";
    const string Fields = "id,name,size,spaces,createdTime";
    const int MaxBytes = 256 * 1024 * 1024;
    const int MaxJson = 1024 * 1024;
    static readonly HttpClient Shared = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, CheckCertificateRevocationList = true
    }) { Timeout = Timeout.InfiniteTimeSpan };

    static string Id(string id) =>
        id.Length is > 0 and <= 256 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? id : throw new DriveException(DriveFailure.Other);

    static bool OwnName(string name) => name.StartsWith(Prefix, StringComparison.Ordinal) &&
        name.Length > Prefix.Length && name.Length <= 512 &&
        name.AsSpan(Prefix.Length).IndexOfAnyExcept("0123456789abcdef-") < 0;

    static string Text(JsonElement data, string key) =>
        data.GetProperty(key).GetString() ?? throw new DriveException(DriveFailure.Other);

    static long Bytes(JsonElement data, string key) =>
        long.TryParse(Text(data, key), NumberStyles.None, CultureInfo.InvariantCulture, out long n)
            ? n : throw new DriveException(DriveFailure.Other);

    static CloudFile FileInfo(JsonElement data)
    {
        string name = Text(data, "name");
        if (!OwnName(name) || !data.GetProperty("spaces").EnumerateArray().Any(s => s.ValueEquals(Space)))
            throw new DriveException(DriveFailure.Conflict);
        return new CloudFile(Id(Text(data, "id")), name, Bytes(data, "size"),
            data.GetProperty("createdTime").GetDateTimeOffset());
    }

    public Task<string> GenerateIdAsync(CancellationToken ct) =>
        JsonAsync(new(HttpMethod.Get, Api + "files/generateIds?count=1&space=appDataFolder&fields=ids"),
            json => Id(json.GetProperty("ids").EnumerateArray().Single().GetString() ??
                throw new DriveException(DriveFailure.Other)), ct);

    public Task<CloudQuota> QuotaAsync(CancellationToken ct) =>
        JsonAsync(new(HttpMethod.Get, Api + "about?fields=storageQuota(usage,limit)"), json =>
        {
            var q = json.GetProperty("storageQuota");
            return new CloudQuota(Bytes(q, "usage"), q.TryGetProperty("limit", out _) ? Bytes(q, "limit") : null);
        }, ct);

    public async Task<IReadOnlyList<CloudFile>> ListAsync(CancellationToken ct)
    {
        // Missing pages must never look like an empty account or a single current head.
        var files = new Dictionary<string, CloudFile>(StringComparer.Ordinal);
        var pages = new HashSet<string>(StringComparer.Ordinal);
        string url = Api + "files?spaces=appDataFolder&pageSize=500&q=" +
            Uri.EscapeDataString("trashed = false and name contains 'mf-v1-'") +
            "&fields=nextPageToken,incompleteSearch,files(" + Fields + ")";
        string? next = null;
        do
        {
            string page = next == null ? url : url + "&pageToken=" + Uri.EscapeDataString(next);
            next = await JsonAsync(new(HttpMethod.Get, page), json =>
            {
                if (json.TryGetProperty("incompleteSearch", out var partial) && partial.GetBoolean())
                    throw new DriveException(DriveFailure.Conflict);
                foreach (var item in json.GetProperty("files").EnumerateArray())
                {
                    if (!Text(item, "name").StartsWith(Prefix, StringComparison.Ordinal)) continue;
                    var file = FileInfo(item);
                    if (!files.TryAdd(file.Id, file) && files[file.Id] != file)
                        throw new DriveException(DriveFailure.Conflict);
                }
                return json.TryGetProperty("nextPageToken", out _) ? Text(json, "nextPageToken") : null;
            }, ct).ConfigureAwait(false);
            if (next != null && (next.Length is 0 or > 8192 || !pages.Add(next) || pages.Count > 256))
                throw new DriveException(DriveFailure.Other);
        } while (next != null);
        return files.Values.ToArray();
    }

    static (CloudFile File, string? Hash) Metadata(JsonElement json) =>
        (FileInfo(json), json.TryGetProperty("sha256Checksum", out _) ? Text(json, "sha256Checksum") : null);

    Task<(CloudFile File, string? Hash)> InspectAsync(string id, CancellationToken ct) =>
        JsonAsync(new(HttpMethod.Get, Api + "files/" + Id(id) + "?fields=" + Fields + ",sha256Checksum"),
            json =>
            {
                var remote = Metadata(json);
                if (remote.File.Id != id) throw new DriveException(DriveFailure.Conflict);
                return remote;
            }, ct);

    public async Task DeleteAsync(string id, CancellationToken ct)
    {
        // appDataFolder may contain other application namespaces. Validate before
        // deletion even when the ID came from a previously authenticated snapshot.
        await InspectAsync(id, ct).ConfigureAwait(false);
        await SendAsync(new(HttpMethod.Delete, Api + "files/" + Id(id)),
            (response, _) => Task.FromResult(response.StatusCode == HttpStatusCode.NoContent
                ? true : throw new DriveException(DriveFailure.Other)), ct).ConfigureAwait(false);
    }

    public async Task<byte[]> DownloadAsync(string id, CancellationToken ct)
    {
        var remote = await InspectAsync(id, ct).ConfigureAwait(false);
        return await DownloadAsync(remote.File, remote.Hash, ct).ConfigureAwait(false);
    }

    Task<byte[]> DownloadAsync(CloudFile file, string? hash, CancellationToken ct)
    {
        if (file.Size is <= 0 or > MaxBytes) throw new DriveException(DriveFailure.Other);
        return SendAsync(new(HttpMethod.Get, Api + "files/" + Id(file.Id) + "?alt=media"), async (response, token) =>
        {
            if (response.StatusCode != HttpStatusCode.OK ||
                response.Content.Headers.ContentLength is long length && length != file.Size)
                throw new DriveException(DriveFailure.Conflict);
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var bytes = new byte[(int)file.Size];
            await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            if (await stream.ReadAsync(new byte[1], token).ConfigureAwait(false) != 0 ||
                hash != null && !HashMatches(bytes, hash))
                throw new DriveException(DriveFailure.Conflict);
            return bytes;
        }, ct);
    }

    static bool HashMatches(byte[] bytes, string hash) =>
        string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), hash, StringComparison.OrdinalIgnoreCase);

    public async Task CreateAsync(string id, string name, byte[] content, CancellationToken ct)
    {
        if (!OwnName(name) || content.Length is 0 or > MaxBytes) throw new DriveException(DriveFailure.Other);
        var metadata = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = Id(id), name, mimeType = Binary, parents = new[] { Space }
        });
        (CloudFile File, string? Hash) remote;
        try
        {
            remote = content.Length <= 5_000_000
                ? await MultipartAsync(metadata, content, ct).ConfigureAwait(false)
                : await ResumableAsync(metadata, content, ct).ConfigureAwait(false);
        }
        catch (DriveException ex) when (ex.Failure == DriveFailure.Conflict)
        {
            // A lost acknowledgement followed by another create with the same
            // pre-generated ID yields HTTP 409. Verify before accepting that ID.
            remote = await InspectAsync(id, ct).ConfigureAwait(false);
        }
        if (remote.File.Id != id || remote.File.Name != name || remote.File.Size != content.Length)
            throw new DriveException(DriveFailure.Conflict);
        bool matches = remote.Hash != null
            ? HashMatches(content, remote.Hash)
            : (await DownloadAsync(remote.File, null, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(content);
        if (!matches) throw new DriveException(DriveFailure.Conflict);
    }

    static ByteArrayContent Part(byte[] content, string mediaType)
    {
        var part = new ByteArrayContent(content);
        part.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return part;
    }

    Task<(CloudFile File, string? Hash)> MultipartAsync(byte[] metadata, byte[] content, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Upload + "?uploadType=multipart&fields=" + Fields + ",sha256Checksum")
        {
            Content = new MultipartContent("related") { Part(metadata, "application/json"), Part(content, Binary) }
        };
        return JsonAsync(request, Metadata, ct);
    }

    async Task<(CloudFile File, string? Hash)> ResumableAsync(byte[] metadata, byte[] content, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Upload + "?uploadType=resumable&fields=" + Fields + ",sha256Checksum")
        {
            Content = Part(metadata, "application/json")
        };
        request.Headers.Add("X-Upload-Content-Type", Binary);
        request.Headers.Add("X-Upload-Content-Length", content.Length.ToString(CultureInfo.InvariantCulture));
        var session = await SendAsync(request, (response, _) =>
        {
            var location = response.Headers.Location;
            if (location is not { IsAbsoluteUri: true } || location.Scheme != Uri.UriSchemeHttps ||
                location.Host != "www.googleapis.com" || !location.IsDefaultPort || location.UserInfo.Length != 0 ||
                location.AbsolutePath != "/upload/drive/v3/files" || location.Fragment.Length != 0)
                throw new DriveException(DriveFailure.Other);
            return Task.FromResult(location);
        }, ct).ConfigureAwait(false);

        // Chunks are 256 KiB multiples. Continue from the server's exact acknowledged
        // byte, never the amount we attempted to send. Do not persist session URLs.
        const int chunkSize = 8 * 1024 * 1024;
        int offset = 0;
        for (int attempt = 0; attempt < MaxBytes / chunkSize + 8; attempt++)
        {
            int count = Math.Min(chunkSize, content.Length - offset);
            var chunk = new ByteArrayContent(content, offset, count);
            chunk.Headers.ContentType = new MediaTypeHeaderValue(Binary);
            chunk.Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + count - 1, content.Length);
            var part = new HttpRequestMessage(HttpMethod.Put, session) { Content = chunk };
            var result = await SendAsync<(CloudFile File, string? Hash)?>(part, async (response, token) =>
            {
                if ((int)response.StatusCode != 308)
                {
                    if (offset + count != content.Length) throw new DriveException(DriveFailure.Other);
                    using var doc = await ParseAsync(response.Content, token).ConfigureAwait(false);
                    return Metadata(doc.RootElement);
                }
                if (!response.Headers.TryGetValues("Range", out var headers) ||
                    !RangeHeaderValue.TryParse(headers.Single(), out var range) || range.Unit != "bytes" ||
                    range.Ranges.Single() is not { From: 0, To: long end } ||
                    end < offset || end >= offset + count || end >= content.Length - 1)
                    throw new DriveException(DriveFailure.Other);
                offset = (int)end + 1;
                return null;
            }, ct, acceptResume: true).ConfigureAwait(false);
            if (result.HasValue) return result.Value;
        }
        throw new DriveException(DriveFailure.Offline);
    }

    static async Task<JsonDocument> ParseAsync(HttpContent content, CancellationToken ct)
    {
        await content.LoadIntoBufferAsync(MaxJson, ct).ConfigureAwait(false);
        return JsonDocument.Parse(await content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
    }

    Task<T> JsonAsync<T>(HttpRequestMessage request, Func<JsonElement, T> parse, CancellationToken ct) =>
        SendAsync(request, async (response, token) =>
        {
            using var doc = await ParseAsync(response.Content, token).ConfigureAwait(false);
            return parse(doc.RootElement);
        }, ct);

    async Task<T> SendAsync<T>(HttpRequestMessage request, Func<HttpResponseMessage, CancellationToken, Task<T>> read,
        CancellationToken ct, bool acceptResume = false)
    {
        using (request)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            var token = deadline.Token;
            try
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    string bearer = await accessToken(token).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(bearer)) throw new DriveException(DriveFailure.Authorization);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                }
                catch (InvalidOperationException) { throw new DriveException(DriveFailure.Authorization); }
                request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true, NoCache = true };
                using var response = await (client ?? Shared).SendAsync(request,
                    HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode && !(acceptResume && (int)response.StatusCode == 308))
                    throw new DriveException(await FailureAsync(response, token).ConfigureAwait(false));
                return await read(response, token).ConfigureAwait(false);
            }
            catch (DriveException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or TimeoutException)
            {
                throw new DriveException(DriveFailure.Offline);
            }
            // Never include response bodies, access tokens, session URLs or IDs in diagnostics.
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException
                or FormatException or ArgumentException or OverflowException)
            {
                throw new DriveException(DriveFailure.Other);
            }
        }
    }

    static async Task<DriveFailure> FailureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        int status = (int)response.StatusCode;
        if (status == 403)
        {
            try
            {
                using var doc = await ParseAsync(response.Content, ct).ConfigureAwait(false);
                if (doc.RootElement.TryGetProperty("error", out var error) && error.TryGetProperty("errors", out var errors))
                    foreach (var entry in errors.EnumerateArray())
                        if (entry.TryGetProperty("reason", out var reason) && reason.GetString() is
                            "storageQuotaExceeded" or "quotaExceeded" or "dailyLimitExceeded" or
                            "userRateLimitExceeded" or "rateLimitExceeded" or "activeItemCreationLimitExceeded")
                            return DriveFailure.Quota;
            }
            catch (JsonException) { }
            return DriveFailure.Authorization;
        }
        return status switch
        {
            401 => DriveFailure.Authorization,
            429 or 507 => DriveFailure.Quota,
            404 or 409 or 412 => DriveFailure.Conflict,
            408 or >= 500 => DriveFailure.Offline,
            _ => DriveFailure.Other
        };
    }
}
