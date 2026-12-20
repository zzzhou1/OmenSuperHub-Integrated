param([Parameter(Mandatory)][string]$Run,[ValidateRange(25,10000)][int]$Count=2400)
$ErrorActionPreference='Stop'
$folder=(Resolve-Path -LiteralPath $Run).Path
if((Split-Path $folder -Parent) -ne $PSScriptRoot -or (Split-Path $folder -Leaf) -notlike 'memory-*'){throw 'invalid run path'}
$src=Join-Path $folder 'bin\OmenSuperHub.exe'
$ref=Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\Release\OmenSuperHub.exe'
if((Test-Path -LiteralPath $ref) -and (Get-FileHash -LiteralPath $src).Hash -ne (Get-FileHash -LiteralPath $ref).Hash){throw 'build hash mismatch against artifacts\Release'}
$d=(New-Item -Type Directory -Path "$folder\stress").FullName
New-Item -Type Directory -Path "$d\bin","$d\OmenMonitor\history" | Out-Null
Copy-Item -LiteralPath $src -Destination "$d\bin"
$day=Get-Date -Format 'yyyy-MM-dd'
Copy-Item -LiteralPath "$folder\source.csv" -Destination "$d\OmenMonitor\history\$day.csv"
$exe=Join-Path $d 'bin\Accelerated.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /main:Accelerated "/out:$exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll "$PSScriptRoot\MemoryProbe.cs" "$PSScriptRoot\Accelerated.cs"
if($LASTEXITCODE){throw 'stress compile'}
$p=Start-Process -FilePath $exe -ArgumentList "$Count" -WorkingDirectory "$d\bin" -RedirectStandardError "$d\stress.err" -RedirectStandardOutput "$d\stress.out" -WindowStyle Hidden -PassThru
[pscustomobject]@{Folder=$d; StressPid=$p.Id; Windows=$Count}
