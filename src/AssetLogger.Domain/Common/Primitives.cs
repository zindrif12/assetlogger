using System.Security.Cryptography;

namespace AssetLogger.Domain.Common;

/// <summary>Time-ordered UUIDs (v7) so primary keys index well and stay unguessable.</summary>
public static class Uuid7
{
    public static Guid New() => New(DateTimeOffset.UtcNow);

    public static Guid New(DateTimeOffset at)
    {
        Span<byte> b = stackalloc byte[16];
        RandomNumberGenerator.Fill(b);
        long ms = at.ToUnixTimeMilliseconds();
        b[0] = (byte)(ms >> 40); b[1] = (byte)(ms >> 32); b[2] = (byte)(ms >> 24);
        b[3] = (byte)(ms >> 16); b[4] = (byte)(ms >> 8); b[5] = (byte)ms;
        b[6] = (byte)((b[6] & 0x0F) | 0x70);   // version 7
        b[8] = (byte)((b[8] & 0x3F) | 0x80);   // RFC 4122 variant
        // Guid's constructor expects little-endian for the first three groups; swap so the string form is big-endian.
        return new Guid(
            (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3],
            (short)((b[4] << 8) | b[5]),
            (short)((b[6] << 8) | b[7]),
            b[8], b[9], b[10], b[11], b[12], b[13], b[14], b[15]);
    }
}

public interface IClock { DateTimeOffset UtcNow { get; } }
public sealed class SystemClock : IClock { public DateTimeOffset UtcNow => DateTimeOffset.UtcNow; }

/// <summary>A domain rule was violated. Code is stable and machine-readable (surfaces as problem+json).</summary>
public sealed class DomainException : Exception
{
    public string Code { get; }
    public DomainException(string code, string message) : base(message) => Code = code;
}

public static class Guard
{
    public static string NotBlank(string? value, string field)
        => string.IsNullOrWhiteSpace(value) ? throw new DomainException("validation.required", $"{field} is required.") : value.Trim();
    public static void True(bool condition, string code, string message) { if (!condition) throw new DomainException(code, message); }
}

/// <summary>Every tenant-owned entity carries TenantId directly, so isolation is a predicate, not a join.</summary>
public abstract class TenantEntity
{
    public Guid Id { get; protected set; }
    public Guid TenantId { get; protected set; }
}

/// <summary>Ambient tenant for the current request; set once by the API from the authenticated principal.</summary>
public interface ITenantContext { Guid TenantId { get; } bool IsResolved { get; } }
