using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace KinoSofa;

/// <summary>The words of the language that the app is in now.</summary>
public static class Language
{
    public static string Plain(string text) => Texts.IsEnglish ? English.Plain(text) : Lithuanian.Plain(text);
    public static List<string> Words(string text) => Texts.IsEnglish ? English.Words(text) : Lithuanian.Words(text);
    public static string Stem(string word) => Texts.IsEnglish ? English.Stem(word) : Lithuanian.Stem(word);
    /// <summary>The rules for foreign names fit both languages.</summary>
    public static string SoundOf(string name) => Lithuanian.SoundOf(English.Plain(name));
    public static (int Value, bool IsPlace)? Number(string word) => Texts.IsEnglish ? English.Number(word) : Lithuanian.Number(word);
    public static (int Value, bool IsPlace)? Number(IEnumerable<string> words) => Texts.IsEnglish ? English.Number(words) : Lithuanian.Number(words);
}

/// <summary>What the search and the voice commands need to know about the English language.</summary>
public static partial class English
{
    /// <summary>Small letters without accents and apostrophes: "Don't" is "dont".</summary>
    public static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (c is not ('\'' or '’' or '`') && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(char.ToLowerInvariant(c));
        return plain.ToString();
    }

    public static List<string> Words(string text) => Word().Matches(Plain(text)).Select(m => m.Value).ToList();

    /// <summary>Cuts the ending from a plain word, so that "robbers", "robbed" and "robbing" are close to "rob".</summary>
    public static string Stem(string word)
    {
        if (word.Length > 4 && word.EndsWith("ies")) return word[..^3] + "i";
        if (word.Length > 5 && word.EndsWith("ing")) word = word[..^3];
        else if (word.Length > 4 && word.EndsWith("ed")) word = word[..^2];
        else if (word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss") && !word.EndsWith("us")) word = word[..^1];
        if (word.Length > 3 && word.EndsWith('e')) word = word[..^1];
        if (word.Length > 3 && word[^1] == word[^2] && word[^1] is not ('l' or 's')) word = word[..^1];
        return word.Length > 3 && word.EndsWith('y') ? word[..^1] + "i" : word;
    }

    // ---------- Numbers ----------

    private static readonly Dictionary<string, (int Value, bool IsPlace)> Numbers = MakeNumbers();

    private static Dictionary<string, (int, bool)> MakeNumbers()
    {
        var all = new Dictionary<string, (int, bool)>();
        void Add(string words, bool place, int step, int from)
        {
            foreach (var word in words.Split(' ')) { all[word] = (from, place); from += step; }
        }
        Add("zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen", false, 1, 0);
        Add("twenty thirty forty fifty sixty seventy eighty ninety hundred", false, 10, 20);
        Add("first second third fourth fifth sixth seventh eighth ninth tenth eleventh twelfth thirteenth fourteenth fifteenth sixteenth seventeenth eighteenth nineteenth", true, 1, 1);
        Add("twentieth thirtieth fortieth fiftieth sixtieth seventieth eightieth ninetieth hundredth", true, 10, 20);
        return all;
    }

    /// <summary>"five" is 5, "fifth" is 5 and a place in a row. Null for a word that is no number.</summary>
    public static (int Value, bool IsPlace)? Number(string word) =>
        int.TryParse(word, out var digits) ? digits is >= 0 and < 10_000 ? (digits, false) : null
        : Numbers.TryGetValue(word, out var number) ? number
        : Digits().Match(word) is { Success: true } place ? (int.Parse(place.Groups[1].Value), true) : null;

    /// <summary>The sum of the numbers in the words: "forty five" is 45. "One hundred" is 100.</summary>
    public static (int Value, bool IsPlace)? Number(IEnumerable<string> words)
    {
        (int Value, bool IsPlace)? sum = null;
        foreach (var word in words)
            if (Number(word) is { } n) sum = word.StartsWith("hundred") && sum is { Value: > 0 and < 10 } times ? (times.Value * 100, n.IsPlace) : ((sum?.Value ?? 0) + n.Value, n.IsPlace || sum?.IsPlace == true);
        return sum;
    }

    /// <summary>"ten minutes", "half an hour", "an hour and a half", "minute forty". IsPlace: a place in the movie, not an amount.</summary>
    public static (int Seconds, bool IsPlace)? Seconds(List<string> words)
    {
        double total = 0, number = 0;
        var (found, place, half) = (false, false, false);
        var last = 0;
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            // "ten seconds" is a time, "the second" a place in a row.
            var unit = word is "hour" or "hours" ? 3600 : word is "minute" or "minutes" or "min" or "mins" ? 60
                : word is "seconds" or "sec" || word == "second" && (number > 0 || i > 0 && words[i - 1] is "a" or "one") ? 1 : 0;
            if (word == "half")
            {
                // "an hour and a half"
                if (last > 0 && number == 0) { total += last / 2.0; last = 0; }
                else half = true;
            }
            else if (unit > 0)
            {
                // "minute forty": the number comes after it.
                if (number == 0 && !half && unit == 60 && word == "minute" && i + 1 < words.Count && Number(words[i + 1]) is not null)
                {
                    total += Number(words.Skip(i + 1))!.Value.Value * 60;
                    return ((int)total, true);
                }
                total += half ? (number + 0.5) * unit : (number > 0 ? number : 1) * unit;
                (number, found, half, last) = (0, true, false, unit);
            }
            else if (Number(word) is { } n) (number, place) = (number + n.Value, place || n.IsPlace);
        }
        // "one hour twenty"
        if (last == 3600 && number > 0) total += number * 60;
        return found ? ((int)total, place) : null;
    }

