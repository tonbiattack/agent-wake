using System.Globalization;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using AgentWake.Core.Configuration;

namespace AgentWake.Core.Wake;

/// <summary>
/// Uses Windows System.Speech (the same WSR engine as Windows speech recognition) with a closed
/// grammar containing only the configured wake phrases. One engine is kept loaded per language.
/// </summary>
public sealed class WindowsSpeechRecognizer : ISpeechRecognizer
{
    private sealed class EngineBinding
    {
        public required SpeechRecognitionEngine Engine { get; init; }
        public required string Culture { get; init; }
        public object Gate { get; } = new();
    }

    private readonly List<EngineBinding> _engines = new();
    private readonly List<string> _unavailableCultures = new();
    private bool _disposed;

    public WindowsSpeechRecognizer(IEnumerable<RouteConfig> routes)
    {
        var installed = SpeechRecognitionEngine.InstalledRecognizers()
            .GroupBy(info => info.Culture.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var phrasesByCulture = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var route in routes)
        {
            foreach (var phrase in route.Phrases)
            {
                var culture = RecognitionText.PhraseCulture(phrase, route);
                if (!phrasesByCulture.TryGetValue(culture, out var phrases))
                {
                    phrases = new HashSet<string>(StringComparer.Ordinal);
                    phrasesByCulture.Add(culture, phrases);
                }

                phrases.Add(phrase.Text);
            }
        }

        foreach (var (culture, phrases) in phrasesByCulture)
        {
            if (phrases.Count == 0)
            {
                continue;
            }

            if (!installed.TryGetValue(culture, out var info))
            {
                _unavailableCultures.Add(culture);
                continue;
            }

            try
            {
                var engine = new SpeechRecognitionEngine(info.Culture);
                var choices = new Choices(phrases.ToArray());
                var grammarBuilder = new GrammarBuilder(choices) { Culture = info.Culture };
                var grammar = new Grammar(grammarBuilder)
                {
                    Name = "agent-wake-" + culture,
                };
                engine.LoadGrammar(grammar);
                _engines.Add(new EngineBinding { Engine = engine, Culture = info.Culture.Name });
            }
            catch (Exception exception)
            {
                _unavailableCultures.Add(culture + " (" + exception.Message + ")");
            }
        }
    }

    public bool CanRecognize => _engines.Count > 0;

    public IReadOnlyList<string> UnavailableCultures => _unavailableCultures;

    public async Task<IReadOnlyList<PhraseMatch>> RecognizeAsync(byte[] pcm, CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WindowsSpeechRecognizer));
        }

        if (_engines.Count == 0)
        {
            return Array.Empty<PhraseMatch>();
        }

        var tasks = _engines.Select(binding => Task.Run(
            () => RecognizeWith(binding, pcm, cancellationToken),
            cancellationToken));
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.Where(match => match is not null).Select(match => match!).ToList();
    }

    private static PhraseMatch? RecognizeWith(EngineBinding binding, byte[] pcm, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (binding.Gate)
        {
            using var stream = new MemoryStream(pcm, writable: false);
            binding.Engine.SetInputToAudioStream(
                stream,
                new SpeechAudioFormatInfo(16_000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            var result = binding.Engine.Recognize();
            if (result is null || string.IsNullOrWhiteSpace(result.Text))
            {
                return null;
            }

            return new PhraseMatch(result.Text, binding.Culture, result.Confidence);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var binding in _engines)
        {
            lock (binding.Gate)
            {
                try
                {
                    binding.Engine.SetInputToNull();
                }
                catch
                {
                    // The native recognizer can already be gone during shutdown; disposal is best-effort.
                }

                binding.Engine.Dispose();
            }
        }

        _engines.Clear();
    }
}
