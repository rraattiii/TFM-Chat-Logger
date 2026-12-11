param(
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$ArchiveCache
)

$ErrorActionPreference = 'Stop'
$sources = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'ocr-sources.json') | ConvertFrom-Json -AsHashtable
$hashes = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'ocr-files.json') | ConvertFrom-Json -AsHashtable
$destinationPath = [IO.Path]::GetFullPath($Destination)
$cachePath = [IO.Path]::GetFullPath($ArchiveCache)
if (Test-Path -LiteralPath $destinationPath) { throw 'Use a new OCR destination directory.' }
New-Item -ItemType Directory -Force -Path $cachePath | Out-Null
$tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path
$staging = Join-Path $tempRoot ("tfm-ocr-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging | Out-Null
try {
    $packageFiles = Join-Path $staging 'package'
    $verified = Join-Path $staging 'verified'
    New-Item -ItemType Directory -Path $packageFiles, (Join-Path $verified 'tessdata') | Out-Null
    foreach ($package in $sources.Values) {
        $uri = [Uri]$package.url
        if ($uri.Scheme -ne 'https' -or $uri.Host -ne 'mirror.msys2.org') { throw 'Unexpected package source.' }
        $archive = Join-Path $cachePath ([IO.Path]::GetFileName($uri.AbsolutePath))
        if (!(Test-Path -LiteralPath $archive)) {
            $download = Join-Path $staging 'download.pkg'
            curl.exe --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --output $download $uri.AbsoluteUri
            if ($LASTEXITCODE -ne 0) { throw "Could not fetch $($uri.AbsoluteUri)" }
            if ((Get-FileHash -Algorithm SHA256 -LiteralPath $download).Hash -ne $package.sha256) { throw 'Package digest changed.' }
            Move-Item -LiteralPath $download -Destination $archive
        }
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash -ne $package.sha256) { throw 'Cached package digest changed.' }
        $entries = @($package.files.Values)
        tar.exe -xf $archive -C $packageFiles @entries
        if ($LASTEXITCODE -ne 0) { throw "Could not extract $archive" }
        foreach ($file in $package.files.GetEnumerator()) {
            $source = Join-Path $packageFiles $file.Value
            if ((Get-FileHash -Algorithm SHA256 -LiteralPath $source).Hash -ne $hashes[$file.Key]) {
                throw "Unapproved OCR component $($file.Key)"
            }
            Copy-Item -LiteralPath $source -Destination (Join-Path $verified $file.Key)
        }
    }
    Copy-Item -LiteralPath $verified -Destination $destinationPath -Recurse
    Write-Output "Prepared $($hashes.Count) pinned OCR components in $destinationPath"
}
finally {
    $resolved = (Resolve-Path -LiteralPath $staging).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq $tempRoot -and [IO.Path]::GetFileName($resolved) -like 'tfm-ocr-*') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
