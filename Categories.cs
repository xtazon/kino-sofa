using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KinoSofa;

/// <summary>
/// The movie categories. movie-categories.json holds the main category chosen by hand, by IMDb number.
/// For all other movies the app chooses it from the genres it finds, so new movies always find a place.
/// To add a category: add a line here, its name in web\texts.json ("cat_" and the key), and its icon in web\app.js (CATEGORY_ICONS).
/// </summary>
public static class Categories
{
    /// <summary>Key, and the genres that belong to it. The library shows them in this order.</summary>
    private static readonly (string Key, string Genres)[] All =
    [
        ("cartoons", @"\banimat|\bcartoon|\banime\b"),
        ("family", @"\bfamily\b|\bchildren"),
        ("teenage", @"\bteen|\bcoming-of-age|\bhigh school|\byouth"),
        ("comedy", @"\bcomed"),
        ("adventure", @"\badventure|\bfantasy|\bscience fiction|\bsci-fi|\bfairy"),
        ("action", @"\baction|\bmartial arts|\bsuperhero|\bspy"),
        ("love", @"\bromance|\bromantic|\bmelodrama"),
        ("success", @"\bbiograph"),
        ("history", @"\bhistorical|\bwar\b|\bdocudrama"),
        ("thriller", @"\bthriller|\bcrime|\bheist|\bmystery|\bdetective|\bgangster|\bnoir"),
        ("western", @"\bwestern\b"),
        ("drama", @"\bdrama"),
        ("horror", @"\bhorror|\bslasher|\bzombie"),
        ("series", @"\A\z")   // everything that has episodes, whatever its genres are
    ];

    public static IEnumerable<string> Keys => All.Select(c => c.Key);

    /// <summary>These say more about a movie than "comedy" or "thriller", so they win.</summary>
    private static readonly string[] Special = ["cartoons", "teenage", "family", "western", "horror"];

    private static readonly Lazy<Dictionary<string, string>> Chosen = new(() => JsonSerializer.Deserialize<Dictionary<string, string>>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "movie-categories.json")))!);

    /// <summary>
    /// The main category comes first: the one chosen by hand, a special one, or else the one with the most genres.
    /// "Drama" is true for almost every movie, so it is the main one only when nothing else fits.
    /// </summary>
    public static List<string> Of(Movie movie)
    {
        var chosen = Chosen.Value.GetValueOrDefault(movie.ImdbId ?? "");
        return All
            .Select(c => (c.Key, Count: movie.Tags.Count(tag => Regex.IsMatch(tag, c.Genres, RegexOptions.IgnoreCase))
                // A life story about kings or a war belongs to history.
                + (c.Key == "history" && movie.Tags.Any(t => t.Contains("biograph")) && movie.Keywords.Any(k => Regex.IsMatch(k, @"\bkar(as|o)\b|\bkarali|\bmonarch|\bwar\b|\bking\b|\bqueen\b", RegexOptions.IgnoreCase)) ? 2 : 0)))
            .Where(c => c.Count > 0 || c.Key == chosen || movie.IsSeries && c.Key == "series")
            .OrderByDescending(c => movie.IsSeries && c.Key == "series").ThenByDescending(c => c.Key == chosen).ThenByDescending(c => Special.Contains(c.Key))
            .ThenBy(c => c.Key == "drama").ThenByDescending(c => c.Count)
            .Select(c => c.Key).ToList();
    }
}
