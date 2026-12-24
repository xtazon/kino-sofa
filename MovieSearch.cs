using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KinoSofa;

/// <summary>
/// Finds movies from a free phrase, such as "something funny about gangsters". It compares the phrase with everything
/// known about each movie: story, themes, categories, people, country, year and title. It always gives a few movies, best first.
/// The themes, and the words children and adults use for them, are in lt\search-words.json and en\search-words.json.
/// </summary>
public static partial class MovieSearch
{
    private const int Results = 4;
    private const int MostExamples = 14;

    /// <summary>A theme: the starts of the words people say, and how to see that a movie has this theme.</summary>
    private sealed record Theme(string Say, string? Categories, string? Tags, string? Story, string? Avoid, bool Best)
    {
        public string[] SayStarts { get; } = Split(Say);
        public string[] CategoryKeys { get; } = Split(Categories);
        public string[] StoryStarts { get; } = Split(Story);
        public string[] AvoidKeys { get; } = Split(Avoid);
        private static string[] Split(string? text) => text is null ? [] : Language.Plain(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>The words of a movie, prepared once.</summary>
    private sealed class Index(Movie movie)
    {
        public string Source { get; } = movie.SearchText;
        public string MadeFor { get; } = Texts.Language;
        public List<string> Categories { get; } = KinoSofa.Categories.Of(movie);
        public HashSet<string> Titles { get; } = Stems(string.Join(' ', movie.Titles.Values));
        public HashSet<string> People { get; } = Stems(string.Join(' ', movie.People.Select(p => Texts.Pick(p))));
        public List<string> KeywordWords { get; } = Words(string.Join(' ', movie.Keywords));
        public HashSet<string> Subjects { get; } = Stems(string.Join(' ', movie.Genres.Select(g => Texts.Pick(g)).Concat(movie.Keywords)));
        public HashSet<string> Countries { get; } = Stems(string.Join(' ', movie.Countries.Select(c => Texts.Pick(c.Names))));
        public List<string> CountryNames { get; } = movie.Countries.Select(c => Language.Plain(Texts.Pick(c.Names) ?? "")).ToList();
        public List<string> PeopleSounds { get; } = movie.People.SelectMany(p => (Texts.Pick(p) ?? "").Split(' ')).Select(Language.SoundOf).Where(p => p.Length > 3).Distinct().ToList();
        public List<string> TitleSounds { get; } = movie.Titles.Values.Select(Language.SoundOf).Where(s => s.Length > 3).Distinct().ToList();
        public List<string> StoryWords { get; } = Words(movie.SearchText);
        public HashSet<string> Story { get; } = Stems(movie.SearchText);
        /// <summary>Everyday words for this movie, written by hand: moods, themes, things that people remember.</summary>
        public List<string> Everyday { get; } = Words(EverydayWords.Value.GetValueOrDefault(movie.ImdbId ?? "", ""));
        public HashSet<string> EverydayStems { get; } = Stems(EverydayWords.Value.GetValueOrDefault(movie.ImdbId ?? "", ""));
    }

    private static readonly Texts.PerLanguage<Dictionary<string, string>> EverydayWords = new(() => Texts.ReadWords("movie-words.json"));

    private static readonly Texts.PerLanguage<Theme[]> Themes = new(() => JsonSerializer.Deserialize<Theme[]>(
        File.ReadAllText(Texts.FileOf("search-words.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!);

    private static readonly ConditionalWeakTable<Movie, Index> Indexes = [];

    // Words people say around the ones that matter
    private static readonly HashSet<string> LithuanianSkip =
    [
        .. Lithuanian.Words("ir o a į iš su be ant po prie už apie per nuo iki dėl pas pagal tarp ar bet kad kai kur kas ką ko kuo kam koks kokia kokį kokią kokie kokios kokius kokių kokio nors kažkas kažką kažkoks kažkokį kažkokią " +
            "aš mes jūs tu jis ji jie jos man mums tau jums mane mus tave jus jį ją jam jai juos jas jų jo mano mūsų tavo jūsų savo save " +
            "tas ta tai to tą tie tos šis ši šį šią šie šios šito šitą šitas toks tokia tokį tokią tokie tokios čia ten " +
            "noriu norim norime norėčiau norisi reikia duok duokit rask surask ieškok rodyk parodyk įjunk paleisk žiūrėti pažiūrėti pamatyti matyti prašau prašom " +
            "filmas filmo filmą filme filmai filmų filmus filmams kinas kiną kino pagrindinis pagrindinį vaidmuo vaidmenį vaidina vaidino vaidinantis " +
            "yra buvo būna būtų būti labai pats pati patį pačią daug mažai truputį šiek tiek tiesiog na dar jau vis visi visas visą viską tik tiktai galima gali gal šiandien dabar paskui " +
            "vienas viena vieno vieną žmogus žmogų žmonės žmones žmonių istorija istoriją pasakojimas siužetas siužetu metų metai metais gerai taip ne arba jei kuris kuri kurį kurią kurie kurios kuriame kurio the and of for with")
    ];

    private static readonly HashSet<string> EnglishSkip = [.. English.Words("the a an and or of in on at to from by for with without about under over into as is are was were be been it its this that these those there here " +
        "i me my we us our you your he him his she her they them their who whom whose what which when where how why some something someone any anything somebody " +
        "want wanna would like need give find search show play start watch see please lets let can could will do does did have has had get got go goes going makes make made " +
        "movie movies film films picture story stories main role plays played playing actor actress starring very really just only also too much many more most a bit little kind sort thing things " +
        "one ones people person man men year years time today now not no all every everything everyone himself herself themselves if")];

    private static HashSet<string> Skip => Texts.IsEnglish ? EnglishSkip : LithuanianSkip;

    // Everything here is compared in plain letters: see Language.Plain.
    private static readonly HashSet<string> LithuanianNegations = [.. "ne be isskyrus nenoriu nenorim nenorime nereikia jokiu jokio jokios".Split(' ')];
    private static readonly HashSet<string> LithuanianBetween = [.. "labai per apie tik pats tokio tokiu tokios visokiu jokiu jokio jokios daug filmo filmu".Split(' ')];
    private static readonly HashSet<string> EnglishNegations = [.. "not no without except dont isnt nothing never non".Split(' ')];
    private static readonly HashSet<string> EnglishBetween = [.. "a an the any too very about with want so much many film films movie movies".Split(' ')];
    private static HashSet<string> Negations => Texts.IsEnglish ? EnglishNegations : LithuanianNegations;
    private static HashSet<string> BetweenNegation => Texts.IsEnglish ? EnglishBetween : LithuanianBetween;

    /// <summary>What people say, and the starts of the country's name.</summary>
    private static readonly (string Say, string Country)[] LithuanianCountries =
    [
        ("amerik", "jungtines amerikos|jav"), ("holivud", "jungtines amerikos|jav"), ("brit", "jungtine karalyste"), ("angl", "jungtine karalyste"), ("prancuz", "prancuz"), ("vokie", "vokiet"),
        ("ital", "ital"), ("rusisk", "rusij"), ("rusij", "rusij"), ("rusu", "rusij"), ("soviet", "soviet|tsrs"), ("tarybin", "soviet|tsrs"), ("ispan", "ispan"), ("lietuv", "lietuv"), ("lenk", "lenk"),
        ("japon", "japon"), ("korej", "korej"), ("indij", "indij"), ("indisk", "indij"), ("kinij", "kinij"), ("kinisk", "kinij")
    ];

    private static readonly (string Say, string Country)[] EnglishCountries =
    [
        ("americ", "united states"), ("hollywood", "united states"), ("brit", "united kingdom"), ("english", "united kingdom"), ("england", "united kingdom"), ("french", "france"), ("france", "france"),
        ("german", "germany"), ("ital", "italy"), ("russia", "russia"), ("soviet", "soviet"), ("spanish", "spain"), ("spain", "spain"), ("lithuania", "lithuania"), ("polish", "poland"), ("poland", "poland"),
        ("japan", "japan"), ("korea", "south korea|korea"), ("india", "india"), ("chin", "china|people")
    ];

    private static (string Say, string Country)[] CountryWords => Texts.IsEnglish ? EnglishCountries : LithuanianCountries;

    /// <summary>The best movies for a phrase. There are always some, also when nothing fits well.</summary>
    public static List<Movie> Find(IReadOnlyCollection<Movie> movies, string spoken) => Rank(movies, spoken).Take(Results).Select(r => r.Movie).ToList();

    private static List<(Movie Movie, double Score)> Rank(IReadOnlyCollection<Movie> movies, string spoken)
    {
        var words = Words(spoken);
        var indexes = movies.ToDictionary(m => m, IndexOf);
        return movies.Select(m => (Movie: m, Score: Score(m, indexes[m], words, spoken, indexes.Values)))
            .OrderByDescending(r => r.Score).ThenByDescending(r => r.Movie.Rating ?? 0).ToList();
    }

    /// <summary>Movies with the same mood, themes, people and category.</summary>
    public static List<Movie> Similar(IReadOnlyCollection<Movie> movies, Movie to)
    {
        var all = movies.Select(IndexOf).ToList();
        var mine = IndexOf(to);
        // What only a few movies have in common says more than what many have.
        double Shared(Func<Index, HashSet<string>> words, Index other, double weight) =>
            words(mine).Where(words(other).Contains).Sum(w => weight * Math.Log((all.Count + 1.0) / all.Count(i => words(i).Contains(w))));
        return movies.Where(m => m != to).Select(m => (Movie: m, Index: IndexOf(m)))
            .Select(m => (m.Movie, Score: Shared(i => i.EverydayStems, m.Index, 2) + Shared(i => i.Subjects, m.Index, 1) + Shared(i => i.People, m.Index, 1.5)
                + (mine.Categories.FirstOrDefault() == m.Index.Categories.FirstOrDefault() ? 4 : 0) + mine.Categories.Intersect(m.Index.Categories).Count()))
            .OrderByDescending(m => m.Score).ThenByDescending(m => m.Movie.Rating ?? 0).Take(Results).Select(m => m.Movie).ToList();
    }

    /// <summary>Different things to say that find good movies in this library. They come from search-examples.txt, in that order.</summary>
    public static List<string> Examples(IReadOnlyCollection<Movie> movies)
    {
        var phrases = File.ReadAllLines(Texts.FileOf("search-examples.txt")).Where(l => l.Trim().Length > 0)
            .Select(l => (Text: l.Trim(), Best: Rank(movies, l).FirstOrDefault())).ToList();
        var good = phrases.Where(p => p.Best.Score >= 10).ToList();
        // First one phrase for each movie, then the others.
        var chosen = good.DistinctBy(p => p.Best.Movie).Concat(good).Concat(good.Count < 10 ? phrases : []).Select(p => p.Text).Distinct().Take(MostExamples).ToHashSet();
        return phrases.Select(p => p.Text).Where(chosen.Contains).ToList();
    }

    private static Index IndexOf(Movie movie)
    {
        if (Indexes.TryGetValue(movie, out var index) && index.Source == movie.SearchText && index.MadeFor == Texts.Language) return index;
        index = new Index(movie);
        Indexes.AddOrUpdate(movie, index);
        return index;
    }

    private static double Score(Movie movie, Index index, List<string> words, string spoken, ICollection<Index> all)
    {
        double score = 0;
        var used = new HashSet<Theme>();
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            var way = IsNegated(words, i) ? -1.5 : 1;

            foreach (var theme in Themes.Value)
                if (theme.SayStarts.Any(s => Starts(word, s)) && used.Add(theme))
                    score += way * ThemeScore(movie, index, theme);

            foreach (var (start, country) in CountryWords)
                if (word.StartsWith(start)) { if (index.CountryNames.Any(name => country.Split('|').Any(name.StartsWith))) score += way * 4; break; }

            // "nebaisus": the opposite is in the word itself.
            if (!Texts.IsEnglish && word.Length > 6 && word.StartsWith("ne") && way > 0 && !Themes.Value.Any(t => t.SayStarts.Any(s => Starts(word, s))))
                foreach (var theme in Themes.Value)
                    if (theme.SayStarts.Any(s => s.Length > 3 && Starts(word[2..], s)) && used.Add(theme)) score -= 1.5 * ThemeScore(movie, index, theme);

            if (Skip.Contains(word) || word.Length < 3) continue;
            var stem = Language.Stem(word);
            if (index.Titles.Contains(stem)) score += way * 5;
            else if (word.Length > 4 && index.Titles.Any(t => t.Length > 4 && Likeness(stem, t) >= 0.75)) score += way * 3;
            if (index.People.Contains(stem) || word.Length > 4 && IsPerson(word, index)) score += way * 6;
            if (index.EverydayStems.Contains(stem)) score += way * 4;
            else if (index.Subjects.Contains(stem)) score += way * 3;
            if (index.Countries.Contains(stem)) score += way * 4;
            // A word that only one movie's story has says more than a word that all of them have.
            if (index.Story.Contains(stem)) score += way * 1.2 * Math.Log((all.Count + 1) / (all.Count(a => a.Story.Contains(stem)) + 0.5));
        }

        // The whole title was said.
        var said = string.Concat(words);
        if (movie.Titles.Values.Select(t => string.Concat(Words(t))).Any(t => t.Length > 3 && (said.Contains(t) || Likeness(said, t) >= 0.8))
            || said.Length > 3 && index.TitleSounds.Any(t => Likeness(Language.SoundOf(spoken), t) >= 0.82)) score += 12;
        return score + YearScore(movie, words);
    }

    /// <summary>"su Stalone", "su Di Kapriju": the name as it sounds, with any ending.</summary>
    private static bool IsPerson(string word, Index index)
    {
        var sound = Language.SoundOf(word);
        var stem = Language.Stem(sound);
        return index.PeopleSounds.Any(p => Likeness(sound, p) >= 0.8 || stem.Length > 4 && p.StartsWith(stem) && p.Length <= sound.Length + 1);
    }

    private static double ThemeScore(Movie movie, Index index, Theme theme)
    {
        double score = 0;
        var place = index.Categories.FindIndex(c => theme.CategoryKeys.Contains(c));
        // The main category counts more than a side one.
        if (place >= 0) score = place == 0 ? 5 : 3.5;
        if (theme.Tags is { } tags) score = Math.Max(score, Math.Min(5, 3 + 0.5 * movie.Tags.Count(t => Regex.IsMatch(t, tags, RegexOptions.IgnoreCase)) is var s and > 3 ? s : 0));
        if (theme.StoryStarts.Length > 0)
        {
            // Long stories have more of every word, so count how often it comes up in a thousand words.
            var hits = index.StoryWords.Count(w => theme.StoryStarts.Any(s => Starts(w, s)));
            score += Math.Min(5, 1.1 * Math.Log(1 + hits) + 1.1 * Math.Log(1 + 1000.0 * hits / Math.Max(300, index.StoryWords.Count)) * 0.6);
        }
        if (index.Everyday.Any(w => theme.SayStarts.Any(s => Starts(w, s)))) score += 5;
        else if (index.KeywordWords.Any(w => theme.SayStarts.Any(s => Starts(w, s)))) score += 4;
        else if (index.Categories.Count > 0 && theme.AvoidKeys.Contains(index.Categories[0])) score -= 4;
        else if (index.Categories.Any(theme.AvoidKeys.Contains)) score -= 2;
        if (theme.Best) score += Math.Max(0, (movie.Rating ?? 6) - 6);
        return score;
    }

    /// <summary>Short beginnings such as "mum" must be nearly the whole word. Longer ones may go on in any way.</summary>
    private static bool Starts(string word, string start) =>
        word.StartsWith(start, StringComparison.Ordinal) && (start.Length > 3 || word.Length <= start.Length + 2);

    private static bool IsNegated(List<string> words, int at)
    {
        for (var i = at - 1; i >= 0 && i >= at - 3; i--)
        {
            if (Negations.Contains(words[i])) return true;
            if (!BetweenNegation.Contains(words[i])) return false;
        }
        return false;
    }

    // ---------- Years ----------

    private static double YearScore(Movie movie, List<string> words)
    {
        if (movie.Year is not { } year) return 0;
        if (Texts.IsEnglish) return English.YearScore(year, words);
        // "dešimtojo dešimtmečio" are the nineties, "devyniasdešimtųjų" as well.
        if (words.Any(w => w.StartsWith("desimtmet")))
        {
            var from = words.Any(w => w.StartsWith("sestoj") || w.StartsWith("sestas")) ? 1950 : words.Any(w => w.StartsWith("septintoj") || w.StartsWith("septintas")) ? 1960
                : words.Any(w => w.StartsWith("astuntoj") || w.StartsWith("astuntas")) ? 1970 : words.Any(w => w.StartsWith("devintoj") || w.StartsWith("devintas")) ? 1980
                : words.Any(w => w.StartsWith("desimtoj") || w.StartsWith("desimtas")) ? 1990 : 0;
            if (from > 0) return year >= from && year < from + 10 ? 5 : 0;
        }
        (string Start, int From)[] decades = [("sesiasdesimtuj", 1960), ("septyniasdesimtuj", 1970), ("astuoniasdesimtuj", 1980), ("devyniasdesimtuj", 1990), ("nulini", 2000), ("dutukstantuj", 2000)];
        foreach (var (start, from) in decades)
            if (words.Any(w => w.StartsWith(start))) return year >= from && year < from + 10 ? 5 : 0;
        if (SpokenYear(words) is { } said) return year == said ? 6 : Math.Abs(year - said) <= 1 ? 3 : 0;
        // "senas filmas", "naujas kinas"
        var film = words.FindIndex(w => w.StartsWith("film") || w is "kinas" or "kina" or "kino");
        if (film < 0) return 0;
        var near = words.Skip(Math.Max(0, film - 2)).Take(4).ToList();
        if (near.Any(w => w.StartsWith("sen") && !w.StartsWith("senel") && !w.StartsWith("senuk"))) return year < 2000 ? 4 : year < 2008 ? 1.5 : 0;
        if (near.Any(w => w.StartsWith("nauj") || w.StartsWith("sviez") || w.StartsWith("siuolaik"))) return year >= 2015 ? 4 : year >= 2010 ? 1.5 : 0;
        return 0;
    }

    /// <summary>"du tūkstančiai antrų metų" is 2002, "devyniasdešimt aštuntų metų" is 1998.</summary>
    private static int? SpokenYear(List<string> words)
    {
        foreach (var word in words)
            if (word.Length == 4 && int.TryParse(word, out var digits) && digits is >= 1900 and < 2100) return digits;
        var aboutYear = words.Any(w => w is "metu" or "metai" or "metais");
        var thousand = words.FindIndex(w => w.StartsWith("tukstan"));
        if (!aboutYear && thousand < 0) return null;
        var last = words.Skip(thousand + 1).Where(w => w != "devyni" && !w.StartsWith("simt")).ToList();
        var rest = Lithuanian.Number(last);
        // "devyni šimtai devyni" is so rare that a nine there may get lost.
        var old = words.Any(w => w.StartsWith("simt"));
        if (thousand >= 0) return (old ? 1900 : 2000) + Math.Clamp(rest?.Value ?? 0, 0, 99);
        // "dvidešimtų metų" is 2020. An amount, such as "prieš penkis metus", is no year.
        return rest is { IsPlace: true, Value: < 100 } year ? (year.Value <= 30 ? 2000 : 1900) + year.Value : null;
    }

    // ---------- Words ----------

    private static List<string> Words(string text) => Language.Words(text);

    private static HashSet<string> Stems(string text) => Words(text).Where(w => w.Length > 2 && !Skip.Contains(w)).Select(Language.Stem).ToHashSet();

    /// <summary>1 for the same text, 0 for a completely different one.</summary>
    public static double Likeness(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var row = new int[b.Length + 1];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                row[j] = Math.Min(Math.Min(row[j - 1], previous[j]) + 1, previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            previous = row;
        }
        return 1 - (double)previous[^1] / Math.Max(1, Math.Max(a.Length, b.Length));
    }

}
