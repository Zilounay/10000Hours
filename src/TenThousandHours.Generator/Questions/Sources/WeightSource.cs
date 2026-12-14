namespace TenThousandHours.Questions.Sources;

internal sealed class WeightSource : IQuestionSource
{
    public string Category => "weight";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog) =>
    [
        StatQuestions.CreateGroup(
            catalog,
            "weight",
            [
                new StatRule("weight", "weight", null)
                {
                    Unit = "kg",
                    Min = 0.001,
                    // Guessing grams is no fun: keep the answers clearly apart.
                    AnswerGap = 0.2,
                    HighestText = "Which {0} is the heaviest?",
                    LowestText = "Which {0} is the lightest?"
                }
            ])
    ];
}
