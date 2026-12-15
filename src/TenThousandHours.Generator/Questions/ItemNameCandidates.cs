using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TenThousandHours.Data;

namespace TenThousandHours.Questions;

/// <summary>
/// One hand-made "Name this item" entry of <c>item-names.json</c>. <see cref="Item"/> is the right answer as it is shown
/// (a weapon's short name, otherwise the full name without a colour), and also how the item is found. The three wrong
/// answers are <see cref="LookAlikes"/> (real names) and <see cref="Misspellings"/> (names that do not exist).
/// </summary>
/// <param name="Picture">The exact name of the item whose picture is shown, when <see cref="Item"/> fits several colours.</param>
internal sealed record ItemNameEntry(
    string Item,
    string? Picture,
    IReadOnlyList<string> LookAlikes,
    IReadOnlyList<string> Misspellings);

/// <summary>
/// <c>item-names.json</c>: the hand-made entries, and what is never asked on top of <see cref="ItemNameTypes"/>.
/// <code>
/// {
///   "deniedTypes": [ "Foregrip" ],            // more types that are never asked (and never a look-alike)
///   "deniedNameParts": [ "Killa" ],           // a word of the name starts with one of these: never asked
///   "excludedItems": [ "Graphics card" ],     // names or answers struck by hand
///   "entries": [
///     { "item": "AKS-74U", "lookAlikes": [ "AKS-74UN", "AKS-74UB", "AKS-74" ] },
///     { "item": "Ophthalmoscope", "misspellings": [ "Opthalmoscope", "Ophtalmoscope", "Ophthalmascope" ] }
///   ]
/// }
/// </code>
/// A malformed file stops every command (<see cref="InvalidDataException"/>). A name that matches no item only warns,
/// when the questions are made.
/// </summary>
internal sealed class ItemNameList
{
    public const string FileName = "item-names.json";

    /// <summary>A hand-made entry has exactly this many wrong answers.</summary>
    public const int WrongAnswers = 3;

    public static readonly ItemNameList Empty = new([], [], [], []);

    private static readonly HashSet<string> RootProperties =
        new(["deniedTypes", "deniedNameParts", "excludedItems", "entries"], StringComparer.Ordinal);

    private static readonly HashSet<string> EntryProperties =
        new(["item", "picture", "lookAlikes", "misspellings"], StringComparer.Ordinal);

    private readonly HashSet<string> _deniedTypes;
    private readonly HashSet<string> _excluded;

    public ItemNameList(
        IReadOnlyList<ItemNameEntry> entries,
        IReadOnlyList<string> deniedTypes,
        IReadOnlyList<string> deniedNameParts,
        IReadOnlyList<string> excludedItems)
    {
        Entries = entries;
        DeniedTypes = deniedTypes;
        DeniedNameParts = deniedNameParts;
        ExcludedItems = excludedItems;
        _deniedTypes = new HashSet<string>(deniedTypes.Select(type => ItemTypes.Normalize(type.Trim())), StringComparer.OrdinalIgnoreCase);
        _excluded = new HashSet<string>(excludedItems.Select(ItemNameCandidates.Normalize), StringComparer.Ordinal);
    }

    public IReadOnlyList<ItemNameEntry> Entries { get; }

    public IReadOnlyList<string> DeniedTypes { get; }

    public IReadOnlyList<string> DeniedNameParts { get; }

    public IReadOnlyList<string> ExcludedItems { get; }

    /// <summary>The item may be asked about and used as a look-alike: <see cref="ItemNameTypes"/> and this file's deny lists.</summary>
    public bool IsAllowed(QuizItem item) =>
        ItemNameTypes.IsAllowed(item.Type, item.Name)
        && !_deniedTypes.Contains(item.Type)
        && !ItemNameTypes.HasWordStartingWith(item.Name, DeniedNameParts);

    /// <summary>Struck by hand: by its full name, its name without the colour, or its answer.</summary>
    public bool IsExcluded(QuizItem item, string label) =>
        _excluded.Contains(ItemNameCandidates.Normalize(item.Name))
        || _excluded.Contains(ItemNameCandidates.Normalize(item.VariantKey))
        || _excluded.Contains(ItemNameCandidates.Normalize(label));

