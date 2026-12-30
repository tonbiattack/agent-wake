param(
    [string]$Manifest = (Join-Path $PSScriptRoot 'data\tts\manifest.json'),
    [string]$OutputDir = (Join-Path $PSScriptRoot 'results\wsr-realtime'),
    [string]$Language = 'ja',
    [double]$TrailingSilenceSeconds = 1.0,
    [double]$TimeoutSeconds = 4.0
)

$ErrorActionPreference = 'Stop'
$sampleRate = 16000
Add-Type -AssemblyName System.Speech
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
$speechAssembly = [System.Speech.Recognition.SpeechRecognitionEngine].Assembly.Location

$source = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Threading;

public static class WsrPcm
{
    public static byte[] ReadWavPcm(string path)
    {
        byte[] all = File.ReadAllBytes(path);
        if (all.Length < 44 || System.Text.Encoding.ASCII.GetString(all, 0, 4) != "RIFF")
            throw new InvalidDataException("Not a RIFF/WAV file: " + path);

        int position = 12;
        while (position + 8 <= all.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(all, position, 4);
            int size = BitConverter.ToInt32(all, position + 4);
            if (size < 0)
                throw new InvalidDataException("Invalid WAV chunk size: " + path);
            if (id == "data")
            {
                int length = Math.Min(size, all.Length - (position + 8));
                byte[] pcm = new byte[length];
                Buffer.BlockCopy(all, position + 8, pcm, 0, length);
                return pcm;
            }
            position += 8 + size + (size & 1);
        }
        throw new InvalidDataException("No data chunk in WAV: " + path);
    }

    public static byte[] AddTrailingSilence(byte[] pcm, int sampleRate, double seconds)
    {
        if (seconds <= 0)
            return pcm;
        int silenceBytes = ((int)Math.Round(sampleRate * seconds) * 2) & ~1;
        byte[] result = new byte[pcm.Length + silenceBytes];
        Buffer.BlockCopy(pcm, 0, result, 0, pcm.Length);
        return result;
    }

    public static int FindSpeechEndByte(byte[] pcm, int sampleRate, double dbThreshold)
    {
        int frameSamples = sampleRate / 50;
        int hopSamples = sampleRate / 100;
        double threshold = Math.Pow(10.0, dbThreshold / 20.0);
        int lastEndSample = 0;
        int samples = pcm.Length / 2;

        for (int start = 0; start + frameSamples <= samples; start += hopSamples)
        {
            double sum = 0.0;
            for (int i = 0; i < frameSamples; i++)
            {
                short sample = BitConverter.ToInt16(pcm, (start + i) * 2);
                double value = sample / 32768.0;
                sum += value * value;
            }
            double rms = Math.Sqrt(sum / frameSamples);
            if (rms >= threshold)
                lastEndSample = start + frameSamples;
        }
        return Math.Min(pcm.Length, lastEndSample * 2);
    }
}

public sealed class PacedPcmStream : MemoryStream
{
    private readonly byte[] data;
    private readonly int bytesPerSecond;
    private readonly int markerByte;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private double markerTime = -1.0;

    public PacedPcmStream(byte[] data, int bytesPerSecond, int markerByte) : base(data, false)
    {
        this.data = data;
        this.bytesPerSecond = bytesPerSecond;
        this.markerByte = markerByte;
    }

    public double ElapsedSeconds { get { return clock.Elapsed.TotalSeconds; } }
    public double MarkerReachedSeconds { get { return markerTime; } }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (Position >= data.Length)
            return 0;

        int target = (int)Math.Min((long)count, data.Length - Position);
        double due = (Position + target) / (double)bytesPerSecond;
        double wait = due - clock.Elapsed.TotalSeconds;
        if (wait > 0)
            Thread.Sleep((int)Math.Round(wait * 1000.0));

        int bytesRead = base.Read(buffer, offset, count);
        if (markerTime < 0 && markerByte > 0 && Position >= markerByte)
            markerTime = markerByte / (double)bytesPerSecond;
        return bytesRead;
    }
}

public sealed class WsrRealtimeClipResult
{
    public string Text = "";
    public float Confidence;
    public double LatencyMs = double.NaN;
    public bool Recognized;
    public double SpeechEndSeconds = double.NaN;
    public double StreamSeconds = double.NaN;
    public double EventSeconds = double.NaN;
}

