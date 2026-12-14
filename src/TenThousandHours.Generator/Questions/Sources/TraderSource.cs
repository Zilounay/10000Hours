using System.Globalization;

namespace TenThousandHours.Questions.Sources;

/// <summary>
/// Trader prices, one group per trader. The texts are fixed by the rework plan ("Question wording"), and the
/// loyalty level is never shown.
/// </summary>
internal sealed class TraderSource(string category, bool playerBuys) : IQuestionSource
{
    private const int MinPricesToCompare = 4;

    public string Category => category;

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
        catalog.Offers
            .Where(offer => offer.PlayerBuys == playerBuys)
            // What Ref (Arena) pays is never asked.
            .Where(offer => offer.PlayerBuys || offer.Trader != "Ref")
            .GroupBy(offer => offer.Trader)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => CreateGroup(group.Key, KeepSinglePrices(group)))
            .ToArray();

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
        var comparable = offers
            .GroupBy(offer => (offer.Item.Type, offer.Currency))
            .Where(group => group.Select(offer => offer.Price).Distinct().Count() >= MinPricesToCompare)
            .ToDictionary(group => group.Key, group => group.ToArray());
        return new QuestionGroup(
            trader,
            [
                QuestionKind.Create($"{trader}: price", offers, GetKey, CreateValueQuestion),
                QuestionKind.Create(
                    $"{trader}: compare",
                    comparable.Values.SelectMany(pool => pool),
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
        var options = QuestionAnswers.PickComparison(offer, pool, option => option.Price, random);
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
