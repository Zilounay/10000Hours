using System.Text.RegularExpressions;

namespace TenThousandHours.Questions;

/// <summary>One caliber of the table below. <see cref="Index"/> is its place in its family (the family is in order of bullet size).</summary>
internal sealed record Caliber(string Name, CaliberFamily Family, int Index, IReadOnlyList<string> Aliases)
{
    public override string ToString() => Name;

    /// <summary>The name and all aliases in the form <see cref="CaliberFamilies.Key"/> compares.</summary>
    public IReadOnlySet<string> AliasKeys { get; } =
        Aliases.Prepend(Name).Select(CaliberFamilies.Key).ToHashSet(StringComparer.Ordinal);

    /// <summary>Aliases that count when they are part of a longer word ("AK-308"): one word, with a digit, three characters or more.</summary>
    public IReadOnlyList<string> WordAliases { get; } = Aliases
        .Prepend(Name)
        .Where(alias => alias.Length >= 3 && !alias.Contains(' ') && alias.Any(char.IsDigit))
        .Select(alias => alias.ToLowerInvariant())
        .Distinct()
        .ToArray();
}

internal sealed record CaliberFamily(string Name, IReadOnlyList<Caliber> Calibers);

/// <summary>One part of a caliber text such as "5.56x45mm NATO, .300 Blackout". <see cref="Caliber"/> is null when it is not in the table.</summary>
internal sealed record CaliberToken(string Text, Caliber? Caliber);

/// <summary>What <see cref="CaliberFamilies.CheckName"/> found in a name.</summary>
/// <param name="Name">The name without the caliber and its aliases.</param>
/// <param name="HadAlias">The caliber (or an alias) was in the text.</param>
/// <param name="InsideWord">The caliber is part of a longer word, such as the "308" in "AK-308".</param>
internal sealed record CaliberNameCheck(string Name, bool HadAlias, bool InsideWord);

/// <summary>
/// The only place that knows the calibers. Each family is in order of bullet size; a wrong answer is one of the five
/// nearest calibers of the right answer's family (T28). A caliber that is not here is never asked or offered.
/// </summary>
internal static partial class CaliberFamilies
{
    public static IReadOnlyList<CaliberFamily> All { get; } =
    [
        Family("Pistol and SMG",
            ("4.6x30mm HK", ["4.6x30", "4.6x30mm"]),
            ("5.7x28mm FN", ["5.7x28", "5.7x28mm"]),
            ("7.62x25mm Tokarev", ["7.62x25", "7.62x25mm", "7.62x25 TT", "7.62mm Tokarev", "7.62 Tokarev"]),
            ("9x18mm Makarov", ["9x18", "9x18mm", "9x18PM", "9x18PMM", "9x18 PM", "9x18 PMM", "9mm Makarov", "9mm Mak"]),
            ("9x19mm Parabellum", ["9x19", "9x19mm", "9x19 Parabellum", "9mm", "9mm Parabellum", "9mm Luger", "9x19 Luger", "9x19mm Luger"]),
            ("9x21mm Gyurza", ["9x21", "9x21mm", "9x21 Gyurza"]),
            (".357 Magnum", [".357", ".357 Mag", "357 Magnum", "357"]),
            (".45 ACP", [".45", "45", ".45 Auto", ".45ACP", "45 ACP", "11.43x23mm"]),
            (".50 Action Express", [".50 AE", ".50AE", "50 AE", "12.7x33mm"])),
        Family("Assault rifle",
            ("5.45x39mm", ["5.45x39", "5.45", "5.45mm", "545"]),
            ("5.56x45mm NATO", ["5.56x45", "5.56x45mm", "5.56x45 NATO", "5.56 NATO", "5.56mm NATO", "5.56", "5.56mm", ".223", ".223 Remington", ".223 Rem"]),
            ("5.8x42mm", ["5.8x42", "5.8x42mm", "5.8", "DBP10"]),
            (".300 Blackout", [".300 BLK", ".300BLK", ".300 AAC Blackout", ".300 AAC", "300 Blackout", "300 BLK", ".300", "7.62x35mm"]),
            ("7.62x39mm", ["7.62x39", "7.62", "7.62mm"]),
            ("9x39mm", ["9x39", "9x39mm", "9x39 SP-5", "9x39 SP-6"]),
            (".366 TKM", [".366", "366 TKM", ".366TKM", "9.3x39mm"])),
        Family("Large rifle",
            ("6.8x51mm", ["6.8x51", "6.8x51mm", ".277 Fury", "277 Fury", "6.8mm"]),
            ("7.62x51mm NATO", ["7.62x51", "7.62x51mm", "7.62x51 NATO", "7.62 NATO", "7.62mm NATO", "7.62", "7.62mm", ".308", "308", ".308 Win", ".308 Winchester", "308 Winchester"]),
            (".308 Marlin Express", [".308 ME", "308 ME", ".308 MXLR", ".308 Marlin", "308 Marlin Express"]),
            ("7.62x54mmR", ["7.62x54R", "7.62x54", "7.62x54mm", "7.62x54 R", "7.62R", "7.62", "7.62mm"]),
            (".338 Lapua Magnum", [".338 LM", ".338 Lapua", ".338 Lap Mag", ".338 Lapua Mag", "338 Lapua Magnum", "338 LM", ".338"]),
            ("9.3x64mm", ["9.3x64", "9.3x64mm", "9.3x64mm Brenneke", "9.3x64 Brenneke"]),
            ("12.7x55mm", ["12.7x55", "12.7x55mm", "12.7x55 STs-130", "12.7x55mm STs-130", "STs-130"]),
            (".50 BMG", [".50BMG", "50 BMG", "12.7x99mm", "12.7x99mm NATO", "12.7x99"]),
            ("12.7x108mm", ["12.7x108", "12.7x108mm", "12.7mm"])),
        Family("Shotgun",
            ("20/70", ["20ga", "20 ga", "20 gauge", "20-gauge", "20/70mm"]),
            ("16/70", ["16ga", "16 ga", "16 gauge", "16-gauge", "16/70mm"]),
            ("12/70", ["12ga", "12 ga", "12 gauge", "12-gauge", "12/70mm"]),
            ("23x75mmR", ["23x75", "23x75mm", "23x75R", "23x75 R", "23mm"])),
        Family("Launcher",
            ("26x75mm", ["26x75", "26mm"]),
            ("30x29mm", ["30x29", "30mm"]),
            ("40x46mm", ["40x46", "40mm"]),
            ("40x53mm", ["40x53", "40mm"]),
            ("72.5mm", ["72.5", "72.5x"]))
    ];

