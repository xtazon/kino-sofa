using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KinoSofa;

/// <summary>
/// Finds movie details. Only the movie title is sent out, never the file.
///   Wikidata   country, budget, genre, director, IMDb number, YouTube trailer
///   Wikipedia  story text and poster
///   IMDb       rating (their free file for personal, non-commercial use)
///   TMDB       YouTube trailer and a sharp poster, only when there is a tmdb-key.txt
///   KinoCheck  YouTube trailers that Wikidata does not have
///   YouTube    checks that a trailer can be played in the app
/// </summary>
public sealed partial class MetadataService
{
    private const string Languages = "en|mul|lt|ru|pl|de|fr|es|it|uk";

    private static readonly HashSet<string> FilmTypes =
    [
        "Q11424", "Q24862", "Q202866", "Q29168811", "Q506240", "Q93204", "Q24856", "Q24869", "Q20650540",
        "Q226730", "Q18011172", "Q52207399", "Q1261214", "Q130232", "Q157443", "Q188473", "Q200092",
        "Q471839", "Q319221", "Q2484376", "Q645928", "Q17013749", "Q31235"
    ];

    /// <summary>Only these sites are asked, and only over an encrypted connection.</summary>
    private static readonly string[] Sites = ["wikidata.org", "wikipedia.org", "wikimedia.org", "kinocheck.com", "youtube.com", "imdbws.com", "themoviedb.org", "tmdb.org"];

    private static readonly HashSet<string> SeriesTypes =
        ["Q5398426", "Q1259759", "Q581714", "Q117467246", "Q63952888", "Q1366112", "Q526877", "Q21188110", "Q21232614", "Q7725310"];

