using System.Text.RegularExpressions;

namespace KinoSofa;

/// <param name="Name">What to do. "search" and "unknown" keep the words in Text.</param>
/// <param name="Value">A number: percent of volume, seconds, an episode or a place in the list.</param>
public sealed record VoiceCommand(string Name, int Value = 0, string? Text = null);

/// <summary>
/// Understands what was said into the remote: a command for the player, a title, a category, or something to search for.
/// All comparing is done in plain letters, without accents. The phrases are in VoicePhrases.cs.
/// </summary>
public static partial class VoiceCommands
{
    /// <summary>What can be said in one language.</summary>
    /// <param name="Fillers">Words that say nothing.</param>
    /// <param name="Phrases">The whole phrase must be one of these, so that "animation about a dog" stays a search.</param>
    private sealed record Speech(HashSet<string> Fillers, (string Name, string Phrases)[] Phrases, (string Name, string Phrases)[] Categories,
        Regex LeadingVerb, Regex TrailingFilm, Regex Loudness, Regex Choice, Regex Episode)
    {
        private Dictionary<string, string>? _phrases, _categories;
        public Dictionary<string, string> PhraseTable => _phrases ??= Table(Fillers, Phrases);
        public Dictionary<string, string> CategoryTable => _categories ??= Table(Fillers, Categories);
    }

    private static Speech Now => Texts.IsEnglish ? EnglishSpeech : LithuanianSpeech;

    private static List<string> Clean(string said, HashSet<string> fillers) => Language.Words(said).Where(w => !fillers.Contains(w)).ToList();

    private static Dictionary<string, string> Table(HashSet<string> fillers, (string Name, string Phrases)[] rows)
    {
        var table = new Dictionary<string, string>();
        // Without the Lithuanian marks some forms become the same. The first one stays.
        foreach (var (name, phrases) in rows)
            foreach (var phrase in phrases.Split('|')) table.TryAdd(string.Join(' ', Clean(phrase, fillers)), name);
        return table;
    }

    /// <param name="playing">A movie is on the screen, not the trailer or the library.</param>
    /// <param name="movies">Movies and series, for their titles and categories.</param>
    public static VoiceCommand Understand(string said, bool playing, IReadOnlyCollection<Movie> movies)
    {
        var speech = Now;
        var words = Clean(said, speech.Fillers);
        var text = string.Join(' ', words);
        if (text.Length == 0) return new("unknown", Text: said);

        if (speech.PhraseTable.TryGetValue(text, out var name)) return name switch
        {
            // In a movie these words are about the time, elsewhere about the pages.
            "back" when playing && text is "atgal" or "back" => new("jump", -30),
            "forward" => playing ? new("jump", 30) : new("next"),
            "rewind" => playing ? new("jump", -30) : new("back"),
            _ => new(name)
        };
        if (WithTime(text, words) is { } timed) return timed;
        if (WithNumber(text, words) is { } number) return number;

        // "rodyk komedijas", "įjunk Kazino"
        var rest = speech.LeadingVerb.Replace(text, "");
        var knownCategory = false;
        if (rest.Length > 0)
        {
            if (speech.PhraseTable.TryGetValue(rest, out name) && name is "movies" or "home" or "nextMovie" or "nextEpisode" or "random" or "best" or "unfinished" or "similar" or "previous") return new(name);
            if (ByTitle(rest, movies) is { } movie) return new("open", Text: movie.Id);
            var asCategory = speech.TrailingFilm.Replace(rest, "");
            knownCategory = speech.CategoryTable.TryGetValue(rest, out var key) || speech.CategoryTable.TryGetValue(asCategory, out key);
            if (knownCategory && movies.Any(m => Categories.Of(m).FirstOrDefault() == key)) return new("category", Text: key);
        }
        // A movie is not left because of a word that was heard wrong: a search during a movie must sound like one.
        return playing && !knownCategory && rest == text && words.Count < 3 ? new("unknown", Text: said) : new("search", Text: said);
    }

    private static Movie? ByTitle(string text, IReadOnlyCollection<Movie> movies)
    {
        var said = text.Replace(" ", "");
        if (said.Length < 4) return null;
        var sound = Language.SoundOf(text);
        // "įjunk Kazino" and "įjunk filmą Karalienę": the last letters can be different.
        var stem = Language.Stem(said);
        return movies.Select(m => (Movie: m, Like: m.Titles.Values.Max(title =>
            {
                var name = string.Concat(Language.Words(title));
                return Math.Max(Math.Max(MovieSearch.Likeness(said, name), stem.Length > 3 && stem == Language.Stem(name) ? 0.95 : 0), MovieSearch.Likeness(sound, Language.SoundOf(title)) - 0.02);
            })))
            .Where(m => m.Like >= 0.82).OrderByDescending(m => m.Like).Select(m => m.Movie).FirstOrDefault();
    }

