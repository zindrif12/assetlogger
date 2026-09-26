using System.Security.Cryptography;
using Amazon.S3;
using Amazon.S3.Model;
using AssetLogger.Domain.Common;
using Microsoft.Extensions.Options;

namespace AssetLogger.Infrastructure.Storage;

public sealed class R2Options
{
    public string AccountId { get; set; } = "";
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";
    public string Bucket { get; set; } = "assetlogger";
}

/// <summary>Cloudflare R2 through the S3-compatible API. Devices upload/download directly via presigned URLs; the API never proxies bytes.</summary>
public sealed class R2ObjectStore : IObjectStore
{
    private readonly IAmazonS3 _s3; private readonly string _bucket;
    public R2ObjectStore(IOptions<R2Options> opt)
    {
        var o = opt.Value; _bucket = o.Bucket;
        _s3 = new AmazonS3Client(o.AccessKey, o.SecretKey, new AmazonS3Config { ServiceURL = $"https://{o.AccountId}.r2.cloudflarestorage.com", ForcePathStyle = true });
    }
    public Task<Uri> PresignUploadAsync(string key, string contentType, long sizeBytes, TimeSpan ttl, CancellationToken ct = default)
    {
        var req = new GetPreSignedUrlRequest { BucketName = _bucket, Key = key, Verb = HttpVerb.PUT, Expires = DateTime.UtcNow.Add(ttl), ContentType = contentType };
        return Task.FromResult(new Uri(_s3.GetPreSignedURL(req)));
    }
    public Task<Uri> PresignDownloadAsync(string key, TimeSpan ttl, CancellationToken ct = default)
        => Task.FromResult(new Uri(_s3.GetPreSignedURL(new GetPreSignedUrlRequest { BucketName = _bucket, Key = key, Verb = HttpVerb.GET, Expires = DateTime.UtcNow.Add(ttl) })));
    public async Task<bool> ExistsAsync(string key, CancellationToken ct = default)
    {
        try { await _s3.GetObjectMetadataAsync(_bucket, key, ct); return true; }
        catch (AmazonS3Exception e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound) { return false; }
    }
    public Task PutAsync(string key, Stream content, string contentType, CancellationToken ct = default)
        => _s3.PutObjectAsync(new PutObjectRequest { BucketName = _bucket, Key = key, InputStream = content, ContentType = contentType }, ct);
}

/// <summary>Local-disk store for development so the stack runs with no cloud account at all.</summary>
public sealed class LocalObjectStore : IObjectStore
{
    private readonly string _root; private readonly string _publicBase;
    public LocalObjectStore(string root, string publicBase) { _root = root; _publicBase = publicBase.TrimEnd('/'); Directory.CreateDirectory(root); }
    private string Path(string key) => System.IO.Path.Combine(_root, key.Replace('/', System.IO.Path.DirectorySeparatorChar));
    public Task<Uri> PresignUploadAsync(string key, string contentType, long sizeBytes, TimeSpan ttl, CancellationToken ct = default) => Task.FromResult(new Uri($"{_publicBase}/dev-blob/{key}"));
    public Task<Uri> PresignDownloadAsync(string key, TimeSpan ttl, CancellationToken ct = default) => Task.FromResult(new Uri($"{_publicBase}/dev-blob/{key}"));
    public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => Task.FromResult(File.Exists(Path(key)));
    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken ct = default)
    {
        var p = Path(key); Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        await using var f = File.Create(p); await content.CopyToAsync(f, ct);
    }
    public Stream Open(string key) => File.OpenRead(Path(key));
}

/// <summary>PBKDF2-SHA256, 100k iterations. Format: PBKDF2$iterations$saltB64$hashB64. Swap for Argon2id at GA behind the same interface.</summary>
public sealed class Pbkdf2Hasher : IPasswordHasher
{
    private const int Iterations = 100_000;
    public string Hash(string secret)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(secret, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"PBKDF2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }
    public bool Verify(string secret, string stored)
    {
        var parts = stored.Split('$'); if (parts.Length != 4 || parts[0] != "PBKDF2") return false;
        var iters = int.Parse(parts[1]); var salt = Convert.FromBase64String(parts[2]); var expected = Convert.FromBase64String(parts[3]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(secret, salt, iters, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}

/// <summary>Set once per request by the API from the authenticated principal (or from the tag on public scan routes).</summary>
public sealed class TenantContext : ITenantContext
{
    public Guid TenantId { get; private set; }
    public bool IsResolved { get; private set; }
    public void Resolve(Guid tenantId) { TenantId = tenantId; IsResolved = true; }
}
