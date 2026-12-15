namespace TenThousandHours.Questions.Sources;

/// <summary>Stub for the "crafts" category. Off by default (weight 0); questions come in a later ticket.</summary>
internal sealed class CraftSource : IQuestionSource
{
    public string Category => "crafts";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) => [];
}
