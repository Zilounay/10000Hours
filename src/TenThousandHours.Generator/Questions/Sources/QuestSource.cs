using System.Text.RegularExpressions;

namespace TenThousandHours.Questions.Sources;

/// <summary>
/// Questions about the quests that are in the game now (Tarkov.dev's feed, see <c>TarkovQuestSyncClient</c>), in six
/// kinds: the trader, an objective to its quest and back, the map, the quest a quest opens, and a reward. The wiki's
/// quest pages are never used: the wiki also lists old events and renamed quests.
/// <para>
/// The hard part is that exactly one answer is right. All the pieces are in <see cref="QuestData"/> and
/// <see cref="QuestText"/>: quests with one name are one quest (the BEAR and USEC versions), a wrong answer may never
/// be right in any form, a series ("Gunsmith - Part 5") never meets its own series, and nothing the question shows
/// may be part of an answer.
/// </para>
/// </summary>
internal sealed class QuestSource : IQuestionSource
{
    /// <summary>Quests of the Arena trader. They are not Tarkov quests.</summary>
    internal const string ArenaTrader = "Ref";

    /// <summary>The longest objective that is asked, in characters: a phone shows it on a few lines.</summary>
    internal const int MaxObjectiveLength = 90;

    internal const int MinObjectiveLength = 14;

    /// <summary>A map is offered as a wrong answer only when this many quests have it as their one map.</summary>
    internal const int MinMapPool = 3;

    public string Category => "quests";

    public IReadOnlyList<QuestionGroup> CreateGroups(QuestionCatalog catalog)
    {
        var data = QuestData.Create(catalog);
        return
        [
            new QuestionGroup("quests",
            [
                TraderKind(data),
                ObjectiveToQuestKind(data),
                QuestToObjectiveKind(data),
                MapKind(data),
                UnlockKind(data),
                RewardKind(data, catalog)
            ])
        ];
    }

    /// <summary>The pool of each kind, for checks and reports.</summary>
    internal static IReadOnlyDictionary<string, int> PoolSizes(QuestionCatalog catalog) =>
        new QuestSource().CreateGroups(catalog).Single().Kinds.ToDictionary(kind => kind.Name, kind => kind.PoolSize);

    // ---- Which trader gives the quest "X"? ----

    private static QuestionKind TraderKind(QuestData data) =>
        QuestionKind.Create(
            "trader",
            data.Entries.Where(entry => entry.Traders.Count == 1 && !data.MentionsTrader(entry.Name)),
            entry => entry.Key,
            (entry, random) =>
            {
                var others = data.Traders.Where(trader => !entry.Traders.Contains(trader)).ToList();
                if (others.Count < 3)
                {
                    return null;
                }

                QuestionAnswers.Shuffle(others, random);
                var answers = others
                    .Take(3)
                    .Select(trader => new AnswerOption(new QuizAnswerOption(trader), false))
                    .Append(new AnswerOption(new QuizAnswerOption(entry.Traders.Single()), true))
                    .ToList();
                return QuestionAnswers.Create($"Which trader gives the quest \"{entry.Name}\"?", answers, random);
            });

    // ---- Which quest has the objective "..."? ----

    private static QuestionKind ObjectiveToQuestKind(QuestData data) =>
        QuestionKind.Create(
            "objective-to-quest",
            data.AskableObjectives,
            subject => subject.Key,
            (subject, random) =>
            {
                var entry = subject.Entry;
                var text = subject.Objective.Text;
                if (data.MentionsQuestName(text, entry))
                {
                    return null;
                }

                var candidates = data.Entries
                    .Where(other => other != entry
                        && !other.SameSeries(entry)
                        && !data.MentionsQuestName(text, other)
                        && !other.ObjectiveTexts.Any(own => QuestText.Overlap(own, text)))
                    .ToList();
                var picked = PickQuests(candidates, entry, random, quests => quests.All(quest =>
                    !data.MentionsQuestName(text, quest)));
                return picked is null
                    ? null
                    : Create(
                        $"Which quest has the objective \"{text}\"?",
                        picked.Select(quest => new AnswerOption(new QuizAnswerOption(quest.Name), quest == entry)),
                        random);
            });

