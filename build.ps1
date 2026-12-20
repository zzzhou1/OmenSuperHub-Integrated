param([switch]$Restore,[switch]$SkipTests,[switch]$GameWakeTrial,[switch]$FeatureTrial,[switch]$TransparentTrial,[switch]$PhaseOneTrial,[switch]$ModernTrial,[switch]$StudioTrial)
$output=if($StudioTrial){'artifacts\Studio'}elseif($ModernTrial){'artifacts\Modern'}elseif($PhaseOneTrial){'artifacts\PhaseOne'}elseif($TransparentTrial){'artifacts\Transparent'}elseif($FeatureTrial){'artifacts\Features'}elseif($GameWakeTrial){'artifacts\GameWakeTrial'}else{'artifacts'}
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
New-Item -ItemType Directory -Path "$PWD\.build" -Force | Out-Null
if (Test-Path -LiteralPath "$PWD\.build\sdk\dotnet.exe") {
    $env:DOTNET_ROOT="$PWD\.build\sdk"
    $env:PATH="$env:DOTNET_ROOT;$env:PATH"
    $env:DOTNET_CLI_HOME="$PWD\.build\home"
    $env:NUGET_PACKAGES="$PWD\.build\nuget"
    $env:NUGET_HTTP_CACHE_PATH="$PWD\.build\http"
    $tools="$env:DOTNET_ROOT\dotnet.exe"
} else {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $cmd) { throw 'dotnet SDK not found in .build\sdk or PATH. Install .NET SDK first.' }
    $tools = $cmd.Source
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_NOLOGO='1'
$refs="$PWD\.build\refs\Microsoft.NETFramework.ReferenceAssemblies.net48.1.0.3\build"
$lhm='src\LibreHardwareMonitor\LibreHardwareMonitorLib\LibreHardwareMonitorLib.csproj'
if ($Restore) {
    $nuget = $null
    if (Test-Path -LiteralPath '.build\nuget.exe') {
        $nuget = '.build\nuget.exe'
    } else {
        $nc = Get-Command nuget -ErrorAction SilentlyContinue
        if ($nc) { $nuget = $nc.Source }
    }
    if (-not $nuget) { throw 'nuget.exe not found in .build\nuget.exe or PATH.' }
    if($nuget -eq '.build\nuget.exe' -and (Get-AuthenticodeSignature $nuget).Status -ne 'Valid'){throw 'NuGet signature check failed'}
    & $nuget restore src\packages.config -PackagesDirectory src\packages -Source https://api.nuget.org/v3/index.json -NonInteractive -Verbosity quiet
    if($LASTEXITCODE){ throw 'NuGet restore failed' }
    & $nuget install Microsoft.NETFramework.ReferenceAssemblies.net48 -Version 1.0.3 -OutputDirectory .build\refs -Source https://api.nuget.org/v3/index.json -NonInteractive -Verbosity quiet
    if($LASTEXITCODE){ throw 'Framework reference restore failed' }
}
$lhmArgs=@('build',$lhm,'-c','Release','-p:Platform=x64','-p:TargetFrameworks=net472','-p:RuntimeIdentifiers=','-p:GeneratePackageOnBuild=false','-v:q')
if(!$Restore){$lhmArgs+='--no-restore'}
& $tools @lhmArgs
if($LASTEXITCODE){throw 'Sensor library build failed'}
powershell.exe -NoProfile -File .\resources.ps1
if($LASTEXITCODE){throw 'Resource preparation failed'}
$hasRefs = Test-Path -LiteralPath $refs
foreach($preview in 'false','true'){
    $msArgs = @('msbuild','src\OmenSuperHub.csproj','-t:Build','-p:Configuration=Release','-p:Platform=x64','-p:BuildProjectReferences=false','-p:TargetFrameworks=net472','-p:RuntimeIdentifiers=','-p:GeneratePackageOnBuild=false',"-p:ReadOnlyPreview=$preview",'-v:m','-nologo')
    if ($hasRefs) { $msArgs += "-p:TargetFrameworkRootPath=$refs\\" }
    & $tools @msArgs
    if ($LASTEXITCODE) { throw "Build failed (preview=$preview)" }
}
$bins='Release\OmenSuperHub','Preview\OmenSuperHub.Preview'
if(!$SkipTests){
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /out:tests\Integration.exe /r:System.Drawing.dll /r:System.Windows.Forms.dll tests\Integration.cs
    if ($LASTEXITCODE) { throw 'Integration test compile failed' }
    $monitorSeed = Join-Path (Split-Path $PWD -Parent) 'OmenMonitor'
    foreach($name in $bins){
        & .\tests\Integration.exe "$PWD\src\bin\x64\$name.exe" "$monitorSeed"
        if($LASTEXITCODE){ throw 'Integration test failed' }
    }
    & .\tests\storage\run.ps1
    if($LASTEXITCODE){throw 'Storage test failed'}
}
foreach($name in $bins){
    $dir=Join-Path "$PWD\$output" (Split-Path $name)
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    foreach($ext in '.exe','.exe.config'){Copy-Item -LiteralPath "$PWD\src\bin\x64\$name$ext" -Destination $dir -Force}
    Get-FileHash -Algorithm SHA256 -LiteralPath "$PWD\$output\$name.exe" | Format-List Hash,Path
}
