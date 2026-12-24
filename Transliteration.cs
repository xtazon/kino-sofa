namespace KinoSofa;

/// <summary>Russian film names in file names are often written in Latin letters, each time a little differently.</summary>
public static class Transliteration
{
    // Longer pieces first
    private static readonly (string Latin, string Cyrillic)[] Pieces =
    [
        ("shch", "щ"), ("sch", "щ"), ("zh", "ж"), ("kh", "х"), ("ts", "ц"), ("tc", "ц"), ("ch", "ч"), ("sh", "ш"), ("yo", "ё"),
        ("yu", "ю"), ("iu", "ю"), ("ju", "ю"), ("ya", "я"), ("ia", "я"), ("ja", "я"),
        ("a", "а"), ("b", "б"), ("c", "ц"), ("d", "д"), ("e", "е"), ("f", "ф"), ("g", "г"), ("h", "х"), ("i", "и"), ("j", "й"), ("k", "к"), ("l", "л"),
        ("m", "м"), ("n", "н"), ("o", "о"), ("p", "п"), ("q", "к"), ("r", "р"), ("s", "с"), ("t", "т"), ("u", "у"), ("v", "в"), ("w", "в"), ("x", "кс"), ("y", "ы"), ("z", "з")
    ];

    private static readonly Dictionary<char, string> Latin = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "g", ['д'] = "d", ['е'] = "e", ['ё'] = "e", ['ж'] = "zh", ['з'] = "z", ['и'] = "i", ['й'] = "y",
        ['к'] = "k", ['л'] = "l", ['м'] = "m", ['н'] = "n", ['о'] = "o", ['п'] = "p", ['р'] = "r", ['с'] = "s", ['т'] = "t", ['у'] = "u", ['ф'] = "f",
        ['х'] = "kh", ['ц'] = "ts", ['ч'] = "ch", ['ш'] = "sh", ['щ'] = "shch", ['ъ'] = "", ['ы'] = "y", ['ь'] = "", ['э'] = "e", ['ю'] = "yu", ['я'] = "ya"
    };

    public static string ToCyrillic(string text)
    {
        text = text.ToLowerInvariant();
        foreach (var (latin, cyrillic) in Pieces) text = text.Replace(latin, cyrillic);
        return text;
    }

    /// <summary>True when a name in Latin letters is this Russian name: "Igra v Imitatcyiu" and "игравимитацию".</summary>
    public static bool IsAlike(string latin, string russianName)
    {
        if (!russianName.Any(Latin.ContainsKey)) return false;
        var wanted = string.Concat(latin.ToLowerInvariant().Where(char.IsLetterOrDigit).Select(c => Latin.GetValueOrDefault(c, c.ToString())));
        var name = string.Concat(russianName.Select(c => Latin.GetValueOrDefault(c, c.ToString())));
        return MovieSearch.Likeness(wanted, name) >= 0.8;
    }
}
