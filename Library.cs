using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KinoSofa;

public sealed class Country
{
    public Dictionary<string, string> Names { get; set; } = [];
    /// <summary>File name of the flag picture in the pictures folder.</summary>
    public string? Flag { get; set; }
}

/// <summary>A sound track in the file. Index counts from 0.</summary>
public sealed class Track
{
    public int Id { get; set; }
    public int Index { get; set; }
    /// <summary>Two-letter code, or null when the file does not say.</summary>
    public string? Language { get; set; }
    public string? Name { get; set; }
}

public enum LookupStatus { New, Found, NotFound, Failed }

public sealed class Movie
{
    public string Id { get; set; } = "";
    public string Path { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTime Modified { get; set; }
    public DateTime Added { get; set; }

    // Read from the file itself
    public long DurationMs { get; set; }
    public uint Width { get; set; }
    public uint Height { get; set; }
    /// <summary>Width divided by height, as it is shown on the screen.</summary>
    public double Aspect { get; set; } = 16 / 9.0;
    public List<Track> Tracks { get; set; } = [];
    /// <summary>A sound file next to the movie, when its language is better than what is in the movie.</summary>
    public string? SoundFile { get; set; }
    public bool FileRead { get; set; }
    public List<string> Screenshots { get; set; } = [];
    public bool ScreenshotsTried { get; set; }

    // Found on the internet. Dictionaries hold a Lithuanian and an original text: lt, en.
    public LookupStatus Status { get; set; }
    public Dictionary<string, string> Titles { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public string Title => Titles.GetValueOrDefault("en", "");
    public int? Year { get; set; }
    public string? ImdbId { get; set; }
    public double? Rating { get; set; }
    public int? Votes { get; set; }
    public List<Country> Countries { get; set; } = [];
    public List<Dictionary<string, string>> Genres { get; set; } = [];
    public string? Director { get; set; }
    /// <summary>Director and main actors, for the search.</summary>
    public List<Dictionary<string, string>> People { get; set; } = [];
    public decimal? Budget { get; set; }
    public string? BudgetCurrency { get; set; }
    public Dictionary<string, string> SourceTexts { get; set; } = [];
    /// <summary>The longer text (Lithuanian and English) and themes, places and characters. Only for the search.</summary>
    public string SearchText { get; set; } = "";
    public List<string> Keywords { get; set; } = [];
    public List<string> Trailers { get; set; } = [];
    public string? Poster { get; set; }

    /// <summary>All genre names in English. The categories are made from these.</summary>
    public List<string> Tags { get; set; } = [];

    public long PositionMs { get; set; }
    public DateTime? LastPlayed { get; set; }

    /// <summary>Clicks on the two thumbs on the trailer screen.</summary>
    public int Likes { get; set; }
    public int Dislikes { get; set; }
    /// <summary>How many times it ran for a few minutes at least.</summary>
    public int TimesStarted { get; set; }
    /// <summary>When it was seen to its end. The number of dates is how many times.</summary>
    public List<DateTime> WatchedAt { get; set; } = [];

    // Series. The series itself is one entry with all details, and each episode file is an entry that belongs to it.
    public bool IsSeries { get; set; }
    public string? SeriesId { get; set; }
    public int Season { get; set; }
    public int Episode { get; set; }
    /// <summary>This episode was seen to its end.</summary>
    public bool Watched { get; set; }
    /// <summary>The episodes that are there now, in order. Only for a series.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<Movie> Episodes { get; set; } = [];

    /// <summary>How much of the movie, or of all episodes together, was seen: 0 to 1.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double Progress => IsSeries
        ? Episodes.Count == 0 ? 0 : Episodes.Average(e => e.Progress)
        : Watched && SeriesId is not null ? 1 : DurationMs > 0 ? Math.Clamp((double)PositionMs / DurationMs, 0, 1) : 0;

    /// <summary>The episode to go on with: the one that was watched last, or the one after it when it was seen to its end.</summary>
    public Movie CurrentEpisode()
    {
        var last = Episodes.Where(e => e.LastPlayed is not null).MaxBy(e => e.LastPlayed);
        if (last is null) return Episodes[0];
        if (!last.Watched) return last;
        return EpisodeAfter(last) ?? Episodes.FirstOrDefault(e => !e.Watched) ?? Episodes[0];
    }

    public Movie? EpisodeAfter(Movie episode) => Episodes.ElementAtOrDefault(Episodes.IndexOf(episode) + 1);
}

public sealed class LibraryData
{
    public List<string> Folders { get; set; } = [];
    public List<Movie> Movies { get; set; } = [];
    /// <summary>Loudness of the movies in percent.</summary>
    public int Volume { get; set; } = 100;
    /// <summary>How often each voice command was used. The tips show the others first.</summary>
    public Dictionary<string, int> VoiceUsed { get; set; } = [];
    public bool TipsOff { get; set; }
}

/// <summary>The saved list of folders and movies. Use it from the window's thread only.</summary>
public sealed class Library
{
    private static readonly string[] Extensions = [".mkv", ".mp4", ".avi"];
    /// <summary>Smaller files are samples and clips.</summary>
    private const long SmallestMovie = 30_000_000;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _file = System.IO.Path.Combine(App.DataDir, "library.json");

    public LibraryData Data { get; private set; } = new();

    public void Load()
    {
        if (!File.Exists(_file))
        {
            // First start: when the app is inside a folder with movies, use that folder.
            for (var folder = new DirectoryInfo(AppContext.BaseDirectory).Parent; folder?.Parent is not null; folder = folder.Parent)
            {
                if (!folder.EnumerateFiles().Any(f => Extensions.Contains(f.Extension.ToLowerInvariant()))) continue;
                Data.Folders.Add(folder.FullName);
                break;
            }
            return;
        }
        try
        {
            Data = JsonSerializer.Deserialize<LibraryData>(File.ReadAllText(_file)) ?? new();
        }
        catch (JsonException ex)
        {
            App.Log(ex);
            File.Copy(_file, _file + ".broken", true);
        }
    }

    public void Save()
    {
        // Write to a second file first, so a power cut cannot destroy the library.
        var temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(Data, Json));
        File.Move(temp, _file, true);
    }

    /// <summary>What the library shows: movies whose file is there now, and series. The others keep their details for when a drive comes back.</summary>
    public List<Movie> Available { get; private set; } = [];

    /// <summary>All files that are there now: movies and episodes.</summary>
    public List<Movie> Files { get; private set; } = [];

    /// <summary>The last look found a movie that was still being copied or downloaded.</summary>
    public bool HasUnfinished { get; private set; }

    /// <summary>Looks through the folder. Gives true when movies came or went.</summary>
    public async Task<bool> ScanAsync()
    {
        var before = Files.Select(m => (m.Id, m.SizeBytes, m.Modified)).ToList();
        var folders = Data.Folders.ToList();
        var sizes = Data.Movies.ToDictionary(m => m.Path, m => m.SizeBytes, StringComparer.OrdinalIgnoreCase);
        var found = await Task.Run(() => folders.SelectMany(FindMovies)
            .DistinctBy(f => f.FullName, StringComparer.OrdinalIgnoreCase)
            .Select(f => (f.FullName, f.Length, f.LastWriteTimeUtc, Complete: sizes.GetValueOrDefault(f.FullName, -1) == f.Length || IsComplete(f))).ToList());
        var files = found.Where(f => f.Complete).ToList();
        HasUnfinished = files.Count < found.Count;

        var known = Data.Movies.ToDictionary(m => m.Path, StringComparer.OrdinalIgnoreCase);
        var available = new List<Movie>();
        foreach (var (path, size, modified, _) in files)
        {
            if (!known.TryGetValue(path, out var movie))
            {
                var name = FileNameParser.Parse(path);
                movie = new Movie
                {
                    Id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..16],
                    Path = path,
                    Added = DateTime.Now,
                    Titles = { ["en"] = name.Title },
                    Year = name.Year
                };
                Data.Movies.Add(movie);
            }
            if (movie.Modified == default) movie.Modified = modified;
            if (movie.SizeBytes != size || movie.Modified != modified)
            {
                (movie.SizeBytes, movie.Modified) = (size, modified);
                movie.FileRead = false;
                movie.ScreenshotsTried = false;
            }
            available.Add(movie);
        }
        Files = available;
        Available = WithSeries(available);
        if (before.SequenceEqual(available.Select(m => (m.Id, m.SizeBytes, m.Modified)))) return false;
        Save();
        return true;
    }

