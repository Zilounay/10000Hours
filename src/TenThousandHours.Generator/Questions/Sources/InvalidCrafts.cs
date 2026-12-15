using System.Globalization;

namespace TenThousandHours.Questions.Sources;

/// <summary>The one change that turns a real craft into an invalid one.</summary>
internal enum CraftMutation
{
    /// <summary>One consumed input ±1 or ×2.</summary>
    Count,

    /// <summary>One input or tool replaced by an item of the same type.</summary>
    Swap,

    /// <summary>One input left out (only when the recipe has 3 or more).</summary>
    Drop,

    /// <summary>One input added that another craft of the station uses.</summary>
    Add
}

/// <summary>A changed recipe and what changed, for the reveal (at most <see cref="InvalidCrafts.MaxDetailLength"/> characters).</summary>
internal sealed record InvalidRecipe(IReadOnlyList<RecipeItem> Items, CraftMutation Mutation, string Detail);

/// <summary>
/// The invalid crafts of "What do these components craft into?" (T50, plan 3.4). A real craft gets one change; the
/// result is kept only when its items (feed item ID → count, tools included) differ from <b>every</b> craft of the
/// feed, at all stations and levels, also the ones never asked about (quest, edition and fractional ones). The same
/// holds by catalog page, so a preset or two feed items of one page cannot look like a real recipe either.
/// </summary>
internal sealed class InvalidCrafts
{
    /// <summary>The share of turns that show an invalid craft.</summary>
    public const double InvalidShare = 0.25;

    /// <summary>Changes tried before the turn falls back to the valid question.</summary>
    public const int MaxAttempts = 5;

    public const int MaxDetailLength = 60;

    /// <summary>Always the last answer.</summary>
    public const string NotValidLabel = "This is not a valid craft";

    private readonly IReadOnlyDictionary<long, QuizItem> _items;
    private readonly Dictionary<string, int> _feedKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _pageKeys = new(StringComparer.Ordinal);

    /// <summary>Inputs of every craft (all stations) that can be shown: known item, no preset, a whole count.</summary>
    private readonly RecipeItem[] _inputs;

    /// <summary>The same per station.</summary>
    private readonly ILookup<string, RecipeItem> _stationInputs;

    /// <summary>A feed item ID per page, for items of the catalog that no craft uses.</summary>
    private readonly Dictionary<long, string> _feedIdOfPage = [];

    private readonly ILookup<string, QuizItem> _itemsByType;

    /// <param name="all">Every craft of the feed.</param>
    /// <param name="items">The catalog items by page.</param>
    public InvalidCrafts(IReadOnlyList<QuizCraft> all, IReadOnlyDictionary<long, QuizItem> items)
    {
        _items = items;
        foreach (var craft in all)
        {
            Count(_feedKeys, FeedKey(craft.Items));
            Count(_pageKeys, PageKey(craft.Items));
        }

        var shown = all
            .SelectMany(craft => craft.Items.Select(item => (craft.Station, Item: item)))
            .Where(entry => IsShowable(entry.Item))
            .ToArray();
        _inputs = shown.Select(entry => entry.Item).ToArray();
        _stationInputs = shown.ToLookup(entry => entry.Station, entry => entry.Item, StringComparer.Ordinal);
        foreach (var item in all.SelectMany(craft => craft.Items.Append(craft.Product)).OrderBy(item => item.FeedItemId, StringComparer.Ordinal))
        {
            if (item.PageId is { } page && !item.IsPreset)
            {
                _feedIdOfPage.TryAdd(page, item.FeedItemId);
            }
        }

        _itemsByType = items.Values.OrderBy(item => item.PageId).ToLookup(item => item.Type, StringComparer.Ordinal);
    }

