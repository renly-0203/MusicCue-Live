param([Parameter(Mandatory=$true)][string]$Name,[Parameter(Mandatory=$true)][string[]]$Sources,[switch]$Gui,[string]$Main,[switch]$AppIcon,[switch]$DpiLayoutTest,[string]$OutputDirectory,[string]$VersionSource)
$ErrorActionPreference = 'Stop'
if (!$OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot 'output\portable' }
if (!(Test-Path -LiteralPath $OutputDirectory -PathType Container)) {
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
}
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$sdk = (Get-ChildItem -Path "${env:ProgramFiles(x86)}\Windows Kits\10\UnionMetadata\*\Windows.winmd" | Where-Object BaseName -eq Windows | Where-Object { $_.Directory.Name -match '^\d' } | Sort-Object { [version]$_.Directory.Name } -Descending | Select-Object -First 1).FullName
$facade = (Get-ChildItem -Path "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Runtime\*\System.Runtime.dll" | Select-Object -First 1).FullName
$target = if ($Gui) { 'winexe' } else { 'exe' }
$out = Join-Path $OutputDirectory ($Name + '.exe')
$filePaths = $Sources | ForEach-Object { if ($_ -eq 'AppVersion.cs' -and $VersionSource) { $VersionSource } else { Join-Path $PSScriptRoot $_ } }
$interop = (Get-ChildItem -Path "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Runtime.InteropServices.WindowsRuntime\*\System.Runtime.InteropServices.WindowsRuntime.dll" | Select-Object -First 1).FullName
$entry = if ($Main) { @("/main:$Main") } else { @() }
if (($Sources -contains 'LocalPlayer.cs') -or ($Sources -contains 'AudioMix.cs') -or ($Sources -contains 'VoiceActivityMonitor.cs')) {
    $netstandard = (Get-ChildItem -Path "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\netstandard\*\netstandard.dll" | Select-Object -First 1).FullName
    $entry = @($entry) + @("/r:$netstandard", "/r:$PSScriptRoot\deps\NAudio.Core.dll", "/r:$PSScriptRoot\deps\NAudio.Wasapi.dll")
    foreach ($dll in 'NAudio.Core.dll','NAudio.Wasapi.dll') {
        $srcDll = Join-Path $PSScriptRoot "deps\$dll"
        $dstDll = Join-Path $OutputDirectory $dll
        if (![string]::Equals($srcDll, $dstDll, [StringComparison]::OrdinalIgnoreCase)) {
            Copy-Item -LiteralPath $srcDll -Destination $dstDll -Force
        }
    }
}
if ($AppIcon) { $entry = @($entry) + @("/win32icon:$PSScriptRoot\MusicCue.ico", "/resource:$PSScriptRoot\MusicCue.ico,MusicCue.ico") }
$entry = @($entry) + @("/win32manifest:$PSScriptRoot\MusicCue.manifest")
if ($DpiLayoutTest) {
    if ($Main -ne 'DpiLayoutVerification') { throw 'DPI overrides are allowed only in the DPI test executable.' }
    $entry += '/define:DPI_LAYOUT_TEST'
}
if (($Sources -contains 'AppUpdater.cs') -or ($Sources -contains 'AudioUrlImporter.cs')) {
    foreach ($assembly in 'System.Net.Http') {
        $dll = (Get-ChildItem -Path "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\$assembly\*\$assembly.dll" | Select-Object -First 1).FullName
        if (!$dll) { throw "Missing .NET Framework reference: $assembly" }
        $entry += "/r:$dll"
    }
}
& "$fx\csc.exe" /nologo /optimize+ /warnaserror+ /codepage:65001 "/target:$target" "/out:$out" "/r:$fx\System.Runtime.WindowsRuntime.dll" "/r:$sdk" "/r:$facade" "/r:$interop" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Xml.dll $entry $filePaths
if ($LASTEXITCODE -ne 0) { throw "Compilation of $Name failed ($LASTEXITCODE)" }
