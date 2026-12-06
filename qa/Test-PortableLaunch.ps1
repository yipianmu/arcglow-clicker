$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:windir 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$verification = Join-Path $PSScriptRoot ('portable-' + [Guid]::NewGuid().ToString('N'))
$payload = Join-Path $verification 'release'
New-Item -Path $payload -ItemType Directory -Force | Out-Null
$name = 'ArcGlow.exe'
$release = Join-Path $payload $name
$candidate = if ($args.Count -gt 0) { $args[0] } else { Join-Path $PSScriptRoot $name }
Copy-Item -LiteralPath $candidate -Destination $release
$launcher = Join-Path $verification 'PrivateDesktop.exe'
$probe = Join-Path $verification 'PortableLaunchCheck.exe'
$receipt = Join-Path $verification 'portable-result.txt'
& $compiler /nologo /optimize+ "/out:$launcher" (Join-Path $PSScriptRoot 'PrivateDesktop.cs')
if ($LASTEXITCODE) { throw 'The private desktop launcher did not compile.' }
& $compiler /nologo /optimize+ /codepage:65001 "/out:$probe" (Join-Path $PSScriptRoot 'PortableLaunchCheck.cs')
if ($LASTEXITCODE) { throw 'The portable probe did not compile.' }
& $launcher $probe $release $receipt
if ($LASTEXITCODE) { throw 'The EXE did not open on the private test desktop.' }
$verification
Get-Content -LiteralPath $receipt -Encoding UTF8
Get-FileHash -LiteralPath $release | Select-Object -ExpandProperty Hash
