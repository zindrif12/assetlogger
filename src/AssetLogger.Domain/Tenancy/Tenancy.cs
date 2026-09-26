using AssetLogger.Domain.Common;

namespace AssetLogger.Domain.Tenancy;

public enum Role { Admin, OpsManager, Supervisor, Technician, Contractor, Auditor }

public sealed class Tenant
{
    public Guid Id { get; private set; }
    public string Name { get; private set; } = "";
    public string PlanCode { get; private set; } = "pilot";
    public bool IsActive { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }
    private Tenant() { }
    public static Tenant Create(string name, IClock clock, string planCode = "pilot")
        => new() { Id = Uuid7.New(), Name = Guard.NotBlank(name, "Tenant name"), PlanCode = planCode, CreatedAt = clock.UtcNow };
    public void Suspend() => IsActive = false;
    public void Reactivate() => IsActive = true;
}

public sealed class Site : TenantEntity
{
    public string Name { get; private set; } = "";
    public string? Address { get; private set; }
    /// <summary>IANA zone id (e.g. Asia/Colombo). All due-date evaluation happens in this zone.</summary>
    public string TimeZoneId { get; private set; } = "UTC";
    private Site() { }
    public static Site Create(Guid tenantId, string name, string timeZoneId, string? address = null)
    {
        _ = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); // throws if unknown
        return new Site { Id = Uuid7.New(), TenantId = tenantId, Name = Guard.NotBlank(name, "Site name"), TimeZoneId = timeZoneId, Address = address };
    }
    public TimeZoneInfo TimeZone => TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
}

public sealed class AppUser : TenantEntity
{
    public string FullName { get; private set; } = "";
    public string Email { get; private set; } = "";
    public string? Phone { get; private set; }
    public Role Role { get; private set; }
    public string? PasswordHash { get; private set; }
    public string? PinHash { get; private set; }
    public bool IsActive { get; private set; } = true;
    private AppUser() { }
    public static AppUser Create(Guid tenantId, string fullName, string email, Role role)
        => new() { Id = Uuid7.New(), TenantId = tenantId, FullName = Guard.NotBlank(fullName, "Name"), Email = Guard.NotBlank(email, "Email").ToLowerInvariant(), Role = role };
    public void SetPasswordHash(string hash) => PasswordHash = hash;
    public void SetPinHash(string hash) => PinHash = hash;
    /// <summary>Deactivation never deletes: historical attributions must survive.</summary>
    public void Deactivate() => IsActive = false;
    public bool CanCapture => IsActive && Role is Role.Admin or Role.OpsManager or Role.Supervisor or Role.Technician or Role.Contractor;
    public bool CanConfigure => IsActive && Role is Role.Admin;
    public bool CanManage => IsActive && Role is Role.Admin or Role.OpsManager;
    public bool CanRead => IsActive;
}
