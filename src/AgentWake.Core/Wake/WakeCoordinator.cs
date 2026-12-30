using AgentWake.Core.Audio;
using AgentWake.Core.Configuration;
using AgentWake.Core.Launching;

namespace AgentWake.Core.Wake;

public enum WakeState
{
    Stopped,
    Listening,
    Recognizing,
    Launching,
    Cooldown,
    Paused,
    Error,
}

public sealed record WakeStatus(
    WakeState State,
    string Message,
    string? RouteId,
    DateTimeOffset At);

/// <summary>
/// Timing and outcome of one isolated utterance, for measurement and verification CLIs.
/// </summary>
public sealed record WakeTrace(
    UtteranceAudio Utterance,
    WakeResolution Resolution,
    DateTimeOffset ResolvedAt,
    TimeSpan PhraseEndToRoute);

/// <summary>
/// Owns the microphone lifecycle, voice activity detection, recognition, routing and launch handoff.
/// It stops and disposes capture before recognition and never writes audio anywhere.
/// </summary>
public sealed class WakeCoordinator : IAsyncDisposable
{
    private readonly AppConfig _config;
    private readonly Func<IAudioCapture> _captureFactory;
    private readonly ISpeechRecognizer _recognizer;
    private readonly ITargetActivator _activator;
    private readonly WakeDetector _detector;
    private readonly WakeRouter _router;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _statusLock = new();
    private readonly Action? _readyFeedback;

    private IAudioCapture? _capture;
    private CancellationTokenSource? _runCts;
    private Task? _operationTask;
    private WakeStatus _status = new(WakeState.Stopped, "停止中", null, DateTimeOffset.UtcNow);
    private int _acceptingAudio;
    private bool _disposed;

    public WakeCoordinator(
        AppConfig config,
        Func<IAudioCapture> captureFactory,
        ISpeechRecognizer recognizer,
        ITargetActivator activator,
        Action? readyFeedback = null)
    {
        _config = config;
        _captureFactory = captureFactory;
        _recognizer = recognizer;
        _activator = activator;
        _readyFeedback = readyFeedback;
        _detector = new WakeDetector(config.Microphone);
        _detector.UtteranceReady += OnUtteranceReady;
        _router = new WakeRouter(config.Routes);
    }

    public WakeStatus Status
    {
        get
        {
            lock (_statusLock)
            {
                return _status;
            }
        }
    }

    public event EventHandler<WakeStatus>? StatusChanged;

    /// <summary>Raised after each utterance is routed, before any launch is attempted.</summary>
    public event EventHandler<WakeTrace>? UtteranceRouted;

    /// <summary>Starts or resumes listening. Calling it while already listening is a no-op.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (Status.State is WakeState.Listening or WakeState.Recognizing or WakeState.Launching or WakeState.Cooldown)
            {
                return;
            }

            if (_operationTask is { IsCompleted: false })
            {
                return;
            }

            var validationErrors = ConfigValidator.Validate(_config);
            if (validationErrors.Count > 0)
            {
                SetStatus(WakeState.Error, "設定エラー: " + string.Join(" / ", validationErrors));
                return;
            }

            if (!_recognizer.CanRecognize)
            {
                SetStatus(WakeState.Error, "利用可能な音声認識エンジンがありません。Windows の言語と音声認識を確認してください。");
                return;
            }

            if (Status.State != WakeState.Paused || _runCts is null || _runCts.IsCancellationRequested)
            {
                _runCts?.Cancel();
                _runCts?.Dispose();
                _runCts = new CancellationTokenSource();
            }

