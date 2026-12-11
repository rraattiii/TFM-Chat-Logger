#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$ArchiveCache,
    [Parameter(Mandatory)][string]$Toolchain,
    [string]$CmakePath = 'cmake',
    [string]$NinjaPath = 'ninja',
    [ValidateRange(1,32)][int]$Jobs = 4
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$destinationPath = [IO.Path]::GetFullPath($Destination)
$cache = [IO.Path]::GetFullPath($ArchiveCache)
if (Test-Path -LiteralPath $destinationPath) { throw 'Use a new OCR build destination.' }

$llvm = (Resolve-Path -LiteralPath $Toolchain).Path
$bin = Join-Path $llvm 'bin'
$cmake = (Get-Command $CmakePath -CommandType Application).Source
$ninja = (Get-Command $NinjaPath -CommandType Application).Source
$cc = Join-Path $bin 'x86_64-w64-mingw32-clang.exe'
$cxx = Join-Path $bin 'x86_64-w64-mingw32-clang++.exe'
$readobj = Join-Path $bin 'llvm-readobj.exe'
$env:SOURCE_DATE_EPOCH = '1797033600'

$sources = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'ocr-native-sources.json') | ConvertFrom-Json -AsHashtable
$sourceDir = Join-Path $destinationPath 'source'
$prefix = Join-Path $destinationPath 'prefix'
$payload = Join-Path $destinationPath 'ocr'
$notices = Join-Path $destinationPath 'notices'
New-Item -ItemType Directory -Force -Path $cache,$sourceDir,$prefix,$notices,(Join-Path $payload 'tessdata') | Out-Null
foreach ($source in $sources.GetEnumerator()) {
    $archive = Join-Path $cache $source.Key
    if (!(Test-Path -LiteralPath $archive)) {
        $download = Join-Path $destinationPath ($source.Key + '.download')
        curl.exe --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --output $download $source.Value.url
        if ((Get-FileHash -LiteralPath $download).Hash -ne $source.Value.sha256) { throw "Digest mismatch for $($source.Key)." }
        Move-Item -LiteralPath $download -Destination $archive
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $source.Value.sha256) { throw "Digest mismatch for $($source.Key)." }
    if ($source.Key -like '*.tar.gz') { tar.exe -xf $archive -C $sourceDir }
}

$fix = Join-Path $cache 'leptonica-c493a77.patch'
$leptonica = Join-Path $sourceDir 'leptonica-1.87.0'
$byteArray = Join-Path $leptonica 'src/bytearray.c'
$original = (Get-FileHash -LiteralPath $byteArray).Hash
$previousCeiling = $env:GIT_CEILING_DIRECTORIES
$env:GIT_CEILING_DIRECTORIES = $sourceDir
Push-Location $leptonica
try {
    git apply --check --no-index $fix
    git apply --no-index $fix
    if ((Get-FileHash -LiteralPath $byteArray).Hash -eq $original) { throw 'Leptonica security patch was not applied.' }
    git apply --reverse --check --no-index $fix
}
finally {
    Pop-Location
    $env:GIT_CEILING_DIRECTORIES = $previousCeiling
}

