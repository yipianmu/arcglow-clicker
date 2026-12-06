param(
    [string]$BaselineRoot,
    [int]$SampleMs = 5000,
    [int]$Runs = 3,
    [switch]$ProfileDecode,
    [switch]$SingleKeyDecode,
    [switch]$WaitResources,
    [int]$DecodeIterations = 250
)

$ErrorActionPreference = 'Stop'
if ($SampleMs -lt 3000 -or $SampleMs -gt 30000 -or $Runs -lt 1 -or $Runs -gt 8) { throw 'Invalid benchmark duration or run count.' }
if ($DecodeIterations -lt 50 -or $DecodeIterations -gt 1000) { throw 'Invalid profile sample size.' }
$framework = Join-Path $env:windir 'Microsoft.NET/Framework64/v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $framework = Join-Path $env:windir 'Microsoft.NET/Framework/v4.0.30319'
    $compiler = Join-Path $framework 'csc.exe'
}
$verification = (New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot ('verify-benchmark-' + [guid]::NewGuid().ToString('N')))).FullName
$previousTemp = $env:TEMP
$previousTmp = $env:TMP

try {
    $env:TEMP = $verification
    $env:TMP = $verification
    $launcher = Join-Path $verification 'PrivateDesktop.exe'
    & $compiler /nologo /optimize+ "/out:$launcher" (Join-Path $PSScriptRoot 'PrivateDesktop.cs')
    if ($LASTEXITCODE) { throw 'The private desktop launcher did not compile.' }
    $projects = [ordered]@{ candidate = (Split-Path -Parent $PSScriptRoot) }
    if ($BaselineRoot) { $projects['baseline'] = $BaselineRoot }
    $executables = @{}
    foreach ($name in $projects.Keys) {
        $source = Join-Path $projects[$name] 'src'
        $glass = Join-Path $source 'Glass'
        $exe = Join-Path $verification "$name.exe"
        $arguments = @('/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/utf8output', '/codepage:65001',
            "/win32manifest:$(Join-Path $glass 'app.manifest')", "/out:$exe")
        $arguments += @('WPF/WindowsBase.dll', 'WPF/PresentationCore.dll', 'WPF/PresentationFramework.dll',
            'WPF/UIAutomationClient.dll', 'WPF/UIAutomationTypes.dll', 'System.Windows.Forms.dll', 'System.Drawing.dll',
            'System.Web.Extensions.dll') | ForEach-Object { "/reference:$(Join-Path $framework $_)" }
        $arguments += @('NativeMouse.cs', 'NativeInput.cs') | ForEach-Object { Join-Path $source $_ }
        $arguments += @('WindowTarget.cs', 'ShellMenu.cs', 'ActionSequence.cs', 'RepeatEngine.cs', 'Configuration.cs') |
            ForEach-Object { Join-Path $glass $_ }
        & $compiler @arguments (Join-Path $PSScriptRoot 'BenchmarkCheck.cs')
        if ($LASTEXITCODE) { throw "$name benchmark did not compile." }
        $executables[$name] = $exe
    }
    $rows = @()
    foreach ($jobs in 1, 12) {
        for ($round = 1; $round -le $Runs; $round++) {
            $order = @($projects.Keys)
            if ($round % 2 -eq 0 -and $order.Count -eq 2) { $order = @($order[1], $order[0]) }
            foreach ($name in $order) {
                $run = Join-Path $verification "$name-$jobs-$round"
                if ($WaitResources) { & $launcher $executables[$name] 'wait-resources' $run "$jobs" "$SampleMs" }
                elseif ($SingleKeyDecode) { & $launcher $executables[$name] 'decode-key' $run "$jobs" "$DecodeIterations" }
                elseif ($ProfileDecode) { & $launcher $executables[$name] 'decode' $run "$jobs" "$DecodeIterations" }
                else { & $launcher $executables[$name] $run "$jobs" "$SampleMs" }
                if ($LASTEXITCODE) {
                    Get-Content -LiteralPath (Join-Path $run 'error.txt') -ErrorAction SilentlyContinue
                    throw "$name benchmark run failed."
                }
                $row = Import-Csv -LiteralPath (Join-Path $run 'metrics.csv')
                $row | Add-Member -NotePropertyName build -NotePropertyValue $name
                $row | Add-Member -NotePropertyName round -NotePropertyValue $round
                $rows += $row
            }
        }
    }
    $path = Join-Path $verification 'comparison.csv'
    $rows | Export-Csv -LiteralPath $path -NoTypeInformation
    Get-Item -LiteralPath $path
}
finally {
    $env:TEMP = $previousTemp
    $env:TMP = $previousTmp
}