    // ---- What do you have to do in "X"? ----

    private static QuestionKind QuestToObjectiveKind(QuestData data) =>
        QuestionKind.Create(
            "quest-to-objective",
            data.AskableObjectives,
            subject => subject.Key,
            (subject, random) =>
            {
                var entry = subject.Entry;
                var correct = subject.Objective;
                if (QuestText.Mentions(correct.Text, entry.Name))
                {
                    return null;
                }

                var band = Math.Max(15, correct.Text.Length * 0.35);
                var candidates = data.AskableObjectives
                    .Where(other => other.Entry != entry
                        && !other.Entry.SameSeries(entry)
                        && other.Objective.Type == correct.Type
                        && data.MentionsMap(other.Objective.Text) == data.MentionsMap(correct.Text)
                        && Math.Abs(other.Objective.Text.Length - correct.Text.Length) <= band
                        && !QuestText.Mentions(other.Objective.Text, entry.Name)
                        && !entry.ObjectiveTexts.Any(own => QuestText.Overlap(own, other.Objective.Text)))
                    .ToList();
                candidates.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                QuestionAnswers.Shuffle(candidates, random);

                var picked = new List<AskableObjective>();
                foreach (var candidate in candidates)
                {
                    // Four different quests, and four different series: two parts of one series stand out.
                    if (picked.All(other => !other.Entry.SameSeries(candidate.Entry)
                        && !QuestText.Overlap(other.Objective.Text, candidate.Objective.Text)))
                    {
                        picked.Add(candidate);
                        if (picked.Count == 3)
                        {
                            break;
                        }
                    }
                }

                return picked.Count < 3
                    ? null
                    : Create(
                        $"What do you have to do in the quest \"{entry.Name}\"?",
                        picked
                            .Select(other => new AnswerOption(new QuizAnswerOption(other.Objective.Text), false))
                            .Append(new AnswerOption(new QuizAnswerOption(correct.Text), true)),
                        random);
            });

    // ---- On which map is the quest "X"? ----

