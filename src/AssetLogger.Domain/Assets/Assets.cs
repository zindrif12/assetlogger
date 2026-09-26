using System.Security.Cryptography;
using System.Text;
using AssetLogger.Domain.Common;

namespace AssetLogger.Domain.Assets;

public enum MeterType { None, Hours, Kilometres, Cycles, KilowattHours }
public enum Criticality { Low, Medium, High }
public enum AssetStatus { Running, Down, UnderMaintenance, Retired }

public sealed class AssetCategory : TenantEntity
{
    public string Name { get; private set; } = "";
    public MeterType MeterType { get; private set; }
    private AssetCategory() { }
    public static AssetCategory Create(Guid tenantId, string name, MeterType meterType)
        => new() { Id = Uuid7.New(), TenantId = tenantId, Name = Guard.NotBlank(name, "Category name"), MeterType = meterType };
}

public sealed class Asset : TenantEntity
{
    public Guid SiteId { get; private set; }
    public Guid CategoryId { get; private set; }
    public Guid? ParentAssetId { get; private set; }
    public string Name { get; private set; } = "";
    public string? Location { get; private set; }
    public string? Make { get; private set; }
    public string? Model { get; private set; }
    public string? SerialNumber { get; private set; }
    public Criticality Criticality { get; private set; } = Criticality.Medium;
    public AssetStatus Status { get; private set; } = AssetStatus.Running;
    public DateOnly? InstallDate { get; private set; }
    public DateOnly? WarrantyExpiry { get; private set; }
    public DateTimeOffset? RetiredAt { get; private set; }
    public string? RetirementReason { get; private set; }
    public decimal? FinalMeterValue { get; private set; }
    /// <summary>Hourly downtime cost used to express breakdowns in currency on the dashboard.</summary>
    public decimal? DowntimeCostPerHour { get; private set; }

    private Asset() { }

    public static Asset Register(Guid tenantId, Guid siteId, Guid categoryId, string name)
        => new() { Id = Uuid7.New(), TenantId = tenantId, SiteId = siteId, CategoryId = categoryId, Name = Guard.NotBlank(name, "Asset name") };

    public Asset WithIdentity(string? make, string? model, string? serial) { Make = make?.Trim(); Model = model?.Trim(); SerialNumber = serial?.Trim(); return this; }
    public Asset WithLocation(string? location) { Location = location?.Trim(); return this; }
    public Asset WithDates(DateOnly? installDate, DateOnly? warrantyExpiry) { InstallDate = installDate; WarrantyExpiry = warrantyExpiry; return this; }
    public Asset WithCriticality(Criticality c) { Criticality = c; return this; }
    public Asset WithParent(Guid? parentId)
    {
        Guard.True(parentId != Id, "asset.self_parent", "An asset cannot be its own parent.");
        ParentAssetId = parentId; return this;
    }
    public Asset WithDowntimeCost(decimal? perHour) { DowntimeCostPerHour = perHour; return this; }

    public bool IsUnderWarranty(DateOnly today) => WarrantyExpiry is { } w && w >= today;

    public void TransferTo(Guid siteId)
    {
        Guard.True(Status != AssetStatus.Retired, "asset.retired", "A retired asset cannot be transferred.");
        SiteId = siteId;
    }

    public void SetStatus(AssetStatus status)
    {
        Guard.True(Status != AssetStatus.Retired, "asset.retired", "A retired asset cannot change status.");
        Guard.True(status != AssetStatus.Retired, "asset.use_retire", "Use Retire() to retire an asset.");
        Status = status;
    }

    public void Retire(IClock clock, string reason, decimal? finalMeter)
    {
        Guard.True(Status != AssetStatus.Retired, "asset.retired", "Asset is already retired.");
        Status = AssetStatus.Retired; RetiredAt = clock.UtcNow; RetirementReason = Guard.NotBlank(reason, "Retirement reason"); FinalMeterValue = finalMeter;
    }

    /// <summary>Completeness score drives the "add it while you're here" nudge.</summary>
    public int CompletenessPercent()
    {
        var fields = new bool[] { !string.IsNullOrWhiteSpace(Location), !string.IsNullOrWhiteSpace(Make), !string.IsNullOrWhiteSpace(Model),
            !string.IsNullOrWhiteSpace(SerialNumber), InstallDate.HasValue, WarrantyExpiry.HasValue };
        var got = fields.Count(f => f);
        return 40 + (int)Math.Round(60.0 * got / fields.Length);
    }
}

