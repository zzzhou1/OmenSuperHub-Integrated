param([string]$Python='E:\anaconda\envs\pytorch\python.exe')
$ErrorActionPreference='Stop'
$fixture=New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot ('lock-'+[Guid]::NewGuid().ToString('N')))
$path=Join-Path $fixture.FullName 'monitor.lock'
$exe=Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\Preview\OmenSuperHub.Preview.exe'
$entry=[Reflection.Assembly]::LoadFrom($exe).EntryPoint.DeclaringType
$method=$entry.GetMethod('AcquireWriter',[Reflection.BindingFlags]'NonPublic,Static')
$check=@"
import sys
from PyQt6.QtCore import QLockFile
lock=QLockFile(sys.argv[1])
lock.setStaleLockTime(0)
ok=lock.tryLock(0)
print('PyQt6 acquired:',ok)
if ok: lock.unlock()
sys.exit(0 if ok==(sys.argv[2]=='free') else 1)
"@
try {
    $writer=$method.Invoke($null,@($fixture.FullName))
    if(!$writer){throw 'Lease not acquired'}
    try {
        & $Python -B -c $check $path busy
        if($LASTEXITCODE){throw 'Legacy writer was not blocked'}
    } finally { $writer.Dispose() }
    & $Python -B -c $check $path free
    if($LASTEXITCODE){throw 'Legacy writer unable to acquire after lease release'}
    Write-Output 'PASS: legacy QLockFile mutually exclusive with integrated lease'
} finally {
    if(!(Test-Path -LiteralPath $path)){[IO.Directory]::Delete($fixture.FullName)}
}