    private static readonly Dictionary<string, Caliber> ByKey = BuildLookup();

    /// <summary>The number of wrong answers a question needs.</summary>
    public const int WrongAnswers = 3;

    /// <summary>The wrong answers are picked from this many nearest calibers.</summary>
    public const int NearestCount = 5;

    /// <summary>
    /// Compares calibers regardless of spelling: lower case, no spaces, hyphens or "mm" after a digit
    /// ("9x19mm" and "9x19 mm" and "9x19" are one; so are "7.62x54mmR" and "7.62x54R").
    /// </summary>
    public static string Key(string text) =>
        MillimetreRegex().Replace(
            text.ToLowerInvariant().Replace('×', 'x').Replace(" ", string.Empty).Replace("-", string.Empty).Replace("_", string.Empty),
            string.Empty);

    /// <summary>The parts of a caliber text, split at commas, in the order of the text.</summary>
    public static IReadOnlyList<CaliberToken> Parse(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => new CaliberToken(part, ByKey.GetValueOrDefault(Key(part))))
            .ToArray();

    /// <summary>
    /// The wrong answers' pool: the five calibers of the family nearest in the list to <paramref name="answer"/>
    /// (the larger one first when two are equally near), after taking out the calibers the item also accepts.
    /// Fewer than <see cref="WrongAnswers"/> left: null (nothing can be asked).
    /// </summary>
    public static IReadOnlyList<Caliber>? NearestCalibers(Caliber answer, IReadOnlyCollection<Caliber> alsoAccepted)
    {
        var nearest = answer.Family.Calibers
            .Where(caliber => caliber != answer && !alsoAccepted.Contains(caliber))
            .OrderBy(caliber => Math.Abs(caliber.Index - answer.Index))
            .ThenByDescending(caliber => caliber.Index)
            .Take(NearestCount)
            .ToArray();
        return nearest.Length < WrongAnswers ? null : nearest;
    }

    /// <summary>Takes the caliber and all its aliases out of a name and says whether it was there, and whether it sits inside a longer word.</summary>
    public static CaliberNameCheck CheckName(string text, Caliber caliber)
    {
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>();
        var hadAlias = false;
        for (var index = 0; index < tokens.Length;)
        {
            var length = 0;
            for (var candidate = Math.Min(3, tokens.Length - index); candidate >= 1 && length == 0; candidate--)
            {
                var part = string.Join(' ', tokens.Skip(index).Take(candidate)).Trim(PunctuationToTrim);
                if (caliber.AliasKeys.Contains(Key(part)))
                {
                    length = candidate;
                }
            }

            if (length == 0)
            {
                kept.Add(tokens[index]);
                index++;
            }
            else
            {
                hadAlias = true;
                index += length;
            }
        }

        var name = string.Join(' ', kept).Trim(' ', '-', ',', ':', ';', '/');
        // A name whose quotes or brackets were left open by the removal ("Saiga 545") would look broken: skip it too.
        var insideWord = kept.Any(token =>
                caliber.WordAliases.Any(alias => token.Contains(alias, StringComparison.OrdinalIgnoreCase)))
            || (hadAlias && (name.Count(c => c == '"') % 2 == 1 || name.Count(c => c == '(') != name.Count(c => c == ')')));
        return new CaliberNameCheck(name, hadAlias, insideWord);
    }

    private static readonly char[] PunctuationToTrim = ['(', ')', '"', '\'', ',', ';', ':', '[', ']'];

    private static CaliberFamily Family(string name, params (string Name, string[] Aliases)[] calibers)
    {
        var calibersOfFamily = new List<Caliber>();
        var family = new CaliberFamily(name, calibersOfFamily);
        foreach (var (caliberName, aliases) in calibers)
        {
            calibersOfFamily.Add(new Caliber(caliberName, family, calibersOfFamily.Count, aliases));
        }

        return family;
    }

    /// <summary>Every name and alias, except those two calibers share ("40mm", "7.62").</summary>
    private static Dictionary<string, Caliber> BuildLookup()
    {
        var all = All.SelectMany(family => family.Calibers).ToArray();
        var lookup = new Dictionary<string, Caliber>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        foreach (var caliber in all)
        {
            foreach (var key in caliber.AliasKeys)
            {
                if (lookup.TryGetValue(key, out var other) && other != caliber)
                {
                    ambiguous.Add(key);
                }
                else
                {
                    lookup[key] = caliber;
                }
            }
        }

        foreach (var key in ambiguous)
        {
            lookup.Remove(key);
        }

        foreach (var caliber in all)
        {
            lookup[Key(caliber.Name)] = caliber;
        }

        return lookup;
    }

    [GeneratedRegex(@"(?<=\d)mm", RegexOptions.CultureInvariant)]
    private static partial Regex MillimetreRegex();
}
