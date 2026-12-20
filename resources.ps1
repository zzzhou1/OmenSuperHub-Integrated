$ErrorActionPreference="Stop"
Add-Type -AssemblyName System.Windows.Forms
$props=Join-Path $PSScriptRoot 'src\Properties'
$reader=[System.Resources.ResXResourceReader]::new((Join-Path $props 'Resources.resx'))
$reader.BasePath=$props
$buildDir=Join-Path $PSScriptRoot '.build'
New-Item -ItemType Directory -Path $buildDir -Force | Out-Null
$writer=[System.Resources.ResourceWriter]::new((Join-Path $buildDir 'OmenSuperHub.Properties.Resources.resources'))
try {
    foreach($item in $reader){ $writer.AddResource($item.Key,[object]$item.Value) }
    $writer.Generate()
} finally { $writer.Dispose(); $reader.Dispose() }
