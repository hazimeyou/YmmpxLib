# Test the generated package in an isolated application with an empty package cache.
param([Parameter(Mandatory)][string]$Feed)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. "$PSScriptRoot/CandidateTools.ps1"
$source = (Get-Item -LiteralPath $Feed).FullName
$root = [IO.Directory]::CreateTempSubdirectory('ymmpx-feed-').FullName
$oldCache = $env:NUGET_PACKAGES
$env:NUGET_PACKAGES = "$root/cache"
Push-Location $root
try {
    '{"sdk":{"version":"11.0.101","rollForward":"disable"}}' | Set-Content global.json
    if ((dotnet --version) -ne '11.0.101') { throw 'Expected SDK 11.0.101.' }
    Copy-Item "$PSScriptRoot/../tools/UnifiedSample/*.cs" .
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="YmmpxLibV2" Version="[$rc]" />
  </ItemGroup>
</Project>
"@ | Set-Content Sample.csproj
    dotnet restore Sample.csproj --source $source -p:NuGetAudit=false
    dotnet build Sample.csproj -c Release --no-restore
    $out = "$root/bin/Release/net10.0"
    Assert-InputHash "$out/YmmpxLib.dll" $v1Hash
    Assert-CandidateVersion "$out/YmmpxLibV2.dll"
    '{"FilePath":"demo.png"}' | Set-Content demo.ymmp
    'synthetic' | Set-Content demo.png
    'YES' | dotnet "$out/Sample.dll" "$root/demo.ymmp" "$root/demo.ymmpx" "$root/local" demo.png
    dotnet "$out/Sample.dll" "$root/demo.ymmpx" "$root/restored"
    "PASS local-only feed, both Core assemblies, synthetic sample pack/extract: $root"
    # Simulate an existing direct reference in a second app with another empty cache.
    $client = [IO.Directory]::CreateDirectory("$root/mixed").FullName
    $env:NUGET_PACKAGES = "$root/mixed-cache"
    $pinned = "$PSScriptRoot/../libs/v1.1.0/YmmpxLib.dll"
    Assert-InputHash $pinned $v1Hash
    Copy-Item -LiteralPath $pinned -Destination "$client/YmmpxLib.dll"
    Copy-Item -LiteralPath "$PSScriptRoot/../tools/FeedSmoke/Program.cs" -Destination $client
    $reference = '<Reference Include="YmmpxLib" HintPath="YmmpxLib.dll" Private="true" />'
    (Get-Content Sample.csproj -Raw).Replace('</ItemGroup>', "$reference</ItemGroup>") |
        Set-Content "$client/Mixed.csproj"
    dotnet restore "$client/Mixed.csproj" --source $source -p:NuGetAudit=false
    dotnet build "$client/Mixed.csproj" -c Release --no-restore -warnaserror:MSB3277
    $bin = "$client/bin/Release/net10.0"
    foreach ($dll in 'YmmpxLib.dll','YmmpxLibV2.dll') {
        if (@(Get-ChildItem -LiteralPath $bin -Recurse -File -Filter $dll).Count -ne 1) {
            throw "Missing or duplicate reference: $dll"
        }
    }
    Assert-InputHash "$bin/YmmpxLib.dll" $v1Hash
    Assert-CandidateVersion "$bin/YmmpxLibV2.dll"
    dotnet "$bin/Mixed.dll"
} finally {
    Pop-Location
    $env:NUGET_PACKAGES = $oldCache
}
