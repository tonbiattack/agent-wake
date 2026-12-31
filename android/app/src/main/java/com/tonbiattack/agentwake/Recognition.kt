package com.tonbiattack.agentwake

import java.text.Normalizer
import java.util.Locale

object RecognitionText {
    /**
     * Canonical form used for comparing configured phrases and recognizer output.
     * NFKC folds full-width/half-width kana and Latin variants; case is ignored.
     * Mirrors AgentWake.Core.Wake.RecognitionText.Normalize.
     */
    fun normalize(text: String?): String {
        if (text.isNullOrBlank()) return ""
        val normalized = Normalizer.normalize(text, Normalizer.Form.NFKC)
        return normalized.trim().split(Regex("\\s+")).joinToString(" ").lowercase(Locale.ROOT)
    }

    /**
     * Comparison key for matching recognizer output against configured phrases.
     * Some recognizers (Moonshine) emit a space between Japanese characters
     * ("ハ ロ ー ド ッ ト"), so whitespace is ignored when the text contains CJK
     * characters. Latin phrases keep their word boundaries ("hey dot" != "heydot").
     */
    fun comparisonKey(text: String?): String {
        val normalized = foldJapanese(normalize(text))
        return if (normalized.any(::isCjk)) normalized.replace(" ", "") else normalized
    }

    /**
     * Whisper sometimes writes a long vowel with a kana instead of the length
     * mark (e.g. "ハロウドッドッ" for "ハロードット"). Fold katakana to hiragana
     * and normalize the length mark to keep those variants comparable.
     */
    private fun foldJapanese(text: String): String {
        val folded = StringBuilder(text.length)
        for (character in text) {
            val hiragana = if (character in '\u30A1'..'\u30F6') {
                (character.code - 0x60).toChar()
            } else {
                character
            }
            folded.append(if (hiragana == 'ー') 'う' else hiragana)
        }
        return folded.toString()
    }

    private fun isCjk(c: Char): Boolean =
        c in '\u3000'..'\u303F' || c in '\u3040'..'\u30FF' || c in '\u3400'..'\u4DBF' ||
            c in '\u4E00'..'\u9FFF' || c in '\uF900'..'\uFAFF' || c in '\uFF66'..'\uFF9F'

    /**
     * Levenshtein similarity over the comparison key, in the range 0..1.
     * Whisper often produces a near-miss ("ハロウドッド" for "ハロードット"),
     * so exact matching is too strict for a wake phrase.
     *
     * For Latin phrases, the first word must also be reasonably close. This
     * rejects greetings such as "Hello, Muse." that are similar to "Hey Muse"
     * but are not the configured wake phrase.
     */
    fun similarity(left: String?, right: String?): Double {
        val a = comparisonKey(left)
        val b = comparisonKey(right)
        if (a.isEmpty() || b.isEmpty()) return 0.0
        if (a == b) return 1.0
        if (!a.any(::isCjk) && !b.any(::isCjk)) {
            val firstA = a.substringBefore(' ')
            val firstB = b.substringBefore(' ')
            if (firstA != firstB && rawSimilarity(firstA, firstB) < 0.6) return 0.0
        }
        return rawSimilarity(a, b)
    }

    private fun rawSimilarity(a: String, b: String): Double {
        val longest = maxOf(a.length, b.length)
        if (longest == 0) return 0.0
        return 1.0 - levenshtein(a, b).toDouble() / longest
    }

    private fun levenshtein(a: String, b: String): Int {
        var previous = IntArray(b.length + 1) { it }
        for (i in 1..a.length) {
            val current = IntArray(b.length + 1)
            current[0] = i
            for (j in 1..b.length) {
                val cost = if (a[i - 1] == b[j - 1]) 0 else 1
                current[j] = minOf(
                    previous[j] + 1,
                    current[j - 1] + 1,
                    previous[j - 1] + cost,
                )
            }
            previous = current
        }
        return previous[b.length]
    }

    fun normalizeCulture(culture: String?): String =
        culture?.trim()?.lowercase(Locale.ROOT) ?: ""

    fun phraseCulture(phrase: PhraseConfig, route: RouteConfig): String =
        phrase.culture?.takeIf { it.isNotBlank() } ?: route.culture
}

/** One recognizer hypothesis for an utterance. */
data class PhraseMatch(
    val text: String,
    val culture: String,
    val confidence: Double,
)

data class WakeResolution(
    val route: RouteConfig?,
    val ambiguous: Boolean,
    val recognizedText: String?,
    val recognizedCulture: String?,
    val confidence: Double?,
    val candidateRoutes: List<String>,
)

/**
 * Maps recognizer text to configured routes and decides when a match is ambiguous.
 * Same rules as AgentWake.Core.Wake.WakeRouter.
 */
class WakeRouter(routes: List<RouteConfig>) {
    private data class Entry(val routeId: String, val culture: String, val normalizedText: String)