    private readonly HttpClient _http = new(new KnownSitesOnly()) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 20_000_000 };
    private readonly Dictionary<string, JsonElement> _labels = [];

    /// <summary>
    /// Optional free key from themoviedb.org, in the file tmdb-key.txt next to the app or in its data folder.
    /// With it almost every movie gets its trailer and a sharper poster.
    /// </summary>
    private static readonly string? TmdbKey = new[] { AppContext.BaseDirectory, App.DataDir }
        .Select(folder => Path.Combine(folder, "tmdb-key.txt")).Where(File.Exists)
        .Select(file => File.ReadAllText(file).Trim()).FirstOrDefault(key => key.Length > 0);

    public static string PicturesDir { get; } = Path.Combine(App.DataDir, "pictures");

    public MetadataService()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("LocalMoviePlayer/1.0 (personal desktop app)");
        Directory.CreateDirectory(PicturesDir);
    }

    /// <summary>An address can come out of internet data, so every request is checked here, also after a redirect.</summary>
    private sealed class KnownSitesOnly() : DelegatingHandler(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            for (var step = 0; ; step++)
            {
                if (!IsKnown(request.RequestUri)) throw new HttpRequestException("Not a known site: " + request.RequestUri?.Host);
                var response = await base.SendAsync(request, cancel);
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } target) return response;
                response.Dispose();
                if (step == 5) throw new HttpRequestException("Too many redirects");
                var next = new HttpRequestMessage(HttpMethod.Get, new Uri(request.RequestUri!, target));
                next.Headers.UserAgent.ParseAdd(request.Headers.UserAgent.ToString());
                request = next;
            }
        }

        private static bool IsKnown(Uri? uri) => uri is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true }
            && Sites.Any(site => uri.Host.Equals(site, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + site, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Names of files whose film is known only by its original name.</summary>
    private static readonly Lazy<Dictionary<string, string>> OriginalNames = new(() => new(JsonSerializer.Deserialize<Dictionary<string, string>>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "movie-names.json")))!, StringComparer.OrdinalIgnoreCase));

    public async Task LookUpAsync(Movie movie)
    {
        FileNameParser.Result name;
        FileNameParser.Result? folder;
        if (movie.IsSeries)
        {
            var episode = FileNameParser.ParseEpisode(movie.Episodes[0].Path)!;
            name = new(episode.Title, episode.Year, episode.ImdbId);
            folder = episode.FolderTitle is { } other ? new(other, episode.Year, null) : null;
        }
        else
        {
            name = FileNameParser.Parse(movie.Path);
            folder = FileNameParser.ParseFolder(movie.Path);
        }
        var minutes = movie.DurationMs / 60000.0;
        var found = await FindAsync(OriginalNames.Value.GetValueOrDefault(name.Title, name.Title), name.Year, name.ImdbId, minutes, movie.IsSeries);
        if (found is null && folder is not null && folder.Title != name.Title)
            found = await FindAsync(folder.Title, folder.Year ?? name.Year, folder.ImdbId, minutes, movie.IsSeries);
        if (found is not { } film)
        {
            Clear(movie, name);
            movie.Status = LookupStatus.NotFound;
            return;
        }

        var countryIds = ItemIds(film, "P495").ToList();
        var genreIds = ItemIds(film, "P136").Take(12).ToList();
        var typeIds = ItemIds(film, "P31").ToList();
        var directorIds = ItemIds(film, "P57").Take(2).ToList();
        var actorIds = ItemIds(film, "P161").Take(12).ToList();
        // Themes, places, time and characters
        var keywordIds = new[] { "P921", "P840", "P2408", "P674" }.SelectMany(p => ItemIds(film, p).Take(10)).ToList();
        var budget = PickBudget(film);
        await LoadLabelsAsync([.. countryIds, .. genreIds, .. typeIds, .. directorIds, .. actorIds, .. keywordIds.Take(15), .. budget is { } b ? new[] { b.Unit } : []]);

        var countries = new List<Country>();
        foreach (var id in countryIds)
        {
            countries.Add(new Country { Names = LabelsOf(id), Flag = await FlagAsync(id) });
        }

        var texts = new Dictionary<string, string>();
        string? posterUrl = null;
        var searchText = "";
        (decimal, string)? wikiBudget = null;
        if (WikiTitle(film, "lt") is { } lithuanianTitle)
        {
            var page = await WikipediaAsync("lt", lithuanianTitle);
            if (!string.IsNullOrEmpty(page.Text)) texts["lt"] = page.Text;
            (posterUrl, searchText) = (page.Poster, page.Everything);
        }
        // Few movies have a Lithuanian page, and it is short. The English one also helps the Lithuanian search.
        if (WikiTitle(film) is { } englishTitle)
        {
            var page = await WikipediaAsync("en", englishTitle);
            if (!string.IsNullOrEmpty(page.Text)) texts["en"] = page.Text;
            posterUrl ??= page.Poster;
            wikiBudget = page.Budget;
            searchText = (searchText + "\n" + page.Everything).Trim();
        }

        Clear(movie, name);
        movie.Titles = Labels(film);
        movie.Titles.TryAdd("en", name.Title);
        if (new[] { name.Title, movie.IsSeries ? folder?.Title : null }.FirstOrDefault(t => t is not null && Regex.IsMatch(t, "[ąčęėįšųūž]", RegexOptions.IgnoreCase)) is { } lithuanian) movie.Titles.TryAdd("lt", lithuanian);
        movie.Year = Years(film).Cast<int?>().Min() ?? name.Year;
        movie.ImdbId = Strings(film, "P345").FirstOrDefault(s => ImdbNumber().IsMatch(s));
        movie.Countries = countries;
        movie.Genres = genreIds.Select(LabelsOf)
            .Select(names => names.ToDictionary(n => n.Key, n => CleanGenre(n.Value)))
            .Where(names => names.GetValueOrDefault("en", "").Length > 0)
            .Select(WithLithuanianGenre)
            .DistinctBy(names => names["en"], StringComparer.OrdinalIgnoreCase).Take(3).ToList();
        movie.Tags = genreIds.Concat(typeIds).Select(LabelOf).Where(t => t.Length > 0).Distinct().ToList();
        movie.Director = directorIds.Count == 0 ? null : string.Join(", ", directorIds.Select(LabelOf));
        movie.People = directorIds.Concat(actorIds).Distinct().Select(LabelsOf).ToList();
        if (budget is { } cost)
        {
            movie.Budget = cost.Amount;
            movie.BudgetCurrency = cost.Unit switch
            {
                "Q4917" => "USD",
                "Q4916" => "EUR",
                "Q25224" => "GBP",
                _ => LabelOf(cost.Unit)
            };
        }
        else if (wikiBudget is { } found2) (movie.Budget, movie.BudgetCurrency) = found2;
        movie.SearchText = searchText;
        movie.Keywords = keywordIds.SelectMany(id => LabelsOf(id).Values).Where(k => k.Length > 0).Distinct().ToList();
        movie.SourceTexts = texts;
        var videos = new List<string>();
        if (movie.ImdbId is { } imdbId)
        {
            videos.AddRange(ChosenTrailers(imdbId));
            var (tmdbVideos, tmdbPoster) = await TmdbAsync(imdbId, movie.IsSeries);
            videos.AddRange(tmdbVideos);
            posterUrl = tmdbPoster ?? posterUrl;
            if (videos.Count == 0 && await KinoCheckAsync(imdbId, movie.IsSeries) is { } more) videos.Add(more);
        }
        videos.AddRange(Strings(film, "P1651"));
        movie.Trailers = await RankTrailersAsync(videos.Distinct().ToList());
        movie.Poster = posterUrl is null ? null : await DownloadAsync(posterUrl, "poster-" + movie.Id);
        movie.Status = LookupStatus.Found;
    }

    private static void Clear(Movie movie, FileNameParser.Result name)
    {
        movie.Titles = new() { ["en"] = name.Title };
        movie.Year = name.Year;
        movie.ImdbId = movie.Director = movie.BudgetCurrency = movie.Poster = null;
        movie.SourceTexts = [];
        movie.SearchText = "";
        movie.Keywords = [];
        movie.Rating = null;
        movie.Votes = null;
        movie.Budget = null;
        movie.Countries = [];
        movie.Genres = [];
        movie.People = [];
        movie.Tags = [];
        movie.Trailers = [];
    }

    // ---------- Finding the right film ----------

    private async Task<JsonElement?> FindAsync(string title, int? year, string? imdb, double minutes, bool series)
    {
        if (imdb is not null)
        {
            var byId = await EntitiesAsync(await SearchAsync($"haswbstatement:P345={imdb}"));
            if (byId.Count > 0) return byId[0];
        }

        // Wikimedia allows an app without an account only about 10 requests a minute, so stop at the first sure answer.
        List<string> ids;
        if (year is not null)
        {
            // Many things are called "Casino". Wikidata describes films as "1995 film by ...".
            ids = await SearchAsync($"{title.Replace(":", " ")} {year} {(series ? "television series" : "film")} haswbstatement:P345");
            if (await BestAsync(ids, title, year, minutes, series, 18) is { } sure) return sure;
        }
        ids = await SearchAsync($"{title.Replace(":", " ")} haswbstatement:P345");
        ids.AddRange(await SearchByLabelAsync(title));
        if (await BestAsync(ids, title, year, minutes, series) is { } film) return film;
        // Lithuanian names, also without the Lithuanian letters: "Pagauk jei gali"
        if (!Regex.IsMatch(title, @"\p{IsCyrillic}"))
        {
            ids = await SearchByLabelAsync(title, "lt");
            ids.AddRange(await WikipediaSearchAsync("lt", $"{title} {(series ? "serialas" : "filmas")}"));
            if (await BestAsync(ids, title, year, minutes, series) is { } lithuanianFilm) return lithuanianFilm;
        }
        // Russian names, also when they are written in Latin letters: "Temnye vremena"
        var kind = series ? "сериал" : "фильм";
        var russian = Transliteration.ToCyrillic(title);
        var fuzzy = string.Join(' ', russian.Split(' ').Select(w => w.Length > 3 ? w + "~" : w));
        ids = await SearchAsync($"{fuzzy} haswbstatement:P345");
        ids.AddRange(await WikipediaSearchAsync("ru", $"{russian} {year} {kind}"));
        ids.AddRange(await WikipediaSearchAsync("ru", $"{fuzzy} {year} {kind}"));
        ids.AddRange(await WikipediaSearchAsync("ru", fuzzy));
        if (await BestAsync(ids, title, year, minutes, series) is { } russianFilm) return russianFilm;

        // Other words can follow the title in a file name. Leave them out one by one.
        var words = title.Split(' ');
        for (var count = words.Length - 1; count >= Math.Max(1, words.Length - 3); count--)
        {
            var shorter = string.Join(' ', words[..count]);
            if (await BestAsync(await SearchAsync($"{shorter.Replace(":", " ")} haswbstatement:P345"), shorter, year, minutes, series, 14) is { } other) return other;
        }
        return null;
    }

    private async Task<JsonElement?> BestAsync(List<string> ids, string title, int? year, double minutes, bool series, double enough = 10) =>
        (await EntitiesAsync(ids.Distinct().ToList()))
            .Where(c => Strings(c, "P345").Any(s => s.StartsWith("tt")))
            .Select(c => (Film: c, Score: Score(c, title, year, minutes, series)))
            .Where(c => c.Score >= enough)
            .OrderByDescending(c => c.Score)
            .Select(c => (JsonElement?)c.Film)
            .FirstOrDefault();

    private async Task<List<string>> WikipediaSearchAsync(string language, string query)
    {
        var json = await GetJsonAsync($"https://{language}.wikipedia.org/w/api.php?action=query&format=json&formatversion=2&generator=search&gsrlimit=10&prop=pageprops&ppprop=wikibase_item&gsrsearch="
            + Uri.EscapeDataString(query));
        if (!json.TryGetProperty("query", out var result)) return [];
        return result.GetProperty("pages").EnumerateArray()
            .Where(p => p.TryGetProperty("pageprops", out _)).Select(p => p.GetProperty("pageprops").GetProperty("wikibase_item").GetString()!).ToList();
    }

    private static double Score(JsonElement item, string title, int? year, double minutes, bool series)
    {
        if (!ItemIds(item, "P31").Any((series ? SeriesTypes : FilmTypes).Contains)) return 0;

        var wanted = Normalize(title);
        var names = AllNames(item).Select(Normalize).Where(n => n.Length > 0).ToList();
        double score = 0;
        if (names.Contains(wanted)) score += 10;
        else if (names.Any(n => Transliteration.IsAlike(title, n))) score += 8;
        else if (names.Any(n => n.StartsWith(wanted) || wanted.StartsWith(n))) score += 4;
        else return 0;

        var years = Years(item).ToList();
        if (year is { } y && years.Count > 0)
        {
            var distance = years.Min(v => Math.Abs(v - y));
            score += distance == 0 ? 8 : distance == 1 ? 6 : -8;
        }

        // The length of the file tells films with the same name apart.
        var length = Values(item, "P2047").Where(v => v.GetProperty("unit").GetString()!.EndsWith("/Q7727"))
            .Select(v => double.Parse(v.GetProperty("amount").GetString()!, CultureInfo.InvariantCulture)).ToList();
        if (length.Count > 0 && minutes > 0)
        {
            var difference = length.Min(l => Math.Abs(l - minutes) / l);
            score += difference < 0.06 ? 3 : difference > 0.25 ? -5 : 0;
        }

        // When two films share a name, the better known one is more likely.
        if (item.TryGetProperty("sitelinks", out var links) && links.ValueKind == JsonValueKind.Object)
            score += Math.Min(3, links.EnumerateObject().Count() / 25.0);
        return score;
    }

    private static string Normalize(string s)
    {
        s = Regex.Replace(s, @"\s*\([^)]*film\)$", "").ToLowerInvariant().Replace("&", "and");
        s = Regex.Replace(s, @"^(the|a|an) ", "");
        var plain = s.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => char.IsLetterOrDigit(c)).ToArray();
        return new string(plain);
    }

    private async Task<List<string>> SearchAsync(string query)
    {
        var json = await GetJsonAsync("https://www.wikidata.org/w/api.php?action=query&list=search&format=json&srlimit=20&srsearch="
            + Uri.EscapeDataString(query));
        return json.GetProperty("query").GetProperty("search").EnumerateArray()
            .Select(r => r.GetProperty("title").GetString()!).ToList();
    }

    private async Task<List<string>> SearchByLabelAsync(string title, string? language = null)
    {
        var json = await GetJsonAsync("https://www.wikidata.org/w/api.php?action=wbsearchentities&format=json&limit=20&language=" + (language ?? (Regex.IsMatch(title, "[а-яё]", RegexOptions.IgnoreCase) ? "ru" : "en")) + "&search="
            + Uri.EscapeDataString(title));
        return json.GetProperty("search").EnumerateArray().Select(r => r.GetProperty("id").GetString()!).ToList();
    }

    private async Task<List<JsonElement>> EntitiesAsync(List<string> ids, string props = "labels|aliases|descriptions|claims|sitelinks")
    {
        var result = new List<JsonElement>();
        foreach (var part in ids.Chunk(50))
        {
            var json = await GetJsonAsync("https://www.wikidata.org/w/api.php?action=wbgetentities&format=json"
                + "&props=" + Uri.EscapeDataString(props) + "&languages=" + Uri.EscapeDataString(Languages)
                + "&ids=" + Uri.EscapeDataString(string.Join('|', part)));
            if (json.TryGetProperty("entities", out var entities))
                result.AddRange(entities.EnumerateObject().Select(e => e.Value).Where(e => !e.TryGetProperty("missing", out _)));
        }
        return result;
    }

    private async Task LoadLabelsAsync(IEnumerable<string> ids)
    {
        var missing = ids.Distinct().Where(id => !_labels.ContainsKey(id)).ToList();
        foreach (var item in await EntitiesAsync(missing, "labels"))
            _labels[item.GetProperty("id").GetString()!] = item;
    }

    // ---------- Reading Wikidata ----------

    private string LabelOf(string id) => _labels.TryGetValue(id, out var item) ? Label(item) ?? "" : "";

    private Dictionary<string, string> LabelsOf(string id) => _labels.TryGetValue(id, out var item) ? Labels(item) : [];

    private static Dictionary<string, string> Labels(JsonElement item)
    {
        var result = new Dictionary<string, string>();
        if (Label(item) is { } english) result["en"] = english;
        if (item.TryGetProperty("labels", out var labels) && labels.ValueKind == JsonValueKind.Object)
            foreach (var language in new[] { "lt" })
                if (labels.TryGetProperty(language, out var label)) result[language] = label.GetProperty("value").GetString()!.Replace("\u0301", "");
        return result;
    }

    private static string? Label(JsonElement item)
    {
        if (item.TryGetProperty("labels", out var labels) && labels.ValueKind == JsonValueKind.Object)
            foreach (var language in new[] { "en", "mul" })
                if (labels.TryGetProperty(language, out var label)) return label.GetProperty("value").GetString();
        return WikiTitle(item) is { } wiki ? Regex.Replace(wiki, @"\s*\([^)]*\)$", "") : null;
    }

    private static IEnumerable<string> AllNames(JsonElement item)
    {
        if (item.TryGetProperty("labels", out var labels) && labels.ValueKind == JsonValueKind.Object)
            foreach (var label in labels.EnumerateObject()) yield return label.Value.GetProperty("value").GetString()!;
        if (item.TryGetProperty("aliases", out var aliases) && aliases.ValueKind == JsonValueKind.Object)
            foreach (var language in aliases.EnumerateObject())
                foreach (var alias in language.Value.EnumerateArray()) yield return alias.GetProperty("value").GetString()!;
        foreach (var title in Values(item, "P1476"))
            if (title.ValueKind == JsonValueKind.Object) yield return title.GetProperty("text").GetString()!;
        if (WikiTitle(item) is { } wiki) yield return wiki;
    }

    private static string? WikiTitle(JsonElement item, string language = "en") =>
        item.TryGetProperty("sitelinks", out var links) && links.ValueKind == JsonValueKind.Object && links.TryGetProperty(language + "wiki", out var en)
            ? en.GetProperty("title").GetString() : null;

    /// <summary>Values of a property, best ones first, without the ones marked as wrong.</summary>
    private static IEnumerable<JsonElement> Values(JsonElement item, string property)
    {
        if (!item.TryGetProperty("claims", out var claims) || claims.ValueKind != JsonValueKind.Object
            || !claims.TryGetProperty(property, out var list)) return [];
        return list.EnumerateArray()
            .Where(c => c.GetProperty("rank").GetString() != "deprecated")
            .OrderBy(c => c.GetProperty("rank").GetString() == "preferred" ? 0 : 1)
            .Select(c => c.GetProperty("mainsnak"))
            .Where(s => s.TryGetProperty("datavalue", out _))
            .Select(s => s.GetProperty("datavalue").GetProperty("value"));
    }

    private static IEnumerable<string> Strings(JsonElement item, string property) =>
        Values(item, property).Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!);

    private static IEnumerable<string> ItemIds(JsonElement item, string property) =>
        Values(item, property).Where(v => v.ValueKind == JsonValueKind.Object && v.TryGetProperty("id", out _))
            .Select(v => v.GetProperty("id").GetString()!).Where(id => WikidataNumber().IsMatch(id)).Distinct();

    private static IEnumerable<int> Years(JsonElement item) =>
        // The day a film came out, or the start of a series
        Values(item, "P577").Concat(Values(item, "P580")).Select(v => v.GetProperty("time").GetString()!)
            .Where(t => t.Length > 5).Select(t => int.TryParse(t.AsSpan(1, 4), out var y) ? y : 0).Where(y => y > 1880);

    private static (decimal Amount, string Unit)? PickBudget(JsonElement film)
    {
        var costs = Values(film, "P2130")
            .Select(v => (Amount: decimal.Parse(v.GetProperty("amount").GetString()!, CultureInfo.InvariantCulture),
                Unit: v.GetProperty("unit").GetString()!.Split('/')[^1]))
            .Where(c => c.Unit.StartsWith('Q')).ToList();
        if (costs.Count == 0) return null;
        const string dollar = "Q4917";
        return costs.FirstOrDefault(c => c.Unit == dollar) is { Unit: not null } usd ? usd : costs[0];
    }

    /// <summary>The usual genres, for those that have no Lithuanian name in Wikidata.</summary>
    private static readonly (string English, string Lithuanian)[] GenreNames =
    [
        ("animat|cartoon", "animacija"), ("black comedy", "juodoji komedija"), ("romantic comedy", "romantinė komedija"), ("crime comedy", "kriminalinė komedija"),
        ("action comedy", "veiksmo komedija"), ("comedy.?drama", "tragikomedija"), ("comed", "komedija"), ("crime|gangster|heist", "kriminalinis filmas"),
        ("horror|slasher|zombie", "siaubo filmas"), ("western", "vesternas"), ("science fiction|sci-fi", "mokslinė fantastika"), ("fantasy|fairy", "fantastika"),
        ("biograph|docudrama", "biografinis filmas"), ("document", "dokumentika"), ("histor", "istorinis filmas"), ("war", "karinis filmas"), ("romance|romantic", "romantinis filmas"),
        ("melodrama", "melodrama"), ("adventure", "nuotykių filmas"), ("action", "veiksmo filmas"), ("mystery|detective", "detektyvas"), ("thriller|suspense", "trileris"),
        ("music", "miuziklas"), ("family|children", "filmas šeimai"), ("sport|boxing", "sporto filmas"), ("drama", "drama")
    ];

    private static Dictionary<string, string> WithLithuanianGenre(Dictionary<string, string> names)
    {
        var known = GenreNames.FirstOrDefault(g => Regex.IsMatch(names["en"], @"\b(" + g.English + ")", RegexOptions.IgnoreCase)).Lithuanian;
        return known is null ? names : new(names) { ["lt"] = known };
    }

    private static string CleanGenre(string genre)
    {
        genre = Regex.Replace(genre, @"\s*\b(films?|movies?)\b", "", RegexOptions.IgnoreCase).Trim();
        return genre.Length == 0 ? "" : char.ToUpper(genre[0]) + genre[1..];
    }

    // ---------- Wikipedia ----------

    private sealed record WikiPage(string? Text, string? Poster, string Everything, (decimal, string)? Budget);

    private async Task<WikiPage> WikipediaAsync(string language, string title)
    {
        var json = await GetJsonAsync($"https://{language}.wikipedia.org/w/api.php?action=query&format=json&formatversion=2&redirects=1"
            + "&prop=extracts%7Cpageimages%7Crevisions&explaintext=1&piprop=thumbnail&pithumbsize=600&pilicense=any&rvprop=content&rvslots=main&rvsection=0&titles="
            + Uri.EscapeDataString(title));
        var page = json.GetProperty("query").GetProperty("pages")[0];
        var text = page.TryGetProperty("extract", out var extract) ? extract.GetString() : null;
        var poster = page.TryGetProperty("thumbnail", out var thumb) ? thumb.GetProperty("source").GetString() : null;
        var budget = page.TryGetProperty("revisions", out var revisions)
            ? ReadBudget(revisions[0].GetProperty("slots").GetProperty("main").GetProperty("content").GetString()!) : null;
        if (text is null) return new(null, poster, "", budget);

        var plot = PlotSection().Match(text);
        var lead = text.Split("\n==")[0];
        var part = plot.Success ? plot.Groups[1].Value : lead;
        // Some articles start the story with the slogans of the film.
        part = string.Join('\n', part.Split('\n').Where(line => !line.TrimStart().StartsWith("Šūkis"))).Trim();
        var everything = plot.Success ? lead + "\n" + part : text;
        // Only the start of the story is kept for the description: enough for the rules, and no spoilers.
        return new(Start(part, 1500), poster, Start(everything, 12_000), budget);

        static string Start(string s, int length) => s.Length > length ? s[..length] : s;
    }

    /// <summary>The box on an English page has a line such as "| budget = $15&amp;nbsp;million".</summary>
    private static (decimal, string)? ReadBudget(string page)
    {
        var line = BudgetLine().Match(page).Value.Replace("&nbsp;", " ").Replace("{{nbsp}}", " ").Replace("[[", "");
        var amount = BudgetAmount().Match(line);
        if (!amount.Success || !decimal.TryParse(amount.Groups[2].Value.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var number)) return null;
        number *= amount.Groups[3].Value.ToLowerInvariant() switch { "million" => 1_000_000, "billion" => 1_000_000_000, _ => 1 };
        if (number < 1000) return null;
        return (number, amount.Groups[1].Value switch { "€" => "EUR", "£" => "GBP", _ => "USD" });
    }

    [GeneratedRegex(@"^\s*\|\s*budget\s*=.*(\n\s*\*.*)*", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex BudgetLine();

    [GeneratedRegex(@"([$€£])\s*([\d.,]*\d)(?:\s*(?:–|-|to)\s*[$€£]?[\d.,]*\d)?\s*(million|billion)?", RegexOptions.IgnoreCase)]
    private static partial Regex BudgetAmount();

    [GeneratedRegex(@"^==\s*(?:Plot|Synopsis|Plot summary|Story|Premise|Siužetas|Turinys|Filmo siužetas)\s*==\s*\n(.+?)(?=^==[^=]|\z)", RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex PlotSection();

    // ---------- Trailers ----------

    private static List<string> ChosenTrailers(string imdbId)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "trailers.json");
        if (!File.Exists(file)) return [];
        var chosen = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(file));
        return chosen?.GetValueOrDefault(imdbId) ?? [];
    }

    private async Task<(List<string> Videos, string? Poster)> TmdbAsync(string imdbId, bool series)
    {
        if (string.IsNullOrEmpty(TmdbKey)) return ([], null);
        try
        {
            var found = await TmdbGetAsync($"find/{imdbId}?external_source=imdb_id");
            var film = found.GetProperty(series ? "tv_results" : "movie_results").EnumerateArray().FirstOrDefault();
            if (film.ValueKind != JsonValueKind.Object) return ([], null);
            var poster = film.TryGetProperty("poster_path", out var path) && path.ValueKind == JsonValueKind.String
                ? "https://image.tmdb.org/t/p/w780" + path.GetString() : null;
            var list = await TmdbGetAsync($"{(series ? "tv" : "movie")}/{film.GetProperty("id").GetInt32()}/videos?language=en-US");
            var videos = list.GetProperty("results").EnumerateArray()
                .Where(v => v.GetProperty("site").GetString() == "YouTube" && v.GetProperty("type").GetString() == "Trailer")
                .OrderByDescending(v => v.TryGetProperty("official", out var official) && official.ValueKind == JsonValueKind.True)
                .Select(v => v.GetProperty("key").GetString()!).Take(5).ToList();
            return (videos, poster);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            App.Log("TMDB: " + ex.Message);
            return ([], null);
        }
    }

    /// <summary>TMDB gives two kinds of keys: a short one for the address and a long one for the header.</summary>
    private async Task<JsonElement> TmdbGetAsync(string path)
    {
        var isShort = TmdbKey!.Length < 60;
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.themoviedb.org/3/" + path + (isShort ? "&api_key=" + Uri.EscapeDataString(TmdbKey) : ""));
        if (!isShort) request.Headers.Authorization = new("Bearer", TmdbKey);
        using var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private async Task<string?> KinoCheckAsync(string imdbId, bool series)
    {
        try
        {
            var json = await GetJsonAsync($"https://api.kinocheck.com/{(series ? "shows" : "movies")}?language=en&imdb_id={imdbId}");
            return json.TryGetProperty("trailer", out var trailer) && trailer.ValueKind == JsonValueKind.Object
                ? trailer.GetProperty("youtube_video_id").GetString() : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            // An extra source only: the movie is fine without it.
            App.Log("KinoCheck: " + ex.Message);
            return null;
        }
    }

    private async Task<List<string>> RankTrailersAsync(List<string> videos)
    {
        var ranked = new List<(string Id, int Score)>();
        foreach (var id in videos.Where(v => VideoId().IsMatch(v)).Take(8))
        {
            try
            {
                using var response = await _http.GetAsync("https://www.youtube.com/oembed?format=json&url="
                    + Uri.EscapeDataString("https://www.youtube.com/watch?v=" + id));
                // Removed, private, or not allowed outside youtube.com
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    or HttpStatusCode.NotFound or HttpStatusCode.BadRequest) continue;
                response.EnsureSuccessStatusCode();
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var title = json.RootElement.GetProperty("title").GetString()!.ToLowerInvariant();
                // Wikidata also lists whole films for rent and single scenes. Those are not trailers.
                if (!Regex.IsMatch(title, "trailer|teaser|\u0442\u0440\u0435\u0439\u043B\u0435\u0440|anonsas")) continue;
                // The order they came in is the best order. A teaser is only a second choice.
                ranked.Add((id, title.Contains("trailer") ? 1 : 0));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                ranked.Add((id, -2));
            }
        }
        return ranked.OrderByDescending(r => r.Score).Select(r => r.Id).ToList();
    }

    // These numbers become part of file names and addresses, so nothing else may be in them.
    [GeneratedRegex(@"\Att[0-9]{5,12}\z")]
    private static partial Regex ImdbNumber();

    [GeneratedRegex(@"\AQ[0-9]{1,12}\z")]
    private static partial Regex WikidataNumber();

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{11}\z")]
    private static partial Regex VideoId();

    // ---------- IMDb ratings ----------

    public async Task UpdateRatingsAsync(IReadOnlyCollection<Movie> movies)
    {
        var wanted = movies.Where(m => m.ImdbId is not null).ToLookup(m => m.ImdbId!);
        if (wanted.Count == 0) return;

        var file = Path.Combine(App.DataDir, "title.ratings.tsv.gz");
        if (!File.Exists(file) || File.GetLastWriteTime(file) < DateTime.Now.AddDays(-7))
        {
            try
            {
                var temp = file + ".tmp";
                await using (var source = await _http.GetStreamAsync("https://datasets.imdbws.com/title.ratings.tsv.gz"))
                await using (var target = File.Create(temp))
                    await source.CopyToAsync(target);
                File.Move(temp, file, true);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
            {
                App.Log(ex);
                if (!File.Exists(file)) return;
            }
        }

        var ids = wanted.Select(g => g.Key).ToHashSet();
        var ratings = await Task.Run(() =>
        {
            var found = new Dictionary<string, (double, int)>();
            using var reader = new StreamReader(new GZipStream(File.OpenRead(file), CompressionMode.Decompress));
            while (reader.ReadLine() is { } line)
            {
                var tab = line.IndexOf('\t');
                if (tab < 0 || !ids.Contains(line[..tab])) continue;
                var cells = line.Split('\t');
                found[cells[0]] = (double.Parse(cells[1], CultureInfo.InvariantCulture), int.Parse(cells[2]));
                if (found.Count == ids.Count) break;
            }
            return found;
        });

        foreach (var (id, (rating, votes)) in ratings)
            foreach (var movie in wanted[id])
                (movie.Rating, movie.Votes) = (rating, votes);
    }

    // ---------- Downloads ----------

    private async Task<string?> FlagAsync(string countryId)
    {
        if (Directory.EnumerateFiles(PicturesDir, $"flag-{countryId}.*").FirstOrDefault() is { } existing) return Path.GetFileName(existing);
        var claims = await GetJsonAsync($"https://www.wikidata.org/w/api.php?action=wbgetclaims&format=json&property=P41&entity={countryId}");
        return Strings(claims, "P41").FirstOrDefault() is not { } fileName
            ? null
            : await DownloadAsync($"https://commons.wikimedia.org/wiki/Special:FilePath/{Uri.EscapeDataString(fileName)}?width=120", "flag-" + countryId);
    }

    private async Task<string?> DownloadAsync(string url, string name)
    {
        try
        {
            using var response = await _http.GetAsync(url);
            response.EnsureSuccessStatusCode();
            var extension = response.Content.Headers.ContentType?.MediaType switch
            {
                "image/jpeg" => ".jpg",
                "image/png" => ".png",
                "image/webp" => ".webp",
                "image/gif" => ".gif",
                _ => null
            };
            if (extension is null) return null;
            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (!IsPicture(bytes, extension)) return null;
            await File.WriteAllBytesAsync(Path.Combine(PicturesDir, name + extension), bytes);
            return name + extension;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            App.Log(ex.Message + " " + url);
            return null;
        }
    }

    /// <summary>The first bytes tell what a file really is, whatever the website says.</summary>
    private static bool IsPicture(ReadOnlySpan<byte> bytes, string extension) => extension switch
    {
        ".jpg" => bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]),
        ".png" => bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
        ".gif" => bytes.StartsWith("GIF8"u8),
        ".webp" => bytes.Length > 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8),
        _ => false
    };

    private async Task<JsonElement> GetJsonAsync(string url)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var response = await _http.GetAsync(url);
            if ((response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500) && attempt < 9)
            {
                await Task.Delay(response.Headers.RetryAfter?.Delta is { TotalSeconds: < 60 } wait ? wait : TimeSpan.FromSeconds(attempt * 3));
                continue;
            }
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            // Wikidata reports a busy server as a normal answer with an error inside.
            if (json.RootElement.TryGetProperty("error", out var error))
            {
                if (attempt >= 4) throw new HttpRequestException(error.ToString());
                await Task.Delay(TimeSpan.FromSeconds(attempt * 3));
                continue;
            }
            return json.RootElement.Clone();
        }
    }
}
