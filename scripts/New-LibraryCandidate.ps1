#requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$Assets,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$Sdk11
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. "$PSScriptRoot/CandidateTools.ps1"
$assets = (Get-Item -LiteralPath $Assets).FullName
$sdk11 = (Get-Item -LiteralPath $Sdk11).FullName
Assert-CandidateCheckout "$PSScriptRoot/.."
$destination = (New-Item -ItemType Directory -Path $Output).FullName
$work = [IO.Directory]::CreateTempSubdirectory('ymmpx-library-').FullName
Push-Location "$PSScriptRoot/.."
try {
    & ./scripts/Prepare-V1.ps1 "$assets/YmmpxLib-v1.1.0.zip"
    $ymme = "$assets/YmmpxLibPlugin.ymme"
    $v1 = "$work/v1"
    $stream = [IO.File]::OpenRead($ymme)
    try {
        if ((Get-FileHash -InputStream $stream).Hash -ne '9D5EE82C96D6A5ED57D805306CFE037A6669F0D3D15D6C28919E1A59158680DA') {
            throw 'Expected official v1.1.0 ymme.'
        }
        $stream.Position = 0
        [IO.Compression.ZipFile]::ExtractToDirectory($stream, $v1)
    } finally { $stream.Dispose() }
    Assert-InputHash "$v1/YmmpxLib.dll" $v1Hash
    Assert-InputHash './libs/YMM4/YukkuriMovieMaker.Plugin.dll' $sdkHash['10']['YukkuriMovieMaker.Plugin.dll']
    Assert-InputHash "$sdk11/YukkuriMovieMaker.Plugin.dll" $sdkHash['11']['YukkuriMovieMaker.Plugin.dll']
    $core = './YmmpxLibV2/bin/Release/net10.0'
    foreach ($net in '10','11') {
        $flags = @()
        if ($net -eq '11') { $flags += "-p:YmmpxSdk11=$sdk11" }
        dotnet build YmmpxLibV2Plugin -c Release "-p:Version=$rc" @flags
        $build = "./YmmpxLibV2Plugin/bin/Release/net$net.0-windows10.0.19041.0"
        $files = @{}
        foreach ($name in 'LICENSE.txt','README.md','YmmpxLib.dll','YmmpxLib.deps.json','YmmpxLibPlugin.dll','YmmpxLibPlugin.deps.json') {
            $files[$name] = "$v1/$name"
        }
        foreach ($name in 'YmmpxLibV2.dll','YmmpxLibV2Plugin.dll') {
            $files[$name] = "$build/$name"
            Assert-CandidateVersion $files[$name]
        }
        $target = (New-Item -ItemType Directory -Path "$destination/net$net").FullName
        # Generate outside the artifact tree. Never upload the builder's staging directory.
        $folder = (New-Item -ItemType Directory -Path "$work/net$net").FullName
        & ./scripts/New-UnifiedPackage.ps1 $ymme $build $folder
        Assert-CandidateArchive "$folder/YmmpxLibPlugin.ymme" $files
        [IO.File]::Move("$folder/YmmpxLibPlugin.ymme", "$target/YmmpxLibPlugin.ymme")
        & ./scripts/Test-UnifiedPackage.ps1 $ymme $build
    }
    dotnet pack YmmpxLibV2 -c Release --no-build "-p:Version=$rc" -o $destination
    $nupkg = "$destination/YmmpxLibV2.$rc.nupkg"
    $files = @{
        'README.md' = './docs/v2/nuget.md'
        'lib/net10.0/YmmpxLib.dll' = "$v1/YmmpxLib.dll"
        'lib/net10.0/YmmpxLibV2.dll' = "$core/YmmpxLibV2.dll"
        'lib/net10.0/YmmpxLibV2.xml' = "$core/YmmpxLibV2.xml"
        'licenses/v1/LICENSE.txt' = './libs/v1.1.0/LICENSE.txt'
    }
    $zip = [IO.Compression.ZipFile]::OpenRead($nupkg)
    try {
        foreach ($name in '_rels/.rels','YmmpxLibV2.nuspec','[Content_Types].xml','package/services/metadata/core-properties/nuget.psmdcp') {
            $file = Join-Path $work ([IO.Path]::GetFileName($name))
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry($name), $file)
            $files[$name] = $file
        }
    } finally { $zip.Dispose() }
    Assert-CandidateArchive $nupkg $files
    New-CheckedArchive "$destination/YmmpxLibV2-$rc-net10.zip" @{
        'YmmpxLib.dll' = "$v1/YmmpxLib.dll"
        'YmmpxLibV2.dll' = "$core/YmmpxLibV2.dll"
        'YmmpxLibV2.xml' = "$core/YmmpxLibV2.xml"
        'LICENSE' = 'LICENSE'
        'licenses/v1/LICENSE.txt' = './libs/v1.1.0/LICENSE.txt'
        'unified-api.md' = './docs/v2/unified-api.md'
    }
    Copy-Item ./docs/v2/distribution-r11.md $destination
    git rev-parse HEAD | Set-Content "$destination/library-commit.txt"
    Write-CandidateHashes $destination
} finally { Pop-Location }
