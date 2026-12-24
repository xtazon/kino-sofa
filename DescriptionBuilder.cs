using System.IO;
using System.Text.RegularExpressions;

namespace KinoSofa;

/// <summary>
/// The rules for the short movie description. THIS IS THE ONLY PLACE TO CHANGE THEM.
/// It runs every time the library is shown, so a new rule applies to all movies at once.
///
/// movie-descriptions.json holds descriptions written by hand, by IMDb number. They are used as they are.
/// PLACEHOLDER RULES for all other movies: the first good sentences of the story, at most 2 sentences and 260 characters.
/// </summary>
public static partial class DescriptionBuilder
{
    private const int MaxSentences = 2;
    private const int MaxCharacters = 260;

    private static readonly Texts.PerLanguage<Dictionary<string, string>> Written = new(() => Texts.ReadWords("movie-descriptions.json"));

    public static string Build(Movie movie)
    {
        if (Written.Value.TryGetValue(movie.ImdbId ?? "", out var written)) return written;
        if (Shorten(movie.SourceTexts.GetValueOrDefault(Texts.Language)) is { Length: > 0 } story) return story;
        // There is no story in this language: say what it is and who plays in it.
        var actors = movie.People.Where(p => movie.Director?.Contains(p.GetValueOrDefault("en", "")) != true).Take(4).Select(Texts.Pick).Where(n => n is not null).ToList();
        // Only genres in this language. Without any, the main category says what it is.
        var genres = string.Join(", ", movie.Genres.Select(g => g.GetValueOrDefault(Texts.Language)).Where(g => g is not null).Distinct());
        if (genres.Length == 0 && Categories.Of(movie).FirstOrDefault() is { } category) genres = Texts.Get("cat_" + category);
        return ((genres.Length > 0 ? char.ToUpper(genres[0]) + genres[1..].ToLowerInvariant() + ". " : "") + (actors.Count > 0 ? string.Format(Texts.Get("starring"), string.Join(", ", actors)) : "")).Trim();
    }

    private static string Shorten(string? source)
    {
        // Notes in brackets, such as actor names or "(angl. The Dude)", are left out.
        var text = Spaces().Replace(Brackets().Replace(source ?? "", ""), " ").Trim();
        if (text.Length == 0) return "";

        var result = "";
        // Sentences in another language, and those about the film instead of its story, are left out.
        var sentences = SentenceEnd().Split(text).Where(s => !Regex.IsMatch(s, Texts.IsEnglish ? @"\p{IsCyrillic}" : @"\p{IsCyrillic}|\b(the|and|of)\b")).ToList();
        var good = sentences.Where(s => s.Length > 30 && !AboutFilm().IsMatch(s)).ToList();
        if (good.Count == 0) good = sentences;
        if (good.Count == 0) return "";
        text = good[0];
        foreach (var sentence in good.Take(MaxSentences))
        {
            var next = result.Length == 0 ? sentence : result + " " + sentence;
            if (next.Length > MaxCharacters) break;
            result = next;
        }

        if (result.Length > 0) return result;

        // Even the first sentence is too long: cut it at a word.
        var cut = text.LastIndexOf(' ', Math.Min(MaxCharacters, text.Length - 1));
        return text[..(cut > 0 ? cut : Math.Min(MaxCharacters, text.Length))].TrimEnd(',', ';', ' ') + "…";
    }

    [GeneratedRegex(@"\s*\([^()]*\)")]
    private static partial Regex Brackets();

    [GeneratedRegex(@"^(Veiksmas|Įvykiai|Pasakojimas|Filmas|Siužetas|Juosta|Filmo pradžioje)\b|\b(filmas|filmo|filmą|filme|režisier\w*|režisav\w*|sukurt\w*|žiūrov\w*|premjer(a|os|ą)|Oskar\w*|serialas|film|movie|directed by|starring|produced by|released|premiered|box office|Academy Awards?|television series|miniseries)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AboutFilm();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // A sentence ends at . ! or ? before a capital letter, but not after "Dr.", "Mr." or an initial like "J."
    [GeneratedRegex(@"(?<=[.!?][""”’»)]?)(?<!\b(?:Dr|Mr|Mrs|Ms|St|Jr|Sr|Lt|Sgt|Capt|Col|Gen|Prof|vs|No|angl|vok|pranc|pvz|šv|m|d|a|mln|mlrd|kt|\p{Lu})\.)\s+(?=[""“‘«(]?[\p{Lu}\d])")]
    private static partial Regex SentenceEnd();
}