    private static QuestionKind MapKind(QuestData data)
    {
        var answerMaps = data.Entries
            .Where(entry => entry.Maps.Count == 1)
            .GroupBy(entry => entry.Maps.Single())
            .Where(group => group.Count() >= MinMapPool)
            .Select(group => group.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();
        return QuestionKind.Create(
            "map",
            data.Entries.Where(entry => entry.Maps.Count == 1
                && answerMaps.Contains(entry.Maps.Single())
                && !data.MentionsMap(entry.Name)
                && entry.ObjectiveTexts.All(text => data.MapsMentionedIn(text).All(map => map == entry.Maps.Single()))),
            entry => entry.Key,
            (entry, random) =>
            {
                var others = answerMaps.Where(map => map != entry.Maps.Single()).ToList();
                if (others.Count < 3)
                {
                    return null;
                }

                QuestionAnswers.Shuffle(others, random);
                return Create(
                    $"On which map is the quest \"{entry.Name}\"?",
                    others.Take(3)
                        .Select(map => new AnswerOption(new QuizAnswerOption(map), false))
                        .Append(new AnswerOption(new QuizAnswerOption(entry.Maps.Single()), true)),
                    random);
            });
    }

    // ---- Which quest do you unlock by finishing "X"? ----

    /// <summary>
    /// The right answer is a quest that needs nothing but the quest in the question: a quest that also waits for
    /// other quests is not "unlocked by finishing" this one. All quests that need X in any way (and those that need
    /// them) are kept out of the wrong answers.
    /// </summary>
    private static QuestionKind UnlockKind(QuestData data) =>
        QuestionKind.Create(
            "unlock",
            data.Entries
                .SelectMany(parent => data.OnlyUnlockedBy(parent).Select(child => (Parent: parent, Child: child)))
                .Where(pair => !pair.Parent.SameSeries(pair.Child)
                    && !QuestText.Overlap(pair.Parent.Name, pair.Child.Name)),
            pair => pair.Parent.Key + "|" + pair.Child.Key,
            (pair, random) =>
            {
                var (parent, child) = pair;
                var related = data.RelatedQuests(parent);
                var candidates = data.Entries
                    .Where(other => other != parent
                        && other != child
                        && !related.Contains(other)
                        && !other.SameSeries(parent)
                        && !QuestText.Overlap(parent.Name, other.Name))
                    .ToList();
                var picked = PickQuests(candidates, child, random, null);
                return picked is null
                    ? null
                    : Create(
                        $"Which quest do you unlock by finishing \"{parent.Name}\"?",
                        picked.Select(quest => new AnswerOption(new QuizAnswerOption(quest.Name), quest == child)),
                        random);
            });

    /// <summary>
    /// Three more quests next to the right one: the same trader when the trader has enough, names of about the same
    /// length, and four different series. Null when there are not enough.
    /// </summary>
    private static List<QuestEntry>? PickQuests(
        List<QuestEntry> candidates,
        QuestEntry correct,
        Random random,
        Func<IReadOnlyList<QuestEntry>, bool>? accept)
    {
        var band = Math.Max(14, correct.Name.Length * 0.6);
        candidates = candidates
            .Where(other => !other.SameSeries(correct)
                && !QuestText.Overlap(other.Name, correct.Name)
                && Math.Abs(other.Name.Length - correct.Name.Length) <= band)
            .OrderBy(other => other.Key, StringComparer.Ordinal)
            .ToList();
        QuestionAnswers.Shuffle(candidates, random);
        var sameTrader = candidates.Where(other => other.Traders.Overlaps(correct.Traders)).ToList();
        var ordered = sameTrader.Concat(candidates.Except(sameTrader)).ToList();

        var picked = new List<QuestEntry>();
        foreach (var candidate in ordered)
        {
            if (picked.All(other => !other.SameSeries(candidate)
                && !QuestText.Overlap(other.Name, candidate.Name)))
            {
                picked.Add(candidate);
                if (picked.Count == 3)
                {
                    break;
                }
            }
        }

        picked.Add(correct);
        return picked.Count == 4 && (accept is null || accept(picked)) ? picked : null;
    }

    // ---- Which of these is a reward for the quest "X"? ----

    private static QuestionKind RewardKind(QuestData data, QuestionCatalog catalog)
    {
        var itemsById = catalog.Items.ToDictionary(item => item.PageId);
        var rewardedElsewhere = data.Entries.SelectMany(entry => entry.RewardItems).ToHashSet();
        return QuestionKind.Create(
            "reward",
            data.Entries
                .SelectMany(entry => entry.RewardItems
                    .Where(id => itemsById.TryGetValue(id, out var item) && item.HasImage && !QuestText.SharesAWord(item.Name, entry.Name))
                    .Select(id => (Entry: entry, Item: itemsById[id]))),
            pair => pair.Entry.Key + "|" + pair.Item.Key,
            (pair, random) =>
            {
                var (entry, correct) = pair;
                var forbiddenKeys = entry.RelatedItems
                    .Where(itemsById.ContainsKey)
                    .Select(id => QuestText.BaseName(itemsById[id].Name))
                    .ToHashSet();
                var candidates = catalog.Items
                    .Where(item => item.HasImage
                        && item.PageId != correct.PageId
                        && item.Type == correct.Type
                        && !entry.RelatedItems.Contains(item.PageId)
                        && !forbiddenKeys.Contains(QuestText.BaseName(item.Name))
                        && !QuestText.Overlap(item.Name, entry.Name)
                        && !QuestText.SharesAWord(item.Name, entry.Name))
                    .ToList();
                // Plausible decoys first (items other quests give), each group in a seeded random order.
                var preferred = candidates.Where(item => rewardedElsewhere.Contains(item.PageId)).ToList();
                var rest = candidates.Where(item => !rewardedElsewhere.Contains(item.PageId)).ToList();
                QuestionAnswers.Shuffle(preferred, random);
                QuestionAnswers.Shuffle(rest, random);

                var picked = new List<QuizItem>();
                var seen = new HashSet<string> { QuestText.BaseName(correct.Name) };
                foreach (var candidate in preferred.Concat(rest))
                {
                    if (seen.Add(QuestText.BaseName(candidate.Name)))
                    {
                        picked.Add(candidate);
                        if (picked.Count == 3)
                        {
                            break;
                        }
                    }
                }

                return picked.Count < 3
                    ? null
                    : Create(
                        $"Which of these is a reward for the quest \"{entry.Name}\"?",
                        picked
                            .Select(item => new AnswerOption(new QuizAnswerOption(item.Name, item.ImagePageId), false))
                            .Append(new AnswerOption(new QuizAnswerOption(correct.Name, correct.ImagePageId), true)),
                        random);
            });
    }

    private static GeneratedQuizQuestion Create(string question, IEnumerable<AnswerOption> answers, Random random) =>
        QuestionAnswers.Create(question, answers.ToList(), random);
}

/// <summary>An objective that identifies exactly one quest.</summary>
internal sealed record AskableObjective(QuestEntry Entry, QuizObjective Objective)
{
    public string Key => Entry.Key + "|" + Objective.Text.ToLowerInvariant();
}

/// <summary>All the quests with one name. The BEAR and USEC versions of a quest are one quest to a player.</summary>
internal sealed class QuestEntry
{
    public required string Name { get; init; }