    public static ItemNameList Load(string path)
    {
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"{path}: {exception.Message}", exception);
        }
    }

    public static ItemNameList Parse(string json)
    {
        using var document = JsonDocument.Parse(
            json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Expected an object with \"entries\".");
        }

        foreach (var property in root.EnumerateObject())
        {
            if (!RootProperties.Contains(property.Name))
            {
                throw new InvalidDataException(
                    $"Unexpected \"{property.Name}\": use \"deniedTypes\", \"deniedNameParts\", \"excludedItems\" and \"entries\".");
            }
        }

        var entries = new List<ItemNameEntry>();
        if (root.TryGetProperty("entries", out var entriesElement))
        {
            if (entriesElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("\"entries\" must be a list.");
            }

            var index = 0;
            foreach (var element in entriesElement.EnumerateArray())
            {
                entries.Add(ParseEntry(element, index++));
            }
        }

        return new ItemNameList(
            entries,
            ReadStrings(root, "deniedTypes", "the root"),
            ReadStrings(root, "deniedNameParts", "the root"),
            ReadStrings(root, "excludedItems", "the root"));
    }

    private static ItemNameEntry ParseEntry(JsonElement element, int index)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Entry {index + 1} must be an object.");
        }

        foreach (var property in element.EnumerateObject())
        {
            if (!EntryProperties.Contains(property.Name))
            {
                throw new InvalidDataException(
                    $"Entry {index + 1}: unexpected \"{property.Name}\"; use \"item\", \"picture\", \"lookAlikes\" and \"misspellings\".");
            }
        }

        var item = ReadString(element, "item", index) ?? throw new InvalidDataException($"Entry {index + 1} has no \"item\".");
        var where = $"entry {index + 1} ({item})";
        var entry = new ItemNameEntry(
            item,
            ReadString(element, "picture", index),
            ReadStrings(element, "lookAlikes", where),
            ReadStrings(element, "misspellings", where));
        if (entry.LookAlikes.Count + entry.Misspellings.Count != WrongAnswers)
        {
            throw new InvalidDataException($"In {where}: give exactly {WrongAnswers} wrong answers (look-alikes and misspellings together).");
        }

        var labels = entry.LookAlikes.Concat(entry.Misspellings).Prepend(entry.Item).Select(ItemNameCandidates.Normalize).ToArray();
        if (labels.Distinct(StringComparer.Ordinal).Count() != labels.Length)
        {
            throw new InvalidDataException($"In {where}: the four answers must all be different (case, spaces and hyphens do not count).");
        }

        return entry;
    }

    private static string? ReadString(JsonElement element, string name, int index)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new InvalidDataException($"Entry {index + 1}: \"{name}\" must be a text.");
        }

        return ItemNames.CollapseSpaces(value.GetString()!);
    }

    private static IReadOnlyList<string> ReadStrings(JsonElement element, string name, string where)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (value.ValueKind != JsonValueKind.Array
            || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString())))
        {
            throw new InvalidDataException($"In {where}: \"{name}\" must be a list of texts.");
        }

        return value.EnumerateArray().Select(item => ItemNames.CollapseSpaces(item.GetString()!)).ToArray();
    }
}

internal enum ItemNameMode
{
    /// <summary>Three other real names.</summary>
    LookAlike,

    /// <summary>Three spellings of the right name that do not exist.</summary>
    Misspelling,

    /// <summary>Real look-alikes, filled up with misspellings.</summary>
    Mixed
}

/// <summary>One subject of "Name this item": the item whose clean picture is shown, its answer and the three wrong ones.</summary>
internal sealed record ItemNameSubject(
    QuizItem Item,
    string Label,
    ItemNameMode Mode,
    IReadOnlyList<string> WrongLabels,
    bool IsCurated)
{
    public string ModeText => Mode switch
    {
        ItemNameMode.LookAlike => "look-alike",
        ItemNameMode.Misspelling => "misspelling",
        _ => "mixed"
    };
}

