namespace TenThousandHours.Questions.Sources;

/// <summary>Stub for the "barters" category. Off by default (weight 0); questions come in a later ticket.</summary>
internal sealed class BarterSource : IQuestionSource
{
    public string Category => "barters";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) => [];
}
