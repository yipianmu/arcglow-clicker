$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$package = Join-Path $project 'package'
$files = @( & (Join-Path $project 'Build.ps1') -PackageDirectory $package )
$portable = $files | Where-Object Extension -eq '.exe' | Select-Object -First 1
$bundle = $files | Where-Object Extension -eq '.zip' | Select-Object -First 1
if (!$portable -or !$bundle) { throw 'The build did not produce a matching EXE and source ZIP.' }
& (Join-Path $PSScriptRoot 'Test-PortableLaunch.ps1') $portable.FullName
Get-FileHash -LiteralPath $portable.FullName, $bundle.FullName