    public string Key => Name.ToLowerInvariant();

    /// <summary>The name before " - ": "Gunsmith - Part 5" and "Gunsmith - Part 6" are one series.</summary>
    public string SeriesKey => QuestText.SeriesKey(Name);

    public bool SameSeries(QuestEntry other) => QuestText.SameSeries(SeriesKey, other.SeriesKey);

    public required IReadOnlyList<QuizQuest> Tasks { get; init; }

    public HashSet<string> Traders { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every map any objective (also an optional one) or the quest itself is on, with the variants merged.</summary>
    public HashSet<string> Maps { get; } = new(StringComparer.Ordinal);

    public List<string> ObjectiveTexts { get; } = [];

    /// <summary>Items given by every version of the quest.</summary>
    public IReadOnlyList<long> RewardItems { get; set; } = [];

    /// <summary>Every item of any reward of any version, in any form.</summary>
    public HashSet<long> RelatedItems { get; } = [];
}

/// <summary>The quests of the catalog, grouped and related. Built once per catalog.</summary>
internal sealed class QuestData
{
    private static readonly Regex PvpZoneRegex =
        new(@"\[[^\]]*\bZONE\b[^\]]*\]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Objective types that say what to do in a way that can be asked. Hand-overs need a name in the text.</summary>
    private static readonly HashSet<string> ObjectiveTypes = new(StringComparer.Ordinal)
    {
        "visit", "shoot", "extract", "findQuestItem", "plantItem", "plantQuestItem", "mark", "useItem",
        "buildWeapon", "giveItem", "findItem"
    };

    private static readonly HashSet<string> NamedItemObjectiveTypes = new(StringComparer.Ordinal)
    {
        "giveItem", "findItem"
    };

    private readonly Dictionary<string, QuestEntry> _byTaskId = [];
    private readonly Dictionary<QuestEntry, HashSet<QuestEntry>> _directChildren = [];
    private readonly Dictionary<QuestEntry, HashSet<QuestEntry>> _directParents = [];
    private readonly List<string> _mapNames;
    private readonly List<string> _traderNames;

    private QuestData(IReadOnlyList<QuestEntry> entries, IEnumerable<string> mapNames, IEnumerable<string> traderNames)
    {
        Entries = entries;
        _mapNames = mapNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _traderNames = traderNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Traders = entries.SelectMany(entry => entry.Traders).Distinct().Order(StringComparer.Ordinal).ToArray();
    }

    public IReadOnlyList<QuestEntry> Entries { get; }

    /// <summary>The traders that can be offered as an answer (never the Arena's).</summary>
    public IReadOnlyList<string> Traders { get; }

    public IReadOnlyList<AskableObjective> AskableObjectives { get; private set; } = [];

    public static QuestData Create(QuestionCatalog catalog)
    {
        var tasks = catalog.Quests
            .Where(quest => !string.Equals(quest.Trader, QuestSource.ArenaTrader, StringComparison.OrdinalIgnoreCase)
                && !PvpZoneRegex.IsMatch(quest.Name)
                && !quest.Name.Contains('"')
                && !string.IsNullOrWhiteSpace(quest.Name))
            .OrderBy(quest => quest.TaskId, StringComparer.Ordinal)
            .ToList();
        var itemIds = catalog.Items.Select(item => item.PageId).ToHashSet();
        var entries = tasks
            .GroupBy(quest => ItemNames.CollapseSpaces(quest.Name).ToLowerInvariant())
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var entry = new QuestEntry { Name = ItemNames.CollapseSpaces(group.First().Name), Tasks = group.ToArray() };
                foreach (var task in group)
                {
                    entry.Traders.Add(task.Trader);
                    if (task.Map is not null)
                    {
                        entry.Maps.Add(QuestText.CanonicalMap(task.Map));
                    }

                    foreach (var objective in task.Objectives)
                    {
                        foreach (var map in objective.Maps)
                        {
                            entry.Maps.Add(QuestText.CanonicalMap(map));
                        }

                        entry.ObjectiveTexts.Add(objective.Text);
                    }

                    entry.RelatedItems.UnionWith(task.RelatedItems);
                    entry.RelatedItems.UnionWith(task.RewardItems);
                }

                // Only what every version gives is the quest's reward; what any version gives is not a wrong answer.
                entry.RewardItems = group
                    .Select(task => task.RewardItems.Where(itemIds.Contains).ToHashSet())
                    .Aggregate((left, right) => { left.IntersectWith(right); return left; })
                    .Order()
                    .ToArray();
                return entry;
            })
            .ToArray();

