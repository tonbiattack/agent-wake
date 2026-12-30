using System.Diagnostics;
using System.Globalization;
using AgentWake.Core.Audio;
using AgentWake.Core.Configuration;
using AgentWake.Core.Launching;
using AgentWake.Core.Wake;
using NAudio.Wave;

namespace AgentWake.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp();
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        var options = ParseOptions(args.Skip(1).ToArray());
        try
        {
            return command switch
            {
                "validate" => Validate(options),
                "init" => Init(options),
                "recognizers" => Recognizers(),
                "devices" => Devices(),
                "replay" => await ReplayAsync(options).ConfigureAwait(false),
                "run" => await RunAsync(options).ConfigureAwait(false),
                "phrase" => await PhraseAsync(options).ConfigureAwait(false),
                _ => Unknown(command),
            };
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("エラー: " + exception.Message);
            return 1;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine(
            """
            agent-wake CLI — 設定検証・マイク確認・リプレイ検証

            使い方:
              agent-wake-cli validate [--config <path>]
                  設定ファイルを検証する。未指定なら既定の config.json。
              agent-wake-cli init [--config <path>]
                  設定ファイルが無ければ既定値で作成する。既存ファイルは変更しない。
              agent-wake-cli devices
                  利用可能な入力マイクを一覧表示する。
              agent-wake-cli replay --wav <file.wav> [--config <path>] [--repeat <n>] [--json]
                  16 kHz/16-bit/mono WAV を WakeDetector + 認識エンジン + WakeRouter に通し、
                  認識結果・ルート・フレーズ終了からルート確定までの遅延を計測する。
                  実際のアプリ起動は行わない。一時ファイルに音声は保存しない。
              agent-wake-cli phrase --wav <file.wav> [--config <path>]
                  1 つのフレーズ WAV を実際のアプリ起動アダプタまで通す（実機確認用）。
              agent-wake-cli run [--config <path>]
                  実マイクで待ち受けを開始する。Ctrl+C で停止。
            """);
    }

    private static Dictionary<string, string?> ParseOptions(string[] args)
    {
        var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException("不明な引数: " + arg);
            }

            var key = arg[2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                options[key] = args[++i];
            }
            else
            {
                options[key] = null;
            }
        }

        return options;
    }

    private static string ConfigPath(Dictionary<string, string?> options)
    {
        return options.TryGetValue("config", out var path) && !string.IsNullOrWhiteSpace(path)
            ? path!
            : ConfigStore.DefaultConfigPath();
    }

    private static AppConfig LoadConfig(Dictionary<string, string?> options)
    {
        var path = ConfigPath(options);
        if (!File.Exists(path))
        {
            Console.Error.WriteLine("設定が見つかりません: " + path);
            throw new FileNotFoundException("設定ファイルがありません。", path);
        }

        return ConfigStore.Load(path);
    }

    private static int Validate(Dictionary<string, string?> options)
    {
        var path = ConfigPath(options);
        if (!File.Exists(path))
        {
            Console.Error.WriteLine("設定が見つかりません: " + path);
            return 1;
        }

        AppConfig config;
        try
        {
            config = ConfigStore.Load(path);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("設定を読み込めません: " + exception.Message);
            return 1;
        }

        var errors = ConfigValidator.Validate(config);
        if (errors.Count == 0)
        {
            Console.WriteLine("設定は有効です: " + path);
            Console.WriteLine($"ルート: {config.Routes.Count} / 待ち受け: {(config.Listening.Enabled ? "有効" : "無効")}");
            return 0;
        }

        Console.Error.WriteLine("設定にエラーがあります: " + path);
        foreach (var error in errors)
        {
            Console.Error.WriteLine("  - " + error);
        }

        return 1;
    }

    private static int Init(Dictionary<string, string?> options)
    {
        var path = ConfigPath(options);
        if (File.Exists(path))
        {
            Console.WriteLine("設定は既に存在します: " + path);
            return 0;
        }

        ConfigStore.Save(path, ConfigStore.CreateDefault());
        Console.WriteLine("既定の設定を作成しました: " + path);
        return 0;
    }

    private static int Recognizers()
    {
        var installed = System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers();
        if (installed.Count == 0)
        {
            Console.WriteLine("音声認識エンジンが見つかりません。");
            return 1;
        }

        foreach (var info in installed)
        {
            Console.WriteLine($"{info.Name} | {info.Culture.Name} | {info.Id}");
        }

        return 0;
    }

    private static int Devices()
    {
        var devices = NaudioCapture.GetDevices();
        if (devices.Count == 0)
        {
            Console.WriteLine("入力マイクが見つかりません。");
            return 1;
        }

        foreach (var device in devices)
        {
            Console.WriteLine(device.DisplayName);
        }

        return 0;
    }

    private sealed record ReplayResult(
        string File,
        string? Text,
        string? Culture,
        double? Confidence,
        string? RouteId,
        bool Ambiguous,
        double PhraseEndToRouteMs,
        bool Detected);

    private static async Task<int> ReplayAsync(Dictionary<string, string?> options)
    {
        var config = LoadConfig(options);
        var errors = ConfigValidator.Validate(config);
        if (errors.Count > 0)
        {
            Console.Error.WriteLine("設定エラー: " + string.Join(" / ", errors));
            return 1;
        }

        var wavPath = options.GetValueOrDefault("wav");
        if (string.IsNullOrWhiteSpace(wavPath))
        {
            Console.Error.WriteLine("--wav <file.wav> が必要です。");
            return 1;
        }

        var repeat = 1;
        if (options.TryGetValue("repeat", out var repeatText)
            && int.TryParse(repeatText, out var parsedRepeat)
            && parsedRepeat is >= 1 and <= 1000)
        {
            repeat = parsedRepeat;
        }

        using var recognizer = new WindowsSpeechRecognizer(config.Routes);
        if (!recognizer.CanRecognize)
        {
            Console.Error.WriteLine(
                "利用可能な音声認識エンジンがありません（未対応言語: "
                + string.Join(", ", recognizer.UnavailableCultures) + "）。");
            return 1;
        }

        var router = new WakeRouter(config.Routes);
        var results = new List<ReplayResult>();
        for (var run = 0; run < repeat; run++)
        {
            var result = await ReplayOnceAsync(wavPath, config, recognizer, router).ConfigureAwait(false);
            results.Add(result);
        }

        if (options.ContainsKey("json"))
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(results));
        }
        else
        {
            foreach (var result in results)
            {
                var outcome = result.Detected
                    ? $"route={result.RouteId ?? (result.Ambiguous ? "(ambiguous)" : "(none)")}"
                    : "not-detected";
                Console.WriteLine(
                    $"{result.File}: text={result.Text ?? "-"} culture={result.Culture ?? "-"} " +
                    $"confidence={result.Confidence?.ToString("0.00", CultureInfo.InvariantCulture) ?? "-"} " +
                    $"{outcome} phraseEndToRoute={result.PhraseEndToRouteMs:0}ms");
            }

            var detected = results.Where(result => result.Detected).ToList();
            if (detected.Count > 0)
            {
                var latency = detected.Select(result => result.PhraseEndToRouteMs).OrderBy(value => value).ToArray();
                var p95 = latency[(int)Math.Ceiling(latency.Length * 0.95) - 1];
                Console.WriteLine(
                    $"summary: {detected.Count}/{results.Count} 検出, p95={p95:0}ms, " +
                    $"max={latency[^1]:0}ms (合成音声・リプレイ計測、実マイクではない)");
            }
        }

        return results.All(result => result.Detected) ? 0 : 2;
    }

    private static async Task<ReplayResult> ReplayOnceAsync(
        string wavPath,
        AppConfig config,
        ISpeechRecognizer recognizer,
        WakeRouter router)
    {
        var pcm = ReadPcm16kMono(wavPath);
        var detector = new WakeDetector(config.Microphone);
        WakeTrace? trace = null;
        var completion = new TaskCompletionSource<WakeTrace?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var detectorTrace = new TraceCollector();
        detector.UtteranceReady += (_, utterance) => detectorTrace.Utterance = utterance;

        // The detector works in real-time frames; feed the whole file quickly with silent padding
        // so the utterance ends the same way as live audio.
        var frameBytes = (int)Math.Round(WakeDetector.BytesPerSecond * (config.Microphone.FrameMs / 1000.0));
        var padded = AppendSilence(pcm, config.Microphone.SilenceMs + config.Microphone.TrailingSilenceMs + 400);
        for (var offset = 0; offset + frameBytes <= padded.Length; offset += frameBytes)
        {
            detector.AcceptAudio(padded.AsSpan(offset, frameBytes));
        }

        if (detectorTrace.Utterance is null)
        {
            return new ReplayResult(
                wavPath, null, null, null, null, false, 0,
                false);
        }

        var utterance = detectorTrace.Utterance;
        var recognizerTask = recognizer.RecognizeAsync(utterance.Pcm, CancellationToken.None);
        var matches = await recognizerTask.ConfigureAwait(false);
        var resolvedAt = DateTimeOffset.UtcNow;
        var resolution = router.Resolve(matches, config.Listening.ConfidenceThreshold, config.Listening.AmbiguityMargin);
        trace = new WakeTrace(utterance, resolution, resolvedAt, resolvedAt - utterance.EndedAt);
        completion.TrySetResult(trace);

        var best = matches.Count > 0 ? matches.OrderByDescending(match => match.Confidence).First() : null;
        return new ReplayResult(
            wavPath,
            resolution.RecognizedText ?? best?.Text,
            resolution.RecognizedCulture ?? best?.Culture,
            resolution.Confidence ?? best?.Confidence,
            resolution.Route?.Id,
            resolution.Ambiguous,
            Math.Max(0, trace.PhraseEndToRoute.TotalMilliseconds),
            resolution.Route is not null);
    }

    private static async Task<int> PhraseAsync(Dictionary<string, string?> options)
    {
        var config = LoadConfig(options);
        var errors = ConfigValidator.Validate(config);
        if (errors.Count > 0)
        {
            Console.Error.WriteLine("設定エラー: " + string.Join(" / ", errors));
            return 1;
        }

        var wavPath = options.GetValueOrDefault("wav");
        if (string.IsNullOrWhiteSpace(wavPath))
        {
            Console.Error.WriteLine("--wav <file.wav> が必要です。");
            return 1;
        }

        using var recognizer = new WindowsSpeechRecognizer(config.Routes);
        if (!recognizer.CanRecognize)
        {
            Console.Error.WriteLine("利用可能な音声認識エンジンがありません。");
            return 1;
        }

        var router = new WakeRouter(config.Routes);
        var replay = await ReplayOnceAsync(wavPath, config, recognizer, router).ConfigureAwait(false);
        Console.WriteLine(
            $"text={replay.Text ?? "-"} confidence={replay.Confidence?.ToString("0.00", CultureInfo.InvariantCulture) ?? "-"} " +
            $"route={replay.RouteId ?? "-"}");
        if (replay.RouteId is null)
        {
            Console.Error.WriteLine("フレーズを確定できませんでした。");
            return 2;
        }

        var route = config.Routes.First(item => string.Equals(item.Id, replay.RouteId, StringComparison.OrdinalIgnoreCase));
        var activator = new TargetActivator(config.Behavior);
        var outcome = await activator.ActivateAsync(route, CancellationToken.None).ConfigureAwait(false);
        Console.WriteLine(
            $"launch: success={outcome.Success} voiceStarted={outcome.VoiceStarted} message={outcome.Message}");
        return outcome.Success ? 0 : 1;
    }

    private static async Task<int> RunAsync(Dictionary<string, string?> options)
    {
        var config = LoadConfig(options);
        var errors = ConfigValidator.Validate(config);
        if (errors.Count > 0)
        {
            Console.Error.WriteLine("設定エラー: " + string.Join(" / ", errors));
            return 1;
        }

        var device = config.Listening.Device.Equals("default", StringComparison.OrdinalIgnoreCase)
            ? -1
            : int.Parse(config.Listening.Device, CultureInfo.InvariantCulture);
        using var recognizer = new WindowsSpeechRecognizer(config.Routes);
        var activator = new TargetActivator(config.Behavior);
        await using var coordinator = new WakeCoordinator(
            config,
            () => new NaudioCapture(device, config.Microphone.FrameMs),
            recognizer,
            activator,
            System.Media.SystemSounds.Asterisk.Play);
        coordinator.StatusChanged += (_, status) =>
            Console.WriteLine($"[{status.At:HH:mm:ss}] {status.State}: {status.Message}");
        coordinator.UtteranceRouted += (_, trace) =>
            Console.WriteLine(
                $"[route] {trace.Resolution.Route?.Id ?? (trace.Resolution.Ambiguous ? "(ambiguous)" : "(none)")} " +
                $"{trace.PhraseEndToRoute.TotalMilliseconds:0}ms text={trace.Resolution.RecognizedText} " +
                $"confidence={trace.Resolution.Confidence}");

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            stop.Cancel();
        };

        await coordinator.StartAsync(stop.Token).ConfigureAwait(false);
        Console.WriteLine("待ち受け中（Ctrl+C で停止）");
        try
        {
            await Task.Delay(Timeout.Infinite, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        await coordinator.StopAsync().ConfigureAwait(false);
        return 0;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine("不明なコマンド: " + command);
        PrintHelp();
        return 1;
    }

    private static byte[] ReadPcm16kMono(string path)
    {
        using var reader = new WaveFileReader(path);
        if (reader.WaveFormat.SampleRate != WakeDetector.SampleRate
            || reader.WaveFormat.BitsPerSample != 16
            || reader.WaveFormat.Channels != 1)
        {
            throw new InvalidDataException(
                "WAV は 16000 Hz / 16 bit / mono にしてください（現在: "
                + reader.WaveFormat + "）。");
        }

        using var memory = new MemoryStream();
        reader.CopyTo(memory);
        return memory.ToArray();
    }

    private static byte[] AppendSilence(byte[] pcm, int milliseconds)
    {
        var bytes = (int)(WakeDetector.BytesPerSecond * (milliseconds / 1000.0));
        var result = new byte[pcm.Length + bytes];
        Buffer.BlockCopy(pcm, 0, result, 0, pcm.Length);
        return result;
    }

    private sealed class TraceCollector
    {
        public UtteranceAudio? Utterance { get; set; }
    }
}
