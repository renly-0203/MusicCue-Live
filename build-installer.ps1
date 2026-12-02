[CmdletBinding()]
param(
    [string]$ReleaseDirectory,
    [string]$OutputPath,
    [string]$Version,
    [AllowEmptyString()][string]$Notes,
    [string]$ManifestPath,
    [string]$PublishedAt = [DateTime]::UtcNow.AddHours(8).ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
)
$ErrorActionPreference = 'Stop'
if (!$ReleaseDirectory) { $ReleaseDirectory = Join-Path $PSScriptRoot 'output\portable' }
if (!$OutputPath) { $OutputPath = Join-Path $PSScriptRoot 'output\MusicCueLive-Setup.exe' }
if (!(Test-Path -LiteralPath $ReleaseDirectory -PathType Container)) {
    New-Item -ItemType Directory -Path $ReleaseDirectory -Force | Out-Null
}
$release = (Resolve-Path -LiteralPath $ReleaseDirectory).Path.TrimEnd('\')
$output = [IO.Path]::GetFullPath($OutputPath)
if (!$ManifestPath) { $ManifestPath = Join-Path ([IO.Path]::GetDirectoryName($output)) 'update.json' }
$manifestOutput = [IO.Path]::GetFullPath($ManifestPath)
foreach ($path in $output,$manifestOutput) {
    if ($path.StartsWith($release + '\', [StringComparison]::OrdinalIgnoreCase) -or $path -eq $release) {
        throw 'The installer and update manifest must be outside the portable release directory.'
    }
}
if ($output -eq $manifestOutput) { throw 'Choose distinct installer and manifest paths.' }
foreach ($path in $output,$manifestOutput) {
    $parentDir = [IO.Path]::GetDirectoryName($path)
    if (!(Test-Path -LiteralPath $parentDir -PathType Container)) {
        New-Item -ItemType Directory -Path $parentDir -Force | Out-Null
    }
}
$versionSource = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'AppVersion.cs'))
$displayMatch = [regex]::Match($versionSource, '(?m)(?<=const string Display = ")[0-9.]+(?=";)')
$notesMatch = [regex]::Match($versionSource, '(?m)(?<=const string DefaultNotes = ")(?:\\.|[^"\\\r\n])+(?=";)')
$feedMatch = [regex]::Match($versionSource, '(?m)(?<=const string ReleaseRoot = ")https://[^"\r\n]+/(?=";)')
$assetMatch = [regex]::Match($versionSource, '(?m)(?<=const string SetupName = ")[^"\r\n]+\.exe(?=";)')
if (!$displayMatch.Success -or !$notesMatch.Success -or !$feedMatch.Success -or !$assetMatch.Success) { throw 'Release constants are missing from AppVersion.cs.' }
if (!$PSBoundParameters.ContainsKey('Version')) { $Version = $displayMatch.Value }
if (!$PSBoundParameters.ContainsKey('Notes')) {
    $Notes = [regex]::Replace($notesMatch.Value, '\\(["\\rn])', {
        param($m)
        switch ($m.Groups[1].Value) {
            'n' { "`n" }
            'r' { "`r" }
            default { $m.Groups[1].Value }
        }
    })
}
if ($Version -notmatch '\A(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\z' -or
    @($Version.Split('.') | Where-Object { [int]$_ -gt 65534 }).Count -gt 0) { throw 'Use a version like 1.0.0 with components from 0 through 65534.' }