        var mapNames = catalog.Quests
            .SelectMany(quest => quest.Objectives.SelectMany(objective => objective.Maps)
                .Concat(quest.Map is null ? [] : [quest.Map]))
            .Concat(QuestText.KnownMaps);
        var data = new QuestData(
            entries,
            mapNames,
            catalog.Quests.Select(quest => quest.Trader));
        data.Link(entries);
        data.AskableObjectives = data.FindAskableObjectives();
        return data;
    }

    private void Link(IReadOnlyList<QuestEntry> entries)
    {
        foreach (var entry in entries)
        {
            _directChildren[entry] = [];
            _directParents[entry] = [];
            foreach (var task in entry.Tasks)
            {
                _byTaskId[task.TaskId] = entry;
            }
        }

        foreach (var entry in entries)
        {
            foreach (var requirement in entry.Tasks.SelectMany(task => task.Requirements))
            {
                if (_byTaskId.TryGetValue(requirement.TaskId, out var parent) && parent != entry)
                {
                    _directChildren[parent].Add(entry);
                    _directParents[entry].Add(parent);
                }
            }
        }
    }

    /// <summary>
    /// Quests that need X and nothing else: every version of the quest has exactly one requirement, X, to be
    /// finished.
    /// </summary>
    public IEnumerable<QuestEntry> OnlyUnlockedBy(QuestEntry parent) =>
        _directChildren[parent]
            .Where(child => child.Tasks.All(task =>
                task.Requirements.Count == 1
                && _byTaskId.TryGetValue(task.Requirements[0].TaskId, out var required)
                && required == parent
                && task.Requirements[0].Statuses.SequenceEqual(new[] { "complete" })))
            .OrderBy(child => child.Key, StringComparer.Ordinal);

