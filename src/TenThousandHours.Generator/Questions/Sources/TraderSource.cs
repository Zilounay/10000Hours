using System.Globalization;

namespace TenThousandHours.Questions.Sources;

/// <summary>
/// Trader prices, one group per trader. The texts are fixed by the rework plan ("Question wording"), and the
/// loyalty level is never shown.
/// <para>
/// What a trader pays (<c>trader-buys</c>) is asked only about the trader who pays most for an item, so every item
/// belongs to one trader: see <see cref="BestBuyers"/>.
/// </para>
/// </summary>
internal sealed class TraderSource(string category, bool playerBuys) : IQuestionSource
{
    private const int MinPricesToCompare = 4;

    /// <summary>
    /// A trader with a smaller pool gets no group: with an equal share of the rounds, a pool of 6 (Peacekeeper) would
    /// repeat the same few questions all day. The pool is counted for each kind of question separately.
    /// </summary>
    internal const int MinBestBuyerPool = 30;

    /// <summary>
    /// Never the best buyer of anything (decided by Gil, 2026-12-14): they are removed before the best offer is chosen.
    /// </summary>
    internal static readonly IReadOnlySet<string> ExcludedBuyers =
        new HashSet<string>(["Ref", "Fence", "Prapor", "Skier"], StringComparer.Ordinal);

    public string Category => category;

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
        (playerBuys
            ? catalog.Offers.Where(offer => offer.PlayerBuys)
            : BestBuyers(catalog.Offers))
            .GroupBy(offer => offer.Trader)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => (Trader: group.Key, Offers: playerBuys ? KeepSinglePrices(group) : group.ToArray()))
            .Where(group => playerBuys || group.Offers.Length >= MinBestBuyerPool)
            .Select(group => CreateGroup(group.Trader, group.Offers))
            .ToArray();

    /// <summary>
    /// For each item, the offer of the trader who pays most in roubles (the feed's own <c>priceRUB</c>), after
    /// removing <see cref="ExcludedBuyers"/>. An item is left out when
    /// <list type="bullet">
    /// <item>one of its offers has no rouble value yet (a foreign-currency price stored before the rouble value was
    /// kept: no rate is guessed, the next sync fills it), because the best one could be the missing one, or</item>
    /// <item>two traders offer the same best amount: it has no single best trader.</item>
    /// </list>
    /// </summary>
    internal static IEnumerable<TraderOffer> BestBuyers(IEnumerable<TraderOffer> offers) =>
        offers
            .Where(offer => !offer.PlayerBuys && !ExcludedBuyers.Contains(offer.Trader))
            .GroupBy(offer => offer.Item.PageId)
            .Select(BestBuyer)
            .OfType<TraderOffer>();

    private static TraderOffer? BestBuyer(IEnumerable<TraderOffer> itemOffers)
    {
        var all = itemOffers.ToArray();
        if (all.Any(offer => offer.Roubles is null))
        {
            return null;
        }

        var best = all.Max(offer => Math.Round(offer.Roubles!.Value, 2));
        var winners = all.Where(offer => Math.Round(offer.Roubles!.Value, 2) == best).ToArray();
        return winners.Select(offer => offer.Trader).Distinct().Count() == 1 ? winners[0] : null;
    }

    /// <summary>
    /// An item that the trader has at two prices (at two levels) has no single right answer once the level is
    /// hidden, so it is left out. The same price at two levels is fine.
    /// </summary>
    private static TraderOffer[] KeepSinglePrices(IEnumerable<TraderOffer> offers) =>
        offers
            .GroupBy(offer => (offer.Item.PageId, offer.Currency))
            .Where(group => group.Select(offer => offer.Price).Distinct().Count() == 1)
            .Select(group => group.First())
            .ToArray();

    private QuestionGroup CreateGroup(string trader, TraderOffer[] offers)
    {
        var comparable = AnswerPicker.WithoutObscurePools<IGrouping<(string Type, string Currency), TraderOffer>, TraderOffer>(
                offers
                    .GroupBy(offer => (offer.Item.Type, offer.Currency))
                    .Where(group => group.Select(offer => offer.Price).Distinct().Count() >= MinPricesToCompare),
                offer => offer.Item,
                offer => offer.Price)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var comparisonSubjects = comparable.Values.SelectMany(pool => pool).ToArray();
        if (!playerBuys && comparisonSubjects.Length < MinBestBuyerPool)
        {
            comparisonSubjects = [];
        }

        return new QuestionGroup(
            trader,
            [
                QuestionKind.Create($"{trader}: price", offers, GetKey, CreateValueQuestion, offer => offer.Item),
                QuestionKind.Create(
                    $"{trader}: compare",
                    comparisonSubjects,
                    GetKey,
                    (offer, random) =>
                        CreateComparison(offer, comparable[(offer.Item.Type, offer.Currency)], random))
            ]);
    }

    private static string GetKey(TraderOffer offer) => $"{offer.Item.Key}:{offer.Currency}";

    private GeneratedQuizQuestion CreateValueQuestion(TraderOffer offer, Random random)
    {
        var (prices, correctIndex) = QuestionAnswers.BuildPriceChoices(offer.Price, offer.Currency, random);
        var answers = prices
            .Select((price, index) => new AnswerOption(
                new QuizAnswerOption($"~{FormatPrice(price, offer.Currency, price >= 100)}"),
                index == correctIndex))
            .ToList();
        return QuestionAnswers.AboutItem(
            playerBuys
                ? $"How much does this cost from {offer.Trader}?"
                : $"How much can you sell this to {offer.Trader} for?",
            offer.Item,
            ItemNames.GetDisplayName(offer.Item.Name, offer.Item.ShortName, null),
            answers,
            random);
    }

    private GeneratedQuizQuestion? CreateComparison(TraderOffer offer, TraderOffer[] pool, Random random)
    {
        var options = QuestionAnswers.PickComparison(offer, pool, option => option.Price, option => option.Item, random);
        if (options is null)
        {
            return null;
        }

        var askHighest = random.Next(2) == 0;
        var superlative = askHighest ? "most expensive" : "cheapest";
        return QuestionAnswers.BetweenItems(
            playerBuys
                ? $"What's the {superlative} item from {offer.Trader}?"
                : $"What's the {superlative} item to sell to {offer.Trader}?",
            options,
            askHighest ? options.MaxBy(option => option.Price)! : options.MinBy(option => option.Price)!,
            option => option.Item,
            option => $"{(playerBuys ? "Purchase price" : "Sale price")}: "
                + FormatPrice(option.Price, option.Currency, wholeNumber: true),
            random);
    }

    private static string FormatPrice(double price, string currency, bool wholeNumber)
    {
        var text = price.ToString(wholeNumber ? "N0" : "0.##", CultureInfo.InvariantCulture);
        return currency.ToUpperInvariant() switch
        {
            "RUB" => $"{text} ₽",
            "USD" => $"${text}",
            "EUR" => $"€{text}",
            _ => $"{text} {currency}"
        };
    }
}
