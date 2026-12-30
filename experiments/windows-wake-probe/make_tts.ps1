param(
    [string]$OutputDir = (Join-Path $PSScriptRoot "data\tts")
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Speech

$format = [System.Speech.AudioFormat.SpeechAudioFormatInfo]::new(
    16000,
    [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen,
    [System.Speech.AudioFormat.AudioChannel]::Mono
)
$synth = [System.Speech.Synthesis.SpeechSynthesizer]::new()

function Voice-Slug([string]$Name) {
    return ($Name -replace '^Microsoft\s+', '' -replace '\s+', '')
}

function Add-Clip {
    param(
        [string]$Id,
        [string]$Text,
        [string]$Kind,
        [string]$Lang,
        [string]$Voice,
        [int]$Rate,
        [int]$Volume,
        [string]$Target = ""
    )
    $slug = Voice-Slug $Voice
    $folder = if ($Kind -eq 'target') { 'targets' } else { 'negatives' }
    $file = "${Id}_${slug}_r${Rate}_v${Volume}.wav"
    $dir = Join-Path $OutputDir $folder
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $path = Join-Path $dir $file
    $synth.SelectVoice($Voice)
    $synth.Rate = $Rate
    $synth.Volume = $Volume
    $synth.SetOutputToWaveFile($path, $format)
    $synth.Speak($Text)
    $synth.SetOutputToNull()
    return [pscustomobject]@{
        id = $Id
        text = $Text
        kind = $Kind
        lang = $Lang
        voice = $Voice
        rate = $Rate
        volume = $Volume
        target = $Target
        file = "$folder/$file"
    }
}

$clips = @()

# 20 synthetic trials per target phrase. Japanese: 4 voices x 5 rates.
$jaTargets = @(
    @{ id = 'ja_dot';  text = 'ハロードット';  target = 'dot' },
    @{ id = 'ja_muse'; text = 'ハローミューズ'; target = 'muse' }
)
$jaVoices = @('Microsoft Haruka Desktop', 'Microsoft Ayumi', 'Microsoft Ichiro', 'Microsoft Sayaka')
$jaRates = @(-2, -1, 0, 1, 2)
foreach ($t in $jaTargets) {
    foreach ($voice in $jaVoices) {
        foreach ($rate in $jaRates) {
            $clips += Add-Clip -Id $t.id -Text $t.text -Kind 'target' -Lang 'ja' -Voice $voice -Rate $rate -Volume 100 -Target $t.target
        }
    }
}

# 20 synthetic trials per English target. Only Zira is installed: vary rate and volume.
$enTargets = @(
    @{ id = 'en_dot';  text = 'Hey Dot';  target = 'dot' },
    @{ id = 'en_muse'; text = 'Hey Muse'; target = 'muse' }
)
$enRates = @(-4, -3, -2, -1, 0, 1, 2, 3, 4, 5)
foreach ($t in $enTargets) {
    foreach ($rate in $enRates) {
        foreach ($volume in @(85, 100)) {
            $clips += Add-Clip -Id $t.id -Text $t.text -Kind 'target' -Lang 'en' -Voice 'Microsoft Zira Desktop' -Rate $rate -Volume $volume -Target $t.target
        }
    }
}

# Negative clips: near misses plus unrelated Japanese/English speech.
$negatives = @(
    @{ id = 'neg_ja_hello_dot';       lang = 'ja'; voice = 'Microsoft Haruka Desktop'; text = 'こんにちは、ドット' },
    @{ id = 'neg_ja_hello_muse';      lang = 'ja'; voice = 'Microsoft Haruka Desktop'; text = 'こんにちは、ミューズ' },
    @{ id = 'neg_ja_hello_world';     lang = 'ja'; voice = 'Microsoft Ayumi';         text = 'ハローワールド' },
    @{ id = 'neg_ja_dot_only';        lang = 'ja'; voice = 'Microsoft Sayaka';        text = 'ドット' },
    @{ id = 'neg_ja_muse_only';       lang = 'ja'; voice = 'Microsoft Ichiro';        text = 'ミューズ' },
    @{ id = 'neg_ja_hey_dot';         lang = 'ja'; voice = 'Microsoft Haruka Desktop'; text = 'ヘイ、ドット' },
    @{ id = 'neg_ja_hey_muse';        lang = 'ja'; voice = 'Microsoft Haruka Desktop'; text = 'ヘイ、ミューズ' },
    @{ id = 'neg_ja_both_topic';      lang = 'ja'; voice = 'Microsoft Ayumi';         text = '今日はドットとミューズについて話しましょう' },
    @{ id = 'neg_ja_weather';         lang = 'ja'; voice = 'Microsoft Haruka Desktop'; text = '今日はいい天気ですね' },
    @{ id = 'neg_ja_timer';           lang = 'ja'; voice = 'Microsoft Sayaka';        text = 'タイマーを三十分にセットして' },
    @{ id = 'neg_ja_music';           lang = 'ja'; voice = 'Microsoft Ichiro';        text = '音楽を再生して' },
    @{ id = 'neg_ja_news';            lang = 'ja'; voice = 'Microsoft Ayumi';         text = 'ニュースを教えて' },
    @{ id = 'neg_ja_thanks';          lang = 'ja'; voice = 'Microsoft Haruka Desktop'; text = 'ありがとうございます' },
    @{ id = 'neg_ja_schedule';        lang = 'ja'; voice = 'Microsoft Sayaka';        text = '明日の予定を確認してください' },
    @{ id = 'neg_en_hello_dot';       lang = 'en'; voice = 'Microsoft Zira Desktop';  text = 'Hello Dot' },
    @{ id = 'neg_en_hello_muse';      lang = 'en'; voice = 'Microsoft Zira Desktop';  text = 'Hello Muse' },
    @{ id = 'neg_en_dot_only';        lang = 'en'; voice = 'Microsoft Zira Desktop';  text = 'Dot' },
    @{ id = 'neg_en_muse_only';       lang = 'en'; voice = 'Microsoft Zira Desktop';  text = 'Muse' },
    @{ id = 'neg_en_time';            lang = 'en'; voice = 'Microsoft Zira Desktop';  text = 'What time is it' },
    @{ id = 'neg_en_weather';         lang = 'en'; voice = 'Microsoft Zira Desktop';  text = 'How is the weather tomorrow' }
)
foreach ($n in $negatives) {
    $clips += Add-Clip -Id $n.id -Text $n.text -Kind 'negative' -Lang $n.lang -Voice $n.voice -Rate 0 -Volume 100
}

$synth.Dispose()
$manifest = [pscustomobject]@{
    generatedAt = (Get-Date).ToString('o')
    format = '16000 Hz, 16-bit, mono PCM (System.Speech)'
    trialsPerTarget = 20
    clips = $clips
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 (Join-Path $OutputDir 'manifest.json')
Write-Output ("Generated {0} target clips and {1} negative clips in {2}" -f @($clips | Where-Object kind -eq 'target').Count, @($clips | Where-Object kind -eq 'negative').Count, $OutputDir)
