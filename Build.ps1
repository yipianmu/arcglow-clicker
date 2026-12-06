param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'),
    [string]$PackageDirectory
)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:windir 'Microsoft.NET/Framework64/v4.0.30319'
if (-not (Test-Path -LiteralPath (Join-Path $framework 'csc.exe'))) {
    $framework = Join-Path $env:windir 'Microsoft.NET/Framework/v4.0.30319'
}
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Build requires the Windows .NET Framework 4.x C# compiler.' }

$output = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
$temporary = (New-Item -ItemType Directory -Path (Join-Path $output ('arcglow-build-' + [guid]::NewGuid().ToString('N')))).FullName
$originalTemp = $env:TEMP
$originalTmp = $env:TMP

try {
    $env:TEMP = $temporary
    $env:TMP = $temporary
    $pack = Join-Path $temporary 'SourceArchive.exe'
    $packSource = Join-Path $PSScriptRoot 'tools\SourceArchive.cs'
    $zipAssemblies = @('System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll') |
        ForEach-Object { "/reference:$(Join-Path $framework $_)" }
    & $compiler /nologo /optimize+ /codepage:65001 "/out:$pack" @zipAssemblies $packSource
    if ($LASTEXITCODE) { throw 'Could not compile the source archive utility.' }

    $snapshot = Join-Path $temporary 'source'
    $archive = Join-Path $temporary 'ArcGlow.Source.zip'
    & $pack snapshot $PSScriptRoot $snapshot $archive
    if ($LASTEXITCODE) { throw 'Could not snapshot the build inputs.' }

    $source = Join-Path $snapshot 'src'
    $glass = Join-Path $source 'Glass'
    $candidate = Join-Path $temporary 'ArcGlow.exe'
    $icon = Join-Path $glass 'arcglow.ico'
    $manifest = Join-Path $glass 'app.manifest'
    $arguments = @('/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/utf8output', '/codepage:65001',
        "/out:$candidate", "/win32manifest:$manifest", "/win32icon:$icon", "/resource:$icon,clicker.ico",
        "/resource:$archive,ArcGlow.Source.zip")
    $references = @('System.Xaml.dll', 'WPF/WindowsBase.dll', 'WPF/PresentationCore.dll', 'WPF/PresentationFramework.dll',
        'WPF/UIAutomationClient.dll', 'WPF/UIAutomationTypes.dll', 'System.Windows.Forms.dll', 'System.Drawing.dll',
        'System.Web.Extensions.dll', 'System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll')
    $arguments += $references | ForEach-Object { "/reference:$(Join-Path $framework $_)" }
    $arguments += @('click.wav', 'key.wav') | ForEach-Object {
        $sound = Join-Path $glass "Audio/$_"
        "/resource:$sound,ArcGlow.Audio.$_"
    }
    $arguments += @((Join-Path $source 'NativeMouse.cs'), (Join-Path $source 'NativeInput.cs'))
    $arguments += Get-ChildItem -LiteralPath $glass -Filter '*.cs' -File | Sort-Object Name | ForEach-Object FullName
    & $compiler @arguments
    if ($LASTEXITCODE) { throw "Build failed with exit code $LASTEXITCODE." }

    $destination = Join-Path $output 'ArcGlow.exe'
    $installArguments = @('install', $candidate, $archive, $destination)
    $packageOutput = $null
    if ($PackageDirectory) {
        $packageOutput = (New-Item -ItemType Directory -Path $PackageDirectory -Force).FullName
        $installArguments += $packageOutput
    }
    $version = & $pack @installArguments
    if ($LASTEXITCODE) { throw 'Could not verify and install the package.' }
    if ($packageOutput) {
        Get-Item -LiteralPath (Join-Path $packageOutput "ArcGlow-v$version-Portable.exe"),
            (Join-Path $packageOutput "ArcGlow-v$version-Source.zip")
    }
    else { Get-Item -LiteralPath $destination }
}
finally {
    $env:TEMP = $originalTemp
    $env:TMP = $originalTmp
    if (Test-Path -LiteralPath $temporary -PathType Container) {
        $resolved = (Resolve-Path -LiteralPath $temporary).ProviderPath
        if ((Split-Path -Parent $resolved) -eq $output -and (Split-Path -Leaf $resolved) -like 'arcglow-build-*') {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
