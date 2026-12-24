# Documentation index only. Run after a Release build. Does not load assemblies.
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '..'
$xml = [xml](Get-Content -LiteralPath "$root/YmmpxLibV2/bin/Release/net10.0/YmmpxLibV2.xml" -Raw)
$ids = [string[]]$xml.doc.members.member.name
[Array]::Sort($ids, [StringComparer]::Ordinal)
$ids | Set-Content -LiteralPath "$root/docs/v2/api-doc-ids.txt" -Encoding utf8