if ($Notes.Length -gt 8000) { throw 'Release notes may contain at most 8000 characters.' }
$null = [DateTime]::ParseExact($PublishedAt, 'yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
$required = @('MusicCueLive.exe','NAudio.Core.dll','NAudio.Wasapi.dll','NAudio-LICENSE.txt','MusicCue.ico','MusicCue-Cue-Key.svg','README.md')
$staticSourceMap = [ordered]@{
    'NAudio.Core.dll'      = Join-Path $PSScriptRoot 'deps\NAudio.Core.dll'
    'NAudio.Wasapi.dll'    = Join-Path $PSScriptRoot 'deps\NAudio.Wasapi.dll'
    'NAudio-LICENSE.txt'   = Join-Path $PSScriptRoot 'deps\NAudio-LICENSE.txt'
    'MusicCue.ico'         = Join-Path $PSScriptRoot 'MusicCue.ico'
    'MusicCue-Cue-Key.svg' = Join-Path $PSScriptRoot 'MusicCue-Cue-Key.svg'
    'README.md'            = Join-Path $PSScriptRoot 'README.md'
}
$inputs = @{}
foreach ($name in $staticSourceMap.Keys) {
    $file = Get-Item -LiteralPath $staticSourceMap[$name]
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Invalid source asset: $name" }
    $inputs[$name] = $file.FullName
}
$work = (New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot ('installer-build-' + [Guid]::NewGuid().ToString('N')))).FullName
$stageVersion = Join-Path $work 'AppVersion.cs'
$payload = Join-Path $work 'payload.zip'
$build = Join-Path $work $assetMatch.Value
$app = Join-Path $work 'MusicCueLive.exe'
$charset = [Text.UTF8Encoding]::new($false)
function Publish-File([string]$SourceFile, [string]$DestinationFile) {
    $temp = Join-Path ([IO.Path]::GetDirectoryName($DestinationFile)) ('.musiccue-publish-' + [Guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [IO.File]::Copy($SourceFile, $temp)
        if ([IO.File]::Exists($DestinationFile)) { [IO.File]::Replace($temp, $DestinationFile, [NullString]::Value) }
        else { [IO.File]::Move($temp, $DestinationFile) }
    } finally {
        if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
    }
}
try {
    $versionSource = $versionSource.Remove($displayMatch.Index, $displayMatch.Length).Insert($displayMatch.Index, $Version)
    [IO.File]::WriteAllText($stageVersion, $versionSource, $charset)
    & (Join-Path $PSScriptRoot 'Build.ps1') -Name MusicCueLive -Sources (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'VisualSources.txt')) -Gui -AppIcon -OutputDirectory $work -VersionSource $stageVersion
    $inputs['MusicCueLive.exe'] = $app
    $inputs['README.md'] = Join-Path $PSScriptRoot 'README.md'

    Add-Type -AssemblyName 'System.IO.Compression','System.IO.Compression.FileSystem'
    $zip = [IO.Compression.ZipFile]::Open($payload, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in $required) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $inputs[$name], $name, [IO.Compression.CompressionLevel]::Optimal)
        }
    } finally { $zip.Dispose() }
    $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    if (!(Test-Path -LiteralPath (Join-Path $fx 'csc.exe'))) { $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
    $references = @('/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Core.dll')
    foreach ($assembly in 'System.IO.Compression','System.IO.Compression.FileSystem') {
        $dll = (Get-ChildItem -Path "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\$assembly\*\$assembly.dll" | Select-Object -First 1).FullName
        if (!$dll) { throw "Missing .NET Framework reference: $assembly" }
        $references += "/r:$dll"
    }
    $icon = $inputs['MusicCue.ico']
    $setupManifest = Join-Path $PSScriptRoot 'MusicCueSetup.manifest'
    $names = @('InstallerProgram.cs','InstallerWindow.cs','InstallerEngine.cs','InstallerIntegration.cs','StartupRegistration.cs','AppWindowMessages.cs',
        'StudioTheme.cs','StudioControls.cs','CueTimeFormat.cs','Brand.cs','DarkScrollPanel.cs')
    $sources = $names | ForEach-Object { Join-Path $PSScriptRoot $_ }
    & (Join-Path $fx 'csc.exe') /nologo /optimize+ /warnaserror+ /codepage:65001 /target:winexe /main:InstallerProgram "/out:$build" "/win32manifest:$setupManifest" "/win32icon:$icon" "/resource:$icon,MusicCue.ico" "/resource:$payload,payload.zip" $references $sources $stageVersion
    if ($LASTEXITCODE -ne 0) { throw "Installer compilation failed ($LASTEXITCODE)." }
    foreach ($path in $app,$build) {
        $expected = $Version + '.0'
        if ([Reflection.AssemblyName]::GetAssemblyName($path).Version.ToString() -ne $expected -or
            [Diagnostics.FileVersionInfo]::GetVersionInfo($path).FileVersion -ne $expected) { throw "Version mismatch: $path" }
    }
    $json = [ordered]@{
        version = $Version
        publishedAt = $PublishedAt
        notes = $Notes
        assetName = $assetMatch.Value
        downloadUrl = $feedMatch.Value + $assetMatch.Value
        sha256 = (Get-FileHash -LiteralPath $build -Algorithm SHA256).Hash.ToLowerInvariant()
        sizeBytes = (Get-Item -LiteralPath $build).Length
    } | ConvertTo-Json
    $stageJson = Join-Path $work 'update.json'
    [IO.File]::WriteAllText($stageJson, $json + [Environment]::NewLine, $charset)
    Publish-File $build $output
    Publish-File $stageJson $manifestOutput
    foreach ($name in $required) {
        $dst = Join-Path $release $name
        if (![string]::Equals([IO.Path]::GetFullPath($inputs[$name]), [IO.Path]::GetFullPath($dst), [StringComparison]::OrdinalIgnoreCase)) {
            Publish-File $inputs[$name] $dst
        }
    }
    Get-Item -LiteralPath $output,$manifestOutput
} finally {
    foreach ($name in 'AppVersion.cs','payload.zip','MusicCueLive.exe','NAudio.Core.dll','NAudio.Wasapi.dll',$assetMatch.Value,'update.json') {
        $path = Join-Path $work $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path }
    }
    if (!(Get-ChildItem -LiteralPath $work -Force)) { Remove-Item -LiteralPath $work }
}
