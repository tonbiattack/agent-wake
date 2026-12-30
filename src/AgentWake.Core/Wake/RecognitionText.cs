using AgentWake.Core.Configuration;

namespace AgentWake.Core.Wake;

public static class RecognitionText
{
    /// <summary>
    /// Canonical form used for comparing configured phrases and recognizer output.
    /// NFKC folds full-width/half-width kana and Latin variants; case is ignored.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var normalized = text.Normalize(System.Text.NormalizationForm.FormKC);
        var parts = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts).Trim().ToLowerInvariant();
    }

    public static string NormalizeCulture(string? culture)
    {
        return string.IsNullOrWhiteSpace(culture) ? string.Empty : culture.Trim().ToLowerInvariant();
    }

    public static string PhraseKey(string? culture, string? text)
    {
        return NormalizeCulture(culture) + "|" + Normalize(text);
    }

    public static string PhraseCulture(PhraseConfig phrase, RouteConfig route)
    {
        return string.IsNullOrWhiteSpace(phrase.Culture) ? route.Culture : phrase.Culture;
    }
}