public sealed class WsrRealtimeRunner : IDisposable
{
    private readonly SpeechRecognitionEngine engine;
    private readonly ManualResetEventSlim recognized = new ManualResetEventSlim(false);
    private readonly ManualResetEventSlim completed = new ManualResetEventSlim(false);

    public WsrRealtimeRunner(string cultureName, string[] phrases)
    {
        CultureInfo culture = CultureInfo.GetCultureInfo(cultureName);
        engine = new SpeechRecognitionEngine(culture);
        Choices choices = new Choices();
        foreach (string phrase in phrases)
            choices.Add(phrase);
        GrammarBuilder builder = new GrammarBuilder(choices);
        Grammar grammar = new Grammar(builder);
        grammar.Name = "agent-wake-rt";
        engine.LoadGrammar(grammar);
        engine.RecognizeCompleted += delegate(object sender, RecognizeCompletedEventArgs e)
        {
            completed.Set();
        };
    }

    public WsrRealtimeClipResult RunClip(byte[] pcm, int speechEndByte, double timeoutSeconds)
    {
        recognized.Reset();
        completed.Reset();

        WsrRealtimeClipResult result = new WsrRealtimeClipResult();
        int bytesPerSecond = 16000 * 2;
        PacedPcmStream stream = new PacedPcmStream(pcm, bytesPerSecond, speechEndByte);
        string recognizedText = null;
        float confidence = 0.0f;
        double eventAt = double.NaN;

        EventHandler<SpeechRecognizedEventArgs> handler = delegate(object sender, SpeechRecognizedEventArgs e)
        {
            if (recognizedText == null)
            {
                recognizedText = e.Result.Text;
                confidence = e.Result.Confidence;
                eventAt = stream.ElapsedSeconds;
            }
            recognized.Set();
        };

        engine.SpeechRecognized += handler;
        try
        {
            engine.SetInputToAudioStream(
                stream,
                new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            engine.RecognizeAsync(RecognizeMode.Multiple);
            bool gotResult = recognized.Wait(TimeSpan.FromSeconds(timeoutSeconds));
            result.Recognized = gotResult;
            result.Text = recognizedText ?? "";
            result.Confidence = confidence;
            result.SpeechEndSeconds = stream.MarkerReachedSeconds;
            result.StreamSeconds = stream.ElapsedSeconds;
            result.EventSeconds = eventAt;
            if (gotResult && stream.MarkerReachedSeconds >= 0 && eventAt >= stream.MarkerReachedSeconds)
                result.LatencyMs = (eventAt - stream.MarkerReachedSeconds) * 1000.0;
        }
        finally
        {
            try
            {
                engine.RecognizeAsyncCancel();
                completed.Wait(TimeSpan.FromSeconds(2));
            }
            catch (InvalidOperationException)
            {
            }
            engine.SetInputToNull();
            engine.SpeechRecognized -= handler;
            stream.Dispose();
        }
        return result;
    }

    public void Dispose()
    {
        engine.Dispose();
    }
}
'@

$referenceAssemblies = @(Get-ChildItem (Join-Path $PSHOME 'ref\*.dll')).FullName
$referenceAssemblies += $speechAssembly
Add-Type -TypeDefinition $source -ReferencedAssemblies $referenceAssemblies

$data = Get-Content -Raw -Encoding utf8 $Manifest | ConvertFrom-Json
$clips = @($data.clips | Where-Object { $_.kind -eq 'target' -and $_.lang -eq $Language })
if ($clips.Count -eq 0) {
    throw "No target clips for language '$Language' in $Manifest"
}

$phrases = @('ハロードット', 'ハローミューズ')
$cultureName = 'ja-JP'
if ($Language -eq 'en') {
    $phrases = @('Hey Dot', 'Hey Muse')
    $cultureName = 'en-US'
}

$runner = [WsrRealtimeRunner]::new($cultureName, $phrases)
$rows = @()
try {
    foreach ($clip in $clips) {
        $path = Join-Path (Split-Path -Parent $Manifest) $clip.file
        $pcm = [WsrPcm]::ReadWavPcm($path)
        $pcm = [WsrPcm]::AddTrailingSilence($pcm, $sampleRate, $TrailingSilenceSeconds)
        $speechEndByte = [WsrPcm]::FindSpeechEndByte($pcm, $sampleRate, -40.0)
        $result = $runner.RunClip($pcm, $speechEndByte, $TimeoutSeconds)
        $targetPhrase = if ($clip.target -eq 'dot') { 'ハロードット' } else { 'ハローミューズ' }
        if ($Language -eq 'en') {
            $targetPhrase = if ($clip.target -eq 'dot') { 'Hey Dot' } else { 'Hey Muse' }
        }
        $rows += [pscustomobject]@{
            clip_id = $clip.id
            target = $clip.target
            voice = $clip.voice
            rate = $clip.rate
            volume = $clip.volume
            speech_end_byte = $speechEndByte
            speech_end_seconds = [Math]::Round($result.SpeechEndSeconds, 4)
            event_seconds = if ([double]::IsNaN($result.EventSeconds)) { $null } else { [Math]::Round($result.EventSeconds, 4) }
            stream_seconds = [Math]::Round($result.StreamSeconds, 4)
            total_audio_seconds = [Math]::Round(($pcm.Length / 2.0) / $sampleRate, 4)
            transcript = $result.Text
            confidence = [Math]::Round([double]$result.Confidence, 4)
            latency_ms = if ([double]::IsNaN($result.LatencyMs)) { $null } else { [Math]::Round($result.LatencyMs, 2) }
            correct = ($result.Recognized -and $result.Text -eq $targetPhrase)
        }
    }
}
finally {
    $runner.Dispose()
}

$recognizedRows = @($rows | Where-Object { $_.correct })
$latencies = @($recognizedRows | ForEach-Object { $_.latency_ms } | Where-Object { $null -ne $_ })
$sorted = @($latencies | Sort-Object)
function Get-Percentile {
    param([double[]]$Values, [double]$Percentile)
    if ($Values.Count -eq 0) { return $null }
    $index = [Math]::Ceiling($Percentile * $Values.Count) - 1
    if ($index -lt 0) { $index = 0 }
    return $Values[[Math]::Min($index, $Values.Count - 1)]
}
$summary = [ordered]@{
    environment = [ordered]@{
        engine = 'Windows Speech Recognizer 8.0 via System.Speech.Recognition.SpeechRecognitionEngine'
        input = '16 kHz mono TTS WAV fed through a real-time paced stream; no microphone; no speaker playback'
        grammar = ($phrases -join ' / ')
        culture = $cultureName
        trailing_silence_seconds = $TrailingSilenceSeconds
        speech_end_detection = 'last 20 ms frame above -40 dBFS'
        latency_definition = 'milliseconds from the speech-end timestamp (audio position) to the SpeechRecognized event'
        note = 'This is a non-microphone real-time stream test. Microphone capture, room noise, and end-to-end routing are not included. Trailing silence gives the engine time to emit its result before end-of-stream.'
    }
    total = $rows.Count
    recognized_correct = $recognizedRows.Count
    recognition_errors = @($rows | Where-Object { -not $_.correct }).Count
    events_before_end_of_stream = @($recognizedRows | Where-Object { $null -ne $_.event_seconds -and $_.event_seconds -lt $_.total_audio_seconds }).Count
    latency_ms = [ordered]@{
        count = $latencies.Count
        min = if ($latencies.Count) { [Math]::Round(($latencies | Measure-Object -Minimum).Minimum, 2) } else { $null }
        median = Get-Percentile -Values $sorted -Percentile 0.5
        p95 = Get-Percentile -Values $sorted -Percentile 0.95
        max = if ($latencies.Count) { [Math]::Round(($latencies | Measure-Object -Maximum).Maximum, 2) } else { $null }
    }
    per_target = [ordered]@{
        dot = [ordered]@{
            trials = @($rows | Where-Object { $_.target -eq 'dot' }).Count
            correct = @($rows | Where-Object { $_.target -eq 'dot' -and $_.correct }).Count
        }
        muse = [ordered]@{
            trials = @($rows | Where-Object { $_.target -eq 'muse' }).Count
            correct = @($rows | Where-Object { $_.target -eq 'muse' -and $_.correct }).Count
        }
    }
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$rows | ConvertTo-Json -Depth 6 | Set-Content -Encoding utf8 (Join-Path $OutputDir 'clips.json')
$rows | Export-Csv -NoTypeInformation -Encoding utf8 (Join-Path $OutputDir 'clips.csv')
$summary | ConvertTo-Json -Depth 8 | Set-Content -Encoding utf8 (Join-Path $OutputDir 'summary.json')
$summary | ConvertTo-Json -Depth 8
