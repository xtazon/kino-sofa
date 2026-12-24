using System.Text.RegularExpressions;

namespace KinoSofa;

/// <summary>What the search and the voice commands need to know about the Lithuanian language.</summary>
public static partial class Lithuanian
{
    /// <summary>Small letters without the Lithuanian marks: "Žiūrėk" is "ziurek". So a letter that was heard or written a little wrong does not matter.</summary>
    public static string Plain(string text) => string.Create(text.Length, text, static (to, from) =>
    {
        for (var i = 0; i < from.Length; i++)
            to[i] = char.ToLowerInvariant(from[i]) switch
            {
                'ą' => 'a', 'č' => 'c', 'ę' or 'ė' => 'e', 'į' => 'i', 'š' => 's', 'ų' or 'ū' => 'u', 'ž' => 'z', var c => c
            };
    });

    /// <summary>The words of a text, in plain letters.</summary>
    public static List<string> Words(string text) => Word().Matches(Plain(text)).Select(m => m.Value).ToList();

    // Endings of nouns, adjectives and verbs in plain letters. The longest that fits is cut.
    private static readonly string[] Endings =
        ("iuosiuose uosiuose iuosius uosius iuosiuos iosiose iosioms osiose osioms iaisiais aisiais iesiems iesioms iausias iausia iausio iausiu " +
         "iuose iomis iemis amies ajame iajame uose iose omis emis imis umis yse ese iams iems ioms iais iuje iaus ajai ojoje ojo osios asias asis usis oji aja aja uju iuju ieji aji " +
         "ams ems ims oms ums ais iai iui ius ias ios iam yje oje eje uje ame iame ies iu ia io is as es us ys os ai ei ui am em im um en a e i y o u " +
         "davo dama damas iant ant int ent antis antys anti ancia iantis intis uoti oti eti yti auti ti").Split(' ').Distinct().OrderByDescending(e => e.Length).ToArray();

    /// <summary>Cuts the ending from a plain word, so that "banditas", "banditų" and "banditams" are the same.</summary>
    public static string Stem(string word)
    {
        foreach (var ending in Endings)
        {
            if (word.Length - ending.Length < 3 || !word.EndsWith(ending, StringComparison.Ordinal)) continue;
            word = word[..^ending.Length];
            break;
        }
        // "medis" and "medžio", "šokis" and "šokio"
        if (word.Length > 3 && word.EndsWith("dz")) word = word[..^1];
        return word.Length > 3 && word.EndsWith('i') ? word[..^1] : word;
    }

    /// <summary>
    /// How a name sounds, roughly. Foreign names are heard the Lithuanian way: "DiCaprio" as "di kaprijo", "Schindler" as "šindler".
    /// </summary>
    public static string SoundOf(string name)
    {
        var s = string.Concat(Words(name));
        foreach (var (from, to) in new[] { ("tion", "sin"), ("sch", "s"), ("sh", "s"), ("ch", "c"), ("th", "t"), ("ph", "f"), ("ck", "k"), ("ca", "ka"), ("co", "ko"), ("cu", "ku"), ("cr", "kr"), ("cl", "kl"),
            ("qu", "kv"), ("q", "k"), ("w", "v"), ("x", "ks"), ("ee", "i"), ("oo", "u"), ("ou", "u"), ("ea", "i"), ("ij", "i"), ("y", "i") }) s = s.Replace(from, to);
        return Doubled().Replace(s, "$1");
    }

    // ---------- Numbers ----------

    private static readonly (string Start, int Value)[] Cardinals =
    [
        ("vienuolik", 11), ("dvylik", 12), ("trylik", 13), ("keturiolik", 14), ("penkiolik", 15), ("sesiolik", 16), ("septyniolik", 17), ("astuoniolik", 18), ("devyniolik", 19),
        ("dvidesimt", 20), ("trisdesimt", 30), ("keturiasdesimt", 40), ("penkiasdesimt", 50), ("sesiasdesimt", 60), ("septyniasdesimt", 70), ("astuoniasdesimt", 80), ("devyniasdesimt", 90),
        ("simt", 100), ("vien", 1), ("dviej", 2), ("dviem", 2), ("trij", 3), ("trim", 3), ("ketur", 4), ("penk", 5), ("ses", 6), ("septyn", 7), ("astuon", 8), ("devyn", 9), ("desimt", 10)
    ];

    private static readonly (string Start, int Value)[] OrdinalStarts =
    [
        ("vienuolikt", 11), ("dvylikt", 12), ("trylikt", 13), ("keturiolikt", 14), ("penkiolikt", 15), ("sesiolikt", 16), ("septyniolikt", 17), ("astuoniolikt", 18), ("devyniolikt", 19),
        ("pirm", 1), ("antr", 2), ("trec", 3), ("ketvirt", 4), ("penkt", 5), ("sest", 6), ("septint", 7), ("astunt", 8), ("devint", 9)
    ];

    /// <summary>"penkias" is 5, "penktą" is 5 and a place in a row. Null for a word that is no number.</summary>
    public static (int Value, bool IsPlace)? Number(string word)
    {
        if (int.TryParse(word, out var digits)) return digits is >= 0 and < 10_000 ? (digits, false) : null;
        if (word is "nulis" or "nulio" or "nuli") return (0, false);
        if (word is "du" or "dvi") return (2, false);
        if (word is "trys" or "tris") return (3, false);
        if (word is "vienas" or "viena" or "vieno" or "vienos" or "vienai") return (1, false);
        foreach (var (start, value) in OrdinalStarts)
            if (word.StartsWith(start) && PlaceEnding().IsMatch(word[start.Length..])) return (value, true);
        foreach (var (start, value) in Cardinals)
        {
            if (value == 1 || !word.StartsWith(start)) continue;
            var end = word[start.Length..];
            // "dešimt" and "dešimties" are an amount, "dešimta" and "dešimtą" a place.
            if (value % 10 == 0 && value < 100) { if (end is "" or "ies" or "imis") return (value, false); if (PlaceEnding().IsMatch(end)) return (value, true); }
            else if (AmountEnding().IsMatch(end)) return (value, false);
        }
        return null;
    }

    /// <summary>The sum of the numbers in the words, and whether it is a place: "keturiasdešimt penktą" is 45, a place.</summary>
    public static (int Value, bool IsPlace)? Number(IEnumerable<string> words)
    {
        (int Value, bool IsPlace)? sum = null;
        foreach (var word in words)
            if (Number(word) is { } n) sum = ((sum?.Value ?? 0) + n.Value, n.IsPlace || sum?.IsPlace == true);
        return sum;
    }

    [GeneratedRegex(@"[\p{L}\d]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"(.)\1+")]
    private static partial Regex Doubled();

    [GeneratedRegex("^i?(as|a|o|os|ai|am|ame|oje|u|us|ieji|oji|aji|aja|asis|ojo|osios|uju|uosius|ojoje|ajame|ius|ia|ios|io|iai|iam|iame|iaji|iaja|iasis|iojo|iosios)$")]
    private static partial Regex PlaceEnding();

    [GeneratedRegex("^(i|ias|is|ios|iu|iem|iom|iems|ioms|iais|iomis|a|as|ai|os|u|o|ams|us)?$")]
    private static partial Regex AmountEnding();
}
