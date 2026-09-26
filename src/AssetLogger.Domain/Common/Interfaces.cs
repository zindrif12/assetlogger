namespace AssetLogger.Domain.Common;

/// <summary>Object storage behind an interface: R2 in production, in-memory in tests.</summary>
public interface IObjectStore
{
    /// <summary>Time-limited URL the device PUTs the object to directly. The API never proxies bytes.</summary>
    Task<Uri> PresignUploadAsync(string key, string contentType, long sizeBytes, TimeSpan ttl, CancellationToken ct = default);
    Task<Uri> PresignDownloadAsync(string key, TimeSpan ttl, CancellationToken ct = default);
    Task<bool> ExistsAsync(string key, CancellationToken ct = default);
    Task PutAsync(string key, Stream content, string contentType, CancellationToken ct = default);
}

public sealed record OutboundMessage(string RecipientAddress, string Subject, string Body, string EventKey);

public interface INotificationChannel
{
    string Name { get; }
    Task<bool> SendAsync(OutboundMessage message, CancellationToken ct = default);
}

/// <summary>Hashing for passwords and PINs. PBKDF2 at pilot; swap to Argon2id at GA without touching callers.</summary>
public interface IPasswordHasher
{
    string Hash(string secret);
    bool Verify(string secret, string hash);
}
