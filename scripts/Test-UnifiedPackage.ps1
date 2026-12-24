#requires -Version 7.6
param(
    [Parameter(Mandatory)][string]$V1Ymme,
    [Parameter(Mandatory)][string]$V2Build
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$dir = [IO.Directory]::CreateTempSubdirectory('ymmpx-upgrade-').FullName
$root = Join-Path $dir 'user/plugin'
$folder = Join-Path $root 'YmmpxLibPlugin'
$old = Join-Path $root 'YmmpxLibV2Plugin/Data'
$new = Join-Path $folder 'Data/v2'
$package = Join-Path $dir 'YmmpxLibPlugin.ymme'
$builder = Join-Path $PSScriptRoot 'New-UnifiedPackage.ps1'
$v1 = (Get-Item -LiteralPath $V1Ymme).FullName
# Only extract the v1 input after verifying the same bytes as the builder.
$bytes = [IO.File]::ReadAllBytes($v1)
if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ne '9D5EE82C96D6A5ED57D805306CFE037A6669F0D3D15D6C28919E1A59158680DA') {
    throw 'Wrong v1 input.'
}
[IO.Compression.ZipFile]::ExtractToDirectory([IO.MemoryStream]::new($bytes), $folder)
& $builder $v1 $V2Build $dir $root
function Get-Snapshot {
    (Get-ChildItem -File -Recurse -LiteralPath $new,$old | Sort-Object FullName | Get-FileHash |
        ForEach-Object { $_.Path + $_.Hash }) -join '|'
}
foreach ($path in $old,$new) {
    [void][IO.Directory]::CreateDirectory($path)
    foreach ($name in 'settings.json','dependencies.json','settings.json.bak','dependencies.json.bak') {
        [IO.File]::WriteAllText((Join-Path $path $name), [guid]::NewGuid().ToString())
    }
}
$before = Get-Snapshot
foreach ($step in 'upgrade','repeat') {
    [IO.Compression.ZipFile]::ExtractToDirectory($package, $folder, $true)
    if ((Get-Snapshot) -ne $before) { throw "Data changed: $step" }
    if (@(Get-ChildItem -File -Filter '*.dll' -LiteralPath $folder).Count -ne 4) { throw 'Missing assembly' }
}
$repeat = [IO.Directory]::CreateDirectory("$dir/repeat")
& $builder $v1 $V2Build $repeat.FullName $root
function Assert-Rejected([string]$Case, [string]$Reason) {
    $out = [IO.Directory]::CreateDirectory("$dir/$Case")
    try {
        & $builder $v1 $V2Build $out.FullName $root
    } catch {
        if ($_.Exception.Message.StartsWith($Reason) -and !(Test-Path -LiteralPath "$out/YmmpxLibPlugin.ymme")) { return }
        throw
    }
    throw "Accepted: $Case"
}
[IO.File]::WriteAllText("$root/YmmpxLibV2Plugin/YmmpxLibV2.dll", 'synthetic duplicate')
Assert-Rejected duplicate 'Duplicate assembly'
# Separate mock root to avoid depending on directory enumeration order.
$root = "$dir/newer"
[void][IO.Directory]::CreateDirectory("$root/YmmpxLibPlugin")
[IO.File]::WriteAllText("$root/YmmpxLibPlugin/YmmpxLib.dll", 'synthetic newer or unknown')
Assert-Rejected conflict 'Different installed binary'
if ((Get-Snapshot) -ne $before) { throw 'Preflight changed Data' }
"PASS v1 upgrade, repeat, 8 Data hashes, duplicate and version conflict guards. $dir"
