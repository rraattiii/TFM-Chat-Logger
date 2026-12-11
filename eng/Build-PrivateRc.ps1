#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$Iscc,
    [Parameter(Mandatory)][string]$ArchiveCache,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Dotnet = 'dotnet',
    [ValidatePattern('^\d+\.\d+\.\d+(-rc\.\d+)?$')][string]$ReleaseVersion = '1.0.0-rc.2'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path -Parent $PSScriptRoot
$output = [IO.Path]::GetFullPath($OutputDirectory)
$archivePath = [IO.Path]::GetFullPath($ArchiveCache)
$compiler = (Get-Command $Iscc -CommandType Application).Source
if (Test-Path -LiteralPath $output) { throw 'Choose a new release output directory.' }
$stage = Join-Path $output 'app'
$build = Join-Path $output 'build'
$installer = Join-Path $output 'installer'
$notices = Join-Path $stage 'Notices'

Push-Location $repo
try {
    & $Dotnet restore TFMChatLogger.App -r win-x64 --locked-mode -p:SelfContained=true -p:PublishSingleFile=true -p:WoodenInterface=true "-p:ArtifactsPath=$build"
    & $Dotnet publish TFMChatLogger.App -c Release -r win-x64 --self-contained --no-restore --output $stage --artifacts-path $build -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:WoodenInterface=true "-p:InformationalVersion=$ReleaseVersion"
    & (Join-Path $PSScriptRoot 'Prepare-OcrPackage.ps1') -Destination (Join-Path $stage 'ocr') -ArchiveCache $archivePath

    New-Item -ItemType Directory -Path $notices | Out-Null
    if ($ReleaseVersion -like '*-rc.*') {
        Copy-Item -LiteralPath 'PRIVATE_RELEASE_CANDIDATE.md' -Destination $stage
    } else {
        Copy-Item -LiteralPath 'INSTALL.md','PRIVACY.md','RELEASE_NOTES.md' -Destination $stage
    }
    Copy-Item -LiteralPath 'VisualReview/CREDITS_AND_ASSETS.md','eng/THIRD_PARTY_RUNTIME.md','eng/ocr-files.json','eng/ocr-sources.json' -Destination $notices
    Copy-Item -LiteralPath 'eng/licenses' -Destination (Join-Path $notices 'Supplemental') -Recurse
    Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $compiler) 'license.txt') -Destination (Join-Path $notices 'Inno-Setup-LICENSE.txt')

    $packages = Get-Content -Raw -LiteralPath 'eng/ocr-sources.json' | ConvertFrom-Json -AsHashtable
    foreach ($package in $packages.GetEnumerator()) {
        $archive = Join-Path $archivePath ([IO.Path]::GetFileName(([Uri]$package.Value.url).AbsolutePath))
        $destination = Join-Path $notices ('OCR/' + $package.Key)
        New-Item -ItemType Directory -Path $destination | Out-Null
        $entries = @(tar.exe -tf $archive | Where-Object { $_ -match '^ucrt64/share/licenses/[\w.+-]+/[\w.+-]+$' })
        tar.exe -xf $archive -C $destination '.PKGINFO' '.BUILDINFO' @entries
    }

    $nuget = (& $Dotnet nuget locals global-packages --list) -replace '^global-packages: ', ''
    $runtimePackages = @(
        'microsoft.netcore.app.runtime.win-x64/10.0.16'
        'microsoft.windowsdesktop.app.runtime.win-x64/10.0.16'
        'microsoft.data.sqlite.core/10.0.16'
        'microsoft.extensions.dependencyinjection.abstractions/10.0.16'
        'microsoft.extensions.logging.abstractions/10.0.16'
        'sqlitepclraw.config.e_sqlite3/3.0.5'
        'sqlitepclraw.core/3.0.5'
        'sqlitepclraw.provider.e_sqlite3/3.0.5'
        'sourcegear.sqlite3/3.55.0'
    )
    foreach ($package in $runtimePackages) {
        $destination = Join-Path $notices "Runtime/$package"
        New-Item -ItemType Directory -Path $destination | Out-Null
        Get-ChildItem -LiteralPath (Join-Path $nuget $package) -File |
            Where-Object { $_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES)(\.txt)?$|\.nuspec$' } |
            Copy-Item -Destination $destination
    }
    & $compiler "/DReleaseVersion=$ReleaseVersion" "/DPackageDir=$stage" "/DSetupOutput=$installer" (Join-Path $PSScriptRoot 'TFMChatLogger.iss')
}
finally {
    Pop-Location
}
