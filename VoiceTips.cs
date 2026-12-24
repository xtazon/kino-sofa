using System.IO;
using System.Text.Json;

namespace KinoSofa;

/// <summary>The small changing tips about what can be said, and the list of all commands. The texts are in voice-tips.json.</summary>
public static class VoiceTips
{
    /// <param name="Place">The screen it is for: trailer, library, search, movie or any.</param>
    /// <param name="Name">The command it teaches.</param>
    public sealed record Tip(string Place, string Name, string Say, string What);
    /// <param name="Movie">Also useful while a movie plays.</param>
    public sealed record Help(string Name, string Say, bool Movie);
    private sealed record Content(Help[] Help, Tip[] Tips);

    private static readonly Texts.PerLanguage<Content> All = new(() => JsonSerializer.Deserialize<Content>(
        File.ReadAllText(Texts.FileOf("voice-tips.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!);

    public static Help[] Commands => All.Value.Help;

    /// <summary>In a new order each time. What was never said comes first, so the tips teach something new.</summary>
    public static List<Tip> For(LibraryData settings) => settings.TipsOff ? [] :
        All.Value.Tips.OrderBy(t => Math.Min(3, settings.VoiceUsed.GetValueOrDefault(t.Name))).ThenBy(_ => Random.Shared.Next()).ToList();
}
