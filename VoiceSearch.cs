using System.IO;
using System.Threading.Channels;
using NAudio.Wave;
#if VOICE
using SherpaOnnx;
#endif

namespace KinoSofa;

/// <summary>Listens to speech in the language of the app and turns it into words. Everything happens on this PC: no sound is saved or sent.</summary>
public sealed class VoiceListener
{
    private const int Rate = 16000;
    private static string ModelFolder => Path.Combine(AppContext.BaseDirectory, "speech-" + Texts.Language);
    private static string ModelFile => Path.Combine(ModelFolder, "model.int8.onnx");
    private static string TokensFile => Path.Combine(ModelFolder, "tokens.txt");
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(12);
    /// <summary>The words stayed the same for this long: the person has stopped speaking.</summary>
    private const double SilenceSeconds = 1.3;

#if VOICE
    private OfflineRecognizer? _model;
    private string _modelLanguage = "";
#endif
    private CancellationTokenSource? _stop;
    private int _hearing;
    private readonly SemaphoreSlim _using = new(1);

    public static bool IsInstalled =>
#if VOICE
        File.Exists(ModelFile) && File.Exists(TokensFile);
#else
        false;
#endif
    public bool IsListening => _stop is not null;

    public void Cancel() => _stop?.Cancel();

    /// <summary>Gives the memory of the speech model back. The next search loads it again in a second or two.</summary>
    public void Unload()
    {
        if (IsListening || _hearing > 0) return;
#if VOICE
        _model?.Dispose();
        _model = null;
#endif
    }

    /// <summary>The words in a sound. Without any, the text is empty.</summary>
    private async Task<string> ReadAsync(float[] sound)
    {
        await _using.WaitAsync();
        try { return await Task.Run(() => Read(sound)); }
        finally { _using.Release(); }
    }

    private string Read(float[] sound)
    {
#if VOICE
        var language = Texts.Language;
        if (_model is null || _modelLanguage != language)
        {
            _model?.Dispose();
            _model = null;
            var config = new OfflineRecognizerConfig();
            config.FeatConfig.SampleRate = Rate;
            config.FeatConfig.FeatureDim = 80;
            if (language == "en") config.ModelConfig.NeMoCtc.Model = ModelFile;
            else config.ModelConfig.ZipformerCtc.Model = ModelFile;
            config.ModelConfig.Tokens = TokensFile;
            // A slow PC also has a movie to play.
            config.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
            config.DecodingMethod = "greedy_search";
            _model = new OfflineRecognizer(config);
            _modelLanguage = language;
        }
        // Too short for a word, and the model needs a little sound.
        if (sound.Length < Rate / 5) return "";
        // The microphone of the remote is quiet, so every sound is made equally loud.
        var loudest = sound.Max(Math.Abs);
        if (loudest < 0.003f) return "";
        var louder = Math.Clamp(0.5f / loudest, 1, 12);
        // A little silence at the end, so that the last word is complete.
        var samples = new float[sound.Length + Rate * 2 / 5];
        for (var i = 0; i < sound.Length; i++) samples[i] = sound[i] * louder;
        using var stream = _model.CreateStream();
        stream.AcceptWaveform(Rate, samples);
        _model.Decode(stream);
        return stream.Result.Text.Trim().ToLowerInvariant();
#else
        return "";
#endif
    }

    /// <summary>All sound so far. It is written by the microphone and read by the recognition.</summary>
    private sealed class Recording
    {
        private readonly List<float> _samples = [];

        public void Add(ReadOnlySpan<byte> bytes)
        {
            lock (_samples)
                for (var i = 0; i + 1 < bytes.Length; i += 2) _samples.Add(BitConverter.ToInt16(bytes[i..]) / 32768f);
        }

        public float[] Samples { get { lock (_samples) return [.. _samples]; } }
    }

    /// <summary>Listens until the person stops speaking. Gives the words, or null when it was cancelled.</summary>
    public async Task<string?> ListenAsync(Action<string> heardSoFar)
    {
        using var stop = _stop = new CancellationTokenSource();
        try
        {
            await ReadAsync([]);   // loads the model
            if (stop.IsCancellationRequested) return null;
            var recording = new Recording();
            Exception? broken = null;
            using var microphone = new WaveIn { WaveFormat = new WaveFormat(Rate, 16, 1), BufferMilliseconds = 100 };
            microphone.DataAvailable += (_, e) => recording.Add(e.Buffer.AsSpan(0, e.BytesRecorded));
            microphone.RecordingStopped += (_, e) => broken = e.Exception;
            microphone.StartRecording();
            var started = DateTime.Now;
            var text = "";
            double changedAt = 0;
            try
            {
                while (DateTime.Now - started < Longest)
                {
                    await Task.Delay(300, stop.Token);
                    if (broken is not null) throw broken;
                    var sound = recording.Samples;
                    var now = await ReadAsync(sound);
                    if (stop.IsCancellationRequested) return null;
                    var seconds = (double)sound.Length / Rate;
                    if (now != text)
                    {
                        (text, changedAt) = (now, seconds);
                        if (text.Length > 0) heardSoFar(text);
                    }
                    else if (text.Length > 0 && seconds - changedAt >= SilenceSeconds) break;
                }
            }
            catch (OperationCanceledException) { return null; }
            finally { microphone.StopRecording(); }
            return text;
        }
        finally { _stop = null; }
    }

    /// <summary>Understands sound that comes from the remote, until the button is let go. The sound waits while the model is loading.</summary>
    public async Task<(string Text, double Seconds)> UnderstandAsync(ChannelReader<byte[]> sound, Action<string> heardSoFar)
    {
        _hearing++;
        try
        {
            var recording = new Recording();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var collecting = Task.Run(async () =>
            {
                try { await foreach (var piece in sound.ReadAllAsync(limit.Token)) recording.Add(piece); }
                catch (OperationCanceledException) { }
            });
            var shown = "";
            await ReadAsync([]);   // loads the model
            while (await Task.WhenAny(collecting, Task.Delay(400)) != collecting)
            {
                var text = await ReadAsync(recording.Samples);
                if (text.Length > 0 && text != shown && !collecting.IsCompleted) heardSoFar(shown = text);
            }
            var all = recording.Samples;
            return (await ReadAsync(all), (double)all.Length / Rate);
        }
        finally { _hearing--; }
    }
}