            StartCaptureLocked(_runCts.Token);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        return StartAsync(cancellationToken);
    }

    public async Task StopAsync()
    {
        IAudioCapture? capture;
        Task? operation;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _runCts?.Cancel();
            capture = DetachCaptureLocked();
            operation = _operationTask;
            SetStatus(WakeState.Stopped, "停止中");
        }
        finally
        {
            _gate.Release();
        }

        DisposeCapture(capture);
        if (operation is not null)
        {
            try
            {
                await operation.ConfigureAwait(false);
            }
            catch
            {
                // The operation observes cancellation and reports its own status.
            }
        }
    }

    private void StartCaptureLocked(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _detector.Reset();
        IAudioCapture? capture = null;
        try
        {
            capture = _captureFactory();
            capture.DataAvailable += OnDataAvailable;
            capture.CaptureError += OnCaptureError;
            _capture = capture;
            Interlocked.Exchange(ref _acceptingAudio, 1);
            capture.Start();
            var warning = _recognizer.UnavailableCultures.Count == 0
                ? ""
                : "（認識できない言語: " + string.Join(", ", _recognizer.UnavailableCultures) + "）";
            SetStatus(WakeState.Listening, "待機中" + warning);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Interlocked.Exchange(ref _acceptingAudio, 0);
            if (capture is not null)
            {
                Unsubscribe(capture);
                if (ReferenceEquals(_capture, capture))
                {
                    _capture = null;
                }

                DisposeCapture(capture);
            }

            SetStatus(WakeState.Error, "マイクを開始できません: " + exception.Message);
        }
    }

    private void OnDataAvailable(object? sender, AudioDataEventArgs eventArgs)
    {
        if (Volatile.Read(ref _acceptingAudio) != 1)
        {
            return;
        }

        if (!ReferenceEquals(sender, _capture))
        {
            return;
        }

        _detector.AcceptAudio(eventArgs.Pcm);
    }

    private void OnUtteranceReady(object? sender, UtteranceAudio utterance)
    {
        if (Interlocked.Exchange(ref _acceptingAudio, 0) != 1)
        {
            return;
        }

        if (_operationTask is { IsCompleted: false })
        {
            Interlocked.Exchange(ref _acceptingAudio, 1);
            return;
        }

        var token = _runCts?.Token ?? CancellationToken.None;
        if (token.IsCancellationRequested)
        {
            return;
        }

        _operationTask = ProcessUtteranceAsync(utterance, token);
    }

    private async Task ProcessUtteranceAsync(UtteranceAudio utterance, CancellationToken token)
    {
        IAudioCapture? capture = null;
        try
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                capture = DetachCaptureLocked();
                SetStatus(WakeState.Recognizing, "発話を認識しています。");
            }
            finally
            {
                _gate.Release();
            }

            DisposeCapture(capture);
            capture = null;

            if (_config.Microphone.ReleaseDelayMs > 0)
            {
                await Task.Delay(_config.Microphone.ReleaseDelayMs, token).ConfigureAwait(false);
            }

            var matches = await _recognizer.RecognizeAsync(utterance.Pcm, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var resolvedAt = DateTimeOffset.UtcNow;
            var resolution = _router.Resolve(
                matches,
                _config.Listening.ConfidenceThreshold,
                _config.Listening.AmbiguityMargin);
            UtteranceRouted?.Invoke(
                this,
                new WakeTrace(utterance, resolution, resolvedAt, resolvedAt - utterance.EndedAt));

            if (resolution.Route is null)
            {
                var message = resolution.Ambiguous
                    ? "フレーズが曖昧でした: " + string.Join(", ", resolution.CandidateRoutes)
                    : "フレーズを認識できませんでした。";
                SetStatusIfActive(token, WakeState.Cooldown, message);
                await CooldownAndResumeAsync(token).ConfigureAwait(false);
                return;
            }

            var route = resolution.Route;
            if (_config.Listening.FeedbackSound)
            {
                try
                {
                    _readyFeedback?.Invoke();
                }
                catch
                {
                    // A feedback sound must never block the wake action.
                }
            }

            SetStatusIfActive(token, WakeState.Launching, "起動しています: " + route.Id, route.Id);
            var outcome = await _activator.ActivateAsync(route, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            if (!outcome.Success)
            {
                SetStatusIfActive(token, WakeState.Error, outcome.Message, route.Id);
                await CooldownAndResumeAsync(token).ConfigureAwait(false);
                return;
            }

            if (outcome.VoiceStarted)
            {
                SetStatusIfActive(
                    token,
                    WakeState.Paused,
                    outcome.Message + " 会話が終わったらトレイから「再開」してください。",
                    route.Id);
                return;
            }

            SetStatusIfActive(token, WakeState.Cooldown, outcome.Message, route.Id);
            await CooldownAndResumeAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // StopAsync publishes the Stopped state once cancellation is observed.
        }
        catch (Exception exception)
        {
            if (!token.IsCancellationRequested)
            {
                SetStatusIfActive(token, WakeState.Error, "エラー: " + exception.Message);
            }
        }
        finally
        {
            DisposeCapture(capture);
        }
    }

    private async Task CooldownAndResumeAsync(CancellationToken token)
    {
        var cooldown = _config.Listening.CooldownMs;
        if (cooldown > 0)
        {
            await Task.Delay(cooldown, token).ConfigureAwait(false);
        }

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            StartCaptureLocked(token);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnCaptureError(object? sender, AudioCaptureErrorEventArgs eventArgs)
    {
        if (!ReferenceEquals(sender, _capture))
        {
            return;
        }

        Interlocked.Exchange(ref _acceptingAudio, 0);
        _ = HandleCaptureErrorAsync(eventArgs.Exception);
    }

    private async Task HandleCaptureErrorAsync(Exception exception)
    {
        IAudioCapture? capture;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _runCts?.Cancel();
            capture = DetachCaptureLocked();
            SetStatus(WakeState.Error, "マイクエラー: " + exception.Message);
        }
        finally
        {
            _gate.Release();
        }

        DisposeCapture(capture);
    }

    private IAudioCapture? DetachCaptureLocked()
    {
        Interlocked.Exchange(ref _acceptingAudio, 0);
        var capture = _capture;
        _capture = null;
        if (capture is not null)
        {
            Unsubscribe(capture);
        }

        return capture;
    }

    private void Unsubscribe(IAudioCapture capture)
    {
        capture.DataAvailable -= OnDataAvailable;
        capture.CaptureError -= OnCaptureError;
    }

    private static void DisposeCapture(IAudioCapture? capture)
    {
        if (capture is null)
        {
            return;
        }

        try
        {
            capture.Stop();
        }
        catch
        {
            // Disposal must continue even when the endpoint has already disappeared.
        }

        capture.Dispose();
    }

    private void SetStatus(WakeState state, string message, string? routeId = null)
    {
        WakeStatus status;
        lock (_statusLock)
        {
            status = new WakeStatus(state, message, routeId, DateTimeOffset.UtcNow);
            _status = status;
        }

        StatusChanged?.Invoke(this, status);
    }

    private void SetStatusIfActive(CancellationToken token, WakeState state, string message, string? routeId = null)
    {
        if (token.IsCancellationRequested)
        {
            return;
        }

        SetStatus(state, message, routeId);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _recognizer.Dispose();
        _gate.Dispose();
    }
}
