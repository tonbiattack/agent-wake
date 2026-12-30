using AgentWake.Core.Configuration;

namespace AgentWake.Core.Wake;

public sealed record PhraseMatch(string Text, string Culture, double Confidence);

/// <summary>
/// Recognizes an isolated utterance against the configured wake phrases. Implementations are
/// allowed to be replaced in tests; no microphone or UI types belong in this contract.
/// </summary>
public interface ISpeechRecognizer : IDisposable
{
    /// <summary>False when no configured language has a usable recognizer on this machine.</summary>
    bool CanRecognize { get; }

    /// <summary>Configured cultures for which no recognizer exists on this machine.</summary>
    IReadOnlyList<string> UnavailableCultures { get; }

    Task<IReadOnlyList<PhraseMatch>> RecognizeAsync(byte[] pcm, CancellationToken cancellationToken);
}

public sealed record WakeResolution(
    RouteConfig? Route,
    bool Ambiguous,
    string? RecognizedText,
    string? RecognizedCulture,
    double? Confidence,
    IReadOnlyList<string> CandidateRoutes);

/// <summary>Maps recognizer text to configured routes and decides when a match is ambiguous.</summary>
public sealed class WakeRouter
{
    private sealed record Entry(string RouteId, string Culture, string NormalizedText);

    private readonly Dictionary<string, List<Entry>> _entriesByText = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RouteConfig> _routesById;

    public WakeRouter(IEnumerable<RouteConfig> routes)
    {
        _routesById = routes.ToDictionary(route => route.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var route in routes)
        {
            foreach (var phrase in route.Phrases)
            {
                var culture = RecognitionText.PhraseCulture(phrase, route);
                AddEntry(route, culture, RecognitionText.ComparisonKey(phrase.Text));
            }
        }
    }

    private void AddEntry(RouteConfig route, string culture, string normalizedText)
    {
        if (!_entriesByText.TryGetValue(normalizedText, out var entries))
        {
            entries = new List<Entry>();
            _entriesByText.Add(normalizedText, entries);
        }

        entries.Add(new Entry(route.Id, RecognitionText.NormalizeCulture(culture), normalizedText));
    }

    public WakeResolution Resolve(
        IReadOnlyList<PhraseMatch> matches,
        double confidenceThreshold,
        double ambiguityMargin)
    {
        var candidates = new Dictionary<string, (Entry Entry, double Confidence)>(StringComparer.Ordinal);
        foreach (var match in matches)
        {
            if (match.Confidence < confidenceThreshold)
            {
                continue;
            }

            var normalizedText = RecognitionText.ComparisonKey(match.Text);
            if (normalizedText.Length == 0
                || !_entriesByText.TryGetValue(normalizedText, out var entries))
            {
                continue;
            }

            var normalizedCulture = RecognitionText.NormalizeCulture(match.Culture);
            foreach (var entry in entries)
            {
                if (entry.Culture.Length > 0
                    && normalizedCulture.Length > 0
                    && !string.Equals(entry.Culture, normalizedCulture, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!candidates.TryGetValue(entry.RouteId, out var current)
                    || match.Confidence > current.Confidence)
                {
                    candidates[entry.RouteId] = (entry, match.Confidence);
                }
            }
        }

        if (candidates.Count == 0)
        {
            return new WakeResolution(
                null,
                false,
                matches.Count > 0 ? matches[0].Text : null,
                matches.Count > 0 ? matches[0].Culture : null,
                matches.Count > 0 ? matches[0].Confidence : null,
                Array.Empty<string>());
        }

        var ordered = candidates
            .OrderByDescending(pair => pair.Value.Confidence)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .ToList();
        var best = ordered[0];
        var bestMatch = matches.FirstOrDefault(match =>
            RecognitionText.ComparisonKey(match.Text) == best.Value.Entry.NormalizedText);
        var bestText = bestMatch?.Text;
        var bestCulture = bestMatch?.Culture;

        if (ordered.Count > 1
            && best.Value.Confidence - ordered[1].Value.Confidence < ambiguityMargin)
        {
            return new WakeResolution(
                null,
                true,
                bestText,
                bestCulture,
                best.Value.Confidence,
                ordered.Select(pair => pair.Key).ToList());
        }

        return new WakeResolution(
            _routesById[best.Key],
            false,
            bestText,
            bestCulture,
            best.Value.Confidence,
            ordered.Select(pair => pair.Key).ToList());
    }
}
