param([Parameter(Mandatory)][string]$ReleaseZip)
$ErrorActionPreference = 'Stop'
$files = @{
    'YmmpxLib.dll' = '9D6E0A5F1A6FE096098CE77F2FD7A970A83A5C7F0476844E441F003AAA10FE23'
    'LICENSE.txt' = 'D4A21905AEF3AE4BF9472633E2E3D04934DF000779DC2AE77D46363578409FB9'
}
$stream = [IO.File]::OpenRead((Get-Item -LiteralPath $ReleaseZip).FullName)
try {
    if ((Get-FileHash -InputStream $stream).Hash -ne 'B958B85F5669150E67357F01086D8F233237BF33D308DDCDA9ED81E0277666E0') {
        throw 'Expected official YmmpxLib-v1.1.0.zip'
    }
    $stream.Position = 0
    $archive = [IO.Compression.ZipArchive]::new($stream)
    try {
        $dir = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '../libs/v1.1.0'))
        foreach ($name in $files.Keys) {
            $file = Join-Path $dir.FullName $name
            if (!(Test-Path -LiteralPath $file)) {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry($name), $file, $false)
            }
            if ((Get-FileHash -LiteralPath $file).Hash -ne $files[$name]) {
                throw "Unexpected v1 file: $name. No overwrite."
            }
        }
    } finally { $archive.Dispose() }
} finally { $stream.Dispose() }
