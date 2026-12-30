using AgentWake.Core.Configuration;
using AgentWake.Core.Audio;
using AgentWake.Core.Launching;
using AgentWake.Core.Wake;

namespace AgentWake.Tests;

public sealed class FakeCapture : IAudioCapture
{
    public bool IsRunning { get; private set; }
    public event EventHandler<AudioDataEventArgs>? DataAvailable;
    public event EventHandler<AudioCaptureErrorEventArgs>? CaptureError;
    public int StartCount { get; private set; }
    public int StopCount { get; private set; }
    public bool Disposed { get; private set; }

    public void Start()
    {
        StartCount++;
        IsRunning = true;
    }

    public void Stop()
    {
        StopCount++;
        IsRunning = false;
    }

    public void Emit(byte[] pcm) => DataAvailable?.Invoke(this, new AudioDataEventArgs(pcm));
    public void Fail(Exception exception) => CaptureError?.Invoke(this, new AudioCaptureErrorEventArgs(exception));

    public void Dispose()
    {
        Disposed = true;
        IsRunning = false;
    }
}

public sealed class FakeRecognizer : ISpeechRecognizer
{
    public Queue<IReadOnlyList<PhraseMatch>> Results { get; } = new();
    public bool CanRecognize { get; set; } = true;
    public IReadOnlyList<string> UnavailableCultures { get; set; } = Array.Empty<string>();
    public int Calls { get; private set; }
    public Func<IReadOnlyList<PhraseMatch>>? Fallback { get; set; }

    public Task<IReadOnlyList<PhraseMatch>> RecognizeAsync(byte[] pcm, CancellationToken cancellationToken)
    {
        Calls++;
        var result = Results.Count > 0 ? Results.Dequeue() : Fallback?.Invoke() ?? Array.Empty<PhraseMatch>();
        return Task.FromResult(result);
    }

    public void Dispose() { }
}

public sealed class FakeActivator : ITargetActivator
{
    public List<RouteConfig> Activated { get; } = new();
    public LaunchOutcome Outcome { get; set; } = new(true, false, "ok");

    public Task<LaunchOutcome> ActivateAsync(RouteConfig route, CancellationToken cancellationToken)
    {
        Activated.Add(route);
        return Task.FromResult(Outcome);
    }
}

public class WakeCoordinatorTests
{
    private static AppConfig Config()
    {
        var config = ConfigStore.CreateDefault();
        config.Listening.CooldownMs = 0;
        config.Microphone.ReleaseDelayMs = 0;
        return config;
    }

    private static async Task<WakeTrace> WaitForRouteAsync(WakeCoordinator coordinator, Func<Task<WakeTrace?>> wait)
    {
        var waitTask = wait();
        var completed = await Task.WhenAny(waitTask, Task.Delay(3000));
        Assert.True(completed == waitTask, "Timed out waiting for an utterance to be routed.");
        var trace = await waitTask;
        Assert.NotNull(trace);
        return trace!;
    }

