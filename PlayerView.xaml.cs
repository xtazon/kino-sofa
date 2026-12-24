using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace KinoSofa;

/// <summary>Plays one movie with VLC. The file is read piece by piece, so its size does not matter.</summary>
public partial class PlayerView : UserControl
{
    /// <summary>Every movie starts here, because the first seconds are only logos.</summary>
    private const long SkippedMs = 10_000;

    private readonly LibVLC _vlc;
    private const int BarCount = 16;

    private readonly Movie _movie;
    private readonly LibraryData _settings;
    private readonly VlcPlayer _player;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private long _startAt;
    private bool _dragging;
    private bool _updating;
    private bool _closed;
    private bool _tracksChosen;
    private Point _lastMouse;
    private DateTime _lastActivity = DateTime.Now;

    /// <summary>The player closed: an error text or null, and true when the next movie should follow.</summary>
    public event Action<string?, bool>? Finished;

    /// <summary>The place in the movie was noted. It is saved now and then, so that a power cut does not lose it.</summary>
    public event Action? PlaceNoted;

    /// <summary>After closing: go on with the next episode of the series.</summary>
    public bool WantsNextEpisode { get; private set; }

    private readonly bool _hasNextEpisode;
    private DateTime _lastNoted = DateTime.Now;
    /// <summary>A movie counts as started after this time, so that skipping through movies counts nothing.</summary>
    private const int StartedAfterSeconds = 120;
    private double _playedSeconds;
    private bool _startCounted;
    private bool _endCounted;

    /// <param name="next">The movie for the button that leaves this one.</param>
    /// <param name="title">What is playing now.</param>
    /// <param name="nextEpisode">The name of the next episode, or null for a movie and for the last episode.</param>
    public PlayerView(LibVLC vlc, Movie movie, Movie next, long startAt, LibraryData settings, string title, string? nextEpisode)
    {
        InitializeComponent();
        _vlc = vlc;
        _movie = movie;
        _startAt = startAt;
        _settings = settings;
        _player = new VlcPlayer(vlc) { EnableHardwareDecoding = true, EnableKeyInput = false, EnableMouseInput = false };
        TitleText.Text = title;
        _hasNextEpisode = nextEpisode is not null;
        if (_hasNextEpisode)
        {
            EpisodeButton.Visibility = Visibility.Visible;
            EpisodeLabel.Text = Texts.Get("nextEpisode");
            EpisodeTitle.Text = nextEpisode;
            EpisodeButton.Click += (_, _) => { WantsNextEpisode = true; Close(savePosition: true, goOn: true); };
        }
        NextLabel.Text = Texts.Get("next");
        NextTitle.Text = Texts.Pick(next.Titles);
        var picture = next.Poster ?? next.Screenshots.FirstOrDefault();
        if (picture is not null && File.Exists(Path.Combine(MetadataService.PicturesDir, picture)))
            NextPicture.Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(Path.Combine(MetadataService.PicturesDir, picture)));
        else NextPicture.Visibility = Visibility.Collapsed;
        Overlay.SizeChanged += (_, e) =>
        {
            var scale = Math.Max(1, e.NewSize.Width / 1280);
            Controls.LayoutTransform = new System.Windows.Media.ScaleTransform(scale, scale);
        };

        // VLC must not be called from its own events, so go back to the window's thread first.
        _player.EndReached += (_, _) => Dispatcher.BeginInvoke(() => { Ended = true; (_movie.PositionMs, _movie.Watched) = (0, true); CountEnd(); WantsNextEpisode = _hasNextEpisode; Close(savePosition: false, goOn: true); });
        _player.EncounteredError += (_, _) => Dispatcher.BeginInvoke(() => Close(savePosition: false, Texts.Get("badFile")));

        Video.Loaded += (_, _) => Dispatcher.BeginInvoke(Start, DispatcherPriority.Loaded);
        _timer.Tick += (_, _) => Update();

        NextButton.Click += (_, _) => Close(savePosition: true, goOn: true);
        PlayButton.Click += (_, _) => TogglePause();
        RewindButton.Click += (_, _) => Jump(-30);
        ForwardButton.Click += (_, _) => Jump(30);

