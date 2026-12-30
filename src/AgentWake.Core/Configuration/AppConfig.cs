using System.IO;
using System.Text.Json;

namespace AgentWake.Core.Configuration;

/// <summary>
/// User-editable settings for agent-wake. The same shape is stored on disk as JSON.
/// </summary>
public sealed class AppConfig
{
    public int Version { get; set; } = 1;
    public ListeningConfig Listening { get; set; } = new();
    public MicrophoneConfig Microphone { get; set; } = new();
    public List<RouteConfig> Routes { get; set; } = new();
    public BehaviorConfig Behavior { get; set; } = new();

    /// <summary>Deep copy for editing in the settings UI without mutating the live config.</summary>
    public AppConfig Clone()
    {
        return new AppConfig
        {
            Version = Version,
            Listening = new ListeningConfig
            {
                Enabled = Listening.Enabled,
                Device = Listening.Device,
                CooldownMs = Listening.CooldownMs,
                ConfidenceThreshold = Listening.ConfidenceThreshold,
                AmbiguityMargin = Listening.AmbiguityMargin,
                FeedbackSound = Listening.FeedbackSound,
            },
            Microphone = new MicrophoneConfig
            {
                FrameMs = Microphone.FrameMs,
                RmsThreshold = Microphone.RmsThreshold,
                SpeechStartFrames = Microphone.SpeechStartFrames,
                SilenceMs = Microphone.SilenceMs,
                PreRollMs = Microphone.PreRollMs,
                MinSpeechMs = Microphone.MinSpeechMs,
                MaxSpeechMs = Microphone.MaxSpeechMs,
                TrailingSilenceMs = Microphone.TrailingSilenceMs,
                ReleaseDelayMs = Microphone.ReleaseDelayMs,
            },
            Routes = Routes.Select(route => new RouteConfig
            {
                Id = route.Id,
                Culture = route.Culture,
                Phrases = route.Phrases.Select(phrase => new PhraseConfig
                {
                    Text = phrase.Text,
                    Culture = phrase.Culture,
                }).ToList(),
                Target = new TargetConfig
                {
                    Type = route.Target.Type,
                    Value = route.Target.Value,
                },
                Voice = new VoiceConfig
                {
                    Mode = route.Voice.Mode,
                },
            }).ToList(),
            Behavior = new BehaviorConfig
            {
                StartListeningOnStartup = Behavior.StartListeningOnStartup,
                LaunchTimeoutSeconds = Behavior.LaunchTimeoutSeconds,
                DotTimeoutSeconds = Behavior.DotTimeoutSeconds,
                DotPollMilliseconds = Behavior.DotPollMilliseconds,
            },
        };
    }
}

public sealed class ListeningConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>"default" or a zero-based device number from the microphone list.</summary>
    public string Device { get; set; } = "default";

    public int CooldownMs { get; set; } = 3000;

    /// <summary>Minimum SpeechRecognitionEngine.Result.Confidence. 0 accepts every grammar match.</summary>
    public double ConfidenceThreshold { get; set; }

    /// <summary>
    /// When two different routes both have a candidate above the threshold, the best one must
    /// lead the runner-up by at least this margin. Otherwise the utterance is treated as ambiguous.
    /// </summary>
    public double AmbiguityMargin { get; set; } = 0.10;

    public bool FeedbackSound { get; set; } = true;
}

public sealed class MicrophoneConfig
{
    public int FrameMs { get; set; } = 20;

    /// <summary>RMS normalized to 0..1. Raise this in a noisy room.</summary>
    public double RmsThreshold { get; set; } = 0.01;

    public int SpeechStartFrames { get; set; } = 3;
    public int SilenceMs { get; set; } = 300;
    public int PreRollMs { get; set; } = 200;
    public int MinSpeechMs { get; set; } = 200;
    public int MaxSpeechMs { get; set; } = 8000;