    /// <summary>Puts the episodes of a series together, so that the library shows the series once.</summary>
    private List<Movie> WithSeries(List<Movie> files)
    {
        var shown = new List<Movie>();
        var groups = new Dictionary<string, List<Movie>>();
        foreach (var file in files)
        {
            file.SeriesId = null;
            if (FileNameParser.ParseEpisode(file.Path) is not { } name) { shown.Add(file); continue; }
            (file.Season, file.Episode) = (name.Season, name.Episode);
            file.SeriesId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("series:" + Regex.Replace(name.Title.ToLowerInvariant(), @"[\W_]+", ""))))[..16];
            if (!groups.TryGetValue(file.SeriesId, out var group)) groups[file.SeriesId] = group = [];
            group.Add(file);
        }
        foreach (var (id, episodes) in groups)
        {
            var series = Data.Movies.FirstOrDefault(m => m.IsSeries && m.Id == id);
            if (series is null)
            {
                var name = FileNameParser.ParseEpisode(episodes[0].Path)!;
                series = new Movie { Id = id, IsSeries = true, Path = "series:" + id, Added = DateTime.Now, Titles = { ["en"] = name.Title }, Year = name.Year };
                Data.Movies.Add(series);
            }
            // The same episode can be there twice, in two qualities. The bigger file is the better one.
            series.Episodes = episodes.GroupBy(e => (e.Season, e.Episode)).Select(g => g.MaxBy(e => e.SizeBytes)!)
                .OrderBy(e => e.Season).ThenBy(e => e.Episode).ToList();
            shown.Add(series);
        }
        return shown;
    }

    /// <summary>
    /// A movie that is still being copied cannot be opened yet, and one that is being downloaded was changed a moment ago.
    /// It is taken at a later look.
    /// </summary>
    private static bool IsComplete(FileInfo file)
    {
        if (DateTime.UtcNow - file.LastWriteTimeUtc is { TotalMinutes: > -1 and < 2 }) return false;
        try
        {
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            return stream.Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static IEnumerable<FileInfo> FindMovies(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        return new DirectoryInfo(folder).EnumerateFiles("*", options)
            .Where(f => Extensions.Contains(f.Extension.ToLowerInvariant()))
            .Where(f => f.Length > SmallestMovie && !Regex.IsMatch(f.FullName[folder.Length..], @"(^|[\W_])samples?([\W_]|$)|[\W_](trailer|anonsas|трейлер)\.\w+$|\\(trailers?|extras)\\", RegexOptions.IgnoreCase));
    }
}

public static partial class FileNameParser
{
    public sealed record Result(string Title, int? Year, string? ImdbId);

    /// <summary>An episode of a series. FolderTitle is the name of the folder, which can be in another language than the file.</summary>
    public sealed record EpisodeName(string Title, string? FolderTitle, int? Year, string? ImdbId, int Season, int Episode);

    /// <summary>"Show.S01.E02.avi", "Show 1x02.mkv", "1 sezonas\2 serija.avi" or "Show S01\02. Name.mkv". Gives null for a movie.</summary>
    public static EpisodeName? ParseEpisode(string path)
    {
        var file = System.IO.Path.GetFileNameWithoutExtension(path);
        var folder = new FileInfo(path).Directory;
        var folderSeason = folder is null ? null : SeasonOf(folder.Name);
        int season, episode, at;
        if (SeasonEpisode().Match(file) is { Success: true } both && (both.Index > 0 || folderSeason is not null || both.Value.StartsWith('S')))
            (season, episode, at) = (int.Parse(both.Groups["s"].Value), int.Parse(both.Groups["e"].Value), both.Index);
        else if (EpisodeWord().Match(file) is { Success: true } word)
        {
            var own = SeasonOf(file);
            // "Star Wars Episode 4" is a movie.
            if (own is null && folderSeason is null && Regex.IsMatch(word.Value, "ep", RegexOptions.IgnoreCase)) return null;
            (season, episode) = (own?.Season ?? folderSeason?.Season ?? 1, int.Parse(word.Groups["e"].Value));
            at = Math.Min(word.Index, own?.Index ?? int.MaxValue);
        }
        else if (folderSeason is { } inFolder && LeadingNumber().Match(file) is { Success: true } number)
            (season, episode, at) = (inFolder.Season, int.Parse(number.Groups["e"].Value), 0);
        else return null;

        // "Show\Season 1\02.mkv": the name is one folder higher.
        var folderName = folderSeason is { } f ? folder!.Name[..f.Index] : null;
        if (folderName is not null && !folderName.Any(char.IsLetter)) folderName = folder!.Parent?.Name;
        var title = file[..at].Any(char.IsLetter) ? file[..at] : folderName ?? folder?.Name ?? file;
        var name = Parse(title.Trim('.', '_', ' ', '-') + ".mkv");
        var other = folderName is null ? null : Parse(folderName.Trim('.', '_', ' ', '-') + ".mkv");
        return new(name.Title, other is null || other.Title == name.Title ? null : other.Title, name.Year ?? other?.Year, ImdbId().Match(path) is { Success: true } m ? m.Value : null, season, episode);
    }

    private static (int Season, int Index)? SeasonOf(string text) => SeasonWord().Match(text) is { Success: true } m
        ? (int.Parse(m.Groups["s"].Value), m.Index) : null;

    [GeneratedRegex(@"(?<![\p{L}\d])S(?<s>\d{1,2})[\s._-]*E(?<e>\d{1,3})(?!\d)|(?<!\d)(?<s>\d{1,2})[xх](?<e>\d{2})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonEpisode();

    [GeneratedRegex(@"(?<!\d)(?<e>\d{1,3})[\s._-]*(?:serija|серия|episode)(?!\p{L})|(?<!\p{L})(?:serija|серия|episode|ep)[\s._-]*(?<e>\d{1,3})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex EpisodeWord();

    [GeneratedRegex(@"(?<![\p{L}\d])S(?<s>\d{1,2})(?![\p{L}\d])|(?<!\d)(?<s>\d{1,2})[\s._-]*(?:sezonas|сезон|season)(?!\p{L})|(?<!\p{L})(?:sezonas|сезон|season)[\s._-]*(?<s>\d{1,2})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonWord();

    [GeneratedRegex(@"^\W*E?(?<e>\d{1,3})(?![\d\p{L}])", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingNumber();

    /// <summary>When a movie has a folder of its own, the folder name can also tell what it is.</summary>
    public static Result? ParseFolder(string path)
    {
        var folder = new FileInfo(path).Directory;
        if (folder?.Parent is null) return null;
        var movies = folder.EnumerateFiles().Count(f => f.Extension.Equals(System.IO.Path.GetExtension(path), StringComparison.OrdinalIgnoreCase));
        return movies == 1 ? Parse(folder.Name + ".mkv") : null;
    }

    /// <summary>"The.Matrix.1999.1080p.BluRay.x264.mkv" gives "The Matrix" and 1999.</summary>
    public static Result Parse(string path)
    {
        var imdb = ImdbId().Match(path) is { Success: true } m ? m.Value : null;
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        name = ImdbId().Replace(name, " ");
        name = Regex.Replace(name, @"[._]+", " ");

        int? year = null;
        // The last year in the name is the release year ("2001 A Space Odyssey 1968"). A name cannot start with it.
        var years = YearPattern().Matches(name).Where(y => y.Index > 0 && int.Parse(y.Value) <= DateTime.Now.Year + 1).ToList();
        if (years.Count > 0)
        {
            year = int.Parse(years[^1].Value);
            name = name[..years[^1].Index];
        }

        var tag = Tags().Match(name);
        if (tag.Success && tag.Index > 0) name = name[..tag.Index];
        name = Regex.Replace(name, @" by \S+@.*$", "");   // who made the file

        name = Regex.Replace(name, @"\[[^\]]*\]|\([^)]*\)", " ");
        name = Regex.Replace(name, @"[\[\](){}]+", " ");
        name = Regex.Replace(name, @"\s+", " ").Trim(' ', '-');
        if (name.Length == 0) name = System.IO.Path.GetFileNameWithoutExtension(path);
        return new Result(name, year, imdb);
    }

    [GeneratedRegex(@"\btt\d{7,9}\b")]
    private static partial Regex ImdbId();

    [GeneratedRegex(@"(?<!\d)(19|20)\d\d(?!\d)")]
    private static partial Regex YearPattern();

    [GeneratedRegex(@"\b(2160p|1080p|1080i|720p|576p|480p|4k|uhd|hdr10?|blu-?ray|b[dr]rip|web-?dl|web-?rip|hdtv|hdrip|dvd-?rip|dvdscr|remux|x26[45]|h ?26[45]|hevc|xvid|divx|aac|ac3|dts|extended cut|directors cut|unrated|remastered|multi|goblin|гоблин|dub|dual|rus|eng|ltu?|lietuviškai|įgarsint\w*|dubliuot\w*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Tags();
}
