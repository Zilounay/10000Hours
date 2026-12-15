using System.Text.Json;
using System.Text.Json.Serialization;

namespace TenThousandHours.Questions;

/// <summary>
/// The records of the game data feeds (hideout, crafts, barters, traders). The same types are stored as JSON in
/// <c>FeedRecords</c> and used by the questions, so the sync and the questions cannot drift apart. Item IDs: the
/// <c>FeedItemId</c> is the game's own item ID (kept for the invalid-craft check), the <c>PageId</c> is the catalog
/// page it was matched to at sync time, or null when there is no match.
/// </summary>
/// <summary>A record that is stored as one <c>FeedRecord</c> row.</summary>
public interface IGameDataRecord
{
    /// <summary>Unique within its kind.</summary>
    string Key { get; }
}

public static class GameDataJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault
    };

    public static string Serialize<T>(T record) => JsonSerializer.Serialize(record, Options);

    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options)
        ?? throw new InvalidDataException("A stored game data record is empty.");
}

/// <summary>One item of a hideout level, a craft or a barter.</summary>
/// <param name="FeedItemId">The game's item ID.</param>
/// <param name="PageId">
/// The catalog page of the item. For a weapon preset (<paramref name="IsPreset"/>) it is the page of the base
/// weapon. Null when the feed item matches no catalog item.
/// </param>
/// <param name="Count">Whole numbers, except for a few filters (0.66 of a craft).</param>
/// <param name="IsPreset">The feed item is a weapon preset ("... Default"), not the plain item.</param>
/// <param name="FoundInRaid">Hideout only: the item must be found in raid.</param>
/// <param name="Tool">Crafts: the item is not used up (the feed's <c>tool</c> or <c>functional</c>).</param>
/// <param name="MinLevel">Barters: the minimum level of the item (dogtags).</param>
public sealed record RecipeItem(
    string FeedItemId,
    long? PageId,
    double Count,
    bool IsPreset = false,
    bool FoundInRaid = false,
    bool Tool = false,
    int? MinLevel = null);

/// <summary>An amount of money (a hideout level costs roubles, dollars or euros).</summary>
/// <param name="Currency">"RUB", "USD" or "EUR".</param>
public sealed record MoneyAmount(string Currency, double Amount);

public sealed record StationRequirement(string StationId, string Station, int Level);

/// <summary>A trader loyalty level that a hideout level needs.</summary>
public sealed record TraderRequirement(string TraderId, string Trader, int Level);

/// <param name="Skill">The feed's key ("HideoutManagement").</param>
/// <param name="SkillName">The English name ("Hideout Management").</param>
public sealed record SkillRequirement(string Skill, string SkillName, int Level);

/// <summary>
/// What it takes to build one level of a hideout station. <see cref="Usable"/> is decided when the catalog is loaded
/// (every item matches an active catalog item that is in use); it is not stored.
/// </summary>
public sealed record QuizHideoutLevel(
    string StationId,
    string Station,
    string NormalizedName,
    int Level,
    IReadOnlyList<RecipeItem> Items,
    IReadOnlyList<MoneyAmount> Money,
    IReadOnlyList<StationRequirement> Stations,
    IReadOnlyList<TraderRequirement> Traders,
    IReadOnlyList<SkillRequirement> Skills) : IGameDataRecord
{
    [JsonIgnore]
    public string Key => $"{StationId}-{Level}";

    [JsonIgnore]
    public bool Usable { get; init; }
}

/// <summary>
/// A hideout craft. All crafts are stored, also the ones that questions never use (quest items, edition-only,
/// fractional counts, no inputs): the invalid-craft check needs every one of them.
/// </summary>
/// <param name="Id">The feed's craft ID.</param>
/// <param name="Level">The station level that the craft needs.</param>
/// <param name="DurationSeconds">The base duration, without the Hideout Management bonus.</param>
/// <param name="QuestItemIds">The quest items the craft needs (feed IDs).</param>
/// <param name="TaskUnlock">The quest that unlocks the craft, or null.</param>
/// <param name="GameEditions">The editions the craft is limited to; empty for everybody.</param>
public sealed record QuizCraft(
    string Id,
    string StationId,
    string Station,
    int Level,
    int DurationSeconds,
    IReadOnlyList<RecipeItem> Items,
    RecipeItem Product,
    IReadOnlyList<string> QuestItemIds,
    string? TaskUnlock,
    IReadOnlyList<string> GameEditions) : IGameDataRecord
{
    [JsonIgnore]
    public string Key => Id;

    [JsonIgnore]
    public bool Usable { get; init; }
}

/// <summary>A trader barter. Barters of the trader Ref are not loaded (see <c>QuestionCatalog</c>).</summary>
/// <param name="Id">The feed's barter ID.</param>
/// <param name="Level">The loyalty level the barter needs.</param>
public sealed record QuizBarter(
    string Id,
    string TraderId,
    string Trader,
    int Level,
    IReadOnlyList<RecipeItem> Items,
    RecipeItem Offer,
    string? TaskUnlock,
    int? BuyLimit) : IGameDataRecord
{
    [JsonIgnore]
    public string Key => Id;

    [JsonIgnore]
    public bool Usable { get; init; }
}

/// <summary>What a trader's loyalty level needs: reputation and player level (no money since the game's 1.0).</summary>
/// <param name="TraderLevelCount">The number of loyalty levels of the trader (1 for the one-level traders).</param>
/// <param name="RequiredReputation">For example 0.7, 2.7 or 7.9.</param>
public sealed record QuizTraderLevel(
    string TraderId,
    string Trader,
    int Level,
    int TraderLevelCount,
    int RequiredPlayerLevel,
    double RequiredReputation) : IGameDataRecord
{
    [JsonIgnore]
    public string Key => $"{TraderId}-{Level}";
}
