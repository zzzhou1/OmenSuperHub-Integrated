$ErrorActionPreference = 'Stop'
$temp = Join-Path $PSScriptRoot ([Guid]::NewGuid().ToString('N'))
$directory = New-Item -ItemType Directory -Path $temp
$junction = Join-Path $temp 'linked\history'
try {
    $target = New-Item -ItemType Directory -Path (Join-Path $temp 'target')
    $null = New-Item -ItemType Directory -Path (Join-Path $temp 'linked')
    $null = New-Item -ItemType Junction -Path $junction -Target $target.FullName
    $exe = Join-Path $temp 'StorageTests.exe'
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror "/out:$exe" `
        "$PSScriptRoot\..\..\src\MonitorStorage.cs" "$PSScriptRoot\StorageTests.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Storage test build failed.' }
    & $exe
    if ($LASTEXITCODE -ne 0) { throw 'Storage checks failed.' }
} finally {
    if ($directory.Parent.FullName -eq $PSScriptRoot -and $directory.Name -match '^[a-f0-9]{32}$') {
        if (Test-Path -LiteralPath $junction) { [IO.Directory]::Delete($junction) }
        Remove-Item -LiteralPath $directory.FullName -Recurse -Force
    }
}
