#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$NativeOcrBuild
)

$ErrorActionPreference = 'Stop'
$source = Join-Path (Resolve-Path -LiteralPath $NativeOcrBuild).Path 'ocr'
$destinationPath = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $destinationPath) { throw 'Use a new OCR destination directory.' }
$manifest = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'ocr-files.json') | ConvertFrom-Json -AsHashtable
foreach ($file in $manifest.GetEnumerator()) {
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $source $file.Key)).Hash -ne $file.Value) {
        throw "Unapproved OCR component $($file.Key)."
    }
}
New-Item -ItemType Directory -Path (Join-Path $destinationPath 'tessdata') | Out-Null
foreach ($file in $manifest.Keys) {
    Copy-Item -LiteralPath (Join-Path $source $file) -Destination (Join-Path $destinationPath $file)
}
Write-Output "Prepared $($manifest.Count) pinned OCR files in $destinationPath"
