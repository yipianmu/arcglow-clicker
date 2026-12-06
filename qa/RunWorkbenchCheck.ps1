param([switch]$EngineOnly, [int]$SoakSeconds = 0)

$ErrorActionPreference = 'Stop'
if ($SoakSeconds -lt 0 -or $SoakSeconds -gt 600) { throw 'Soak duration must be between 0 and 600 seconds.' }
if ($SoakSeconds -gt 0) { $EngineOnly = $true }
$source = Join-Path (Split-Path -Parent $PSScriptRoot) 'src/Glass'
$legacy = Split-Path -Parent $source
$framework = Join-Path $env:windir 'Microsoft.NET/Framework64/v4.0.30319'
$working = Join-Path $PSScriptRoot ('verify-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $working | Out-Null
$exe = Join-Path $working 'WorkbenchCheck.exe'
$receiver = Join-Path $working 'EngineCheck.exe'
$runner = Join-Path $working 'PrivateDesktop.exe'
$icon = Join-Path $source 'arcglow.ico'
$arguments = @('/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/utf8output', '/codepage:65001',
    "/win32manifest:$(Join-Path $source 'app.manifest')", "/resource:$icon,clicker.ico")
$arguments += @('System.Xaml.dll', 'WPF/WindowsBase.dll', 'WPF/PresentationCore.dll', 'WPF/PresentationFramework.dll',
    'WPF/UIAutomationClient.dll', 'WPF/UIAutomationTypes.dll',
    'System.Windows.Forms.dll', 'System.Drawing.dll', 'System.Web.Extensions.dll',
    'System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll') | ForEach-Object { "/reference:$(Join-Path $framework $_)" }
$arguments += @('NativeMouse.cs', 'NativeInput.cs') | ForEach-Object { Join-Path $legacy $_ }
$engineSources = @('WindowTarget.cs','ShellMenu.cs','ActionSequence.cs','RepeatEngine.cs','RunJournal.cs','Configuration.cs','ProfileStore.cs','ProfileArchive.cs','ProfileTransfer.cs',
    'RepeatClickDetector.cs','RepeatClickOffer.cs','SessionSaveQueue.cs') |
    ForEach-Object { Join-Path $source $_ }
$workbenchSources = Get-ChildItem -LiteralPath $source -Filter '*.cs' | ForEach-Object FullName
$sounds = Get-ChildItem -LiteralPath (Join-Path $source 'Audio') -Filter '*.wav' -File | Sort-Object Name |
    ForEach-Object { "/resource:$($_.FullName),ArcGlow.Audio.$($_.Name)" }
$compiler = Join-Path $framework 'csc.exe'
& $compiler '/nologo' '/optimize+' "/out:$runner" (Join-Path $PSScriptRoot 'PrivateDesktop.cs')
if ($LASTEXITCODE) { throw 'Private desktop runner did not compile.' }
& $compiler '/main:EngineCheck' "/out:$receiver" @arguments @engineSources (Join-Path $PSScriptRoot 'EngineCheck.cs')
if ($LASTEXITCODE) { throw 'Engine checks did not compile.' }
if (!$EngineOnly) {
    & $compiler '/main:WorkbenchCheck' "/out:$exe" @arguments @sounds @workbenchSources (Join-Path $PSScriptRoot 'WorkbenchCheck.cs')
    if ($LASTEXITCODE) { throw 'Workbench checks did not compile.' }
}
$engineFolder = Join-Path $working 'engine'
$previousDeadline = $env:ARCGLOW_QA_DESKTOP_TIMEOUT
try {
    if ($SoakSeconds -gt 0) {
        $env:ARCGLOW_QA_DESKTOP_TIMEOUT = 1000 * ($SoakSeconds + 35)
        & $runner $receiver $engineFolder 'soak' ($SoakSeconds * 1000)
    }
    else { & $runner $receiver $engineFolder }
    $engineStatus = $LASTEXITCODE
} finally {
    $env:ARCGLOW_QA_DESKTOP_TIMEOUT = $previousDeadline
}
$working
Get-Content -LiteralPath (Join-Path $engineFolder 'result.txt') -Encoding UTF8
if (!$EngineOnly) {
    $liveFolder = Join-Path $working 'live'
    New-Item -ItemType Directory -Path $liveFolder | Out-Null
    & $runner $exe $liveFolder $receiver 'live'
    $liveStatus = $LASTEXITCODE
    Get-Content -LiteralPath (Join-Path $liveFolder 'ui-result.txt') -Encoding UTF8
    & $runner $exe $working $receiver
    $uiStatus = $LASTEXITCODE
    Get-Content -LiteralPath (Join-Path $working 'ui-result.txt') -Encoding UTF8
    $restartFolder = Join-Path $working 'repeat-restart'
    New-Item -ItemType Directory -Path $restartFolder | Out-Null
    & $runner $exe $restartFolder $receiver 'repeat-restart-save'
    $beforeRestartStatus = $LASTEXITCODE
    Get-Content -LiteralPath (Join-Path $restartFolder 'before-restart.txt') -Encoding UTF8
    & $runner $exe $restartFolder $receiver 'repeat-restart'
    $restartStatus = $LASTEXITCODE
    Get-Content -LiteralPath (Join-Path $restartFolder 'ui-result.txt') -Encoding UTF8
}
if ($engineStatus -or $liveStatus -or $uiStatus -or $beforeRestartStatus -or $restartStatus) { exit 1 }

