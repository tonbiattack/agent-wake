using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using AgentWake.Core.Wake;

namespace AgentWake.Core.Configuration;

public static class ConfigValidator
{
    private static readonly Regex RouteIdPattern = new("^[A-Za-z0-9][A-Za-z0-9_-]*$", RegexOptions.Compiled);
    private static readonly Regex AppUserModelIdPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9._-]*![A-Za-z0-9][A-Za-z0-9._-]*$",
        RegexOptions.Compiled);

    public static IReadOnlyList<string> Validate(AppConfig? config)
    {
        var errors = new List<string>();
        if (config is null)
        {
            errors.Add("設定が null です。");
            return errors;
        }

        if (config.Version != 1)
        {
            errors.Add($"version: 1 のみ対応しています（現在 {config.Version}）。");
        }

        ValidateListening(config.Listening, errors);
        ValidateMicrophone(config.Microphone, errors);
        ValidateBehavior(config.Behavior, errors);
        ValidateRoutes(config.Routes, errors);
        return errors;
    }

    private static void ValidateListening(ListeningConfig? listening, List<string> errors)
    {
        if (listening is null)
        {
            errors.Add("listening: 設定がありません。");
            return;
        }

        if (string.IsNullOrWhiteSpace(listening.Device))
        {
            errors.Add("listening.device: default またはマイク番号を指定してください。");
        }
        else if (!string.Equals(listening.Device, "default", StringComparison.OrdinalIgnoreCase)
                 && (!int.TryParse(listening.Device, out var number) || number < 0))
        {
            errors.Add("listening.device: default または 0 以上の整数を指定してください。");
        }

        if (listening.CooldownMs is < 0 or > 600_000)
        {
            errors.Add("listening.cooldownMs: 0〜600000 の範囲で指定してください。");
        }

        if (double.IsNaN(listening.ConfidenceThreshold)
            || listening.ConfidenceThreshold is < 0 or > 1)
        {
            errors.Add("listening.confidenceThreshold: 0〜1 の範囲で指定してください。");
        }

        if (double.IsNaN(listening.AmbiguityMargin)
            || listening.AmbiguityMargin is < 0 or > 1)
        {
            errors.Add("listening.ambiguityMargin: 0〜1 の範囲で指定してください。");
        }
    }

    private static void ValidateMicrophone(MicrophoneConfig? microphone, List<string> errors)
    {
        if (microphone is null)
        {
            errors.Add("microphone: 設定がありません。");
            return;
        }

        if (microphone.FrameMs is < 10 or > 50)
        {
            errors.Add("microphone.frameMs: 10〜50 の範囲で指定してください。");
        }

        if (double.IsNaN(microphone.RmsThreshold) || microphone.RmsThreshold is < 0 or > 1)
        {
            errors.Add("microphone.rmsThreshold: 0〜1 の範囲で指定してください。");
        }

        if (microphone.SpeechStartFrames is < 1 or > 100)
        {
            errors.Add("microphone.speechStartFrames: 1〜100 の範囲で指定してください。");
        }

        if (microphone.SilenceMs is < 50 or > 5000)
        {
            errors.Add("microphone.silenceMs: 50〜5000 の範囲で指定してください。");
        }

        if (microphone.PreRollMs is < 0 or > 2000)
        {
            errors.Add("microphone.preRollMs: 0〜2000 の範囲で指定してください。");
        }

        if (microphone.MinSpeechMs is < 20 or > 5000)
        {
            errors.Add("microphone.minSpeechMs: 20〜5000 の範囲で指定してください。");
        }

        if (microphone.MaxSpeechMs is < 1000 or > 30000)
        {
            errors.Add("microphone.maxSpeechMs: 1000〜30000 の範囲で指定してください。");
        }

        if (microphone.MaxSpeechMs <= microphone.MinSpeechMs)
        {
            errors.Add("microphone.maxSpeechMs: minSpeechMs より大きい値にしてください。");
        }

        if (microphone.TrailingSilenceMs is < 0 or > 2000)
        {
            errors.Add("microphone.trailingSilenceMs: 0〜2000 の範囲で指定してください。");
        }

        if (microphone.ReleaseDelayMs is < 0 or > 5000)
        {
            errors.Add("microphone.releaseDelayMs: 0〜5000 の範囲で指定してください。");
        }
    }

    private static void ValidateBehavior(BehaviorConfig? behavior, List<string> errors)
    {
        if (behavior is null)
        {
            errors.Add("behavior: 設定がありません。");
            return;
        }

        if (behavior.LaunchTimeoutSeconds is < 1 or > 120)
        {
            errors.Add("behavior.launchTimeoutSeconds: 1〜120 の範囲で指定してください。");
        }

        if (behavior.DotTimeoutSeconds is < 1 or > 120)
        {
            errors.Add("behavior.dotTimeoutSeconds: 1〜120 の範囲で指定してください。");
        }

        if (behavior.DotPollMilliseconds is < 50 or > 5000)
        {
            errors.Add("behavior.dotPollMilliseconds: 50〜5000 の範囲で指定してください。");
        }
    }

    private static void ValidateRoutes(List<RouteConfig>? routes, List<string> errors)
    {
        if (routes is null || routes.Count == 0)
        {
            errors.Add("routes: 1 件以上のルートを定義してください。");
            return;
        }

        var routeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var phraseTexts = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var routeIndex = 0; routeIndex < routes.Count; routeIndex++)
        {
            var route = routes[routeIndex];
            var prefix = $"routes[{routeIndex}]";
            if (route is null)
            {
                errors.Add($"{prefix}: ルートが null です。");
                continue;
            }

            if (string.IsNullOrWhiteSpace(route.Id))
            {
                errors.Add($"{prefix}.id: 必須です。");
            }
            else if (!RouteIdPattern.IsMatch(route.Id))
            {
                errors.Add($"{prefix}.id: 英数字・_・- のみ使えます（先頭は英数字）。");
            }
            else if (!routeIds.Add(route.Id))
            {
                errors.Add($"{prefix}.id: ルート ID '{route.Id}' が重複しています。");
            }

            if (!IsValidCulture(route.Culture))
            {
                errors.Add($"{prefix}.culture: 有効な言語タグを指定してください（例: ja-JP）。");
            }

            if (route.Phrases is null || route.Phrases.Count == 0)
            {
                errors.Add($"{prefix}.phrases: 1 件以上のフレーズを指定してください。");
            }
            else
            {
                for (var phraseIndex = 0; phraseIndex < route.Phrases.Count; phraseIndex++)
                {
                    var phrase = route.Phrases[phraseIndex];
                    var phrasePrefix = $"{prefix}.phrases[{phraseIndex}]";
                    if (phrase is null)
                    {
                        errors.Add($"{phrasePrefix}: フレーズが null です。");
                        continue;
                    }

                    var text = phrase.Text?.Trim() ?? "";
                    if (text.Length == 0)
                    {
                        errors.Add($"{phrasePrefix}.text: 必須です。");
                        continue;
                    }

                    if (text.Length > 100)
                    {
                        errors.Add($"{phrasePrefix}.text: 100 文字以内にしてください。");
                    }

                    var culture = RecognitionText.PhraseCulture(phrase, route);
                    if (!IsValidCulture(culture))
                    {
                        errors.Add($"{phrasePrefix}.culture: 有効な言語タグを指定してください。");
                    }

                    var normalized = RecognitionText.Normalize(text);
                    if (normalized.Length == 0)
                    {
                        errors.Add($"{phrasePrefix}.text: 空白のみのフレーズは使えません。");
                    }
                    else if (phraseTexts.TryGetValue(normalized, out var owner))
                    {
                        errors.Add($"{phrasePrefix}.text: フレーズ '{text}' は {owner} と重複しています。");
                    }
                    else
                    {
                        phraseTexts.Add(normalized, phrasePrefix);
                    }
                }
            }

            ValidateTarget(route.Target, $"{prefix}.target", errors);
            ValidateVoice(route.Voice, $"{prefix}.voice", errors);
        }
    }

    private static void ValidateTarget(TargetConfig? target, string prefix, List<string> errors)
    {
        if (target is null)
        {
            errors.Add($"{prefix}: 設定がありません。");
            return;
        }

        var value = target.Value?.Trim() ?? "";
        switch (target.Type)
        {
            case "app":
                if (value.Length == 0)
                {
                    errors.Add($"{prefix}.value: 必須です。");
                    break;
                }

                if (value.Contains('!'))
                {
                    if (!AppUserModelIdPattern.IsMatch(value))
                    {
                        errors.Add($"{prefix}.value: アプリ ID の形式が不正です。");
                    }
                }
                else if (!Path.IsPathFullyQualified(value)
                         || !string.Equals(Path.GetExtension(value), ".exe", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"{prefix}.value: アプリ ID または .exe の絶対パスを指定してください。");
                }

                break;

            case "url":
                if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
                    || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                    || !string.IsNullOrEmpty(uri.UserInfo))
                {
                    errors.Add($"{prefix}.value: 認証情報を含まない http(s) URL を指定してください。");
                }

                break;

            default:
                errors.Add($"{prefix}.type: app または url を指定してください。");
                break;
        }
    }

    private static void ValidateVoice(VoiceConfig? voice, string prefix, List<string> errors)
    {
        if (voice is null)
        {
            errors.Add($"{prefix}: 設定がありません。");
            return;
        }

        if (voice.Mode is not ("auto" or "dictation" or "conversation" or "launch_only"))
        {
            errors.Add($"{prefix}.mode: auto / dictation / conversation / launch_only のいずれかを指定してください。");
        }
    }

    private static bool IsValidCulture(string? culture)
    {
        if (string.IsNullOrWhiteSpace(culture))
        {
            return false;
        }

        try
        {
            CultureInfo.GetCultureInfo(culture);
            return true;
        }
        catch (CultureNotFoundException)
        {
            return false;
        }
    }
}
