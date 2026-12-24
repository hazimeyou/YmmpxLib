# Network access is explicit. Use only in a clean checkout.
param([Parameter(Mandatory)][string]$Assets)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath "$PSScriptRoot/../libs/YMM4") { throw 'Use a clean checkout or provide SDKs offline.' }
$folder = (New-Item -ItemType Directory -Path $Assets).FullName
foreach ($name in 'YmmpxLib-v1.1.0.zip','YmmpxLibPlugin.ymme') {
    Invoke-WebRequest -Uri "https://github.com/hazimeyou/YmmpxLib/releases/download/v1.1.0/$name" -OutFile (Join-Path $folder $name)
}
& "$PSScriptRoot/Prepare-V1.ps1" "$folder/YmmpxLib-v1.1.0.zip"
& "$PSScriptRoot/fetch-ymm4-libs.ps1" -OutputDir "$PSScriptRoot/../libs/YMM4" -ReleaseTag v4.54.0.0 `
    -AssetName YukkuriMovieMaker_v4.54.0.0.zip -ExpectedSha256 4b6d1690c41f1c24be71e023e6b8c8088c3d8b0a1a040f8bfe626f4a5b0cf660
& "$PSScriptRoot/fetch-ymm4-libs.ps1" -OutputDir "$folder/sdk11" -ReleaseTag v4.58.0.0 `
    -AssetName YukkuriMovieMaker_v4.58.0.0_Lite.zip -ExpectedSha256 88cd71150463233e58a20ddffb5af815449fc7b52839a7cc6c9813551fd031ca
