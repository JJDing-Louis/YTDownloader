param(
    [Parameter(Mandatory = $true)]
    [string]$Path,

    [Parameter(Mandatory = $true)]
    [string]$OutputFile,

    [string]$Filter = "*"
)

$ErrorActionPreference = "Stop"

$resolvedPath = Resolve-Path -LiteralPath $Path
$outputDirectory = Split-Path -Parent $OutputFile

if ($outputDirectory -and -not (Test-Path -LiteralPath $outputDirectory)) {
    New-Item -ItemType Directory -Path $outputDirectory | Out-Null
}

$outputLeaf = Split-Path -Leaf $OutputFile
$files = Get-ChildItem -LiteralPath $resolvedPath -File -Filter $Filter |
    Where-Object { $_.Name -ne $outputLeaf } |
    Sort-Object Name

if (-not $files) {
    throw "No files found in '$Path' matching filter '$Filter'."
}

$lines = foreach ($file in $files) {
    $hash = Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256
    "$($hash.Hash.ToLowerInvariant())  $($file.Name)"
}

$lines | Set-Content -LiteralPath $OutputFile -Encoding utf8
Write-Host "Wrote SHA256 hashes to $OutputFile"
