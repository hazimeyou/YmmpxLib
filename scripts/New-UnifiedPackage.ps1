#requires -Version 7.6
# Build offline. Never install or update an existing environment.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$V1Ymme,
    [Parameter(Mandatory)][string]$V2Build,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$CheckPluginRoot
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$source = (Get-Item -LiteralPath $V1Ymme).FullName
$build = (Get-Item -LiteralPath $V2Build).FullName
$parent = (Get-Item -LiteralPath $OutputDirectory).FullName
$filename = 'YmmpxLibPlugin.ymme'
$output = Join-Path $parent $filename
$names = @('YmmpxLib.dll','YmmpxLibPlugin.dll','YmmpxLibV2.dll','YmmpxLibV2Plugin.dll')

function Assert-CompatibleDirectory([System.IO.DirectoryInfo]$Directory, [string]$Expected, [string]$Stage) {
    if ($Directory.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked folder: $Directory" }
    foreach ($item in Get-ChildItem -Force -LiteralPath $Directory.FullName) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked entry: $item" }
        if ($item.PSIsContainer) {
            Assert-CompatibleDirectory $item $Expected $Stage
        } elseif ($item.Name -in $names) {
            if ($item.DirectoryName -ne $Expected) { throw "Duplicate assembly: $item" }
            $candidate = Join-Path $Stage $item.Name
            if ((Get-FileHash -LiteralPath $candidate).Hash -ne (Get-FileHash -LiteralPath $item.FullName).Hash) {
                throw "Different installed binary, review version before updating: $item"
            }
        }
    }
}

# Keep the input open without write sharing between digest validation and extraction.
$stream = [IO.File]::OpenRead($source)
try {
    $digest = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
    if ($digest -ne '9D5EE82C96D6A5ED57D805306CFE037A6669F0D3D15D6C28919E1A59158680DA') {
        throw 'Expected the official v1.1.0 YmmpxLibPlugin.ymme.'
    }
    $stream.Position = 0
    $stage = Join-Path $parent ('staging-' + [guid]::NewGuid().ToString('N'))
    [IO.Compression.ZipFile]::ExtractToDirectory($stream, $stage)
} finally {
    $stream.Dispose()
}
foreach ($name in $names[2..3]) {
    $file = Join-Path $stage $name
    [IO.File]::Copy((Join-Path $build $name), $file)
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($file)
    if ($version.FileMajorPart -ne 2 -or $version.OriginalFilename -ne $name) {
        throw "Unexpected v2 binary: $name"
    }
}
if ($CheckPluginRoot) {
    $root = Get-Item -LiteralPath $CheckPluginRoot
    Assert-CompatibleDirectory $root (Join-Path $root.FullName 'YmmpxLibPlugin') $stage
}
# Preserve the v1 archive layout and identity. No Data or other build outputs.
$archive = "$stage.ymme"
$zip = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in $names + @('YmmpxLib.deps.json','YmmpxLibPlugin.deps.json','README.md','LICENSE.txt')) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $stage $name), $name)
    }
} finally {
    $zip.Dispose()
}
[IO.File]::Move($archive, $output)
Get-FileHash -Algorithm SHA256 -LiteralPath $output
