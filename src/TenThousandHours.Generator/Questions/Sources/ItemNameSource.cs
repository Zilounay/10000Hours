namespace TenThousandHours.Questions.Sources;

/// <summary>Stub for the "item-names" category. Off by default (weight 0); questions come in a later ticket.</summary>
internal sealed class ItemNameSource : IQuestionSource
{
    public string Category => "item-names";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) => [];
}
