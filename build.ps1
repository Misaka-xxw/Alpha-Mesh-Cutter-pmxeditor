param([string]$Editor = 'D:\art\mmd\softwares\PmxEditor_0257e_CHS')
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$api = Join-Path $Editor 'Lib\PEPlugin\PEPlugin.dll'
$dx = Join-Path $Editor 'Lib\SlimDX\x64\SlimDX.dll'
foreach ($file in $compiler, $api, $dx) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing file: $file" }
}
$out = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force $out | Out-Null
$package = Join-Path $out 'clipper2.2.0.0.zip'
$library = Join-Path $out 'Clipper2Lib.dll'
$packageHash = 'F07DFCF6ADCCD035FDE042F0FF6FD6D746B989E9BB361CDA38216F185304172B'
if (!(Test-Path -LiteralPath $package) -or (Get-FileHash -LiteralPath $package).Hash -ne $packageHash) {
    Invoke-WebRequest -UseBasicParsing 'https://api.nuget.org/v3-flatcontainer/clipper2/2.0.0/clipper2.2.0.0.nupkg' -OutFile $package
}
if ((Get-FileHash -LiteralPath $package).Hash -ne $packageHash) { throw 'Clipper2 package hash mismatch.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($package)
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('lib/netstandard2.0/Clipper2Lib.dll'), $library, $true)
    [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('License.txt'), (Join-Path $out 'Clipper2-License.txt'), $true)
} finally { $archive.Dispose() }
$netstandard = Join-Path (Split-Path $compiler) 'netstandard.dll'
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | ForEach-Object FullName
& $compiler /nologo /target:library /platform:anycpu /optimize+ /codepage:65001 "/out:$out\AlphaMeshCutter.dll" "/r:$api" "/r:$dx" "/r:$library" "/r:$netstandard" /r:System.Drawing.dll /r:System.Windows.Forms.dll $sources
if ($LASTEXITCODE) { throw "Build failed ($LASTEXITCODE)" }

