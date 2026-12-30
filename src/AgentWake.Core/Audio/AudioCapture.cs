using NAudio.Wave;

namespace AgentWake.Core.Audio;

public sealed record MicrophoneDevice(int DeviceNumber, string Name, int Channels)
{
    public string DisplayName => DeviceNumber < 0
        ? "既定のマイク (" + Name + ")"
        : $"{DeviceNumber}: {Name} ({Channels}ch)";
}

public sealed class AudioDataEventArgs : EventArgs
{
    public AudioDataEventArgs(byte[] pcm)
    {
        Pcm = pcm;
    }

    public byte[] Pcm { get; }
}

public sealed class AudioCaptureErrorEventArgs : EventArgs
{
    public AudioCaptureErrorEventArgs(Exception exception)
    {
        Exception = exception;
    }

    public Exception Exception { get; }
}

/// <summary>
/// Capture abstraction so the coordinator can be tested without a real microphone.
/// </summary>
public interface IAudioCapture : IDisposable
{
    bool IsRunning { get; }
    event EventHandler<AudioDataEventArgs>? DataAvailable;
    event EventHandler<AudioCaptureErrorEventArgs>? CaptureError;
    void Start();
    void Stop();
}

/// <summary>
/// NAudio WaveInEvent capture at 16 kHz, 16-bit, mono, the format required by the wake detector.
/// </summary>
public sealed class NaudioCapture : IAudioCapture
{
    private readonly WaveInEvent _waveIn;
    private bool _disposed;

    public NaudioCapture(int deviceNumber, int frameMs)
    {
        _waveIn = new WaveInEvent
        {
            DeviceNumber = deviceNumber,
            WaveFormat = new WaveFormat(Wake.WakeDetector.SampleRate, 16, 1),
            BufferMilliseconds = frameMs,
            NumberOfBuffers = 3,
        };
        _waveIn.DataAvailable += OnDataAvailable;
        _waveIn.RecordingStopped += OnRecordingStopped;
    }

    public bool IsRunning { get; private set; }

    public event EventHandler<AudioDataEventArgs>? DataAvailable;
    public event EventHandler<AudioCaptureErrorEventArgs>? CaptureError;

    public static IReadOnlyList<MicrophoneDevice> GetDevices()
    {
        var devices = new List<MicrophoneDevice>();
        var count = WaveInEvent.DeviceCount;
        for (var index = 0; index < count; index++)
        {
            var capabilities = WaveInEvent.GetCapabilities(index);
            devices.Add(new MicrophoneDevice(index, capabilities.ProductName, capabilities.Channels));
        }

        return devices;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRunning)
        {
            return;
        }

        _waveIn.StartRecording();
        IsRunning = true;
    }

    public void Stop()
    {
        if (_disposed || !IsRunning)
        {
            return;
        }

        IsRunning = false;
        try
        {
            _waveIn.StopRecording();
        }
        catch (Exception exception)
        {
            CaptureError?.Invoke(this, new AudioCaptureErrorEventArgs(exception));
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs args)
    {
        if (args.BytesRecorded == 0)
        {
            return;
        }

        var copy = new byte[args.BytesRecorded];
        Buffer.BlockCopy(args.Buffer, 0, copy, 0, args.BytesRecorded);
        DataAvailable?.Invoke(this, new AudioDataEventArgs(copy));
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs args)
    {
        IsRunning = false;
        if (args.Exception is not null)
        {
            CaptureError?.Invoke(this, new AudioCaptureErrorEventArgs(args.Exception));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _waveIn.DataAvailable -= OnDataAvailable;
        _waveIn.RecordingStopped -= OnRecordingStopped;
        try
        {
            _waveIn.StopRecording();
        }
        catch
        {
            // Disposal is best-effort when the audio endpoint has already disappeared.
        }

        _waveIn.Dispose();
    }
}
