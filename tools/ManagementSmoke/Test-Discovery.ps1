param([ValidateSet("Debug","Release")]$Configuration="Release",[string]$Sdk11)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$tfm = if ($Sdk11) { 'net11.0' } else { 'net10.0' }
$flags = @(if ($Sdk11) { "-p:YmmpxSdk11=$Sdk11" })
dotnet build $PSScriptRoot -c $Configuration @flags
$bin = "$PSScriptRoot/bin/$Configuration/$tfm-windows10.0.19041.0"
foreach ($case in 'missing','damaged','incompatible') {
    $folder = [IO.Directory]::CreateTempSubdirectory("discovery-$case-").FullName
    Get-ChildItem -File $bin | Where-Object Name -ne YmmpxLibV2.dll | Copy-Item -Destination $folder
    if ($case -eq 'damaged') { 'damaged' | Set-Content "$folder/YmmpxLibV2.dll" }
    if ($case -eq 'incompatible') { Copy-Item "$bin/YmmpxLib.dll" "$folder/YmmpxLibV2.dll" }
    Write-Output "$tfm $Configuration $case"
    dotnet "$folder/ManagementSmoke.dll" --repair
}