/// <summary>A physical label. Distinct from the asset: it has its own issue/revoke lifecycle.</summary>
public sealed class QrTag : TenantEntity
{
    public Guid? AssetId { get; private set; }          // null = unassigned pool tag
    public string Token { get; private set; } = "";
    public string ShortCode { get; private set; } = "";  // human-readable fallback printed on the label
    public Guid? LabelBatchId { get; private set; }
    public DateTimeOffset IssuedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public bool IsActive => RevokedAt is null;
    public bool IsBound => AssetId is not null;
    private QrTag() { }

    public static QrTag Issue(Guid tenantId, IClock clock, Guid? assetId = null, Guid? batchId = null)
        => new() { Id = Uuid7.New(), TenantId = tenantId, AssetId = assetId, LabelBatchId = batchId, Token = TokenGenerator.NewToken(), ShortCode = TokenGenerator.NewShortCode(), IssuedAt = clock.UtcNow };

    public void Bind(Guid assetId)
    {
        Guard.True(IsActive, "tag.revoked", "A revoked tag cannot be bound.");
        Guard.True(!IsBound, "tag.already_bound", "This tag is already bound to an asset.");
        AssetId = assetId;
    }
    public void Revoke(IClock clock)
    {
        Guard.True(IsActive, "tag.revoked", "Tag is already revoked.");
        RevokedAt = clock.UtcNow;
    }
}

public sealed class LabelBatch : TenantEntity
{
    public int Quantity { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    private LabelBatch() { }
    public static LabelBatch Create(Guid tenantId, int quantity, Guid userId, IClock clock)
    {
        Guard.True(quantity is > 0 and <= 500, "batch.quantity", "Batch quantity must be between 1 and 500.");
        return new LabelBatch { Id = Uuid7.New(), TenantId = tenantId, Quantity = quantity, CreatedByUserId = userId, CreatedAt = clock.UtcNow };
    }
}

public sealed class AssetDocument : TenantEntity
{
    public Guid? AssetId { get; private set; }
    public Guid? CategoryId { get; private set; }
    public string Title { get; private set; } = "";
    public string BlobKey { get; private set; } = "";
    public string ContentType { get; private set; } = "";
    public long SizeBytes { get; private set; }
    public bool OfflineNominated { get; private set; }
    private AssetDocument() { }
    public static AssetDocument Create(Guid tenantId, string title, string blobKey, string contentType, long size, Guid? assetId, Guid? categoryId, bool offline)
    {
        Guard.True(assetId.HasValue ^ categoryId.HasValue, "document.target", "A document belongs to an asset or a category, not both.");
        return new AssetDocument { Id = Uuid7.New(), TenantId = tenantId, Title = Guard.NotBlank(title, "Title"), BlobKey = blobKey, ContentType = contentType, SizeBytes = size, AssetId = assetId, CategoryId = categoryId, OfflineNominated = offline };
    }
}

/// <summary>128-bit random tokens, base62. Never sequential, never derived from the asset id.</summary>
public static class TokenGenerator
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    public static string NewToken() => Encode(RandomNumberGenerator.GetBytes(16), 22);
    /// <summary>Short code: 8 chars, unambiguous alphabet, for the printed fallback.</summary>
    public static string NewShortCode()
    {
        const string safe = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        var bytes = RandomNumberGenerator.GetBytes(8); var sb = new StringBuilder(9);
        for (int i = 0; i < 8; i++) { sb.Append(safe[bytes[i] % safe.Length]); if (i == 3) sb.Append('-'); }
        return sb.ToString();
    }
    private static string Encode(byte[] bytes, int length)
    {
        var value = new System.Numerics.BigInteger(bytes, isUnsigned: true, isBigEndian: true);
        var sb = new StringBuilder();
        while (value > 0) { value = System.Numerics.BigInteger.DivRem(value, 62, out var rem); sb.Insert(0, Alphabet[(int)rem]); }
        return sb.ToString().PadLeft(length, '0');
    }
}
