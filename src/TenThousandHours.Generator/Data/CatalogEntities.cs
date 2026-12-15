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

/// <summary>
/// A wiki page the importer looked at and did not take into the catalog, with the revision it looked at. The page is
/// offered to the importer again only when the wiki revision or the title changes, or when the rules in
/// <c>PageSkipRules</c> change (their <c>Version</c>). Failed requests are never recorded here. A successful import of
/// the page removes the record.
/// </summary>
public sealed class WikiSkippedPage
{
    public long PageId { get; set; }
    public string Title { get; set; } = string.Empty;

    /// <summary>The wiki revision that was judged.</summary>
    public long RevisionId { get; set; }

    /// <summary>One of <c>SkipReasons</c>.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary><c>PageSkipRules.Version</c> at the time of the decision.</summary>
    public int RuleVersion { get; set; }

    public DateTimeOffset SkippedAtUtc { get; set; }
}

/// <summary>How well players know an item (T25). Set by the popularity sync, used when questions pick items.</summary>
public enum PopularityTier
{
    Obscure,
    Familiar,
    Known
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

    /// <summary>
    /// The tier the questions use. Only the popularity sync changes it, and the next sync starts from it: an item
    /// keeps its tier unless its score clearly crosses the border. Null: not judged yet, or a type that is never used.
    /// </summary>
    public PopularityTier? PopularityTier { get; set; }

    /// <summary>The score behind the tier, for checks and the review page. Only comparable within a type.</summary>
    public double? PopularityScore { get; set; }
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

/// <summary>
/// One quest of the Tarkov.dev <c>regular/tasks</c> feed (the quests that are in the game now), as the quest
/// questions need it. The whole table is replaced by <c>TarkovQuestSyncClient</c> in one transaction; a failed
/// download keeps what is stored. The wiki's <see cref="QuestRecord"/> rows are not used for questions: the wiki also
/// lists old events and renamed quests that are not in the game.
/// </summary>
public sealed class FeedQuest
{
    /// <summary>The game's task ID.</summary>
    public string TaskId { get; set; } = string.Empty;

    /// <summary>The English name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The trader's English name, as the price sync spells it.</summary>
    public string TraderName { get; set; } = string.Empty;

    /// <summary>"Any", "USEC" or "BEAR".</summary>
    public string? FactionName { get; set; }

    /// <summary>The feed's <c>gameMode</c> ("regular" for a few quests); null for most.</summary>
    public string? GameMode { get; set; }

    /// <summary>The quest's own map (English name), or null.</summary>
    public string? MapName { get; set; }

    /// <summary>
    /// JSON array of <c>{ "text", "type", "optional", "maps": [names] }</c>, in the game's order. Objectives
    /// without an English text are left out.
    /// </summary>
    public string ObjectivesJson { get; set; } = "[]";

    /// <summary>JSON array of <c>{ "taskId", "statuses": [...] }</c>: the quests that must be done or started first.</summary>
    public string RequirementsJson { get; set; } = "[]";

    /// <summary>JSON array of catalog page IDs: the items the quest gives when it is finished (no money).</summary>
    public string RewardItemPageIdsJson { get; set; } = "[]";

    /// <summary>
    /// JSON array of catalog page IDs: every item that has anything to do with a reward of the quest (start,
    /// finish, failure, unlocked offers), also in another form: the base weapon of a preset, the rounds in an ammo
    /// box, the parts of a preset. A wrong answer may not be one of them.
    /// </summary>
    public string RelatedItemPageIdsJson { get; set; } = "[]";

    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>The kinds of <see cref="FeedRecord"/>.</summary>
public static class FeedRecordKinds
{
    public const string HideoutLevel = "hideout-level";
    public const string Craft = "craft";
    public const string Barter = "barter";
    public const string TraderLevel = "trader-level";
}

/// <summary>
/// One record of the Tarkov.dev game data feeds (hideout, crafts, barters, traders): a normalized JSON document with
/// catalog page IDs, matched when it was synced. Every kind is replaced as a whole, and an unavailable or empty feed
/// keeps the stored rows. See <c>GameDataRecords</c> for the shapes.
/// </summary>
public sealed class FeedRecord
{
    /// <summary>One of <see cref="FeedRecordKinds"/>.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Unique within the kind: the feed's own ID of the craft or barter, "{station ID}-{level}" and so on.</summary>
    public string Key { get; set; } = string.Empty;

    public string Json { get; set; } = "{}";

    public DateTimeOffset SyncedAtUtc { get; set; }
}

/// <summary>
/// A picture that is not an item's tile, for example the clean (text-free) picture of an item. The key says what it
/// is: <c>clean:{pageId}</c>. Filled by the image sync.
/// </summary>
public sealed class ExtraImage
{
    public string Key { get; set; } = string.Empty;
    public string? SourceUrl { get; set; }
    public string? StorageKey { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
}