        for (var i = 0; i < BarCount; i++)
            Bars.Children.Add(new Border { Width = 8, Height = 6 + i * 2.6, Margin = new Thickness(2, 0, 2, 0), CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Bottom });
        Wave.MouseLeftButtonDown += (_, e) => { Wave.CaptureMouse(); SetVolumeAt(e); };
        Wave.MouseMove += (_, e) => { if (Wave.IsMouseCaptured) SetVolumeAt(e); };
        Wave.MouseLeftButtonUp += (_, _) => Wave.ReleaseMouseCapture();
        ShowVolume();

        Seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _dragging = true));
        Seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => { _dragging = false; SeekTo((long)(Seek.Value * _player.Length)); }));
        Seek.ValueChanged += (_, _) => { if (!_updating && !_dragging) SeekTo((long)(Seek.Value * _player.Length)); };

        Overlay.MouseMove += (_, e) =>
        {
            var now = e.GetPosition(Overlay);
            if (now != _lastMouse) ShowControls();
            _lastMouse = now;
        };
        Overlay.MouseWheel += (_, e) => SetVolume(_settings.Volume + Math.Sign(e.Delta) * 5);
        Overlay.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource != Overlay) return;
            TogglePause();
        };
    }

    private void Start()
    {
        if (_closed) return;
        Video.MediaPlayer = _player;
        // The controls are in a window of their own above the picture, so keys can arrive there too.
        if (Window.GetWindow(Overlay) is { } window && window != Window.GetWindow(this))
            window.PreviewKeyDown += (_, e) => { if (HandleKey(e.Key)) e.Handled = true; };
        using var media = new Media(_vlc, _movie.Path, FromType.FromPath);
        // A stopped movie goes on from a few seconds before that place.
        var start = Math.Max(SkippedMs, _startAt - 3000);
        media.AddOption(FormattableString.Invariant($":start-time={start / 1000.0:0.0}"));
        media.AddOption(":no-spu");
        if (_movie.SoundFile is { } file && File.Exists(file)) media.AddOption(":input-slave=" + new Uri(file).AbsoluteUri);
        else if (Sound.Best(_movie) is { } audio) media.AddOption($":audio-track={audio.Index}");
        _player.Play(media);
        _timer.Start();
        KeepScreenOn(true);
        Overlay.Focus();
    }

    private void Update()
    {
        if (_closed) return;
        if (!_tracksChosen && _player.State == VLCState.Playing && _player.AudioTrackCount > 0) ChooseSound();

        var length = _player.Length;
        var time = Math.Max(0, _player.Time);
        if (length > 0)
        {
            if (!_dragging)
            {
                _updating = true;
                Seek.Value = Math.Clamp((double)time / length, 0, 1);
                _updating = false;
            }
            var shown = _dragging ? (long)(Seek.Value * length) : time;
            TimeText.Text = $"{Clock(shown)} / {Clock(length)}";
        }
        if (_player.IsPlaying && !_startCounted && (_playedSeconds += _timer.Interval.TotalSeconds) >= StartedAfterSeconds)
        {
            _startCounted = true;
            _movie.TimesStarted++;
        }
        if (_tracksChosen && DateTime.Now - _lastNoted > TimeSpan.FromSeconds(20))
        {
            _lastNoted = DateTime.Now;
            NotePlace();
            PlaceNoted?.Invoke();
        }

        var paused = _player.State == VLCState.Paused;
        PlayIcon.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        PauseIcon.Visibility = paused ? Visibility.Collapsed : Visibility.Visible;

        ChangeTip();
        var idle = DateTime.Now - _lastActivity > TimeSpan.FromSeconds(3);
        if (idle && _player.IsPlaying && !_dragging && Controls.Visibility == Visibility.Visible)
        {
            Controls.Visibility = Visibility.Collapsed;
            Overlay.Cursor = Cursors.None;
        }
    }

    private void ChooseSound()
    {
        var id = Sound.Best(_movie)?.Id;
        if (_movie.SoundFile is not null)
        {
            // The sound file comes a moment later, as a track that is not in the movie itself.
            var extra = _player.AudioTrackDescription.Where(t => t.Id >= 0 && _movie.Tracks.All(m => m.Id != t.Id)).ToList();
            if (extra.Count > 0) id = extra[0].Id;
            else if (_player.Time < 20_000 + Math.Max(SkippedMs, _startAt)) return;
        }
        _tracksChosen = true;
        ApplyVolume();
        if (id is { } track && _player.AudioTrack != track) _player.SetAudioTrack(track);
        App.Log($"Playing {Path.GetFileName(_movie.Path)} from {_player.Time / 1000} s, track {_player.AudioTrack}, sound {_movie.SoundFile ?? Sound.Best(_movie)?.Language ?? "unknown"}");
    }

    private static string Clock(long ms) => TimeSpan.FromMilliseconds(ms).ToString(@"h\:mm\:ss");

    private void ShowControls()
    {
        _lastActivity = DateTime.Now;
        Controls.Visibility = Visibility.Visible;
        Overlay.Cursor = null;
    }

    // ---------- Voice and remote ----------

    private bool _muted;
    private bool _quiet;
    private readonly DispatcherTimer _voiceGone = new();

    /// <summary>Shows what the remote hears, or a short answer that goes away by itself. Null hides it.</summary>
    /// <param name="small">For a longer text, such as the list of commands.</param>
    public void ShowVoice(string? text, double seconds = 0, bool small = false)
    {
        _voiceGone.Stop();
        VoiceText.FontSize = small ? 30 : 46;
        VoiceText.TextAlignment = small ? TextAlignment.Left : TextAlignment.Center;
        VoiceText.Text = text ?? "";
        VoiceBox.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        if (text is null || seconds <= 0) return;
        _voiceGone.Interval = TimeSpan.FromSeconds(seconds);
        _voiceGone.Tick -= HideVoice;
        _voiceGone.Tick += HideVoice;
        _voiceGone.Start();
    }

    private void HideVoice(object? sender, EventArgs e) => ShowVoice(null);

    // Tips what can be said. They are only there together with the buttons, never over the running picture.
    private const double TipSeconds = 8;
    private List<VoiceTips.Tip> _tips = [];
    private int _tip = -1;
    private DateTime _tipUntil;

    public void SetTips(IEnumerable<VoiceTips.Tip> tips)
    {
        _tips = tips.Where(t => t.Place is "movie" or "any").ToList();
        _tip = -1;
        _tipUntil = default;
        TipText.BeginAnimation(OpacityProperty, null);
        TipText.Opacity = 0;
    }

    private void ChangeTip()
    {
        if (_tips.Count == 0 || Controls.Visibility != Visibility.Visible || DateTime.Now < _tipUntil) return;
        _tip = (_tip + 1) % _tips.Count;
        _tipUntil = DateTime.Now.AddSeconds(TipSeconds + 2);
        TipText.Text = string.Format(Texts.Get("tip"), _tips[_tip].Say, _tips[_tip].What);
        var fade = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames();
        foreach (var (opacity, at) in new[] { (0, 0), (0.85, 0.7), (0.85, TipSeconds), (0, TipSeconds + 0.8) })
            fade.KeyFrames.Add(new System.Windows.Media.Animation.LinearDoubleKeyFrame(opacity, TimeSpan.FromSeconds(at)));
        TipText.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>How much of the movie is left, or null when that is not known yet.</summary>
    public TimeSpan? Left => _player.Length > 0 ? TimeSpan.FromMilliseconds(Math.Max(0, _player.Length - _player.Time)) : null;

    /// <summary>The movie ran to its end. Nobody closed it.</summary>
    public bool Ended { get; private set; }

    /// <summary>The movie gets quiet while somebody speaks, so that the microphone hears the person.</summary>
    public void Quiet(bool on)
    {
        _quiet = on;
        ApplyVolume();
    }

    private void ApplyVolume() => _player.Volume = _muted ? 0 : _quiet ? _settings.Volume / 6 : _settings.Volume;

    private void Mute(bool on)
    {
        _muted = on;
        ApplyVolume();
        ShowVolume();
        ShowControls();
    }

    /// <summary>Does what was said. False when it is nothing for the movie screen.</summary>
    public bool Obey(VoiceCommand command)
    {
        switch (command.Name)
        {
            case "pause": ShowControls(); _player.SetPause(true); return true;
            case "resume" or "play": ShowControls(); _player.SetPause(false); return true;
            case "next" when _hasNextEpisode: case "nextEpisode" when _hasNextEpisode: WantsNextEpisode = true; Close(savePosition: true, goOn: true); return true;
            case "next" or "nextMovie" or "nextEpisode": Close(savePosition: true, goOn: true); return true;
            case "jump": Jump(command.Value); return true;
            case "goto": SeekTo(command.Value * 1000L); return true;
            case "restart": SeekTo(SkippedMs); _player.SetPause(false); return true;
            case "louder": SetVolume(_settings.Volume + 15); return true;
            case "quieter": SetVolume(_settings.Volume - 15); return true;
            case "volume": SetVolume(command.Value); return true;
            case "mute": Mute(true); return true;
            case "unmute": Mute(false); return true;
            default: return false;
        }
    }

    private void TogglePause()
    {
        ShowControls();
        _player.SetPause(_player.IsPlaying);
    }

    private void Jump(int seconds)
    {
        ShowControls();
        SeekTo(_player.Time + seconds * 1000);
    }

    private void SeekTo(long ms)
    {
        if (_player.Length <= 0) return;
        _player.Time = Math.Clamp(ms, 0, Math.Max(0, _player.Length - 1000));
        ShowControls();
    }

    private void SetVolumeAt(MouseEventArgs e) => SetVolume((int)Math.Round(e.GetPosition(Wave).X / Wave.ActualWidth * 20) * 5);

    private void SetVolume(int percent)
    {
        _settings.Volume = Math.Clamp(percent, 0, 100);
        _muted = false;
        ApplyVolume();
        ShowVolume();
        ShowControls();
    }

    private void ShowVolume()
    {
        var volume = _muted ? 0 : _settings.Volume;
        VolumeText.Text = volume + "%";
        for (var i = 0; i < BarCount; i++)
            ((Border)Bars.Children[i]).Background = i * 100 < volume * BarCount ? Lit : Unlit;
    }

    private static readonly System.Windows.Media.Brush Lit = System.Windows.Media.Brushes.White;
    private static readonly System.Windows.Media.Brush Unlit = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x55, 255, 255, 255));

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    /// <summary>Stops Windows from turning off the screen or going to sleep in the middle of a movie.</summary>
    private static void KeepScreenOn(bool on) => SetThreadExecutionState(on ? 0x80000003 : 0x80000000);

    public bool HandleKey(Key key)
    {
        switch (key)
        {
            case Key.Space or Key.Enter or Key.Select or Key.MediaPlayPause: TogglePause(); return true;
            case Key.MediaNextTrack: Obey(new("next")); return true;
            case Key.Left: Jump(-30); return true;
            case Key.Right: Jump(30); return true;
            case Key.Up: SetVolume(_settings.Volume + 5); return true;
            case Key.Down: SetVolume(_settings.Volume - 5); return true;
            case Key.Escape or Key.BrowserBack: Close(); return true;
            default: return false;
        }
    }

    private void NotePlace()
    {
        var length = _player.Length;
        if (length <= 0) return;
        // In the last 5% the movie counts as watched, and starts from the beginning next time.
        var time = Math.Max(0, _player.Time);
        _movie.Watched = time > length * 0.95;
        _movie.PositionMs = _movie.Watched ? 0 : time;
        if (_movie.Watched) CountEnd();
    }

    /// <summary>Once for each time the movie is opened, and not when somebody only jumped to the end.</summary>
    private void CountEnd()
    {
        if (_endCounted || !_startCounted) return;
        _endCounted = true;
        _movie.WatchedAt.Add(DateTime.Now);
    }

    public void Close() => Close(savePosition: true);

    private void Close(bool savePosition, string? error = null, bool goOn = false)
    {
        if (_closed) return;
        _closed = true;
        _timer.Stop();
        _voiceGone.Stop();
        KeepScreenOn(false);

        if (savePosition) NotePlace();

        var player = _player;
        Video.MediaPlayer = null;
        Task.Run(() =>
        {
            player.Stop();
            player.Dispose();
        });
        Finished?.Invoke(error, goOn);
        Video.Dispose();
    }
}
