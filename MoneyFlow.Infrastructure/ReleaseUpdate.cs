using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MoneyFlow.Infrastructure;

// Only an authenticated descriptor can choose the version and digest.
// Never consume an executable path, command line or download URL from the feed.
public sealed class ReleaseUpdate
{
    const string Repository = "https://github.com/Shenith2003/MoneyFlow/releases/";
    const string Certificate = "cbbaf5b0b1b1f278cedb9307b768e9d714e63d166e93e4bb3ccc61cbdcd8852f";
    public const string FeedName = "MoneyFlow-update.txt";
    const int MaxBytes = 256 * 1024 * 1024;
    public Version Version { get; }
    public string InstallerName => $"MoneyFlow-{Version}-win-x64.msi";
    readonly byte[] digest;

    ReleaseUpdate(Version version, byte[] digest) => (Version, this.digest) = (version, digest);

    public static ReleaseUpdate Parse(byte[] manifest)
    {
        if (manifest.Length is 0 or > 8192) throw new InvalidDataException("Invalid update size.");
        var fields = Encoding.ASCII.GetString(manifest).Split('\n');
        if (fields.Length != 5 || fields[0] != "MoneyFlow-win-x64-v1" ||
            !Version.TryParse(fields[1],out var version) || version.Build < 0 || version.Revision >= 0 ||
            version.ToString(3) != fields[1] || version.Major > 255 || version.Minor > 255 || version.Build > 65535 ||
            fields[2].Length != 64 || !fields[2].All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Invalid update descriptor.");
        byte[] der = Convert.FromBase64String(fields[3]);
        if (!SHA256.HashData(der).AsSpan().SequenceEqual(Convert.FromHexString(Certificate)))
            throw new InvalidDataException("Unexpected update publisher.");
        using var cert = X509CertificateLoader.LoadCertificate(der);
        using var rsa = cert.GetRSAPublicKey() ?? throw new InvalidDataException("Invalid signing identity.");
        var signed = Encoding.ASCII.GetBytes(string.Join('\n', fields[..3]));
        if (!rsa.VerifyData(signed, Convert.FromBase64String(fields[4]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidDataException("Invalid MoneyFlow update signature.");
        return new ReleaseUpdate(version, Convert.FromHexString(fields[2]));
    }

    public bool IsNewer(Version current) => Version > new Version(current.Major, current.Minor, current.Build);

    public void VerifyInstaller(Stream file)
    {
        if (file.Length is 0 or > MaxBytes || file.Position != 0 || !SHA256.HashData(file).AsSpan().SequenceEqual(digest))
            throw new InvalidDataException("The installer does not match the signed release.");
    }

    public static async Task<(ReleaseUpdate Update,byte[] Manifest)> LatestAsync(CancellationToken token)
    {
        using var result = new MemoryStream();
        await FetchAsync(new Uri(Repository + "latest/download/" + FeedName), result, 8192, token);
        var bytes = result.ToArray();
        return (Parse(bytes),bytes);
    }

    public async Task DownloadAsync(string directory, byte[] manifest, CancellationToken token)
    {
        var path = Path.Combine(directory, InstallerName);
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, true);
        await FetchAsync(new Uri($"{Repository}download/v{Version}/{InstallerName}"), file, MaxBytes, token);
        file.Position = 0;
        VerifyInstaller(file);
        await File.WriteAllBytesAsync(Path.Combine(directory, FeedName), manifest, token);
    }

    static async Task FetchAsync(Uri uri, Stream target, long limit, CancellationToken token)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, CheckCertificateRevocationList = true });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MoneyFlow-Updater");
        for (int i=0; i<5; i++)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                uri.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("Unexpected update service.");
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next)
            {
                uri = new Uri(uri, next);
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > limit)
                throw new InvalidDataException("MoneyFlow release is unavailable.");
            await using var body = await response.Content.ReadAsStreamAsync(token);
            var buffer = new byte[65536];
            int count;
            while ((count = await body.ReadAsync(buffer, token)) > 0)
            {
                if (target.Position + count > limit) throw new InvalidDataException("Update size limit exceeded.");
                await target.WriteAsync(buffer.AsMemory(0, count), token);
            }
            return;
        }
        throw new InvalidDataException("Too many redirects.");
    }
}
