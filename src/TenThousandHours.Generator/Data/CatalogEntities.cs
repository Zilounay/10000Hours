namespace TenThousandHours.Data;

public sealed class WikiSourcePage
{
    public long PageId { get; set; }
    public int NamespaceId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string CanonicalUrl { get; set; } = string.Empty;
    public string EntityKind { get; set; } = string.Empty;
    public long ImportedRevisionId { get; set; }
    public DateTimeOffset? ImportedRevisionAtUtc { get; set; }
    public long? PendingRevisionId { get; set; }
    public DateTimeOffset? PendingRevisionAtUtc { get; set; }
    public string? ImportedDataHash { get; set; }
    public DateTimeOffset? LastImportedAtUtc { get; set; }
}

public sealed class CatalogItem
{
    public long PageId { get; set; }
    public WikiSourcePage SourcePage { get; set; } = null!;
    public string Name { get; set; } = string.Empty;
    public string? ShortName { get; set; }

    /// <summary>The short name of the matching Tarkov.dev feed item: the text printed on the inventory tile. Filled by the image sync.</summary>
    public string? FeedShortName { get; set; }
    public bool IsActive { get; set; } = true;
    public string CategoryKey { get; set; } = string.Empty;
    public string? GameItemId { get; set; }
    public string? ImageSourceUrl { get; set; }
    public string? ImageStorageKey { get; set; }

    /// <summary>Where the stored image came from: "tile", "preset-tile", "icon" or "image". Null: none or not decided yet.</summary>
    public string? ImageSource { get; set; }

    /// <summary>The wiki file name that <see cref="ImageSourceUrl"/> was resolved from (icon and image sources only).</summary>
    public string? ImageSourceFile { get; set; }

    /// <summary>File name of the infobox "icon" field (for weapons: the hidden unnamed parameter).</summary>
    public string? WikiIconFile { get; set; }

    /// <summary>File name of the infobox "image" field (the 3D render).</summary>
    public string? WikiImageFile { get; set; }

    /// <summary>The page revision the two file names were read from. Null: never read yet.</summary>
    public long? ImageFilesRevisionId { get; set; }
    public string RequirementsJson { get; set; } = "[]";
}

public sealed class StatCategory
{
    public string Key { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string ValueKind { get; set; } = "number";
    public string? CanonicalUnit { get; set; }
    public string ComparisonMode { get; set; } = "numeric";
    public string AliasesJson { get; set; } = "[]";
}

public sealed class ItemStat
{
    public long Id { get; set; }
    public long ItemPageId { get; set; }
    public CatalogItem Item { get; set; } = null!;
    public string StatCategoryKey { get; set; } = string.Empty;
    public StatCategory StatCategory { get; set; } = null!;
    public double? NumericValue { get; set; }
    public string? TextValue { get; set; }
    public string? Unit { get; set; }
    public string ContextKey { get; set; } = string.Empty;
    public string ContextJson { get; set; } = "{}";
    public string? OriginalValue { get; set; }
}

public sealed class QuestRecord
{
    public long PageId { get; set; }
    public WikiSourcePage SourcePage { get; set; } = null!;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string RequirementsJson { get; set; } = "[]";
    public string ObjectivesJson { get; set; } = "[]";
    public string RewardsJson { get; set; } = "[]";
}

public sealed class WikiSyncState
{
    public string Key { get; set; } = string.Empty;
    public DateTimeOffset? LastSuccessfulRunAtUtc { get; set; }
}
