$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:tests\Replay.exe /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll tests\Replay.cs
    if($LASTEXITCODE){throw 'replay compile failed'}
    $monitorHistory = Join-Path (Split-Path $PWD -Parent) 'OmenMonitor\history'
    $csv = $null
    if (Test-Path -LiteralPath $monitorHistory) {
        $csv = Get-ChildItem $monitorHistory -Filter '????-??-??.csv' -ErrorAction SilentlyContinue | Sort-Object Name -Descending | Select-Object -First 1
    }
    $copy="tests\replay-source.csv"
    if ($csv) {
        Copy-Item -LiteralPath $csv.FullName -Destination $copy -Force
    } else {
        $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
        $rows = @('ts,preset,cpu_temp,gpu_temp,cpu_power,gpu_power,fan_rpm,cpu_clock,gpu_clock,raw_cpu_temp,raw_gpu_temp')
        for ($i = 0; $i -lt 120; $i++) {
            $t = $now - (120 - $i) * 5
            $preset = "PresetCustom$((($i / 40) % 3) + 1)"
            $rows += "$t,$preset,$(58 + ($i % 18)),$(46 + ($i % 15)),$(24 + ($i % 30)),$(18 + ($i % 35)),$(2200 + ($i % 8) * 200),4500,2350,$(59 + ($i % 18)),$(47 + ($i % 15))"
        }
        $rows | Set-Content -LiteralPath $copy -Encoding ASCII
    }
    & .\tests\Replay.exe "$pwd\artifacts\Release\OmenSuperHub.exe" "$pwd\$copy" *> tests\replay.log
    Get-Content tests\replay.log
    if($LASTEXITCODE){throw 'replay failed'}
} finally { Pop-Location }
