namespace TenThousandHours.Questions.Sources;

/// <summary>Stub for the "hideout" category. Off by default (weight 0); questions come in a later ticket.</summary>
internal sealed class HideoutSource : IQuestionSource
{
    public string Category => "hideout";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) => [];
}