    /// <summary>Silence appended after a detected utterance before recognition.</summary>
    public int TrailingSilenceMs { get; set; } = 300;

    /// <summary>Time given to the audio stack to release the microphone before launching.</summary>
    public int ReleaseDelayMs { get; set; } = 250;
}

public sealed class RouteConfig
{
    public string Id { get; set; } = "";
    public string Culture { get; set; } = "ja-JP";
    public List<PhraseConfig> Phrases { get; set; } = new();
    public TargetConfig Target { get; set; } = new();
    public VoiceConfig Voice { get; set; } = new();
}

public sealed class PhraseConfig
{
    public string Text { get; set; } = "";

    /// <summary>Optional BCP-47 language tag. Defaults to the route culture.</summary>
    public string? Culture { get; set; }
}

public sealed class TargetConfig
{
    /// <summary>"app" or "url".</summary>
    public string Type { get; set; } = "app";

    /// <summary>An app user model ID, a fully-qualified .exe path, or an http(s) URL.</summary>
    public string Value { get; set; } = "";
}

public sealed class VoiceConfig
{
    /// <summary>auto, dictation, conversation, or launch_only.</summary>
    public string Mode { get; set; } = "auto";
}

public sealed class BehaviorConfig
{
    public bool StartListeningOnStartup { get; set; } = true;
    public int LaunchTimeoutSeconds { get; set; } = 15;
    public int DotTimeoutSeconds { get; set; } = 10;
    public int DotPollMilliseconds { get; set; } = 250;
}

public static class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string DefaultConfigPath()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "agent-wake",
            "config.json");
    }

    public static AppConfig LoadOrCreateDefault(string? path = null)
    {
        path ??= DefaultConfigPath();
        if (!File.Exists(path))
        {
            var created = CreateDefault();
            Save(path, created);
            return created;
        }

        return Load(path);
    }

    public static AppConfig Load(string path)
    {
        var json = File.ReadAllText(path);
        var config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions)
            ?? throw new InvalidDataException("設定ファイルが空です。");
        return config;
    }

    public static void Save(string path, AppConfig config)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(config, JsonOptions);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, json);
        File.Move(temporary, path, overwrite: true);
    }

    public static AppConfig CreateDefault()
    {
        return new AppConfig
        {
            Listening = new ListeningConfig
            {
                Enabled = true,
                Device = "default",
                CooldownMs = 3000,
                ConfidenceThreshold = 0,
                AmbiguityMargin = 0.10,
                FeedbackSound = true,
            },
            Microphone = new MicrophoneConfig(),
            Routes =
            {
                new RouteConfig
                {
                    Id = "dots",
                    Culture = "ja-JP",
                    Phrases =
                    {
                        new PhraseConfig { Text = "ハロードット" },
                        new PhraseConfig { Text = "Hey Dot", Culture = "en-US" },
                    },
                    Target = new TargetConfig
                    {
                        Type = "app",
                        Value = KnownTargets.DotsAppUserModelId,
                    },
                    Voice = new VoiceConfig { Mode = "auto" },
                },
                new RouteConfig
                {
                    Id = "muse",
                    Culture = "ja-JP",
                    Phrases =
                    {
                        new PhraseConfig { Text = "ハローミューズ" },
                        new PhraseConfig { Text = "Hey Muse", Culture = "en-US" },
                    },
                    Target = new TargetConfig
                    {
                        Type = "app",
                        Value = KnownTargets.MuseAppUserModelId,
                    },
                    Voice = new VoiceConfig { Mode = "launch_only" },
                },
            },
            Behavior = new BehaviorConfig(),
        };
    }
}

public static class KnownTargets
{
    public const string DotsAppUserModelId = "OpenAI.Codex_2p2nqsd0c76g0!App";
    public const string MuseAppUserModelId = "Facebook.Muse_8xx8rvfyw5nnt!App";

    public const string DotsProcessName = "ChatGPT";
    public const string MuseProcessName = "Muse.Root";
}
