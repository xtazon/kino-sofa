using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KinoSofa;

/// <summary>
/// The language of the app: Lithuanian or English. Everything that depends on it is in the folders lt and en.
/// The choice is kept in language.txt in the data folder.
/// </summary>
public static class Texts
{
    private static readonly string Choice = Path.Combine(App.DataDir, "language.txt");

    /// <summary>"lt" or "en". Lithuanian until somebody chooses English.</summary>
    public static string Language { get; private set; } = File.Exists(Choice) && File.ReadAllText(Choice).Trim() == "en" ? "en" : "lt";

    public static bool IsEnglish => Language == "en";

    public static CultureInfo Culture => CultureInfo.GetCultureInfo(IsEnglish ? "en-US" : "lt");

    public static void Use(string language)
    {
        Language = language == "en" ? "en" : "lt";
        Directory.CreateDirectory(App.DataDir);
        File.WriteAllText(Choice, Language);
    }

    /// <summary>A file in the language of the app, such as lt\texts.json.</summary>
    public static string FileOf(string name) => Path.Combine(AppContext.BaseDirectory, Language, name);

    /// <summary>Reads a file of this language once, and again only for the other language.</summary>
    public sealed class PerLanguage<T>(Func<T> read)
    {
        private readonly Dictionary<string, T> _known = [];
        public T Value
        {
            get
            {
                lock (_known) return _known.TryGetValue(Language, out var value) ? value : _known[Language] = read();
            }
        }
    }

    private static readonly PerLanguage<Dictionary<string, string>> Words = new(() => ReadWords("texts.json"));

    public static Dictionary<string, string> ReadWords(string name) => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FileOf(name)))!;

    public static Dictionary<string, string> All => Words.Value;

    public static string Get(string key) => All[key];

    /// <summary>The text of a movie detail in the language of the app, or the original one.</summary>
    public static string? Pick(Dictionary<string, string> texts) =>
        texts.TryGetValue(Language, out var text) || texts.TryGetValue("en", out text) || texts.TryGetValue("lt", out text) ? text : null;
}

/// <summary>
/// The app picks the sound of a movie by itself. There is no button for it, and the app never names the languages.
/// </summary>
public static class Sound
{
    /// <summary>The language of the app first, then the other one, then Russian, then what the file has.</summary>
    private static string[] Order => Texts.IsEnglish ? ["en", "lt", "ru"] : ["lt", "en", "ru"];

    /// <remarks>
    /// When the file names no language at all, the name of the file can help: "Film.2010.BDRip.LT.EN.avi". Without that the last
    /// track is taken, because it usually is the original one.
    /// </remarks>
    public static Track? Best(Movie movie)
    {
        if (movie.Tracks.Any(t => t.Language is not null)) return movie.Tracks.OrderBy(t => Place(t.Language)).FirstOrDefault();
        var named = NamedLanguages(System.IO.Path.GetFileNameWithoutExtension(movie.Path));
        if (named.Count == movie.Tracks.Count && named.Count > 0) return movie.Tracks[named.IndexOf(named.MinBy(Place)!)];
        return !Texts.IsEnglish && named.Contains("lt") ? movie.Tracks.FirstOrDefault() : movie.Tracks.LastOrDefault();
    }

    /// <summary>The sound languages in a file name, in their order. "LT subs" is about subtitles and does not count.</summary>
    public static List<string> NamedLanguages(string fileName) =>
        Regex.Matches(fileName, @"(?<![\p{L}\d])(?:(?<lt>LT|LTU|Lit|Lietuvi\w*)|(?<en>EN|Eng|English)|(?<ru>RU|Rus|Russian))(?![\p{L}\d])(?![\W_]*(?:sub|titr))", RegexOptions.IgnoreCase)
            .Select(m => m.Groups["lt"].Success ? "lt" : m.Groups["en"].Success ? "en" : "ru").ToList();

    private static readonly string[] SoundFiles = [".ac3", ".eac3", ".dts", ".aac", ".mp3", ".mka", ".m4a", ".flac"];

    private static int Place(string? language) => Array.IndexOf(Order, language) is >= 0 and var place ? place : Order.Length;

    /// <summary>Some movies have another language in a file of its own: "Filth.avi" and "Filth_eng.ac3".</summary>
    public static string? BetterFile(Movie movie)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(movie.Path);
        return new System.IO.FileInfo(movie.Path).Directory!.EnumerateFiles()
            .Where(f => f.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase) && SoundFiles.Contains(f.Extension.ToLowerInvariant()))
            .Select(f => (f.FullName, Place: Place(Detect(null, System.IO.Path.GetFileNameWithoutExtension(f.Name)[name.Length..].Replace('_', ' ').Replace('.', ' ')))))
            .Where(f => f.Place < Place(Best(movie)?.Language)).OrderBy(f => f.Place).Select(f => f.FullName).FirstOrDefault();
    }

    /// <summary>Gives a two-letter language code from what the file says, or from the name of the track.</summary>
    public static string? Detect(string? code, string? name)
    {
        name ??= "";
        // A Lithuanian name of a track is always right, also when the language of the track was filled in carelessly.
        if (Regex.IsMatch(name, @"\b(lt|ltu|lit|lietuvi\w*|lithuanian)\b|литов", RegexOptions.IgnoreCase)) return "lt";
        code = code?.Trim().ToLowerInvariant();
        if (code is { Length: 2 or 3 } and not ("und" or "mis" or "mul" or "zxx"))
        {
            code = code switch
            {
                "ltu" => "lit", "ger" => "deu", "fre" => "fra", "dut" => "nld", "chi" => "zho", "cze" => "ces", "gre" => "ell",
                "rum" => "ron", "slo" => "slk", _ => code
            };
            var culture = CultureInfo.GetCultures(CultureTypes.NeutralCultures)
                .FirstOrDefault(c => c.ThreeLetterISOLanguageName == code || c.TwoLetterISOLanguageName == code);
            return culture?.TwoLetterISOLanguageName ?? code;
        }

        if (Regex.IsMatch(name, @"\beng(lish)?\b|англ", RegexOptions.IgnoreCase)) return "en";
        if (Regex.IsMatch(name, @"\p{IsCyrillic}|\brus(sian)?\b", RegexOptions.IgnoreCase)) return "ru";
        return null;
    }
}
