param([switch]$Preview,[switch]$ShowWindows,[switch]$FeatureTrial,[switch]$Styles,[switch]$TransparentTrial,[switch]$PhaseOneTrial,[switch]$PhaseOne,[switch]$ModernTrial,[switch]$StudioTrial)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    $dir=(New-Item -Type Directory -Path "$PSScriptRoot\features-$([guid]::NewGuid().ToString('N'))").FullName
    Write-Output $dir
    $flavor=if($Preview){'Preview'}else{'Release'}
    $binary=if($Preview){'OmenSuperHub.Preview.exe'}else{'OmenSuperHub.exe'}
    $base=if($StudioTrial){'.\artifacts\Studio'}elseif($ModernTrial){'.\artifacts\Modern'}elseif($PhaseOneTrial -or $PhaseOne){'.\artifacts\PhaseOne'}elseif($TransparentTrial){'.\artifacts\Transparent'}elseif($FeatureTrial){'.\artifacts\Features'}else{'.\artifacts'}
    Copy-Item "$base\$flavor\*" -Destination $dir
    Write-Output "$binary SHA256 $((Get-FileHash (Join-Path $dir $binary)).Hash)"
    $siblingInstall = Join-Path (Split-Path $PWD -Parent) 'OmenSuperHub'
    $sourceCurves = @{}
    foreach($name in 'silent','custom','cool'){
        $src = Join-Path $siblingInstall "$name.txt"
        $dst = Join-Path $dir "$name.txt"
        if(Test-Path -LiteralPath $src){
            Copy-Item -LiteralPath $src -Destination $dst
            $sourceCurves[$name] = $src
        } else {
            @("40 1200","60 2400","80 4000","95 5200","---","40 1200","60 2400","80 4000","90 5000") | Set-Content -LiteralPath $dst -Encoding ASCII
        }
    }
    foreach($name in 'CurveCheck','FeatureChecks'){
        $exe=Join-Path $dir "$name.exe"
        $sources=@("tests\$name.cs")
        if($name -eq 'FeatureChecks'){$sources+='tests\PhaseOneChecks.cs';$sources+='tests\ModernChecks.cs';$sources+='tests\StudioChecks.cs'}
        & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$exe" /r:System.Drawing.dll /r:System.Windows.Forms.dll @sources
        if($LASTEXITCODE){throw 'compile failed'}
        $arguments=@("$dir\$binary")
        if($StudioTrial -and !$ShowWindows -and $name -eq 'FeatureChecks'){$arguments+='--studio'}
        if(($ModernTrial -or ($StudioTrial -and $PhaseOne)) -and !$Styles -and $name -eq 'FeatureChecks'){$arguments+='--modern'}
        if($PhaseOne -and $name -eq 'FeatureChecks'){$arguments+='--phase-one'}
        if($Styles -and $name -eq 'FeatureChecks'){$arguments+='--styles'}
        if($ShowWindows -and $name -eq 'FeatureChecks'){$arguments+='--show-windows'}
        & $exe @arguments
        if($LASTEXITCODE){throw "$name failed"}
    }
    foreach($name in $sourceCurves.Keys){
        if((Get-FileHash "$dir\$name.txt").Hash -ne (Get-FileHash $sourceCurves[$name]).Hash){throw 'changed source curve'}
    }
} finally {Pop-Location}
