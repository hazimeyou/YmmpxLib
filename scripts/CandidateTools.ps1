# Dot-source only from the pinned library checkout.
$rc = '2.0.0-rc.1'
$v1Hash = '9D6E0A5F1A6FE096098CE77F2FD7A970A83A5C7F0476844E441F003AAA10FE23'
$sdkHash = @{
    '10' = @{
        'YukkuriMovieMaker.Plugin.dll' = '56D69D6E04EA5E56C9379BC1A86BDFE8D1F6655C54E5BCD8434A91D46C55D175'
        'YukkuriMovieMaker.Controls.dll' = '3AB5A3542A9594B2CD3C43E74C6F559944FC1820A18860568A9C2B4199E8F2E6'
    }
    '11' = @{
        'YukkuriMovieMaker.Plugin.dll' = 'E4CFE084189DA33D0065EA123728C5A233BC281FEC21A4946E53043494ABC66C'
        'YukkuriMovieMaker.Controls.dll' = 'CA5570F4657DDDB40D5834A1EC9C0C31396786529FF373D2CF86F1232799D3E4'
    }
}
function Assert-CandidateCheckout([string]$Root) {
    # Only CI inputs outside the product tree and the generated SDK pin are untracked.
    if ((git -C $Root status --porcelain --untracked-files=normal -- . ':(exclude)inputs/' ':(exclude)library/' ':(exclude)global.json')) {
        throw "Candidate requires a clean checkout: $Root"
    }
    if ((dotnet --version) -ne '11.0.101') { throw 'Use SDK 11.0.101 for rc.1 candidates.' }
}
function Assert-InputHash([string]$Path, [string]$Expected) {
    if ((Get-FileHash -LiteralPath $Path).Hash -ne $Expected) { throw "Unexpected input: $Path" }
}
function Assert-CandidateVersion([string]$Path) {
    $actual = (Get-Item -LiteralPath $Path).VersionInfo.ProductVersion.Split('+')[0]
    if ($actual -ne $rc) { throw "Expected $rc in $Path, found $actual" }
}
function New-CheckedArchive([string]$Path, [hashtable]$Files) {
    $zip = [IO.Compression.ZipFile]::Open($Path, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in ($Files.Keys | Sort-Object)) {
            $source = (Get-Item -LiteralPath $Files[$name]).FullName
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $source, $name)
        }
    } finally { $zip.Dispose() }
    Assert-CandidateArchive $Path $Files
}
function Assert-CandidateArchive([string]$Path, [hashtable]$Files) {
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        if ($zip.Entries.Count -ne $Files.Count) { throw "Wrong entry count: $Path" }
        foreach ($name in $Files.Keys) {
            $entry = $zip.GetEntry($name)
            if (!$entry -or !$entry.Length) { throw "Missing $name in $Path" }
            $stream = $entry.Open()
            try {
                Assert-InputHash $Files[$name] (Get-FileHash -InputStream $stream).Hash
            } finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }
}
function Write-CandidateHashes([string]$Directory) {
    $hashes = foreach ($file in Get-ChildItem -LiteralPath $Directory -File -Recurse -Force | Sort-Object FullName) {
        $relative = [IO.Path]::GetRelativePath($Directory, $file.FullName).Replace('\','/')
        "$((Get-FileHash -LiteralPath $file.FullName).Hash)  $relative"
    }
    $hashes | Set-Content -LiteralPath "$Directory/SHA256SUMS" -Encoding ascii
    $hashes
}