    private val entriesByText = mutableMapOf<String, MutableList<Entry>>()
    private val routesById = routes.associateBy { it.id.lowercase(Locale.ROOT) }

    init {
        routes.forEach { route ->
            route.phrases.forEach { phrase ->
                val culture = RecognitionText.phraseCulture(phrase, route)
                val normalized = RecognitionText.comparisonKey(phrase.text)
                entriesByText.getOrPut(normalized) { mutableListOf() }
                    .add(Entry(route.id, RecognitionText.normalizeCulture(culture), normalized))
            }
        }
    }

    fun resolve(
        matches: List<PhraseMatch>,
        confidenceThreshold: Double,
        ambiguityMargin: Double,
    ): WakeResolution {
        val candidates = mutableMapOf<String, Pair<Entry, Double>>()
        matches.forEach { match ->
            if (match.confidence < confidenceThreshold) return@forEach
            val normalized = RecognitionText.comparisonKey(match.text)
            val entries = entriesByText[normalized]
            if (normalized.isEmpty() || entries == null) return@forEach
            val normalizedCulture = RecognitionText.normalizeCulture(match.culture)
            entries.forEach { entry ->
                if (entry.culture.isNotEmpty() && normalizedCulture.isNotEmpty()
                    && entry.culture != normalizedCulture
                ) {
                    return@forEach
                }
                val current = candidates[entry.routeId]
                if (current == null || match.confidence > current.second) {
                    candidates[entry.routeId] = entry to match.confidence
                }
            }
        }

        if (candidates.isEmpty()) {
            return WakeResolution(
                route = null,
                ambiguous = false,
                recognizedText = matches.firstOrNull()?.text,
                recognizedCulture = matches.firstOrNull()?.culture,
                confidence = matches.firstOrNull()?.confidence,
                candidateRoutes = emptyList(),
            )
        }

        val ordered = candidates.entries.sortedWith(
            compareByDescending<Map.Entry<String, Pair<Entry, Double>>> { it.value.second }
                .thenBy { it.key },
        )
        val best = ordered.first()
        val bestMatch = matches.firstOrNull {
            RecognitionText.comparisonKey(it.text) == best.value.first.normalizedText
        }
        if (ordered.size > 1 && best.value.second - ordered[1].value.second < ambiguityMargin) {
            return WakeResolution(
                route = null,
                ambiguous = true,
                recognizedText = bestMatch?.text,
                recognizedCulture = bestMatch?.culture,
                confidence = best.value.second,
                candidateRoutes = ordered.map { it.key },
            )
        }

        return WakeResolution(
            route = routesById[best.key.lowercase(Locale.ROOT)],
            ambiguous = false,
            recognizedText = bestMatch?.text,
            recognizedCulture = bestMatch?.culture,
            confidence = best.value.second,
            candidateRoutes = ordered.map { it.key },
        )
    }

    /**
     * Fuzzy route resolution for recognizers such as Whisper that return free
     * text instead of a closed grammar match. `confidenceThreshold` is the
     * minimum similarity (0..1) for a phrase to be considered.
     */
    fun resolveText(
        text: String?,
        culture: String?,
        confidenceThreshold: Double,
        ambiguityMargin: Double,
    ): WakeResolution {
        if (text.isNullOrBlank()) {
            return WakeResolution(null, false, null, null, null, emptyList())
        }
        val normalizedCulture = RecognitionText.normalizeCulture(culture)
        val candidates = mutableMapOf<String, Pair<RouteConfig, Double>>()
        routesById.values.forEach { route ->
            var best = 0.0
            route.phrases.forEach { phrase ->
                val phraseCulture = RecognitionText.normalizeCulture(
                    RecognitionText.phraseCulture(phrase, route),
                )
                if (normalizedCulture.isNotEmpty() && phraseCulture.isNotEmpty() &&
                    normalizedCulture != phraseCulture
                ) {
                    return@forEach
                }
                val score = RecognitionText.similarity(text, phrase.text)
                if (score > best) best = score
            }
            if (best >= confidenceThreshold) candidates[route.id] = route to best
        }
        if (candidates.isEmpty()) {
            return WakeResolution(
                route = null,
                ambiguous = false,
                recognizedText = text,
                recognizedCulture = culture?.takeIf { it.isNotBlank() },
                confidence = null,
                candidateRoutes = emptyList(),
            )
        }
        val ordered = candidates.entries.sortedWith(
            compareByDescending<Map.Entry<String, Pair<RouteConfig, Double>>> { it.value.second }
                .thenBy { it.key },
        )
        val best = ordered.first()
        val ambiguous = ordered.size > 1 &&
            best.value.second - ordered[1].value.second < ambiguityMargin
        return WakeResolution(
            route = if (ambiguous) null else best.value.first,
            ambiguous = ambiguous,
            recognizedText = text,
            recognizedCulture = culture?.takeIf { it.isNotBlank() },
            confidence = best.value.second,
            candidateRoutes = ordered.map { it.key },
        )
    }
}

