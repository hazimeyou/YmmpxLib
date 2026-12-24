param([Parameter(Mandatory)][string]$ReleaseZip)
$ErrorActionPreference = 'Stop'
if ((Get-FileHash -LiteralPath $ReleaseZip).Hash -ne 'B958B85F5669150E67357F01086D8F233237BF33D308DDCDA9ED81E0277666E0') {
    throw 'Expected official YmmpxLib-v1.1.0.zip'
}
$dir = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '../libs/v1.1.0'))
$file = Join-Path $dir.FullName 'YmmpxLib.dll'
if (!(Test-Path -LiteralPath $file)) {
    $archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $ReleaseZip).Path)
    try { [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('YmmpxLib.dll'), $file, $false) }
    finally { $archive.Dispose() }
}
if ((Get-FileHash -LiteralPath $file).Hash -ne '9D6E0A5F1A6FE096098CE77F2FD7A970A83A5C7F0476844E441F003AAA10FE23') {
    throw 'Unexpected existing v1 binary. No overwrite.'
}