    private static void Speak(TestFakeHandle handle)
    {
        for (var i = 0; i < 15; i++)
        {
            handle.Capture.Emit(TestAudio.Frame(0.5));
        }

        for (var i = 0; i < 30; i++)
        {
            handle.Capture.Emit(TestAudio.Silence());
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(3);
        while (!condition() && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private sealed class TestFakeHandle
    {
        public TestFakeHandle(FakeCapture capture, FakeRecognizer recognizer, FakeActivator activator, WakeCoordinator coordinator)
        {
            Capture = capture;
            Recognizer = recognizer;
            Activator = activator;
            Coordinator = coordinator;
        }

        public FakeCapture Capture { get; }
        public FakeRecognizer Recognizer { get; }
        public FakeActivator Activator { get; }
        public WakeCoordinator Coordinator { get; }
    }

    private static TestFakeHandle Create(AppConfig? config = null, Action? readyFeedback = null)
    {
        config ??= Config();
        var capture = new FakeCapture();
        var recognizer = new FakeRecognizer();
        var activator = new FakeActivator();
        var coordinator = new WakeCoordinator(config, () => capture, recognizer, activator, readyFeedback);
        return new TestFakeHandle(capture, recognizer, activator, coordinator);
    }

    [Fact]
    public async Task FeedbackSoundPlaysOnlyForRoutedPhrase()
    {
        var config = Config();
        config.Listening.FeedbackSound = true;
        var plays = 0;
        var handle = Create(config, () => plays++);
        handle.Recognizer.Results.Enqueue(Array.Empty<PhraseMatch>());
        handle.Recognizer.Results.Enqueue([new PhraseMatch("ハロードット", "ja-JP", 0.9)]);
        var traces = new System.Collections.Concurrent.ConcurrentQueue<WakeTrace>();
        handle.Coordinator.UtteranceRouted += (_, trace) => traces.Enqueue(trace);

        await handle.Coordinator.StartAsync();
        Speak(handle);
        await WaitUntilAsync(() => traces.Count == 1);
        await WaitUntilAsync(() => handle.Coordinator.Status.State == WakeState.Listening);
        Assert.Equal(0, plays);

        Speak(handle);
        await WaitUntilAsync(() => traces.Count == 2);

        Assert.Equal(1, plays);
        Assert.NotNull(traces.Last().Resolution.Route);
    }

    [Fact]
    public async Task RecognizesPhraseAndActivatesRoute()
    {
        var handle = Create();
        handle.Recognizer.Results.Enqueue([new PhraseMatch("ハロードット", "ja-JP", 0.9)]);
        var routed = new TaskCompletionSource<WakeTrace?>();
        handle.Coordinator.UtteranceRouted += (_, trace) => routed.TrySetResult(trace);

        await handle.Coordinator.StartAsync();
        Speak(handle);
        var trace = await WaitForRouteAsync(handle.Coordinator, () => routed.Task);

        Assert.Equal("dots", trace.Resolution.Route?.Id);
        Assert.Single(handle.Activator.Activated);
        Assert.True(handle.Capture.StopCount >= 1);
    }

    [Fact]
    public async Task UnrecognizedUtteranceIsNotActivated()
    {
        var handle = Create();
        handle.Recognizer.Results.Enqueue(Array.Empty<PhraseMatch>());
        var routed = new TaskCompletionSource<WakeTrace?>();
        handle.Coordinator.UtteranceRouted += (_, trace) => routed.TrySetResult(trace);

        await handle.Coordinator.StartAsync();
        Speak(handle);
        var trace = await WaitForRouteAsync(handle.Coordinator, () => routed.Task);

        Assert.Null(trace.Resolution.Route);
        Assert.Empty(handle.Activator.Activated);
    }

    [Fact]
    public async Task StartWhileListeningIsNoOp()
    {
        var handle = Create();
        await handle.Coordinator.StartAsync();
        await handle.Coordinator.StartAsync();
        Assert.Equal(1, handle.Capture.StartCount);
    }

    [Fact]
    public async Task StopReleasesCaptureAndResumeStartsAgain()
    {
        var handle = Create();
        await handle.Coordinator.StartAsync();
        await handle.Coordinator.StopAsync();
        Assert.Equal(WakeState.Stopped, handle.Coordinator.Status.State);
        Assert.False(handle.Capture.IsRunning);

        await handle.Coordinator.ResumeAsync();
        Assert.Equal(WakeState.Listening, handle.Coordinator.Status.State);
        Assert.True(handle.Capture.IsRunning);
    }

    [Fact]
    public async Task VoiceStartedPausesListening()
    {
        var handle = Create();
        handle.Recognizer.Results.Enqueue([new PhraseMatch("ハロードット", "ja-JP", 0.9)]);
        handle.Activator.Outcome = new LaunchOutcome(true, true, "voice started");

        await handle.Coordinator.StartAsync();
        Speak(handle);
        await WaitUntilAsync(() => handle.Coordinator.Status.State == WakeState.Paused);
        Assert.Equal("dots", handle.Coordinator.Status.RouteId);
    }

    [Fact]
    public async Task CaptureErrorPublishesErrorAndReleasesMic()
    {
        var handle = Create();
        await handle.Coordinator.StartAsync();
        handle.Capture.Fail(new InvalidOperationException("device removed"));
        await WaitUntilAsync(() => handle.Coordinator.Status.State == WakeState.Error);
        Assert.Contains("device removed", handle.Coordinator.Status.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidConfigDoesNotStart()
    {
        var config = Config();
        config.Routes.Clear();
        var handle = Create(config);
        await handle.Coordinator.StartAsync();
        Assert.Equal(WakeState.Error, handle.Coordinator.Status.State);
        Assert.Equal(0, handle.Capture.StartCount);
    }

    [Fact]
    public async Task MissingRecognizerDoesNotStart()
    {
        var handle = Create();
        handle.Recognizer.CanRecognize = false;
        await handle.Coordinator.StartAsync();
        Assert.Equal(WakeState.Error, handle.Coordinator.Status.State);
        Assert.Equal(0, handle.Capture.StartCount);
    }
}