    /// <summary>X, everything that needs it (also through other quests), and everything it needs.</summary>
    public HashSet<QuestEntry> RelatedQuests(QuestEntry quest)
    {
        var related = new HashSet<QuestEntry> { quest };
        foreach (var direction in new[] { _directChildren, _directParents })
        {
            var queue = new Queue<QuestEntry>([quest]);
            while (queue.Count > 0)
            {
                foreach (var next in direction[queue.Dequeue()])
                {
                    if (related.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }
        }

        return related;
    }

    /// <summary>A quest name that shows a trader: the name as a whole word, or a word that starts like it ("Therapy").</summary>
    public bool MentionsTrader(string text) => _traderNames.Any(name => QuestText.Echoes(text, name));

    public bool MentionsMap(string text) => _mapNames.Any(name => QuestText.Echoes(text, name));

    /// <summary>The (merged) maps a text names.</summary>
    public IEnumerable<string> MapsMentionedIn(string text) =>
        _mapNames.Where(name => QuestText.Mentions(text, name)).Select(QuestText.CanonicalMap).Distinct();

    public bool MentionsQuestName(string text, QuestEntry quest) => QuestText.Mentions(text, quest.Name);

    private IReadOnlyList<AskableObjective> FindAskableObjectives()
    {
        var owners = new Dictionary<string, HashSet<QuestEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Entries)
        {
            foreach (var text in entry.ObjectiveTexts)
            {
                if (!owners.TryGetValue(text, out var set))
                {
                    owners[text] = set = [];
                }

                set.Add(entry);
            }
        }

        return Entries
            .SelectMany(entry => entry.Tasks.SelectMany(task => task.Objectives)
                .Where(IsAskable)
                .Where(objective => owners[objective.Text].Count == 1)
                .GroupBy(objective => objective.Text, StringComparer.OrdinalIgnoreCase)
                .Select(group => new AskableObjective(entry, group.First())))
            .ToArray();
    }

    /// <summary>
    /// An objective is asked when it is not optional, says what to do, is short enough, and names what it is about:
    /// "Hand over the items" is in 65 quests, and a hand-over without an item name tells nothing.
    /// </summary>
    private static bool IsAskable(QuizObjective objective)
    {
        if (objective.Optional
            || !ObjectiveTypes.Contains(objective.Type)
            || objective.Text.Length is < QuestSource.MinObjectiveLength or > QuestSource.MaxObjectiveLength
            || objective.Text.Contains('"'))
        {
            return false;
        }

        return !NamedItemObjectiveTypes.Contains(objective.Type) || QuestText.NamesSomething(objective.Text);
    }
}

/// <summary>Whole-word text comparisons, and the names of maps and series.</summary>
internal static partial class QuestText
{
    /// <summary>
    /// Maps that are one place to a player: the 21+ version of Ground Zero, the night raid of Factory and the dark
    /// Lab. A wrong answer may not be a version of the right one.
    /// </summary>
    private static readonly Dictionary<string, string> MapAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ground Zero 21+"] = "Ground Zero",
        ["Ground Zero Tutorial"] = "Ground Zero",
        ["Night Factory"] = "Factory",
        ["The Lab (Dark)"] = "The Lab"
    };

    /// <summary>Map names to look for in a text even when the feed has no quest on them.</summary>
    public static readonly IReadOnlyList<string> KnownMaps =
    [
        "Factory", "Customs", "Woods", "Lighthouse", "Shoreline", "Reserve", "Interchange", "Streets of Tarkov",
        "The Lab", "Ground Zero", "The Labyrinth", "Icebreaker"
    ];

    /// <summary>
    /// The name without any trailing bracket, lower case. Stricter than <see cref="ItemVariants.GetVariantKey"/>,
    /// which keeps brackets such as "(Evasion)": next to a reward "Armband (RFARMY)", an "Armband (Evasion)" looks
    /// like one more of the same family, so it is not offered either.
    /// </summary>
    public static string BaseName(string name) =>
        TrailingBracketRegex().Replace(ItemNames.CollapseSpaces(name), string.Empty).Trim().ToLowerInvariant();

