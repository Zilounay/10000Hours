namespace TenThousandHours.Questions.Sources;

/// <summary>Stub for the "trader-levels" category. Off by default (weight 0); questions come in a later ticket.</summary>
internal sealed class TraderLevelSource : IQuestionSource
{
    public string Category => "trader-levels";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) => [];
}