    private static VoiceCommand? WithNumber(string text, List<string> words)
    {
        if (Now.Loudness.IsMatch(text) && Language.Number(words) is { } percent) return new("volume", Math.Clamp(percent.Value, 0, 100));
        if (Now.Episode.IsMatch(text) && words.Count <= 4 && Language.Number(words) is { Value: > 0 } episode) return new("episode", episode.Value);
        if (Now.Choice.IsMatch(text) && words.Select(Language.Number).FirstOrDefault(n => n is { IsPlace: true }) is { Value: >= 1 and <= 4 } place) return new("choose", place.Value);
        return null;
    }

    /// <summary>"penkias minutes pirmyn", "eik į keturiasdešimtą minutę", "išjunk po pusantros valandos"</summary>
    private static VoiceCommand? WithTime(string text, List<string> words)
    {
        if (Texts.IsEnglish) return WithEnglishTime(text, words);
        if (Seconds(words) is not { } time) return null;
        if (Regex.IsMatch(text, @"\b(isjun|issijun|uzdary|uzsidary|sustok|uzmik|laikma)") && Regex.IsMatch(text, @"\b(po|uz|laikma\w*)\b")) return new("sleep", Math.Max(1, time.Seconds / 60));
        if (Regex.IsMatch(text, @"\b(atgal|atsuk)")) return new("jump", -time.Seconds);
        // "į priekį" is a direction, "į dešimtą minutę" a place.
        if (time.IsPlace && !Regex.IsMatch(text, @"\bi prieki\b|\bpirmyn\b") || Regex.IsMatch(text, @"\bnuo\b")) return new("goto", time.Seconds);
        if (Regex.IsMatch(text, @"\bi prieki\b|\bpirmyn\b|\bpersuk|\bprasuk|\bpraleisk")) return new("jump", time.Seconds);
        return null;
    }

    /// <summary>"five minutes forward", "go to minute forty", "turn off in half an hour"</summary>
    private static VoiceCommand? WithEnglishTime(string text, List<string> words)
    {
        if (English.Seconds(words) is not { } time) return null;
        if (Regex.IsMatch(text, @"\b(turn|switch|shut|close|stop|sleep|quit|timer)\b") && Regex.IsMatch(text, @"\b(in|after|for|timer)\b")) return new("sleep", Math.Max(1, time.Seconds / 60));
        if (Regex.IsMatch(text, @"\b(back|backward|backwards|rewind)\b")) return new("jump", -time.Seconds);
        if (Regex.IsMatch(text, @"\b(forward|forwards|ahead)\b")) return new("jump", time.Seconds);
        if (time.IsPlace || Regex.IsMatch(text, @"\b((go|jump|skip|move) to|start at|play from|^from)\b")) return new("goto", time.Seconds);
        return Regex.IsMatch(text, @"\b(skip|jump)\b") ? new("jump", time.Seconds) : null;
    }

    /// <summary>"valandą dvidešimt", "pusvalandį", "dvi minutes". IsPlace: "keturiasdešimta minutė" is a place in the movie, not an amount.</summary>
    private static (int Seconds, bool IsPlace)? Seconds(List<string> words)
    {
        double total = 0, number = 0;
        bool found = false, place = false, afterHour = false, half = false;
        foreach (var word in words)
        {
            var unit = word.StartsWith("valand") ? 3600 : word.StartsWith("minut") || word.StartsWith("minuc") || word == "min" ? 60 : word.StartsWith("sekund") ? 1 : 0;
            if (word.StartsWith("pusvaland")) (total, found) = (total + 1800, true);
            else if (word.StartsWith("pusminu")) (total, found) = (total + 30, true);
            else if (word.StartsWith("pusantr")) number = 1.5;
            else if (word is "puse" or "puses") half = true;
            else if (unit > 0)
            {
                total += half ? (number + 0.5) * unit : (number > 0 ? number : 1) * unit;
                (number, found, afterHour, half) = (0, true, unit == 3600, false);
            }
            else if (Lithuanian.Number(word) is { } n) (number, place) = (number + n.Value, place || n.IsPlace);
        }
        // "valandą dvidešimt"
        if (afterHour && number > 0) total += number * 60;
        return found ? ((int)total, place) : null;
    }
}
