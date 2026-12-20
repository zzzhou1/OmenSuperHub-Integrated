param(
    [ValidateRange(5,250)][int]$Cycles=100,
    [string]$Source='artifacts\Release\OmenSuperHub.exe'
)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    if (-not (Test-Path -LiteralPath $Source)) { throw "Build not found: $Source" }
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $Source).Hash
    Write-Output "Testing $Source (SHA-256: $hash)"
    $d=(New-Item -Type Directory -Path (Join-Path $PSScriptRoot ('game-wake-'+(Get-Date -Format 'yyyyMMdd-HHmmss')))).FullName
    New-Item -Type Directory -Path "$d\bin" | Out-Null
    Copy-Item -LiteralPath $source,"$source.config" -Destination "$d\bin"
    $compiler="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    foreach($name in 'FullscreenProbe','WakeProbe'){
        & $compiler /nologo "/out:$d\bin\$name.exe" /r:System.Drawing.dll /r:System.Windows.Forms.dll "tests\$name.cs"
        if ($LASTEXITCODE){throw "$name compile failed"}
    }
    & "$d\bin\FullscreenProbe.exe" "$d\bin\OmenSuperHub.exe" $Cycles | Tee-Object -FilePath "$d\fullscreen-final.log"
    if($LASTEXITCODE){throw 'private desktop checks failed'}
    & "$d\bin\WakeProbe.exe" | Tee-Object -FilePath "$d\wake.log"
    if($LASTEXITCODE){throw 'simulated wake checks failed'}
    Write-Output $d
} finally { Pop-Location }
