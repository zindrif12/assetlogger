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
    public const int MaxNameLength = 200, MaxEmailLength = 256, MaxPhoneLength = 30;

    public string FullName { get; private set; } = "";
    public string Email { get; private set; } = "";
    public string? Phone { get; private set; }
    public Role Role { get; private set; }
    public string? PasswordHash { get; private set; }
    public string? PinHash { get; private set; }
    public bool IsActive { get; private set; } = true;
    private AppUser() { }
    public static AppUser Create(Guid tenantId, string fullName, string email, Role role, string? phone = null)
        => new() { Id = Uuid7.New(), TenantId = tenantId, FullName = ValidName(fullName), Email = ValidEmail(email), Phone = ValidPhone(phone), Role = role };

    /// <summary>Email is the sign-in identity and is fixed at creation; only name and phone can be edited.</summary>
    public void Rename(string fullName, string? phone) { FullName = ValidName(fullName); Phone = ValidPhone(phone); }

    /// <summary>A user cannot be moved to a role whose primary credential they do not have.</summary>
    public void ChangeRole(Role role) { EnsureHasPrimaryCredential(role); Role = role; }

    public void SetPasswordHash(string hash) => PasswordHash = hash;
    public void SetPinHash(string hash) => PinHash = hash;
    /// <summary>Deactivation never deletes: historical attributions must survive.</summary>
    public void Deactivate() => IsActive = false;
    /// <summary>Email is unique per tenant, so a mistaken deactivation is undone here rather than by creating a second user.</summary>
    public void Reactivate() { EnsureCanSignIn(); IsActive = true; }

    public static bool RequiresPassword(Role role) => role is Role.Admin or Role.OpsManager or Role.Auditor;
    public static bool RequiresPin(Role role) => role is Role.Supervisor or Role.Technician or Role.Contractor;
    public bool HasPassword => PasswordHash is not null;
    public bool HasPin => PinHash is not null;

    /// <summary>Throws user.credential_required unless the user holds the primary credential for their current role.</summary>
    public void EnsureCanSignIn() => EnsureHasPrimaryCredential(Role);

    private void EnsureHasPrimaryCredential(Role role)
    {
        if (RequiresPassword(role)) Guard.True(HasPassword, "user.credential_required", $"A {role} signs in with a password; set one first.");
        if (RequiresPin(role)) Guard.True(HasPin, "user.credential_required", $"A {role} signs in with a PIN; set one first.");
    }

    private static string ValidName(string? name)
    {
        var v = Guard.NotBlank(name, "Name");
        Guard.True(v.Length <= MaxNameLength, "validation.required", $"Name must be at most {MaxNameLength} characters.");
        return v;
    }
    private static string? ValidPhone(string? phone)
    {
        var v = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        Guard.True(v is null || v.Length <= MaxPhoneLength, "validation.required", $"Phone must be at most {MaxPhoneLength} characters.");
        return v;
    }
    private static string ValidEmail(string? email)
    {
        var v = Guard.NotBlank(email, "Email").ToLowerInvariant();
        var at = v.IndexOf('@');
        Guard.True(v.Length <= MaxEmailLength && at > 0 && at == v.LastIndexOf('@') && at < v.Length - 1 && !v.Any(char.IsWhiteSpace),
            "validation.required", "Enter a valid email address.");
        return v;
    }

    public bool CanCapture => IsActive && Role is Role.Admin or Role.OpsManager or Role.Supervisor or Role.Technician or Role.Contractor;
    public bool CanConfigure => IsActive && Role is Role.Admin;
    public bool CanManage => IsActive && Role is Role.Admin or Role.OpsManager;
    public bool CanRead => IsActive;
}

/// <summary>Credential rules, pure and free of hashing (that stays in Infrastructure). Secrets are never echoed in messages.</summary>
public static class CredentialPolicy
{
    public const int MinPasswordLength = 8, MaxPasswordLength = 128, MinPinLength = 4, MaxPinLength = 6;

    public static void ValidatePassword(string? password)
    {
        Guard.True(password is { Length: >= MinPasswordLength }, "user.password_weak", $"A password needs at least {MinPasswordLength} characters.");
        Guard.True(!string.IsNullOrWhiteSpace(password), "user.password_weak", "A password cannot be blank.");
        Guard.True(password!.Length <= MaxPasswordLength, "user.password_weak", $"A password can have at most {MaxPasswordLength} characters.");
    }

    public static void ValidatePin(string? pin)
    {
        Guard.True(pin is { Length: >= MinPinLength and <= MaxPinLength } && pin.All(c => c is >= '0' and <= '9'),
            "user.pin_format", $"A PIN is {MinPinLength}–{MaxPinLength} digits.");
        Guard.True(!IsRepeated(pin!) && !IsRun(pin!, 1) && !IsRun(pin!, -1), "user.pin_weak", "That PIN is too easy to guess; avoid repeated digits and straight runs such as 1234.");
    }

    private static bool IsRepeated(string pin) => pin.All(c => c == pin[0]);
    private static bool IsRun(string pin, int step) { for (int i = 1; i < pin.Length; i++) if (pin[i] - pin[i - 1] != step) return false; return true; }
}