/// <param name="Skipped">Hand-made entries that are left out for now, with the reason (no clean picture yet...).</param>
/// <param name="Warnings">What is wrong in the file: a name that matches no item, a misspelling that is a real name...</param>
internal sealed record ItemNameCandidateSet(
    IReadOnlyList<ItemNameSubject> Subjects,
    IReadOnlyList<string> Skipped,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Who can be the subject of "Name this item" and what the wrong answers are (plan section 3.5). Hand-made entries of
/// <see cref="ItemNameList"/> win; the rest is automatic: well-known items of the allowed types with a clean picture,
/// no colour variants, no short name that another item also has, and no look-alike that differs only by caliber.
/// Everything here follows from the catalog and the file alone, so <c>name-candidates</c> prints exactly what is asked.
/// </summary>
internal static partial class ItemNameCandidates
{
    private const int MinimumWordLength = 4;
    private const int ShortWeaponName = 4;

    /// <summary>
    /// A word that more catalog names have is no name of its own ("sound", "suppressor", "tactical", "Pack"), so it is
    /// never misspelled.
    /// </summary>
    private const int MaximumWordCount = 8;

    public static ItemNameCandidateSet Build(QuestionCatalog catalog, ItemNameList list, Func<QuizItem, bool> hasCleanPicture)
    {
        var context = new Context(catalog, list);
        var subjects = new List<ItemNameSubject>();
        var skipped = new List<string>();
        var warnings = new List<string>();
        var taken = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in list.Entries)
        {
            var subject = context.FromEntry(entry, hasCleanPicture, skipped, warnings);
            if (subject is null)
            {
                continue;
            }

            if (!taken.Add(subject.Item.VariantKey))
            {
                warnings.Add($"\"{entry.Item}\" is in the file twice (or with another colour); the first entry is used.");
                continue;
            }

            subjects.Add(subject);
        }

        foreach (var item in context.Allowed)
        {
            if (taken.Contains(item.VariantKey) || item.Tier != PopularityTier.Known || !hasCleanPicture(item)
                || !context.CanBeAutomatic(item))
            {
                continue;
            }

            if (context.Automatic(item) is { } subject)
            {
                taken.Add(item.VariantKey);
                subjects.Add(subject);
            }
        }

        return new ItemNameCandidateSet(subjects, skipped, warnings);
    }

    /// <summary>Weapons are named by their short name (what players say), everything else by its full name.</summary>
    public static bool IsWeapon(QuizItem item) => ItemTypes.Guns.Contains(item.Type, StringComparer.OrdinalIgnoreCase);

    /// <summary>The text printed on the inventory tile, or the wiki's short name.</summary>
    public static string? ShortNameOf(QuizItem item)
    {
        var shortName = !string.IsNullOrWhiteSpace(item.FeedShortName) ? item.FeedShortName : item.ShortName;
        return string.IsNullOrWhiteSpace(shortName) ? null : ItemNames.CollapseSpaces(shortName);
    }

    /// <summary>The answer for an item: a weapon's short name, otherwise the full name without a colour.</summary>
    public static string LabelOf(QuizItem item) =>
        IsWeapon(item) && ShortNameOf(item) is { } shortName ? shortName : item.VariantKey;

    /// <summary>For comparing names: lower case, without spaces and hyphens.</summary>
    public static string Normalize(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var character in name)
        {
            if (!char.IsWhiteSpace(character) && character is not ('-' or '‐' or '–'))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// The edit distance where swapping two neighbouring letters counts as one edit (optimal string alignment),
    /// ignoring case.
    /// </summary>
    public static int Distance(string first, string second)
    {
        var a = first.ToLowerInvariant();
        var b = second.ToLowerInvariant();
        var distances = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
        {
            distances[i, 0] = i;
        }

        for (var j = 0; j <= b.Length; j++)
        {
            distances[0, j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                distances[i, j] = Math.Min(
                    Math.Min(distances[i - 1, j] + 1, distances[i, j - 1] + 1),
                    distances[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    distances[i, j] = Math.Min(distances[i, j], distances[i - 2, j - 2] + 1);
                }
            }
        }

        return distances[a.Length, b.Length];
    }

    /// <summary>The short name without its calibers ("Vector 9x19" and "Vector .45ACP" are both "Vector").</summary>
    public static string WithoutCaliber(string shortName) =>
        Normalize(CaliberRegex().Replace(shortName, " "));

    /// <summary>
    /// Wrong spellings of one word of the name, by the rules of plan 3.5: swap two neighbouring inner letters, double or
    /// drop an inner letter, swap a vowel (a/e, i/y, o/u), or a confusable letter (O/Q, C/K, ph/f, x/ks). Each is 1-2
    /// edits from the name and is no real name. The most distinctive word (the one fewest catalog names have, then the
    /// longest) goes first; the next one fills up. The choice depends on the name only, so it never changes by itself.
    /// </summary>
    /// <param name="isRealName">True for any real name, short name or answer (compared with <see cref="Normalize"/>).</param>
    /// <param name="wordCount">How many catalog names have this word (lower case).</param>
    public static IReadOnlyList<string> Misspell(
        string label,
        int count,
        Func<string, bool> isRealName,
        Func<string, int> wordCount)
    {
        var words = WordRegex().Matches(label)
            .Where(match => match.Length >= MinimumWordLength
                && wordCount(match.Value.ToLowerInvariant()) <= MaximumWordCount
                && !InsideBrackets(label, match.Index))
            .OrderBy(match => wordCount(match.Value.ToLowerInvariant()))
            .ThenByDescending(match => match.Length)
            .ThenBy(match => match.Index)
            .ToArray();
        var random = new Random(StableSeed(label));
        var picked = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { Normalize(label) };
        foreach (var word in words)
        {
            var byRule = SpellingVariants(word.Value)
                .Select(variant => (variant.Rule, Text: label[..word.Index] + variant.Word + label[(word.Index + word.Length)..], variant.Word))
                .Where(variant => Distance(variant.Text, label) is >= 1 and <= 2
                    && !isRealName(variant.Text)
                    && !isRealName(variant.Word)
                    && !MakesARudeWord(word.Value, variant.Word))
                .GroupBy(variant => variant.Rule)
                .Select(group => group.Select(variant => variant.Text).Distinct(StringComparer.Ordinal).ToList())
                .ToList();
            QuestionAnswers.Shuffle(byRule, random);
            foreach (var rule in byRule)
            {
                QuestionAnswers.Shuffle(rule, random);
            }

            // One of each rule in turn, so the wrong answers are not all the same kind of mistake.
            for (var round = 0; picked.Count < count && byRule.Any(rule => rule.Count > round); round++)
            {
                foreach (var rule in byRule)
                {
                    if (picked.Count < count && round < rule.Count && seen.Add(Normalize(rule[round])))
                    {
                        picked.Add(rule[round]);
                    }
                }
            }

            if (picked.Count >= count)
            {
                break;
            }
        }

        return picked;
    }

    // Dropping or swapping a letter can make a rude word ("Shift" without its f).
    private static readonly string[] RudeParts =
        ["shit", "fuck", "cunt", "cock", "dick", "piss", "slut", "whore", "bitch", "nigg", "fag", "rape", "porn", "penis", "anus", "tits"];

    internal static bool MakesARudeWord(string word, string variant)
    {
        var before = word.ToLowerInvariant();
        var after = variant.ToLowerInvariant();
        return RudeParts.Any(part => after.Contains(part, StringComparison.Ordinal) && !before.Contains(part, StringComparison.Ordinal));
    }

    /// <summary>The words of at least <see cref="MinimumWordLength"/> letters, lower case.</summary>
    private static HashSet<string> Words(string text) =>
        WordRegex().Matches(text)
            .Where(match => match.Length >= MinimumWordLength)
            .Select(match => match.Value.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);

    private static bool InsideBrackets(string text, int index) =>
        text.LastIndexOf('(', index) > text.LastIndexOf(')', index);

    /// <summary>
    /// Every wrong spelling of one word, with the rule that made it. Only consonants are doubled ("Repelent" reads
    /// like a real mistake, "Repeelent" does not), and f never becomes ph.
    /// </summary>
    internal static IEnumerable<(string Rule, string Word)> SpellingVariants(string word)
    {
        var last = word.Length - 1;
        for (var index = 1; index + 1 < last; index++)
        {
            if (char.ToLowerInvariant(word[index]) != char.ToLowerInvariant(word[index + 1]))
            {
                yield return ("swap", word[..index] + word[index + 1] + word[index] + word[(index + 2)..]);
            }
        }

        for (var index = 1; index < last; index++)
        {
            if (char.IsLetter(word[index]) && VowelPartner(word[index]) is null
                && word[index - 1] != word[index] && word[index + 1] != word[index])
            {
                yield return ("double", word[..index] + word[index] + word[index..]);
            }

            yield return ("drop", word[..index] + word[(index + 1)..]);
        }

        for (var index = 1; index <= last; index++)
        {
            if (VowelPartner(word[index]) is { } partner)
            {
                yield return ("vowel", word[..index] + partner + word[(index + 1)..]);
            }
        }

        for (var index = 0; index <= last; index++)
        {
            var replacement = word[index] switch
            {
                'O' => "Q",
                'Q' => "O",
                'C' => "K",
                'K' => "C",
                'c' => "k",
                'k' => "c",
                'x' => "ks",
                'X' => "KS",
                _ => null
            };
            if (replacement is not null)
            {
                yield return ("confusable", word[..index] + replacement + word[(index + 1)..]);
            }

            if (index < last && string.Equals(word.Substring(index, 2), "ph", StringComparison.OrdinalIgnoreCase))
            {
                yield return ("confusable", word[..index] + (char.IsUpper(word[index]) ? "F" : "f") + word[(index + 2)..]);
            }

            if (index < last && string.Equals(word.Substring(index, 2), "ks", StringComparison.OrdinalIgnoreCase))
            {
                yield return ("confusable", word[..index] + (char.IsUpper(word[index]) ? "X" : "x") + word[(index + 2)..]);
            }
        }
    }

    private static char? VowelPartner(char letter)
    {
        var partner = char.ToLowerInvariant(letter) switch
        {
            'a' => 'e',
            'e' => 'a',
            'i' => 'y',
            'y' => 'i',
            'o' => 'u',
            'u' => 'o',
            _ => (char?)null
        };
        return partner is { } value && char.IsUpper(letter) ? char.ToUpperInvariant(value) : partner;
    }

    // FNV-1a: string.GetHashCode differs per run.
    private static int StableSeed(string value)
    {
        unchecked
        {
            var hash = 2166136261;
            foreach (var part in Encoding.UTF8.GetBytes(value))
            {
                hash = (hash ^ part) * 16777619;
            }

            return (int)hash;
        }
    }

    [GeneratedRegex(@"\p{L}+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    // 9x19, 7.62x39mm, .45ACP, .338, 12ga.
    [GeneratedRegex(@"\d+(\.\d+)?x\d+\w*|\.\d{2,3}\w*|\b\d+ga\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CaliberRegex();

    /// <summary>The catalog, indexed once for one build.</summary>
    private sealed class Context
    {
        private readonly QuestionCatalog _catalog;
        private readonly ItemNameList _list;
        private readonly HashSet<string> _realNames = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _wordCounts = new(StringComparer.Ordinal);
        private readonly ILookup<string, QuizItem> _byVariant;
        private readonly Dictionary<long, HashSet<string>> _labelWords;
        private readonly Dictionary<long, (string Short, string WithoutCaliber)> _shortKeys;

        public Context(QuestionCatalog catalog, ItemNameList list)
        {
            _catalog = catalog;
            _list = list;
            Allowed = catalog.Items.Where(list.IsAllowed).ToArray();
            _labelWords = Allowed.ToDictionary(item => item.PageId, item => Words(LabelOf(item)));
            _shortKeys = Allowed
                .Where(item => ShortNameOf(item) is not null)
                .ToDictionary(item => item.PageId, item => (Normalize(ShortNameOf(item)!), WithoutCaliber(ShortNameOf(item)!)));
            _byVariant = catalog.Items.ToLookup(item => item.VariantKey, StringComparer.Ordinal);
            foreach (var item in catalog.Items)
            {
                foreach (var name in new[] { item.Name, item.ShortName, item.FeedShortName, item.VariantKey })
                {
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        _realNames.Add(Normalize(name));
                    }
                }

                foreach (var word in WordRegex().Matches(item.Name).Select(match => match.Value.ToLowerInvariant()).Distinct())
                {
                    _wordCounts[word] = _wordCounts.GetValueOrDefault(word) + 1;
                }
            }
        }

        public IReadOnlyList<QuizItem> Allowed { get; }

        public bool IsRealName(string name) => _realNames.Contains(Normalize(name));

        private int WordCount(string word) => _wordCounts.GetValueOrDefault(word);

        public ItemNameSubject? FromEntry(
            ItemNameEntry entry,
            Func<QuizItem, bool> hasCleanPicture,
            List<string> skipped,
            List<string> warnings)
        {
            var matches = Find(entry.Picture ?? entry.Item, exactOnly: entry.Picture is not null);
            if (matches.Count == 0)
            {
                warnings.Add(entry.Picture is null
                    ? $"\"{entry.Item}\" matches no item."
                    : $"\"{entry.Item}\": the picture \"{entry.Picture}\" matches no item.");
                return null;
            }

            var item = matches
                .OrderByDescending(hasCleanPicture)
                .ThenByDescending(match => match.Tier)
                .ThenBy(match => match.PageId)
                .First();
            if (_list.IsExcluded(item, entry.Item))
            {
                skipped.Add($"\"{entry.Item}\": excluded by hand.");
                return null;
            }

            if (!_list.IsAllowed(item))
            {
                warnings.Add($"\"{entry.Item}\" is a {item.Type} or has a denied name: never asked.");
                return null;
            }

            if (!hasCleanPicture(item))
            {
                skipped.Add($"\"{entry.Item}\": no clean picture yet.");
                return null;
            }

            var wrong = new List<string>();
            foreach (var lookAlike in entry.LookAlikes)
            {
                if (IsRealName(lookAlike))
                {
                    wrong.Add(lookAlike);
                }
                else
                {
                    warnings.Add($"\"{entry.Item}\": the look-alike \"{lookAlike}\" matches no item; it is left out.");
                }
            }

            var lookAlikes = wrong.Count;
            foreach (var misspelling in entry.Misspellings)
            {
                if (IsRealName(misspelling))
                {
                    warnings.Add($"\"{entry.Item}\": the misspelling \"{misspelling}\" is a real name; it is left out.");
                }
                else
                {
                    wrong.Add(misspelling);
                }
            }

            if (wrong.Count < ItemNameList.WrongAnswers)
            {
                foreach (var fill in Misspell(entry.Item, ItemNameList.WrongAnswers, IsRealName, WordCount))
                {
                    if (wrong.Count < ItemNameList.WrongAnswers
                        && !wrong.Any(other => Normalize(other) == Normalize(fill)))
                    {
                        wrong.Add(fill);
                    }
                }
            }

            if (wrong.Count < ItemNameList.WrongAnswers)
            {
                warnings.Add($"\"{entry.Item}\": fewer than {ItemNameList.WrongAnswers} usable wrong answers; it is left out.");
                return null;
            }

            var mode = lookAlikes == 0 ? ItemNameMode.Misspelling
                : lookAlikes == ItemNameList.WrongAnswers ? ItemNameMode.LookAlike
                : ItemNameMode.Mixed;
            return new ItemNameSubject(item, entry.Item, mode, wrong, IsCurated: true);
        }

        /// <summary>
        /// Known items only, and none that a picture cannot tell apart from another: colour variants, a short name that
        /// another item of the same kind also has, a weapon that differs from another only by caliber.
        /// </summary>
        public bool CanBeAutomatic(QuizItem item)
        {
            var label = LabelOf(item);
            if (_list.IsExcluded(item, label) || _byVariant[item.VariantKey].Skip(1).Any())
            {
                return false;
            }

            if (ShortNameOf(item) is not { } shortName)
            {
                return IsWeapon(item) is false;
            }

            var weapon = IsWeapon(item);
            var shortKey = Normalize(shortName);
            var caliberKey = WithoutCaliber(shortName);
            foreach (var other in Allowed)
            {
                if (other.PageId == item.PageId || IsWeapon(other) != weapon || !_shortKeys.TryGetValue(other.PageId, out var keys))
                {
                    continue;
                }

                if (keys.Short == shortKey || (caliberKey.Length > 0 && keys.WithoutCaliber == caliberKey))
                {
                    return false;
                }
            }

            return true;
        }

        public ItemNameSubject? Automatic(QuizItem item)
        {
            var label = LabelOf(item);
            var wrong = LookAlikes(item, label);
            var lookAlikes = wrong.Count;
            if (IsWeapon(item) && label.Length <= ShortWeaponName && lookAlikes < ItemNameList.WrongAnswers)
            {
                return null;
            }

            foreach (var fill in Misspell(label, ItemNameList.WrongAnswers - lookAlikes, IsRealName, WordCount))
            {
                wrong.Add(fill);
            }

            if (wrong.Count < ItemNameList.WrongAnswers)
            {
                return null;
            }

            var mode = lookAlikes == 0 ? ItemNameMode.Misspelling
                : lookAlikes == ItemNameList.WrongAnswers ? ItemNameMode.LookAlike
                : ItemNameMode.Mixed;
            return new ItemNameSubject(item, label, mode, wrong, IsCurated: false);
        }

        /// <summary>
        /// The nearest short names (edit distance at most max(1, length / 3)) among the allowed items of the same kind
        /// (weapons with weapons, of any weapon type; the rest with the rest), nearest first, then the same type, then
        /// the better known. Never a colour variant of the item, and never the same answer twice.
        /// </summary>
        private List<string> LookAlikes(QuizItem item, string label)
        {
            if (ShortNameOf(item) is not { } shortName)
            {
                return [];
            }

            var limit = Math.Max(1, shortName.Length / 3);
            var weapon = IsWeapon(item);
            var caliberKey = WithoutCaliber(shortName);
            var words = Words(label);
            var seen = new HashSet<string>(StringComparer.Ordinal) { Normalize(label) };
            return Allowed
                .Where(other => IsWeapon(other) == weapon && other.VariantKey != item.VariantKey)
                // Short names like "TP" and "DP" are close by chance: the rest must also share a word of the full name.
                .Where(other => weapon || _labelWords[other.PageId].Overlaps(words))
                .Select(other => (Item: other, Short: ShortNameOf(other)))
                .Where(other => other.Short is not null && (caliberKey.Length == 0 || WithoutCaliber(other.Short) != caliberKey))
                .Select(other => (other.Item, Distance: Distance(shortName, other.Short!), Label: LabelOf(other.Item)))
                .Where(other => other.Distance <= limit)
                .OrderBy(other => other.Distance)
                .ThenByDescending(other => string.Equals(other.Item.Type, item.Type, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(other => other.Item.Tier)
                .ThenBy(other => other.Label, StringComparer.Ordinal)
                .Where(other => seen.Add(Normalize(other.Label)))
                .Select(other => other.Label)
                .Take(ItemNameList.WrongAnswers)
                .ToList();
        }

        /// <summary>The items a hand-made name means: the exact name, else the name without the colour, else the answer.</summary>
        private IReadOnlyList<QuizItem> Find(string name, bool exactOnly)
        {
            var key = Normalize(name);
            var exact = _catalog.Items.Where(item => Normalize(item.Name) == key).ToArray();
            if (exact.Length > 0 || exactOnly)
            {
                return exact;
            }

            var variants = _catalog.Items.Where(item => Normalize(item.VariantKey) == key).ToArray();
            return variants.Length > 0
                ? variants
                : _catalog.Items.Where(item => Normalize(LabelOf(item)) == key).ToArray();
        }
    }
}
