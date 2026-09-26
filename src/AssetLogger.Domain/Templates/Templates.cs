using AssetLogger.Domain.Common;

namespace AssetLogger.Domain.Templates;

public enum TemplatePurpose { Inspection, Registration }
public enum ResponseType { Bool, Numeric, Choice, Text, Photo }

public sealed class ChecklistTemplate : TenantEntity
{
    public Guid? CategoryId { get; private set; }
    public string Name { get; private set; } = "";
    public TemplatePurpose Purpose { get; private set; }
    public bool IsActive { get; private set; } = true;
    private ChecklistTemplate() { }
    public static ChecklistTemplate Create(Guid tenantId, string name, Guid? categoryId, TemplatePurpose purpose = TemplatePurpose.Inspection)
        => new() { Id = Uuid7.New(), TenantId = tenantId, Name = Guard.NotBlank(name, "Template name"), CategoryId = categoryId, Purpose = purpose };
    public void Retire() => IsActive = false;
}

/// <summary>
/// A version is editable until published. Once any response has been captured against it, it is frozen forever:
/// editing produces a new version. This is what keeps every historical answer interpretable.
/// </summary>
public sealed class ChecklistTemplateVersion : TenantEntity
{
    private readonly List<ChecklistItem> _items = new();
    public Guid TemplateId { get; private set; }
    public int Version { get; private set; }
    public DateTimeOffset? PublishedAt { get; private set; }
    public bool HasCapturedResponses { get; private set; }
    public IReadOnlyList<ChecklistItem> Items => _items.OrderBy(i => i.Sequence).ToList();
    public bool IsPublished => PublishedAt is not null;
    public bool IsFrozen => HasCapturedResponses;

    private ChecklistTemplateVersion() { }

    public static ChecklistTemplateVersion Draft(Guid tenantId, Guid templateId, int version)
    {
        Guard.True(version >= 1, "template.version", "Version must be >= 1.");
        return new ChecklistTemplateVersion { Id = Uuid7.New(), TenantId = tenantId, TemplateId = templateId, Version = version };
    }

    public ChecklistItem AddItem(string prompt, ResponseType type, bool mandatory = false, decimal? min = null, decimal? max = null, string? mapsTo = null, IReadOnlyList<string>? choices = null)
    {
        EnsureEditable();
        if (min.HasValue && max.HasValue) Guard.True(min <= max, "item.range", "Min must be <= max.");
        if (type == ResponseType.Choice) Guard.True(choices is { Count: >= 2 }, "item.choices", "A choice item needs at least two choices.");
        var item = ChecklistItem.Create(TenantId, Id, _items.Count + 1, prompt, type, mandatory, min, max, mapsTo, choices);
        _items.Add(item); return item;
    }

    public void RemoveItem(Guid itemId)
    {
        EnsureEditable();
        var idx = _items.FindIndex(i => i.Id == itemId);
        Guard.True(idx >= 0, "item.not_found", "Item not found.");
        _items.RemoveAt(idx);
        for (int i = 0; i < _items.Count; i++) _items[i].Resequence(i + 1);
    }

    public void Publish(IClock clock)
    {
        Guard.True(!IsPublished, "template.published", "Version is already published.");
        Guard.True(_items.Count > 0, "template.empty", "Cannot publish an empty checklist.");
        PublishedAt = clock.UtcNow;
    }

    /// <summary>Called by the capture path when the first response references this version.</summary>
    public void MarkCaptured()
    {
        Guard.True(IsPublished, "template.unpublished", "Cannot capture against an unpublished version.");
        HasCapturedResponses = true;
    }

    /// <summary>The only way to "edit" a frozen version: copy items into a new draft.</summary>
    public ChecklistTemplateVersion NextDraft()
    {
        var next = Draft(TenantId, TemplateId, Version + 1);
        foreach (var it in Items) next._items.Add(ChecklistItem.Create(TenantId, next.Id, it.Sequence, it.Prompt, it.Type, it.IsMandatory, it.Min, it.Max, it.MapsTo, it.Choices));
        return next;
    }

    private void EnsureEditable()
    {
        Guard.True(!IsFrozen, "template.frozen", "This version has captured responses and is frozen. Create a new version.");
        Guard.True(!IsPublished, "template.published", "Published versions are immutable. Create a new version.");
    }
}

public sealed class ChecklistItem : TenantEntity
{
    public Guid VersionId { get; private set; }
    public int Sequence { get; private set; }
    public string Prompt { get; private set; } = "";
    public ResponseType Type { get; private set; }
    public bool IsMandatory { get; private set; }
    public decimal? Min { get; private set; }
    public decimal? Max { get; private set; }
    /// <summary>For registration templates: which asset attribute this answer fills (e.g. "serialNumber").</summary>
    public string? MapsTo { get; private set; }
    public IReadOnlyList<string> Choices { get; private set; } = Array.Empty<string>();
    private ChecklistItem() { }
    internal static ChecklistItem Create(Guid tenantId, Guid versionId, int seq, string prompt, ResponseType type, bool mandatory, decimal? min, decimal? max, string? mapsTo, IReadOnlyList<string>? choices)
        => new() { Id = Uuid7.New(), TenantId = tenantId, VersionId = versionId, Sequence = seq, Prompt = Guard.NotBlank(prompt, "Prompt"), Type = type, IsMandatory = mandatory, Min = min, Max = max, MapsTo = mapsTo, Choices = choices ?? Array.Empty<string>() };
    internal void Resequence(int seq) => Sequence = seq;
    public bool IsOutOfTolerance(decimal value) => (Min.HasValue && value < Min) || (Max.HasValue && value > Max);
}
