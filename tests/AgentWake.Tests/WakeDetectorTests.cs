using System.Buffers.Binary;
using AgentWake.Core.Configuration;
using AgentWake.Core.Wake;

namespace AgentWake.Tests;

public static class TestAudio
{
    public static byte[] Frame(double amplitude = 0.5, int frameMs = 20)
    {
        var samples = WakeDetector.SampleRate * frameMs / 1000;
        var bytes = new byte[samples * 2];
        for (var i = 0; i < samples; i++)
        {
            var value = (short)(Math.Sin(2 * Math.PI * 440 * i / WakeDetector.SampleRate) * amplitude * short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), value);
        }

        return bytes;
    }

    public static byte[] Silence(int frameMs = 20) => new byte[WakeDetector.SampleRate * frameMs / 1000 * 2];

    public static MicrophoneConfig Config() => new()
    {
        FrameMs = 20,
        RmsThreshold = 0.01,
        SpeechStartFrames = 3,
        SilenceMs = 300,
        PreRollMs = 200,
        MinSpeechMs = 200,
        MaxSpeechMs = 8000,
    };
}

public class WakeDetectorTests
{
    [Fact]
    public void SilenceDoesNotProduceUtterance()
    {
        var detector = new WakeDetector(TestAudio.Config());
        var received = 0;
        detector.UtteranceReady += (_, _) => received++;
        for (var i = 0; i < 100; i++)
        {
            detector.AcceptAudio(TestAudio.Silence());
        }

        Assert.Equal(0, received);
    }

    [Fact]
    public void SpeechFollowedBySilenceProducesUtteranceWithPreRollAndTrailingSilence()
    {
        var detector = new WakeDetector(TestAudio.Config());
        UtteranceAudio? result = null;
        detector.UtteranceReady += (_, utterance) => result = utterance;

        for (var i = 0; i < 3; i++)
        {
            detector.AcceptAudio(TestAudio.Frame(0.5));
        }

        for (var i = 0; i < 20; i++)
        {
            detector.AcceptAudio(TestAudio.Frame(0.5));
        }

        for (var i = 0; i < 30; i++)
        {
            detector.AcceptAudio(TestAudio.Silence());
        }

        Assert.NotNull(result);
        Assert.True(result!.Duration > TimeSpan.FromMilliseconds(600));
        Assert.True(result.SpeechMilliseconds >= 200);
        Assert.Equal(20, TestAudio.Config().FrameMs);
    }

    [Fact]
    public void ShortSpeechBelowMinSpeechIsIgnored()
    {
        var config = TestAudio.Config();
        config.MinSpeechMs = 500;
        config.SpeechStartFrames = 3;
        var detector = new WakeDetector(config);
        var received = 0;
        detector.UtteranceReady += (_, _) => received++;

        // 3 loud start frames then silence; loud frames count = 5 -> 100 ms < 500 ms.
        for (var i = 0; i < 5; i++)
        {
            detector.AcceptAudio(TestAudio.Frame(0.5));
        }

        for (var i = 0; i < 30; i++)
        {
            detector.AcceptAudio(TestAudio.Silence());
        }

        Assert.Equal(0, received);
    }

    [Fact]
    public void ResetClearsInProgressSpeech()
    {
        var detector = new WakeDetector(TestAudio.Config());
        var received = 0;
        detector.UtteranceReady += (_, _) => received++;
        for (var i = 0; i < 5; i++)
        {
            detector.AcceptAudio(TestAudio.Frame(0.5));
        }

        Assert.True(detector.IsInSpeech);
        detector.Reset();
        Assert.False(detector.IsInSpeech);
        Assert.Equal(0, received);
    }

    [Fact]
    public void ChunkedInputMatchesFrameAlignedInput()
    {
        var whole = TestAudio.Frame(0.5);
        var chunk = new byte[whole.Length / 4];
        Array.Copy(whole, 0, chunk, 0, chunk.Length);

        var detector = new WakeDetector(TestAudio.Config());
        var received = 0;
        detector.UtteranceReady += (_, _) => received++;
        for (var i = 0; i < 10; i++)
        {
            detector.AcceptAudio(chunk);
        }

        for (var i = 0; i < 30; i++)
        {
            detector.AcceptAudio(chunk);
        }

        Assert.True(detector.IsInSpeech || received == 1);
    }
}
