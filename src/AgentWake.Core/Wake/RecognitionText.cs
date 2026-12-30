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

    /// <summary>
    /// Comparison key for matching recognizer output against configured phrases.
    /// Some recognizers emit spaces between Japanese characters ("ハ ロ ー ド ッ ト"),
    /// so whitespace is ignored when the text contains CJK characters. Latin phrases
    /// keep their word boundaries ("hey dot" != "heydot").
    /// </summary>
    public static string ComparisonKey(string? text)
    {
        var normalized = Normalize(text);
        if (!normalized.Any(IsCjk))
        {
            return normalized;
        }

        return normalized.Replace(" ", string.Empty, StringComparison.Ordinal);
    }

    private static bool IsCjk(char c)
    {
        return c is >= '\u3000' and <= '\u303F'
            or >= '\u3040' and <= '\u30FF'
            or >= '\u3400' and <= '\u4DBF'
            or >= '\u4E00' and <= '\u9FFF'
            or >= '\uF900' and <= '\uFAFF'
            or >= '\uFF66' and <= '\uFF9F';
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