    // ---------- Years ----------

    public static double YearScore(int year, List<string> words)
    {
        (string Word, int From)[] decades = [("fifties", 1950), ("sixties", 1960), ("seventies", 1970), ("eighties", 1980), ("nineties", 1990),
            ("50s", 1950), ("60s", 1960), ("70s", 1970), ("80s", 1980), ("90s", 1990), ("2000s", 2000), ("2010s", 2010)];
        foreach (var (word, from) in decades)
            if (words.Contains(word)) return year >= from && year < from + 10 ? 5 : 0;
        if (SpokenYear(words) is { } said) return year == said ? 6 : Math.Abs(year - said) <= 1 ? 3 : 0;
        // "an old movie", "a new film"
        var film = words.FindIndex(w => w is "movie" or "movies" or "film" or "films");
        if (film < 0) return 0;
        var near = words.Skip(Math.Max(0, film - 3)).Take(4).ToList();
        if (near.Any(w => w is "old" or "older" or "classic")) return year < 2000 ? 4 : year < 2008 ? 1.5 : 0;
        if (near.Any(w => w is "new" or "newer" or "newest" or "latest" or "recent" or "modern")) return year >= 2015 ? 4 : year >= 2010 ? 1.5 : 0;
        return 0;
    }

    /// <summary>"nineteen ninety eight" is 1998, "two thousand six" 2006, "twenty fifteen" 2015.</summary>
    private static int? SpokenYear(List<string> words)
    {
        foreach (var word in words)
            if (word.Length == 4 && int.TryParse(word, out var digits) && digits is >= 1900 and < 2100) return digits;
        var thousand = words.IndexOf("thousand");
        if (thousand > 0 && words[thousand - 1] == "two") return 2000 + Math.Clamp(Number(words.Skip(thousand + 1).Take(3))?.Value ?? 0, 0, 99);
        var start = words.FindIndex(w => w is "nineteen" or "twenty");
        if (start < 0 || Number(words.Skip(start + 1).TakeWhile(w => Number(w) is not null).Take(2)) is not { Value: >= 10 and < 100, IsPlace: false } rest) return null;
        return (words[start] == "nineteen" ? 1900 : 2000) + rest.Value;
    }

    [GeneratedRegex(@"[\p{L}\d]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"^(\d{1,3})(st|nd|rd|th)$")]
    private static partial Regex Digits();
}
