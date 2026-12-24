using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace KinoSofa;

public partial class MainWindow : Window
{
    private const string AppHost = "kinosofa.example";
    private const string PicturesHost = "pictures.example";
    private static readonly JsonSerializerOptions Web2 = new(JsonSerializerDefaults.Web);

    private readonly Library _library = new();
    private readonly MetadataService _metadata = new();
    private readonly VoiceListener _voice = new();
    private readonly RemoteVoice _remote = new();
    private Movie? _playing;          // the movie or series on the screen
    private string? _votedInMovie;
    private LibVLC? _vlc;
    private PlayerView? _player;
    private bool _working;
    private bool _workAgain;
    private bool _scanning;
    private (string Key, string Name) _busy = ("", "");

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await StartAsync();
        PreviewKeyDown += (_, e) =>
        {
            if (_player?.HandleKey(e.Key) == true) e.Handled = true;
            else if (e.Key == Key.F11) { ToggleFullScreen(); e.Handled = true; }
        };
        Closing += (_, _) =>
        {
            _voice.Cancel();
            _remote.Dispose();
            _player?.Close();
            _library.Save();
        };
    }

    private async Task StartAsync()
    {
        _library.Load();
        try
        {
            // Trailers start by themselves, with sound. Without QUIC the browser needs no open UDP ports for them.
            var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required --disable-quic");
            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(App.DataDir, "browser"), options);
            await Web.EnsureCoreWebView2Async(environment);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(Texts.Get("needWebView"), "Kino Sofa");
            OpenInBrowser("https://developer.microsoft.com/microsoft-edge/webview2/");
            Close();
            return;
        }

        var core = Web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        LockDown(core);
        core.SetVirtualHostNameToFolderMapping(AppHost, Path.Combine(AppContext.BaseDirectory, "web"), CoreWebView2HostResourceAccessKind.DenyCors);
        core.SetVirtualHostNameToFolderMapping(PicturesHost, MetadataService.PicturesDir, CoreWebView2HostResourceAccessKind.DenyCors);
        core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith($"https://{AppHost}/", StringComparison.Ordinal);
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            // Only the page of a video. Other addresses of YouTube can lead on to any website.
            if (e.Uri.StartsWith("https://www.youtube.com/watch?", StringComparison.Ordinal)) OpenInBrowser(e.Uri);
        };
        core.WebMessageReceived += async (_, e) =>
        {
            if (!e.Source.StartsWith($"https://{AppHost}/")) return;
            try { await HandleAsync(JsonSerializer.Deserialize<Message>(e.WebMessageAsJson, Web2)!); }
            catch (Exception ex)
            {
                App.Log(ex);
                Send(new { type = "error", text = Texts.Get("tryAgain") });
            }
        };
        core.Navigate($"https://{AppHost}/index.html");
        ConnectRemote();

        // New movies in the folder appear by themselves, also while a movie plays: looking through the folder is little work.
        var look = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        look.Tick += async (_, _) =>
        {
            _ = FindRemoteAsync();   // a remote that was paired after the start
            if (_working || _scanning) return;
            var scan = DateTime.Now >= _nextScan;
            // Try again now and then for movies that failed because the internet was off.
            var again = DateTime.Now - _lastRetry > TimeSpan.FromMinutes(10) && RetryFailed();
            if (!scan && !again) return;
            _scanning = true;
            try
            {
                var changed = scan && await ScanAsync();
                if (!changed && !again) return;
                SendState();
            }
            finally { _scanning = false; }
            await FillDetailsAsync();
        };
        look.Start();
    }

    /// <summary>The page shows our own files and YouTube trailers. Everything else that a browser can do is off.</summary>
    private static void LockDown(CoreWebView2 core)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        // No microphone, camera, location or messages for websites. The voice search does not use the page for listening.
        core.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.Handled = true; };
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        // Links that would start another program on this computer
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.FrameNavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && (uri is { Scheme: "https", Host: "www.youtube.com" } || e.Uri == "about:blank")) return;
            e.Cancel = true;
        };
    }

    private sealed record Message(string Type, string? Id, string? NextId, string? Text, int? At);

    private async Task HandleAsync(Message message)
    {
        var movie = message.Id is null ? null : _library.Available.FirstOrDefault(m => m.Id == message.Id);
        switch (message.Type)
        {
            case "ready":
                SendTips();
                await RefreshAsync();
                break;

            case "chooseFolder":
                var dialog = new OpenFolderDialog { Title = Texts.Get("addFolder") };
                if (dialog.ShowDialog(this) != true) break;
                _library.Data.Folders = [dialog.FolderName];
                await RefreshAsync();
                break;

            case "listen":
                await ListenAsync();
                break;

            case "examples":
                Send(new { type = "examples", list = MovieSearch.Examples(_library.Available), ids = MovieSearch.Find(_library.Available, "").Select(m => m.Id) });
                break;

            case "exampleList":
                Send(new { type = "examples", list = MovieSearch.Examples(_library.Available) });
                break;

            case "about" when movie is not null:
                ShowAbout(movie);
                break;

            case "similar" when movie is not null:
                ShowSimilar(movie);
                break;

            case "find" when message.Text is { } phrase:
                Send(new { type = "heard", text = phrase, ids = MovieSearch.Find(_library.Available, phrase).Select(m => m.Id) });
                break;

            case "stopListening":
                _voice.Cancel();
                break;

            case "language" when message.Text is { } language:
                _voice.Cancel();
                Texts.Use(language);
                // A sound file next to a movie is chosen by language too.
                foreach (var file in _library.Files.Where(f => f.FileRead && File.Exists(f.Path))) file.SoundFile = Sound.BetterFile(file);
                _library.Save();
                SendTips();
                SendState();
                break;

            case "quit":
                Close();
                break;

            case "vote" when movie is not null:
                switch (message.Text)
                {
                    case "like": movie.Likes++; break;
                    case "unlike": movie.Likes = Math.Max(0, movie.Likes - 1); break;
                    case "dislike": movie.Dislikes++; break;
                    case "undislike": movie.Dislikes = Math.Max(0, movie.Dislikes - 1); break;
                }
                _library.Save();
                break;

            case "play" when movie is not null:
                Play(movie, _library.Available.FirstOrDefault(m => m.Id == message.NextId) ?? movie, movie.Episodes.FirstOrDefault(e => e.Id == message.Text), message.At);
                break;
        }
    }

    private async Task ListenAsync()
    {
        if (_voice.IsListening) return;
        try
        {
            var text = await _voice.ListenAsync(partial => Dispatcher.BeginInvoke(() => Send(new { type = "hearing", text = partial })));
            if (text is null) return;
            // Without any words the best rated movies are shown.
            Send(new { type = "heard", text, ids = MovieSearch.Find(_library.Available, text).Select(m => m.Id) });
        }
        catch (Exception ex)
        {
            // Mostly: no microphone, or Windows does not allow the app to use it.
            App.Log(ex);
            Send(new { type = "voiceError" });
        }
    }

    // ---------- The microphone of the remote: commands for the whole player ----------

    private Channel<byte[]>? _spoken;

    private void ConnectRemote()
    {
        if (!VoiceListener.IsInstalled) return;
        // The sound is kept from the first moment, also while the window and the speech model are not ready yet.
        _remote.Started += () =>
        {
            _spoken?.Writer.TryComplete();
            var spoken = _spoken = Channel.CreateUnbounded<byte[]>();
            Dispatcher.BeginInvoke(async () =>
            {
                try { await HearAsync(spoken.Reader); }
                catch (Exception ex) { App.Log(ex); ShowVoice(null); Quiet(false); }
            });
        };
        _remote.Sound += piece => _spoken?.Writer.TryWrite(piece);
        _remote.Stopped += () => _spoken?.Writer.TryComplete();
        _ = FindRemoteAsync();
    }

    /// <summary>The tips are only for a PC that has the remote.</summary>
    private async Task FindRemoteAsync()
    {
        if (_remote.IsFound) return;
        await _remote.ConnectAsync();
        if (_remote.IsFound) SendTips();
    }

    private void SendTips()
    {
        var tips = _remote.IsFound ? VoiceTips.For(_library.Data) : [];
        Send(new { type = "tips", tips });
        _player?.SetTips(tips);
    }

    private async Task HearAsync(ChannelReader<byte[]> spoken)
    {
        if (WindowState == WindowState.Minimized) return;
        _voice.Cancel();
        Quiet(true);
        ShowVoice(Texts.Get("listening"));
        var (text, seconds) = await _voice.UnderstandAsync(spoken, partial => Dispatcher.BeginInvoke(() => { if (!spoken.Completion.IsCompleted) ShowVoice(partial); }));
        Quiet(false);
        if (text.Length == 0)
        {
            // Only a short press: the search opens with its examples.
            if (seconds < 0.7 && _player is null) { ShowVoice(null); Obey(new("search")); }
            else ShowVoice(Texts.Get(seconds < 0.7 ? "holdButton" : "notHeard"), 2.5);
            return;
        }
        var command = VoiceCommands.Understand(text, _player is not null, _library.Available);
        App.Log($"Heard in {seconds:0.0} s: {text} -> {command.Name} {command.Value} {(command.Name is "category" or "open" ? command.Text : "")}");
        ShowVoice(command.Name == "unknown" ? string.Format(Texts.Get("notUnderstood"), text) : text, command.Name == "unknown" ? 3 : 1.5);
        _library.Data.VoiceUsed[command.Name] = _library.Data.VoiceUsed.GetValueOrDefault(command.Name) + 1;
        Obey(command);
    }

    private DateTime _boxUntil;

    /// <summary>A longer text. "Atgal" closes only this text.</summary>
    private void ShowBox(string text, double seconds)
    {
        _boxUntil = DateTime.Now.AddSeconds(seconds);
        ShowVoice(text, seconds, small: true);
    }

    private void ShowVoice(string? text, double seconds = 0, bool small = false)
    {
        // A trailer can end and its movie can start while somebody speaks, so the other screen is always cleared.
        _player?.ShowVoice(text, seconds, small);
        Send(new { type = "voice", text = _player is null ? text : null, seconds, small });
    }

    private void Quiet(bool on)
    {
        _player?.Quiet(on);
        Send(new { type = "quiet", on });
    }

    private void Obey(VoiceCommand command)
    {
        if (command.Name == "unknown") return;
        if (command.Name == "quit") { Close(); return; }
        var boxOpen = DateTime.Now < _boxUntil;
        _boxUntil = default;
        if (boxOpen && (command.Name == "back" || command is { Name: "jump", Value: -30 })) { ShowVoice(null); return; }
        if (Answer(command)) return;
        if (_player is not null)
        {
            if (command.Name is "like" or "dislike" && _playing is { } movie) { VoteInMovie(movie, command.Name); return; }
            if (_player.Obey(command.Name == "random" ? new("nextMovie") : command)) return;
            if (command.Name == "previous") command = command with { Value = 1 };   // this movie is the last one that was opened
            // Everything else is on the pages, so the movie closes. Its place is kept.
            if (command.Name is "up" or "down" or "choose") return;
            if (command.Name == "episode" && _playing is { IsSeries: true } series) command = command with { Text = series.Id };
            _player.Close();
            if (command.Name == "back") return;
        }
        var ids = command.Name == "search" && command.Text is { } phrase ? MovieSearch.Find(_library.Available, phrase).Select(m => m.Id) : [];
        Send(new { type = "obey", name = command.Name, value = command.Value, text = command.Text, ids });
    }

    // ---------- Questions, lists and the sleep timer: the same on every screen ----------

    private DispatcherTimer? _sleep;
    private DateTime _sleepAt;
    private bool _sleepAfterMovie;

    /// <summary>Does what does not depend on the screen. False when the movie or the page must do it.</summary>
    private bool Answer(VoiceCommand command)
    {
        switch (command.Name)
        {
            case "help":
                if (_player is null) { _boxUntil = DateTime.Now.AddSeconds(40); Send(new { type = "help", help = VoiceTips.Commands, seconds = 40 }); }
                else ShowBox(Texts.Get("helpTitle") + "\n\n" + string.Join("\n", VoiceTips.Commands.Where(h => h.Movie).Select(h => $"{h.Name}:  {h.Say}")), 25);
                return true;
            case "tipsOff" or "tipsOn":
                _library.Data.TipsOff = command.Name == "tipsOff";
                _library.Save();
                SendTips();
                ShowVoice(Texts.Get(command.Name), 2.5);
                return true;
            case "clock":
                ShowVoice(string.Format(Texts.Get("timeIs"), DateTime.Now.ToString("HH:mm")), 4);
                return true;
            case "left":
                ShowVoice(_player?.Left is { } left
                    ? string.Format(Texts.Get("leftText"), left.TotalHours >= 1 ? string.Format(Texts.Get("hours"), (int)left.TotalHours, left.Minutes) : string.Format(Texts.Get("minutes"), Math.Ceiling(left.TotalMinutes)), (DateTime.Now + left).ToString("HH:mm"))
                    : Texts.Get("notStarted"), 5);
                return true;
            case "about" when _player is not null && _playing is not null:
                ShowAbout(_playing);
                return true;
            case "similar" when _player is not null && _playing is { } movie:
                _player.Close();
                ShowSimilar(movie);
                return true;
            case "best" or "unfinished":
                var list = command.Name == "best"
                    ? _library.Available.Where(m => m.WatchedAt.Count == 0 && m.Progress < 0.9).OrderByDescending(m => m.Rating ?? 0).ToList()
                    : _library.Available.Where(m => m.Progress is > 0.01 and < 0.98).OrderByDescending(m => m.IsSeries ? m.Episodes.Max(e => e.LastPlayed) : m.LastPlayed).ToList();
                // The movie that plays now is not finished either, but nobody asks for that one.
                if (_player is not null && command.Name == "unfinished") list.Remove(_playing!);
                if (list.Count == 0) { ShowVoice(Texts.Get("unfinishedNone"), 3); return true; }
                _player?.Close();
                ShowList(Texts.Get(command.Name + "Title"), list.Take(4));
                return true;
            case "sleep":
                _sleepAfterMovie = false;
                _sleepAt = DateTime.Now.AddMinutes(command.Value);
                _sleep ??= SleepTimer();
                _sleep.Start();
                ShowVoice(string.Format(Texts.Get("sleepAt"), _sleepAt.ToString("HH:mm")), 4);
                return true;
            case "stopAfter":
                _sleep?.Stop();
                _sleepAfterMovie = true;
                ShowVoice(Texts.Get("sleepAfter"), 4);
                return true;
            case "sleepOff":
                _sleep?.Stop();
                _sleepAfterMovie = false;
                ShowVoice(Texts.Get("sleepOff"), 3);
                return true;
            default:
                return false;
        }
    }

    private DispatcherTimer SleepTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        var warned = false;
        timer.Tick += (_, _) =>
        {
            var left = _sleepAt - DateTime.Now;
            if (left <= TimeSpan.Zero) { timer.Stop(); Close(); }
            else if (left > TimeSpan.FromMinutes(1)) warned = false;
            else if (!warned) { warned = true; ShowVoice(Texts.Get("sleepSoon"), 15, small: true); }
        };
        return timer;
    }

    private void ShowList(string title, IEnumerable<Movie> movies) =>
        Send(new { type = "obey", name = "search", value = 0, text = title, ids = movies.Select(m => m.Id) });

    private void ShowSimilar(Movie movie) => ShowList(string.Format(Texts.Get("similarTitle"), Texts.Pick(movie.Titles)), MovieSearch.Similar(_library.Available, movie));

    private void ShowAbout(Movie movie) => ShowBox($"{Texts.Pick(movie.Titles)}{(movie.Year is { } year ? $" ({year})" : "")}{(movie.Rating is { } rating ? "   ★ " + rating.ToString("0.0", Texts.Culture) : "")}\n\n{DescriptionBuilder.Build(movie)}".Trim(), 12);

    /// <summary>One vote each time a movie plays. The other thumb changes it.</summary>
    private void VoteInMovie(Movie movie, string vote)
    {
        if (_votedInMovie != vote)
        {
            if (_votedInMovie == "like") movie.Likes = Math.Max(0, movie.Likes - 1);
            if (_votedInMovie == "dislike") movie.Dislikes = Math.Max(0, movie.Dislikes - 1);
            _votedInMovie = vote;
            if (vote == "like") movie.Likes++;
            else movie.Dislikes++;
            _library.Save();
        }
        ShowVoice((vote == "like" ? "👍 " : "👎 ") + (vote == "like" ? movie.Likes : movie.Dislikes), 2);
    }

    // ---------- Library ----------

    private async Task RefreshAsync()
    {
        _busy = ("busyScan", "");
        SendState();
        await ScanAsync();
        _library.Save();
        RetryFailed(notFoundToo: true);
        _busy = ("", "");
        SendState();
        await FillDetailsAsync();
    }

    private DateTime _lastRetry;
    private DateTime _nextScan;
    /// <summary>One hour. Tests make it shorter.</summary>
    private static readonly TimeSpan ScanEvery = TimeSpan.FromMinutes(int.TryParse(Environment.GetEnvironmentVariable("KINOSOFA_SCAN_MINUTES"), out var minutes) ? minutes : 60);

    /// <summary>Looks for new and deleted movies: every hour, and sooner when a file is still being copied or there are no movies at all.</summary>
    private async Task<bool> ScanAsync()
    {
        var before = _library.Available.Count;
        var changed = await _library.ScanAsync();
        _nextScan = DateTime.Now + (_library.Available.Count == 0 ? TimeSpan.Zero : _library.HasUnfinished ? TimeSpan.FromMinutes(3) : ScanEvery);
        App.Log($"Scan: {before} movies before, {_library.Available.Count} now{(_library.HasUnfinished ? ", a file is still being copied" : "")}");
        return changed;
    }

    /// <param name="notFoundToo">New films reach the online lists later, so each start of the app looks for them again.</param>
    private bool RetryFailed(bool notFoundToo = false)
    {
        _lastRetry = DateTime.Now;
        var failed = _library.Available.Where(m => m.Status == LookupStatus.Failed || notFoundToo && m.Status == LookupStatus.NotFound).ToList();
        foreach (var movie in failed) movie.Status = LookupStatus.New;
        return failed.Count > 0;
    }

    private async Task FillDetailsAsync()
    {
        if (_working) { _workAgain = true; return; }
        _working = true;
        try
        {
            do
            {
                _workAgain = false;
                foreach (var movie in _library.Files.Where(m => !m.FileRead).ToList())
                {
                    _busy = ("busyRead", movie.Title);
                    SendState();
                    await ReadFileAsync(movie);
                }

                foreach (var movie in _library.Available.Where(m => m.Status == LookupStatus.New || !m.ScreenshotsTried).ToList())
                {
                    // Two films at once are too much for a slow disk: the pictures wait until the person stops watching.
                    if (!movie.ScreenshotsTried && _player is null)
                    {
                        _busy = ("busyShots", movie.Title);
                        SendState();
                        movie.Screenshots = await ScreenshotMaker.MakeAsync(Vlc, movie.IsSeries ? movie.Episodes[0] : movie);
                        movie.ScreenshotsTried = true;
                        _library.Save();
                    }
                    if (movie.Status != LookupStatus.New) continue;
                    _busy = ("busyDetails", movie.Title);
                    SendState();
                    try
                    {
                        await _metadata.LookUpAsync(movie);
                        await _metadata.UpdateRatingsAsync([movie]);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
                    {
                        App.Log($"{movie.Title}: {ex}");
                        movie.Status = LookupStatus.Failed;
                    }
                    _library.Save();
                }

                if (_library.Available.Any(m => m.ImdbId is not null && m.Rating is null))
                {
                    _busy = ("busyRatings", "");
                    SendState();
                    await _metadata.UpdateRatingsAsync(_library.Available);
                }
            } while (_workAgain);
        }
        finally
        {
            _working = false;
            _busy = ("", "");
            _library.Save();
            SendState();
        }
    }

    private LibVLC Vlc => _vlc ??= CreateVlc();

    private static LibVLC CreateVlc()
    {
        Core.Initialize();
        // The VLC parts for internet, playlists and scripts are not in the app at all: see KinoSofa.csproj.
        return new LibVLC("--no-video-title-show", "--no-metadata-network-access", "--no-sub-autodetect-file");
    }

    private async Task ReadFileAsync(Movie movie)
    {
        var vlc = Vlc;
        using var media = new Media(vlc, movie.Path, FromType.FromPath);
        var status = await media.Parse(MediaParseOptions.ParseLocal, 15000);
        movie.FileRead = true;
        if (status != MediaParsedStatus.Done)
        {
            App.Log($"Could not read {movie.Path}: {status}");
            return;
        }

        movie.DurationMs = Math.Max(0, media.Duration);
        movie.Width = movie.Height = 0;
        movie.Tracks = [];
        foreach (var track in media.Tracks)
        {
            if (track.TrackType == TrackType.Video && track.Data.Video.Width > movie.Width)
            {
                var video = track.Data.Video;
                (movie.Width, movie.Height) = (video.Width, video.Height);
                // DVD pictures are stored narrower or wider than they are shown.
                var pixel = video.SarNum > 0 && video.SarDen > 0 ? (double)video.SarNum / video.SarDen : 1;
                if (video.Height > 0) movie.Aspect = Math.Clamp(video.Width * pixel / video.Height, 0.5, 4);
            }
            else if (track.TrackType == TrackType.Audio)
            {
                movie.Tracks.Add(new Track
                {
                    Id = track.Id,
                    Index = movie.Tracks.Count,
                    Language = Sound.Detect(track.Language, track.Description),
                    Name = track.Description
                });
            }
        }
        movie.SoundFile = Sound.BetterFile(movie);
    }

    // ---------- Sending to the page ----------

    private void SendState() => Send(new
    {
        type = "state",
        busy = _busy.Key.Length == 0 ? "" : string.Format(Texts.Get(_busy.Key), _busy.Name),
        texts = Texts.All,
        voice = VoiceListener.IsInstalled,
        language = Texts.Language,
        categories = Categories.Keys,
        hasFolder = _library.Data.Folders.Count > 0,
        movies = _library.Available.Select(ToPage)
    });

    private void Send(object message) =>
        Web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message, Web2));

    private object ToPage(Movie m) => new
    {
        m.Id,
        title = Texts.Pick(m.Titles) ?? "",
        originalTitle = m.Title,
        m.Year,
        m.Rating,
        m.Votes,
        countries = m.Countries.Select(c => new { name = Texts.Pick(c.Names) is { } country ? ShortCountry().Replace(country, Texts.IsEnglish ? "USA" : "JAV") : null, flag = Picture(c.Flag) }),
        categories = Categories.Of(m).Take(1),   // each movie is shown in one category only
        cost = Money(m.Budget, m.BudgetCurrency),
        description = DescriptionBuilder.Build(m),
        m.Trailers,
        poster = Picture(m.Poster),
        screenshots = m.Screenshots.Select(Picture),
        progress = m.Progress,
        m.Likes,
        m.Dislikes,
        series = m.IsSeries && m.Episodes.Count > 0 ? new
        {
            current = m.CurrentEpisode().Id,
            watched = m.Episodes.Count(e => e.Watched),
            episodes = m.Episodes.Select(e => new { e.Id, e.Season, number = e.Episode, progress = e.Progress, e.Watched })
        } : null,
        added = m.Added,
        lastPlayed = m.LastPlayed,
        status = m.Status.ToString()
    };

    [GeneratedRegex("Jungtinės Amerikos Valstijos|United States of America|United States")]
    private static partial Regex ShortCountry();

    private static string? Picture(string? file) => file is null ? null : $"https://{PicturesHost}/{Uri.EscapeDataString(file)}";

    private static string? Money(decimal? amount, string? currency)
    {
        if (amount is not { } value) return null;
        var culture = Texts.Culture;
        var (key, number) = value >= 1_000_000_000 ? ("billion", (value / 1_000_000_000).ToString("0.##", culture))
            : value >= 1_000_000 ? ("million", (value / 1_000_000).ToString("0.#", culture))
            : ("plain", value.ToString("#,0", culture));
        var sign = currency switch { "USD" => "$", "EUR" => "\u20AC", "GBP" => "\u00A3", _ => currency + " " };
        // The texts are written with a dollar sign. Other currencies take its place.
        return Texts.Get(key).Replace("$", sign).Replace("{0}", number).Trim();
    }

    // ---------- Playing ----------

    /// <param name="shown">A movie, or a series.</param>
    /// <param name="next">The movie that comes when this one is left.</param>
    /// <param name="at">Start at this second, not where the person stopped.</param>
    /// <param name="episode">The episode that was chosen, or null to go on where the person stopped.</param>
    private void Play(Movie shown, Movie next, Movie? episode = null, int? at = null)
    {
        if (_player is not null || shown.IsSeries && shown.Episodes.Count == 0) return;
        if (shown.IsSeries && episode is null)
        {
            episode = shown.CurrentEpisode();
            // Everything was seen: the series starts again.
            if (shown.Episodes.All(e => e.Watched)) foreach (var e in shown.Episodes) (e.Watched, e.PositionMs) = (false, 0);
        }
        var movie = episode ?? shown;
        if (!File.Exists(movie.Path))
        {
            // The page goes on with another movie.
            Send(new { type = "playerClosed", error = Texts.Get("fileGone"), goOn = true });
            _nextScan = DateTime.Now;
            return;
        }

        if (at is { } second) movie.PositionMs = second * 1000L + (second > 0 ? 3000 : 0);   // the player goes back 3 seconds
        _voice.Cancel();
        if (_playing != shown) _votedInMovie = null;
        _playing = shown;
        movie.LastPlayed = DateTime.Now;
        var title = Texts.Pick(shown.Titles) + (episode is not null ? " · " + EpisodeName(shown, episode) : shown.Year is null ? "" : $" ({shown.Year})");
        var after = episode is null ? null : shown.EpisodeAfter(episode);
        _player = new PlayerView(Vlc, movie, next, movie.PositionMs, _library.Data, title, after is null ? null : EpisodeName(shown, after));
        if (_remote.IsFound) _player.SetTips(VoiceTips.For(_library.Data));
        _player.PlaceNoted += _library.Save;
        _player.Finished += (error, goOn) =>
        {
            if (_player.Ended && _sleepAfterMovie)
            {
                Root.Children.Remove(_player);
                _player = null;
                Dispatcher.BeginInvoke(Close);
                return;
            }
            var goOnWithSeries = _player.WantsNextEpisode && after is not null && File.Exists(after.Path);
            Root.Children.Remove(_player);
            _player = null;
            if (goOnWithSeries)
            {
                // The next episode starts at once, without a trailer.
                _library.Save();
                Play(shown, next, after);
                return;
            }
            Web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            Web.Visibility = Visibility.Visible;
            Web.Focus();
            _library.Save();
            SendState();
            Send(new { type = "playerClosed", error, goOn });
            _ = FillDetailsAsync();
        };
        Web.Visibility = Visibility.Collapsed;
        // An old PC needs its memory for the movie.
        Web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
        _voice.Unload();
        Root.Children.Add(_player);
    }

    private static string EpisodeName(Movie series, Movie episode) => series.Episodes.Select(e => e.Season).Distinct().Count() > 1
        ? string.Format(Texts.Get("seasonEpisode"), episode.Season, episode.Episode)
        : string.Format(Texts.Get("episode"), episode.Episode);

    /// <summary>The app is always full screen. Only F11 on a keyboard changes that.</summary>
    private void ToggleFullScreen()
    {
        if (WindowStyle == WindowStyle.None)
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            // A window that is already maximized must go back first, or Windows leaves the taskbar on top.
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
    }

    private static void OpenInBrowser(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
