param(
    [string]$Manifest = (Join-Path $PSScriptRoot 'data\tts\manifest.json'),
    [string]$OutputDir = (Join-Path $PSScriptRoot 'results\sapi-ja')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Speech
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()

$process = [System.Diagnostics.Process]::GetCurrentProcess()
$rssBefore = $process.WorkingSet64
$culture = [System.Globalization.CultureInfo]::GetCultureInfo('ja-JP')
$recognizer = [System.Speech.Recognition.SpeechRecognitionEngine]::new($culture)
$choices = [System.Speech.Recognition.Choices]::new()
$choices.Add('ハロードット')
$choices.Add('ハローミューズ')
$grammarBuilder = [System.Speech.Recognition.GrammarBuilder]::new($choices)
$grammar = [System.Speech.Recognition.Grammar]::new($grammarBuilder)
$grammar.Name = 'agent-wake-ja'
$grammarLoad = [System.Diagnostics.Stopwatch]::StartNew()
$recognizer.LoadGrammar($grammar)
$grammarLoad.Stop()
$grammarLoadSeconds = $grammarLoad.Elapsed.TotalSeconds
$rssLoaded = $process.WorkingSet64
$cpuStart = $process.TotalProcessorTime

$data = Get-Content -Raw -Encoding utf8 $Manifest | ConvertFrom-Json
$clips = @($data.clips | Where-Object { $_.lang -eq 'ja' })
$rows = @()
$totalWatch = [System.Diagnostics.Stopwatch]::StartNew()
foreach ($clip in $clips) {
    $path = Join-Path (Split-Path -Parent $Manifest) $clip.file
    $recognizer.SetInputToWaveFile($path)
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $result = $recognizer.Recognize()
    $watch.Stop()
    $recognizer.SetInputToNull()
    $rows += [pscustomobject]@{
        clip_id = $clip.id
        kind = $clip.kind
        text = $clip.text
        target = $clip.target
        voice = $clip.voice
        rate = $clip.rate
        volume = $clip.volume
        transcript = if ($result) { $result.Text } else { '' }
        confidence = if ($result) { [Math]::Round($result.Confidence, 4) } else { $null }
        elapsed_sec = [Math]::Round($watch.Elapsed.TotalSeconds, 3)
    }
}
$totalWatch.Stop()
$cpuEnd = $process.TotalProcessorTime
$rssEnd = $process.WorkingSet64

$summary = [ordered]@{}
$summary.environment = [ordered]@{
    engine = 'Windows Speech Recognizer 8.0 (ja-JP) via System.Speech.Recognition.SpeechRecognitionEngine'
    grammar = 'closed two-phrase grammar: ハロードット / ハローミューズ'
    input = 'SAPI TTS WAV files, 16 kHz mono; no microphone; non-real-time batch run'
    recognizer_id = 'MS-1041-80-DESK'
    recognizer_version = 'Windows 11'
    recognizer_culture = 'ja-JP'
    grammar_load_seconds = [Math]::Round($grammarLoadSeconds, 3)
    latency_note = 'Recognize() on a WAV processes faster than real time. elapsed_sec is not phrase-end-to-route latency.'
}
$summary.resources = [ordered]@{
    rss_before_mb = [Math]::Round($rssBefore / 1MB, 1)
    rss_after_load_mb = [Math]::Round($rssLoaded / 1MB, 1)
    rss_end_mb = [Math]::Round($rssEnd / 1MB, 1)
    wall_seconds = [Math]::Round($totalWatch.Elapsed.TotalSeconds, 3)
    cpu_seconds = [Math]::Round(($cpuEnd - $cpuStart).TotalSeconds, 3)
    cpu_percent_over_wall = if ($totalWatch.Elapsed.TotalSeconds -gt 0) { [Math]::Round(100 * ($cpuEnd - $cpuStart).TotalSeconds / $totalWatch.Elapsed.TotalSeconds, 1) } else { $null }
    recognition_time_sec_sum = [Math]::Round((($rows | Measure-Object elapsed_sec -Sum).Sum), 3)
}
$summary.thresholds = [ordered]@{}
foreach ($threshold in @(0.0, 0.5, 0.7, 0.8, 0.85, 0.9, 0.95)) {
    $perTarget = [ordered]@{}
    foreach ($target in @('ja_dot', 'ja_muse')) {
        $targetRows = @($rows | Where-Object { $_.kind -eq 'target' -and $_.clip_id -eq $target })
        $correct = @($targetRows | Where-Object { $_.transcript -ne '' -and $_.confidence -ge $threshold -and $_.target -eq ($target -replace '^ja_', '') })
        $wrong = @($targetRows | Where-Object { $_.transcript -ne '' -and $_.confidence -ge $threshold -and $_.target -ne ($target -replace '^ja_', '') })
        $perTarget[$target] = [ordered]@{
            trials = $targetRows.Count
            accepted_correct = $correct.Count
            accepted_wrong_target = $wrong.Count
            rejected = $targetRows.Count - $correct.Count - $wrong.Count
        }
    }
    $negativeRows = @($rows | Where-Object { $_.kind -eq 'negative' })
    $falseWakes = @($negativeRows | Where-Object { $_.transcript -ne '' -and $_.confidence -ge $threshold })
    $summary.thresholds[[string]$threshold] = [ordered]@{
        per_target = $perTarget
        negatives = $negativeRows.Count
        false_wake_clips = $falseWakes.Count
        false_wake_ids = @($falseWakes | ForEach-Object { $_.clip_id })
    }
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$rows | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 (Join-Path $OutputDir 'clips.json')
$rows | Export-Csv -NoTypeInformation -Encoding utf8 (Join-Path $OutputDir 'clips.csv')
$summary | ConvertTo-Json -Depth 8 | Set-Content -Encoding utf8 (Join-Path $OutputDir 'summary.json')
$summary | ConvertTo-Json -Depth 8
$recognizer.Dispose()