    public static string CanonicalMap(string name) => MapAliases.GetValueOrDefault(name, name);

    /// <summary>The name before " - ", lower case. A quest without one is its own series.</summary>
    public static string SeriesKey(string name)
    {
        var separator = name.IndexOf(" - ", StringComparison.Ordinal);
        return (separator > 0 ? name[..separator] : name).Trim().ToLowerInvariant();
    }

    /// <summary>
    /// The same series: the same start, or one starts with the other as whole words ("Gunsmith" and "Gunsmith
    /// Master"), so that two of them among the answers do not point at each other.
    /// </summary>
    public static bool SameSeries(string left, string right) =>
        left == right
        || left.StartsWith(right + " ", StringComparison.Ordinal)
        || right.StartsWith(left + " ", StringComparison.Ordinal);

    /// <summary>The lower-case words of a text. Punctuation separates them: "Peacekeeper's" is two words.</summary>
    public static string[] Words(string text) =>
        WordRegex().Matches(text).Select(match => match.Value.ToLowerInvariant()).ToArray();

    /// <summary>Whether the words of <paramref name="name"/> appear in a row in <paramref name="text"/>.</summary>
    public static bool Mentions(string text, string name)
    {
        var haystack = Words(text);
        var needle = Words(name);
        if (needle.Length == 0)
        {
            return false;
        }

        for (var start = 0; start + needle.Length <= haystack.Length; start++)
        {
            if (haystack.AsSpan(start, needle.Length).SequenceEqual(needle))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The name as whole words, or a word of the text that starts like a word of the name ("Therapy" and "Therapist",
    /// "Mechanical" and "Mechanic"): a player sees the trader or map in it even though it is not the same word. The
    /// shared start must be at least the name's word or 6 letters, and the name's word at least 5 letters.
    /// </summary>
    public static bool Echoes(string text, string name)
    {
        if (Mentions(text, name))
        {
            return true;
        }

        var nameWords = Words(name).Where(word => word.Length >= 5).ToArray();
        return Words(text).Any(word => nameWords.Any(other =>
            CommonPrefix(word, other) >= Math.Min(6, other.Length)));
    }

    private static int CommonPrefix(string left, string right)
    {
        var length = 0;
        while (length < left.Length && length < right.Length && left[length] == right[length])
        {
            length++;
        }

        return length;
    }

    /// <summary>One text contains the other as whole words, in either direction.</summary>
    public static bool Overlap(string left, string right) => Mentions(left, right) || Mentions(right, left);

    /// <summary>
    /// A word of four letters or more that both texts have, apart from the little words. A quest and its own reward
    /// often share one ("Salewa" in "Salewa First Aid Kit").
    /// </summary>
    public static bool SharesAWord(string left, string right)
    {
        var rightWords = Words(right).Where(word => word.Length >= 4 && !LittleWords.Contains(word)).ToHashSet();
        return Words(left).Any(word => word.Length >= 4 && !LittleWords.Contains(word) && rightWords.Contains(word));
    }

    /// <summary>A hand-over or search that names the thing: a capital after the first word, or a number.</summary>
    public static bool NamesSomething(string text) =>
        text.Any(char.IsDigit) || CapitalAfterFirstWordRegex().IsMatch(text);

    private static readonly HashSet<string> LittleWords = new(StringComparer.Ordinal)
    {
        "part", "that", "with", "from", "this", "your", "the", "and", "for", "item", "items", "assault", "rifle"
    };

    [GeneratedRegex(@"\s*\([^()]*\)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingBracketRegex();

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    [GeneratedRegex(@"\s\p{Lu}", RegexOptions.CultureInvariant)]
    private static partial Regex CapitalAfterFirstWordRegex();
}
