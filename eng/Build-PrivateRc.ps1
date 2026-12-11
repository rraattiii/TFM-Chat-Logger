#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$Iscc,
    [Parameter(Mandatory)][string]$NativeOcrBuild,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Dotnet = 'dotnet',
    [ValidatePattern('^\d+\.\d+\.\d+(-rc\.\d+)?$')][string]$ReleaseVersion = '1.0.0-rc.2'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path -Parent $PSScriptRoot
$output = [IO.Path]::GetFullPath($OutputDirectory)
$ocrBuild = (Resolve-Path -LiteralPath $NativeOcrBuild).Path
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
    & (Join-Path $PSScriptRoot 'Prepare-OcrPackage.ps1') -Destination (Join-Path $stage 'ocr') -NativeOcrBuild $ocrBuild

    New-Item -ItemType Directory -Path $notices | Out-Null
    if ($ReleaseVersion -like '*-rc.*') {
        Copy-Item -LiteralPath 'PRIVATE_RELEASE_CANDIDATE.md' -Destination $stage
    } else {
        Copy-Item -LiteralPath 'INSTALL.md','PRIVACY.md','RELEASE_NOTES.md' -Destination $stage
    }
    Copy-Item -LiteralPath 'VisualReview/CREDITS_AND_ASSETS.md','eng/THIRD_PARTY_RUNTIME.md','eng/ocr-files.json','eng/ocr-native-sources.json','eng/ocr-toolchain.json','eng/OCR_SOURCE.md' -Destination $notices
    Copy-Item -LiteralPath 'eng/managed-notices' -Destination (Join-Path $notices 'Managed') -Recurse
    Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $compiler) 'license.txt') -Destination (Join-Path $notices 'Inno-Setup-LICENSE.txt')

    $nativeNotices = Join-Path $notices 'Native-OCR'
    New-Item -ItemType Directory -Path $nativeNotices | Out-Null
    foreach ($name in 'Tesseract-and-English-model-Apache-2.0.txt','Tesseract-AUTHORS.txt','Leptonica-BSD-2-Clause.txt','libpng-LICENSE.txt','zlib-LICENSE.txt',
                      'libtiff-LICENSE.md','libjpeg-turbo-LICENSE.md','libjpeg-turbo-README.ijg','libjpeg-turbo-jsimdext.inc') {
        Copy-Item -LiteralPath (Join-Path (Join-Path $ocrBuild 'notices') $name) -Destination $nativeNotices
    }
    Copy-Item -LiteralPath (Join-Path $ocrBuild 'notices/Toolchain') -Destination $nativeNotices -Recurse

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
