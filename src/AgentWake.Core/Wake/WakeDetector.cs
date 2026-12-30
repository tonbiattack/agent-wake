using System.Buffers.Binary;
using AgentWake.Core.Configuration;

namespace AgentWake.Core.Wake;

public sealed record UtteranceAudio(
    byte[] Pcm,
    TimeSpan Duration,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    int SpeechMilliseconds);

/// <summary>
/// Energy-based voice activity detector for 16 kHz, 16-bit, mono PCM.
/// It only wakes on speech-like loudness; it is not a keyword detector by itself.
/// </summary>
public sealed class WakeDetector
{
    public const int SampleRate = 16_000;
    public const int BytesPerSample = 2;
    public const int BytesPerSecond = SampleRate * BytesPerSample;

    private readonly MicrophoneConfig _config;
    private readonly int _frameBytes;
    private readonly List<byte[]> _preRoll = new();
    private readonly byte[] _carry;
    private int _carryLength;
    private List<byte[]>? _utteranceFrames;
    private int _consecutiveLoudFrames;
    private int _silenceFrames;
    private int _loudFrames;
    private int _consecutiveQuietFrames;
    private DateTimeOffset _startedAt;
    private bool _ignoreUntilSilence;
    private long _frameIndex;

    public WakeDetector(MicrophoneConfig config)
    {
        _config = config;
        _frameBytes = (int)Math.Round(BytesPerSecond * (config.FrameMs / 1000.0));
        _carry = new byte[_frameBytes];
    }

    public event EventHandler? SpeechStarted;
    public event EventHandler<UtteranceAudio>? UtteranceReady;

    public bool IsInSpeech => _utteranceFrames is not null;

    public void Reset()
    {
        _preRoll.Clear();
        _utteranceFrames = null;
        _carryLength = 0;
        _consecutiveLoudFrames = 0;
        _silenceFrames = 0;
        _loudFrames = 0;
        _consecutiveQuietFrames = 0;
        _ignoreUntilSilence = false;
        _frameIndex = 0;
    }

    /// <summary>
    /// Feeds arbitrary-sized PCM chunks. Partial frames are carried over to the next call.
    /// </summary>
    public void AcceptAudio(ReadOnlySpan<byte> pcm)
    {
        var offset = 0;
        if (_carryLength > 0)
        {
            var take = Math.Min(_frameBytes - _carryLength, pcm.Length);
            pcm[..take].CopyTo(_carry.AsSpan(_carryLength));
            _carryLength += take;
            offset += take;
            if (_carryLength == _frameBytes)
            {
                ProcessFrame(_carry);
                _carryLength = 0;
            }
        }

        while (pcm.Length - offset >= _frameBytes)
        {
            ProcessFrame(pcm.Slice(offset, _frameBytes).ToArray());
            offset += _frameBytes;
        }

        if (offset < pcm.Length)
        {
            pcm[offset..].CopyTo(_carry);
            _carryLength = pcm.Length - offset;
        }
    }

    private void ProcessFrame(byte[] frame)
    {
        _frameIndex++;
        var now = DateTimeOffset.UtcNow;

        if (_utteranceFrames is null)
        {
            if (_ignoreUntilSilence)
            {
                if (IsLoud(frame))
                {
                    _consecutiveQuietFrames = 0;
                }
                else
                {
                    _consecutiveQuietFrames++;
                    if (_consecutiveQuietFrames * _config.FrameMs >= _config.SilenceMs)
                    {
                        _ignoreUntilSilence = false;
                        _consecutiveQuietFrames = 0;
                    }
                }

                return;
            }

            AddToPreRoll(frame);
            if (IsLoud(frame))
            {
                _consecutiveLoudFrames++;
            }
            else
            {
                _consecutiveLoudFrames = 0;
            }

            if (_consecutiveLoudFrames < _config.SpeechStartFrames)
            {
                return;
            }

            _utteranceFrames = new List<byte[]>(_preRoll);
            _startedAt = now.AddMilliseconds(-_preRoll.Count * _config.FrameMs);
            _preRoll.Clear();
            _silenceFrames = 0;
            _loudFrames = _consecutiveLoudFrames;
            _consecutiveLoudFrames = 0;
            SpeechStarted?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            _utteranceFrames.Add(frame);
            if (IsLoud(frame))
            {
                _loudFrames++;
                _silenceFrames = 0;
            }
            else
            {
                _silenceFrames++;
            }

            var totalMs = _utteranceFrames.Count * _config.FrameMs;
            var shouldFinishOnSilence = _silenceFrames * _config.FrameMs >= _config.SilenceMs;
            if (shouldFinishOnSilence || totalMs >= _config.MaxSpeechMs)
            {
                var speechEndedAt = shouldFinishOnSilence
                    ? now.AddMilliseconds(-_silenceFrames * _config.FrameMs)
                    : now;
                FinishUtterance(speechEndedAt, forceStopped: !shouldFinishOnSilence);
            }
        }
    }

    private void FinishUtterance(DateTimeOffset endedAt, bool forceStopped)
    {
        var frames = _utteranceFrames!;
        _utteranceFrames = null;
        var speechMilliseconds = _loudFrames * _config.FrameMs;
        _silenceFrames = 0;
        _loudFrames = 0;

        if (forceStopped)
        {
            _ignoreUntilSilence = true;
            _consecutiveQuietFrames = 0;
        }

        if (speechMilliseconds < _config.MinSpeechMs)
        {
            return;
        }

        var trailingFrames = _config.TrailingSilenceMs / _config.FrameMs;
        var pcm = new byte[(frames.Count + trailingFrames) * _frameBytes];
        var offset = 0;
        foreach (var frame in frames)
        {
            frame.CopyTo(pcm, offset);
            offset += frame.Length;
        }

        var duration = TimeSpan.FromMilliseconds((frames.Count + trailingFrames) * _config.FrameMs);
        UtteranceReady?.Invoke(
            this,
            new UtteranceAudio(pcm, duration, _startedAt, endedAt, speechMilliseconds));
    }

    private void AddToPreRoll(byte[] frame)
    {
        _preRoll.Add(frame);
        var maxFrames = Math.Max(1, _config.PreRollMs / _config.FrameMs);
        while (_preRoll.Count > maxFrames)
        {
            _preRoll.RemoveAt(0);
        }
    }

    private bool IsLoud(byte[] frame)
    {
        if (frame.Length < 2)
        {
            return false;
        }

        double sumSquares = 0;
        var samples = frame.Length / 2;
        for (var i = 0; i < samples; i++)
        {
            var sample = BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(i * 2, 2));
            var value = sample / 32768.0;
            sumSquares += value * value;
        }

        var rms = Math.Sqrt(sumSquares / samples);
        return rms >= _config.RmsThreshold;
    }
}