    /// <summary>No other craft of the feed has the same items (by feed ID and by page): the recipe gives one product.</summary>
    public bool IsUnique(QuizCraft craft) =>
        _feedKeys.GetValueOrDefault(FeedKey(craft.Items)) <= 1
        && _pageKeys.GetValueOrDefault(PageKey(craft.Items)) <= 1;

    /// <summary>Some craft of the feed (any station, any level) has exactly these items.</summary>
    public bool IsReal(IEnumerable<RecipeItem> items)
    {
        var list = items as IReadOnlyCollection<RecipeItem> ?? items.ToArray();
        return _feedKeys.ContainsKey(FeedKey(list)) || _pageKeys.ContainsKey(PageKey(list));
    }

    /// <summary>
    /// An invalid version of the craft: one change chosen at random, checked against every craft of the feed. Null
    /// after <see cref="MaxAttempts"/> failures; the turn then asks the valid question.
    /// </summary>
    public InvalidRecipe? Create(QuizCraft craft, Random random)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            if (Mutate(craft, PickMutation(craft, random), random) is { } invalid && IsAcceptable(invalid))
            {
                return invalid;
            }
        }

        return null;
    }

    /// <summary>Count, swap, or drop/add, each a third of the time. Drop or add is decided by what the recipe allows.</summary>
    private CraftMutation PickMutation(QuizCraft craft, Random random)
    {
        switch (random.Next(3))
        {
            case 0:
                return CraftMutation.Count;
            case 1:
                return CraftMutation.Swap;
            default:
                var canDrop = craft.Items.Count >= 3;
                var canAdd = craft.Items.Count < QuizQuestionGenerator.MaxRecipeParts;
                return canDrop && canAdd
                    ? random.Next(2) == 0 ? CraftMutation.Drop : CraftMutation.Add
                    : canDrop ? CraftMutation.Drop : CraftMutation.Add;
        }
    }

    private bool IsAcceptable(InvalidRecipe invalid) =>
        invalid.Items.Count is > 0 and <= QuizQuestionGenerator.MaxRecipeParts
        && invalid.Items.All(item => item.Count >= 1 && IsWhole(item.Count))
        && invalid.Detail.Length <= MaxDetailLength
        && !IsReal(invalid.Items);

    /// <summary>One change of the given kind, not yet checked against the feed. Null when the recipe does not allow it.</summary>
    public InvalidRecipe? Mutate(QuizCraft craft, CraftMutation mutation, Random random) =>
        mutation switch
        {
            CraftMutation.Count => ChangeCount(craft, random),
            CraftMutation.Swap => Swap(craft, random),
            CraftMutation.Drop => Drop(craft, random),
            CraftMutation.Add => Add(craft, random),
            _ => throw new ArgumentOutOfRangeException(nameof(mutation))
        };

    /// <summary>One consumed input ±1 or ×2, never 0. Tools stay at 1.</summary>
    private InvalidRecipe? ChangeCount(QuizCraft craft, Random random)
    {
        var consumed = craft.Items
            .Select((item, index) => (Item: item, Index: index))
            .Where(entry => !entry.Item.Tool && IsWhole(entry.Item.Count) && Known(entry.Item) is not null)
            .ToArray();
        if (consumed.Length == 0)
        {
            return null;
        }

        var (item, index) = consumed[random.Next(consumed.Length)];
        var count = Whole(item.Count);
        var options = new[] { count + 1, count - 1, count * 2 }.Where(option => option >= 1 && option != count).Distinct().ToArray();
        var changed = options[random.Next(options.Length)];
        var items = craft.Items.ToList();
        items[index] = item with { Count = changed };
        var detail = Fit(names => $"Needs {count}x {names[0]}, not {changed}x", (Known(item)!, true));
        return detail is null ? null : new InvalidRecipe(items, CraftMutation.Count, detail);
    }

    /// <summary>
    /// One input or tool replaced by an item of the same type, with the same count: first an item another craft of this
    /// station uses, then one any craft uses, then any catalog item of that type. Never an item of the recipe, a colour
    /// variant of one, or the product.
    /// </summary>
    private InvalidRecipe? Swap(QuizCraft craft, Random random)
    {
        var parts = craft.Items
            .Select((item, index) => (Item: item, Index: index, Known: Known(item)))
            .Where(entry => entry.Known is not null)
            .ToArray();
        if (parts.Length == 0)
        {
            return null;
        }

        var (removed, index, removedItem) = parts[random.Next(parts.Length)];
        bool Fits(QuizItem candidate) =>
            candidate.Type == removedItem!.Type && IsNew(craft, candidate);

        var nearby = Choices(_stationInputs[craft.Station], Fits);
        var anywhere = Choices(_inputs, Fits);
        var catalog = _itemsByType[removedItem!.Type]
            .Where(Fits)
            .Select(item => new RecipeItem(
                _feedIdOfPage.GetValueOrDefault(item.PageId) ?? $"page:{item.PageId}", item.PageId, 1))
            .ToArray();
        var tier = new[] { nearby, anywhere, catalog }.FirstOrDefault(choices => choices.Length > 0);
        if (tier is null)
        {
            return null;
        }

        var added = tier[random.Next(tier.Length)];
        var items = craft.Items.ToList();
        items[index] = new RecipeItem(added.FeedItemId, added.PageId, removed.Count, Tool: removed.Tool);
        var detail = Fit(names => $"Needs {names[0]}, not {names[1]}", (removedItem, false), (_items[added.PageId!.Value], true));
        return detail is null ? null : new InvalidRecipe(items, CraftMutation.Swap, detail);
    }

    /// <summary>One input or tool left out, when the recipe has 3 or more and something is still used up.</summary>
    private InvalidRecipe? Drop(QuizCraft craft, Random random)
    {
        if (craft.Items.Count < 3)
        {
            return null;
        }

        var droppable = Enumerable.Range(0, craft.Items.Count)
            .Where(index => Known(craft.Items[index]) is not null
                && craft.Items.Where((_, other) => other != index).Any(item => !item.Tool))
            .ToArray();
        if (droppable.Length == 0)
        {
            return null;
        }

        var index = droppable[random.Next(droppable.Length)];
        var items = craft.Items.ToList();
        items.RemoveAt(index);
        var detail = Fit(names => $"Missing: {names[0]}", (Known(craft.Items[index])!, false));
        return detail is null ? null : new InvalidRecipe(items, CraftMutation.Drop, detail);
    }

    /// <summary>
    /// One input that another craft of the station uses, with the count (and tool flag) it has there. A consumed input
    /// goes somewhere among the consumed ones, a tool at the end, so its place is no hint.
    /// </summary>
    private InvalidRecipe? Add(QuizCraft craft, Random random)
    {
        if (craft.Items.Count >= QuizQuestionGenerator.MaxRecipeParts)
        {
            return null;
        }

        var choices = _stationInputs[craft.Station].Where(item => IsNew(craft, _items[item.PageId!.Value])).ToArray();
        if (choices.Length == 0)
        {
            return null;
        }

        var chosen = choices[random.Next(choices.Length)];
        var added = new RecipeItem(chosen.FeedItemId, chosen.PageId, Whole(chosen.Count), Tool: chosen.Tool);
        var items = craft.Items.ToList();
        var firstTool = items.FindIndex(item => item.Tool);
        var consumedEnd = firstTool < 0 ? items.Count : firstTool;
        items.Insert(added.Tool ? items.Count : random.Next(consumedEnd + 1), added);
        var detail = Fit(names => $"Not in it: {names[0]}", (_items[added.PageId!.Value], true));
        return detail is null ? null : new InvalidRecipe(items, CraftMutation.Add, detail);
    }

    /// <summary>The item is not in the recipe, no colour variant of a recipe item, and not the product.</summary>
    private bool IsNew(QuizCraft craft, QuizItem candidate) =>
        candidate.PageId != craft.Product.PageId
        && (craft.Product.PageId is not { } product || !_items.TryGetValue(product, out var productItem)
            || productItem.VariantKey != candidate.VariantKey)
        && craft.Items.All(item => item.PageId != candidate.PageId
            && (Known(item) is not { } known || known.VariantKey != candidate.VariantKey));

    /// <summary>One entry per page (the first feed ID wins), in a fixed order.</summary>
    private RecipeItem[] Choices(IEnumerable<RecipeItem> inputs, Func<QuizItem, bool> fits) =>
        inputs
            .Where(item => fits(_items[item.PageId!.Value]))
            .OrderBy(item => item.PageId)
            .ThenBy(item => item.FeedItemId, StringComparer.Ordinal)
            .DistinctBy(item => item.PageId)
            .ToArray();

    private QuizItem? Known(RecipeItem item) =>
        item.PageId is { } page && _items.TryGetValue(page, out var known) ? known : null;

    private bool IsShowable(RecipeItem item) => !item.IsPreset && IsWhole(item.Count) && Known(item) is not null;

    /// <summary>
    /// The text with the items' full names, or with short names where the full ones are too long. An item that the
    /// recipe shows keeps its full name longest, so the player finds it in the recipe ("Superwater" is the short name of
    /// "Canister with purified water"). Null when nothing fits in <see cref="MaxDetailLength"/> characters.
    /// </summary>
    private static string? Fit(Func<string[], string> text, params (QuizItem Item, bool Shown)[] items)
    {
        var names = items
            .Select(entry => new[] { entry.Item.Name, entry.Item.ShortName, entry.Item.FeedShortName }
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => ItemNames.CollapseSpaces(name!))
                .Distinct()
                .ToArray())
            .ToArray();
        IEnumerable<int[]> combinations = [[]];
        foreach (var choices in names)
        {
            combinations = combinations.SelectMany(chosen => choices.Select((_, rank) => chosen.Append(rank).ToArray()));
        }

        // Full names first: of the shown items, then of the others.
        return combinations
            .Select(ranks => (
                Text: text(ranks.Select((rank, index) => names[index][rank]).ToArray()),
                ShownShort: ranks.Where((rank, index) => rank > 0 && items[index].Shown).Count(),
                Short: ranks.Count(rank => rank > 0)))
            .Where(option => option.Text.Length <= MaxDetailLength)
            .OrderBy(option => option.ShownShort)
            .ThenBy(option => option.Short)
            .Select(option => option.Text)
            .FirstOrDefault();
    }

    /// <summary>The items by feed ID, the counts of one ID added up, in a fixed order.</summary>
    internal static string FeedKey(IEnumerable<RecipeItem> items) =>
        Key(items.Select(item => (item.FeedItemId, item.Count)));

    /// <summary>The same by catalog page (a preset counts as its weapon); an item without a page by its feed ID.</summary>
    internal static string PageKey(IEnumerable<RecipeItem> items) =>
        Key(items.Select(item => (item.PageId is { } page ? $"page:{page}" : $"feed:{item.FeedItemId}", item.Count)));

    private static string Key(IEnumerable<(string Id, double Count)> items) =>
        string.Join(
            '|',
            items
                .GroupBy(item => item.Id, StringComparer.Ordinal)
                .Select(group => (Id: group.Key, Count: group.Sum(item => item.Count)))
                .OrderBy(item => item.Id, StringComparer.Ordinal)
                .Select(item => $"{item.Id}={item.Count.ToString("R", CultureInfo.InvariantCulture)}"));

    private static void Count(Dictionary<string, int> keys, string key) =>
        keys[key] = keys.GetValueOrDefault(key) + 1;

    private static bool IsWhole(double count) => count >= 1 && Math.Abs(count - Math.Round(count)) < 1e-9;

    private static int Whole(double count) => (int)Math.Round(count);
}
