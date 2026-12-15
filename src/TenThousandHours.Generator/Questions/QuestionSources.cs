using TenThousandHours.Questions.Sources;

namespace TenThousandHours.Questions;

/// <summary>The question source of each category. A category without one is left out of the cycle.</summary>
public static class QuestionSources
{
    public static IReadOnlyList<IQuestionSource> All { get; } =
    [
        new AmmoSource(),
        new QuestSource(),
        new PartsSource(),
        new ArmorSource(),
        new TraderSource("trader-buys", playerBuys: false),
        new TraderSource("trader-sells", playerBuys: true),
        new SlotsSource(),
        new WeaponsSource(),
        new CaliberSource(),
        new SuppliesSource(),
        new AmmoOtherSource(),
        new WeightSource(),
        new LootXpSource(),
        new PartsOtherSource(),
        new HideoutSource(),
        new CraftSource(),
        new BarterSource(),
        new TraderLevelSource(),
        new ItemNameSource()
    ];
}
