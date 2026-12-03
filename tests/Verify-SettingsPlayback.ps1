$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$tempDirectory = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$testRoot = Join-Path $tempDirectory ('MusicCueSettingsTests-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $testRoot
$previousDpi = [Environment]::GetEnvironmentVariable('MUSICCUE_TEST_DPI')
try {
    $urlSources = Get-Content -LiteralPath (Join-Path $repo 'VisualSources.txt')
    & (Join-Path $repo 'Build.ps1') -Name AudioUrlImporterTests -Sources ($urlSources + 'tests\AudioUrlImporterTests.cs') -Main AudioUrlImporterTests -OutputDirectory $testRoot
    $importTestRoot = Join-Path $testRoot 'audio-test'
    & (Join-Path $testRoot 'AudioUrlImporterTests.exe') $importTestRoot
    if ($LASTEXITCODE -ne 0) { throw 'Audio URL importer tests failed.' }
    $sources = (Get-Content -LiteralPath (Join-Path $repo 'VisualSources.txt')) + @('tests\SettingsPlaybackTests.cs','tests\AudioUrlImporterTests.cs')
    & (Join-Path $repo 'Build.ps1') -Name SettingsPlaybackTests -Sources $sources -Main DpiLayoutVerification -AppIcon -DpiLayoutTest -OutputDirectory $testRoot
    $exe = Join-Path $testRoot 'SettingsPlaybackTests.exe'
    foreach ($dpi in 96, 120, 144) {
        $data = Join-Path $testRoot "data-$dpi"
        $null = New-Item -ItemType Directory -Path $data
        $env:MUSICCUE_TEST_DPI = [string]$dpi
        if ($dpi -eq 96) { & $exe $data '--playback' }
        else { & $exe $data }
        if ($LASTEXITCODE -ne 0) { throw "Regression tests failed at $dpi DPI." }
    }
} finally {
    [Environment]::SetEnvironmentVariable('MUSICCUE_TEST_DPI', $previousDpi)
    $target = (Resolve-Path -LiteralPath $testRoot).Path
    if ([IO.Path]::GetDirectoryName($target) -ne $tempDirectory.TrimEnd('\') -or
        [IO.Path]::GetFileName($target) -notmatch '\AMusicCueSettingsTests-[a-f0-9]{32}\z') { throw "Unexpected test directory: $target" }
    Remove-Item -LiteralPath $target -Recurse -Force
}