$map = '-ffile-prefix-map="' + ($destinationPath.Replace('\','/')) + '"=/tfm-ocr'
$commonArgs = @(
    '-G','Ninja',"-DCMAKE_MAKE_PROGRAM=$ninja",'-DCMAKE_BUILD_TYPE=Release',
    "-DCMAKE_C_COMPILER=$cc","-DCMAKE_CXX_COMPILER=$cxx",
    "-DCMAKE_INSTALL_PREFIX=$prefix","-DCMAKE_PREFIX_PATH=$prefix",
    '-DBUILD_SHARED_LIBS=OFF','-DCMAKE_EXE_LINKER_FLAGS=-static -Wl,--no-insert-timestamp',
    "-DCMAKE_C_FLAGS_INIT=$map","-DCMAKE_CXX_FLAGS_INIT=$map"
)

function Build-Library([string]$Name, [string[]]$Extra) {
    $build = Join-Path $destinationPath "build/$Name"
    & $cmake -S (Join-Path $sourceDir $Name) -B $build @commonArgs @Extra
    & $cmake --build $build --parallel $Jobs
    & $cmake --install $build
}

Build-Library 'zlib-1.4' @('-DZLIB_BUILD_SHARED=OFF','-DZLIB_BUILD_TESTING=OFF')
$zlib = @("-DZLIB_INCLUDE_DIR=$prefix/include","-DZLIB_LIBRARY=$prefix/lib/libzs.a")
Build-Library 'libpng-1.6.59' ($zlib + @('-DPNG_SHARED=OFF','-DPNG_TESTS=OFF','-DPNG_TOOLS=OFF','-DPNG_EXECUTABLES=OFF'))
Build-Library 'libjpeg-turbo-3.2.1' @('-DENABLE_SHARED=OFF','-DWITH_SIMD=OFF','-DWITH_TURBOJPEG=OFF','-DWITH_TOOLS=OFF','-DWITH_TESTS=OFF')
Build-Library 'tiff-4.7.2' @(
    '-Dtiff-tools=OFF','-Dtiff-tests=OFF','-Dtiff-contrib=OFF','-Dtiff-docs=OFF','-Dcxx=OFF',
    '-Djpeg=OFF','-Dold-jpeg=OFF','-Djbig=OFF','-Dzstd=OFF','-Dlzma=OFF','-Dwebp=OFF',
    '-Dlerc=OFF','-Dzlib=OFF','-Dlibdeflate=OFF'
)
Build-Library 'leptonica-1.87.0' ($zlib + @(
    "-DPNG_LIBRARY=$prefix/lib/libpng16.a","-DPNG_PNG_INCLUDE_DIR=$prefix/include",
    "-DTIFF_LIBRARY=$prefix/lib/libtiff.a","-DTIFF_INCLUDE_DIR=$prefix/include",
    "-DJPEG_LIBRARY=$prefix/lib/libjpeg.a","-DJPEG_INCLUDE_DIR=$prefix/include",
    '-DSW_BUILD=OFF','-DBUILD_PROG=OFF','-DENABLE_GIF=OFF','-DENABLE_JPEG=ON',
    '-DENABLE_TIFF=ON','-DENABLE_WEBP=OFF','-DENABLE_OPENJPEG=OFF'
))

$tesseractBuild = Join-Path $destinationPath 'build/tesseract'
$linkMap = (Join-Path $tesseractBuild 'worker.map').Replace('\','/')
$ocrArgs = @(
    '-DBUILD_TRAINING_TOOLS=OFF','-DBUILD_TESTS=OFF','-DOPENMP_BUILD=OFF','-DGRAPHICS_DISABLED=ON',
    '-DDISABLE_TIFF=ON','-DDISABLE_ARCHIVE=ON','-DDISABLE_CURL=ON',
    "-DCMAKE_CXX_FLAGS=$map -D_USE_MATH_DEFINES",
    ('-DCMAKE_EXE_LINKER_FLAGS=-static -Wl,--no-insert-timestamp -Wl,-Map,"' + $linkMap + '"')
)
& $cmake -S (Join-Path $sourceDir 'tesseract-5.5.5') -B $tesseractBuild @commonArgs @ocrArgs
& $cmake --build $tesseractBuild --target tesseract --parallel $Jobs
Copy-Item -LiteralPath (Join-Path $tesseractBuild 'bin/tesseract.exe') -Destination $payload

$modelEntry = 'ucrt64/share/tessdata/eng.traineddata'
tar.exe -xf (Join-Path $cache 'eng.pkg.tar.zst') -C $sourceDir $modelEntry
Copy-Item -LiteralPath (Join-Path $sourceDir $modelEntry) -Destination (Join-Path $payload 'tessdata')

Copy-Item -LiteralPath (Join-Path $sourceDir 'tesseract-5.5.5/LICENSE') -Destination (Join-Path $notices 'Tesseract-and-English-model-Apache-2.0.txt')
Copy-Item -LiteralPath (Join-Path $sourceDir 'tesseract-5.5.5/AUTHORS') -Destination (Join-Path $notices 'Tesseract-AUTHORS.txt')
Copy-Item -LiteralPath (Join-Path $leptonica 'leptonica-license.txt') -Destination (Join-Path $notices 'Leptonica-BSD-2-Clause.txt')
Copy-Item -LiteralPath (Join-Path $sourceDir 'libpng-1.6.59/LICENSE') -Destination (Join-Path $notices 'libpng-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $sourceDir 'zlib-1.4/LICENSE') -Destination (Join-Path $notices 'zlib-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $sourceDir 'tiff-4.7.2/LICENSE.md') -Destination (Join-Path $notices 'libtiff-LICENSE.md')
$jpeg = Join-Path $sourceDir 'libjpeg-turbo-3.2.1'
Copy-Item -LiteralPath (Join-Path $jpeg 'LICENSE.md') -Destination (Join-Path $notices 'libjpeg-turbo-LICENSE.md')
Copy-Item -LiteralPath (Join-Path $jpeg 'README.ijg') -Destination (Join-Path $notices 'libjpeg-turbo-README.ijg')
Copy-Item -LiteralPath (Join-Path $jpeg 'simd/nasm/jsimdext.inc') -Destination (Join-Path $notices 'libjpeg-turbo-jsimdext.inc')
$runtimeNotices = Join-Path $notices 'Toolchain'
New-Item -ItemType Directory -Path $runtimeNotices | Out-Null
Copy-Item -LiteralPath (Join-Path $llvm 'LICENSE.TXT') -Destination (Join-Path $runtimeNotices 'LLVM-LICENSE.TXT')
foreach ($name in 'COPYING.MinGW-w64-runtime.txt','COPYING.MinGW-w64.txt','COPYING.winpthreads.txt') {
    Copy-Item -LiteralPath (Join-Path $llvm "x86_64-w64-mingw32/share/mingw32/$name") -Destination $runtimeNotices
}

$exe = Join-Path $payload 'tesseract.exe'
$dependencies = @(& $readobj --coff-imports $exe | ForEach-Object {
    if ($_ -match '^\s*Name: (.+\.dll)\s*$') { $Matches[1] }
})
if (!$dependencies -or ($dependencies | Where-Object { $_ -notmatch '^(KERNEL32|ADVAPI32|USER32|SHELL32|OLE32|MSVCRT|UCRTBASE|API-MS-WIN-[\w-]+)\.dll$' })) {
    throw "Unexpected native dependency: $($dependencies -join ', ')."
}
$dependencies | Set-Content -LiteralPath (Join-Path $destinationPath 'imports.txt')
& $exe --version
$languages = & $exe --tessdata-dir (Join-Path $payload 'tessdata') --list-langs 2>&1
if ($languages -notcontains 'eng' -or ($languages -match '^Error')) {
    throw "OCR initialization failed: $($languages -join ' ')"
}
Get-ChildItem -LiteralPath $payload -Recurse -File | Get-FileHash -Algorithm SHA256
