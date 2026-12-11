#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$Iscc,
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][string]$PreviousExecutable,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [ValidatePattern('^\d+\.\d+\.\d+(-rc\.\d+)?$')][string]$ReleaseVersion = '1.0.0-rc.2',
    [ValidatePattern('^\d+\.\d+\.\d+(-rc\.\d+)?$')][string]$PreviousVersion = '1.0.0-rc.2'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$compiler = (Get-Command $Iscc -CommandType Application).Source
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
$previous = (Resolve-Path -LiteralPath $PreviousExecutable).Path
$evidence = [IO.Path]::GetFullPath($EvidenceDirectory)
$product = 'TFM Chat Logger Setup QA'
$setupName = "TFMChatLogger-$ReleaseVersion-win-x64-Setup.exe"
$previousSetupName = "TFMChatLogger-$PreviousVersion-win-x64-Setup.exe"
$runKey = 'HKCU:/Software/Microsoft/Windows/CurrentVersion/Run'
$startupName = 'TFMChatLogger.SetupQA'
$uninstallKey = 'HKCU:/Software/Microsoft/Windows/CurrentVersion/Uninstall/{C21C711B-C0A1-4615-B567-A61676C1883F}_is1'
$desktop = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) "$product.lnk"
$startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) "$product.lnk"
$installed = Join-Path $evidence 'Installed Files'
$installedExe = Join-Path $installed 'TFMChatLogger.App.exe'
$checks = 0

function Check([bool]$Condition, [string]$Description) {
    if (!$Condition) { throw $Description }
    $script:checks++
    Write-Output "PASS $Description"
}

function Invoke-Setup([string]$Executable, [string[]]$Arguments) {
    $process = Start-Process -FilePath $Executable -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    if (!$process.WaitForExit(90000)) {
        $process.Kill($true)
        throw 'Private installer fixture timed out.'
    }
    if ($process.ExitCode -ne 0) { throw "Installer fixture exited with code $($process.ExitCode)." }
}

function Get-FixtureUninstaller {
    $registration = Get-ItemProperty -LiteralPath $uninstallKey -ErrorAction SilentlyContinue
    if (!$registration) { return }
    if ($registration.UninstallString -notmatch '^"([^"]+)"$') { throw 'Unexpected QA uninstall command.' }
    $path = $Matches[1]
    if ((Split-Path -Parent $path) -ne $installed -or (Split-Path -Leaf $path) -notmatch '^unins\d{3}\.exe$') {
        throw 'QA uninstall command is outside the isolated install directory.'
    }
    return $path
}

function Invoke-FixtureUninstall([string[]]$Arguments) {
    $path = Get-FixtureUninstaller
    if (!$path -or !(Test-Path -LiteralPath $path)) { throw 'The QA uninstaller is missing.' }
    Invoke-Setup $path $Arguments
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (Test-Path -LiteralPath $path) {
        if ($timer.Elapsed.TotalSeconds -ge 15) { throw 'The QA uninstaller did not finish removing itself.' }
        Start-Sleep -Milliseconds 100
    }
}

if ((Test-Path -LiteralPath $evidence) -or (Test-Path -LiteralPath $desktop) -or
    (Test-Path -LiteralPath $startMenu) -or (Test-Path -LiteralPath $uninstallKey) -or
    (Get-ItemProperty -LiteralPath $runKey -Name $startupName -ErrorAction SilentlyContinue)) {
    throw 'Use a new evidence directory and remove any previous Setup QA installation.'
}

$earlierPackage = Join-Path $evidence 'earlier-package'
$earlierSetup = Join-Path $evidence 'earlier-setup'
$latestSetup = Join-Path $evidence 'latest-setup'
New-Item -ItemType Directory -Path $earlierPackage | Out-Null
Copy-Item -LiteralPath $previous -Destination (Join-Path $earlierPackage 'TFMChatLogger.App.exe')
$previousPackage = Split-Path -Parent $previous
Copy-Item -LiteralPath (Join-Path $previousPackage 'ocr'),(Join-Path $previousPackage 'Notices') -Destination $earlierPackage -Recurse
Get-ChildItem -LiteralPath $previousPackage -File -Filter '*.md' | Copy-Item -Destination $earlierPackage
$recipe = Join-Path $PSScriptRoot 'TFMChatLogger.iss'
& $compiler /Q /DSetupQa "/DReleaseVersion=$PreviousVersion" "/DPackageDir=$earlierPackage" "/DSetupOutput=$earlierSetup" $recipe
& $compiler /Q /DSetupQa "/DReleaseVersion=$ReleaseVersion" "/DPackageDir=$package" "/DSetupOutput=$latestSetup" $recipe

$dbPath = Join-Path $evidence 'fictional-journal.db'
sqlite3.exe -batch $dbPath "CREATE TABLE Journal(Message TEXT); INSERT INTO Journal VALUES('FICTIONAL INSTALLER MARKER'); CREATE TABLE Settings(Key TEXT,Value TEXT); INSERT INTO Settings VALUES('Paused','true'),('RecordPrivate','false'),('Consent','withdrawn');"
$originalHash = (Get-FileHash -LiteralPath $dbPath).Hash
$silent = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')
$installArgs = $silent + @('/TASKS=desktopicon',('/DIR="' + $installed + '"'))
try {
    Invoke-Setup (Join-Path $earlierSetup $previousSetupName) ($installArgs + ('/LOG="' + (Join-Path $evidence 'install.log') + '"'))
    Check ((Get-FileHash -LiteralPath $installedExe).Hash -eq (Get-FileHash -LiteralPath $previous).Hash) 'Fresh installation copies the baseline executable.'
    $uninstaller = Get-FixtureUninstaller
    Check ($uninstaller -and (Test-Path -LiteralPath $uninstaller)) 'Installer registers a per-user uninstaller.'
    Check ((Get-FileHash -LiteralPath $dbPath).Hash -eq $originalHash) 'Fresh installation preserves the disposable journal and settings.'

    Invoke-Setup (Join-Path $latestSetup $setupName) ($installArgs + ('/LOG="' + (Join-Path $evidence 'update.log') + '"'))
    Check ((Get-FileHash -LiteralPath $installedExe).Hash -eq (Get-FileHash -LiteralPath (Join-Path $package 'TFMChatLogger.App.exe')).Hash) 'In-place update replaces the executable with the release candidate.'
    Check ((Get-FileHash -LiteralPath $dbPath).Hash -eq $originalHash) 'Update preserves the disposable SQLite file byte-for-byte.'
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $installed 'Notices/ocr-files.json') | ConvertFrom-Json -AsHashtable
    foreach ($component in $manifest.GetEnumerator()) {
        $installedHash = (Get-FileHash -LiteralPath (Join-Path (Join-Path $installed 'ocr') $component.Key)).Hash
        if ($installedHash -ne $component.Value) { throw "Unexpected installed OCR file $($component.Key)." }
    }
    $installedOcr = Get-ChildItem -LiteralPath (Join-Path $installed 'ocr') -File -Recurse
    Check (@($installedOcr).Count -eq $manifest.Count) 'The installed OCR directory matches the pinned manifest without obsolete libraries.'

    $shell = New-Object -ComObject WScript.Shell
    foreach ($shortcut in @($startMenu, $desktop)) {
        Check ((Test-Path -LiteralPath $shortcut) -and $shell.CreateShortcut($shortcut).TargetPath -eq $installedExe) 'Shortcut points to the installed release candidate.'
    }
    & $installedExe --verify-runtime | Out-Null
    Check ($LASTEXITCODE -eq 0) 'Installed executable loads its bundled .NET runtime and SQLite.'
    $languages = & (Join-Path $installed 'ocr/tesseract.exe') --tessdata-dir (Join-Path $installed 'ocr/tessdata') --list-langs 2>&1
    Check ($LASTEXITCODE -eq 0 -and $languages -contains 'eng' -and !($languages -match '^Error')) 'Installed Tesseract loads its libraries and English model without initialization errors.'

    Set-ItemProperty -LiteralPath $runKey -Name $startupName -Value ('"' + $installedExe + '" --tray')
    Invoke-FixtureUninstall ($silent + ('/LOG="' + (Join-Path $evidence 'uninstall.log') + '"'))
    Check (!(Get-ItemProperty -LiteralPath $runKey -Name $startupName -ErrorAction SilentlyContinue)) 'Uninstall removes the startup entry for the removed executable.'
    Check (!(Test-Path -LiteralPath $startMenu) -and !(Test-Path -LiteralPath $desktop)) 'Uninstall removes both shortcuts.'
    Check (!(Test-Path -LiteralPath $installedExe) -and !(Test-Path -LiteralPath $uninstallKey)) 'Uninstall removes the app and its uninstall registration.'
    Check ((Get-FileHash -LiteralPath $dbPath).Hash -eq $originalHash -and
        (sqlite3.exe -batch $dbPath 'PRAGMA integrity_check;') -eq 'ok') 'Uninstall preserves all fictional journal and settings bytes and SQLite integrity.'

    Invoke-Setup (Join-Path $latestSetup $setupName) ($installArgs + ('/LOG="' + (Join-Path $evidence 'fresh-candidate-install.log') + '"'))
    $stdout = Join-Path $evidence 'fresh-candidate-settings.txt'
    $stderr = Join-Path $evidence 'fresh-candidate-settings-errors.txt'
    $probe = Start-Process -FilePath $installedExe -ArgumentList @('--background-smoke-test','--verify-first-run-settings') -WindowStyle Hidden -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    if (!$probe.WaitForExit(30000)) {
        $probe.Kill($true)
        throw 'First-run settings check timed out.'
    }
    $firstRun = Get-Content -LiteralPath $stdout
    if ($probe.ExitCode -ne 0) { Get-Content -LiteralPath $stderr | Write-Output }
    Check ($probe.ExitCode -eq 0 -and $firstRun -contains 'PASS first-run settings in the installed app with a fresh journal.') 'Fresh installation uses explicit approval and displays the three recording defaults.'
    Check (!(Get-ItemProperty -LiteralPath $runKey -Name $startupName -ErrorAction SilentlyContinue)) 'Fresh installation leaves Windows startup unregistered.'
    $logLine = $firstRun | Where-Object { $_ -like 'Lifecycle log: *' } | Select-Object -First 1
    if ($logLine) { Move-Item -LiteralPath $logLine.Substring(15) -Destination (Join-Path $evidence 'fresh-candidate-lifecycle.jsonl') }
    Invoke-FixtureUninstall ($silent + ('/LOG="' + (Join-Path $evidence 'fresh-candidate-uninstall.log') + '"'))
    Check (!(Test-Path -LiteralPath $uninstallKey) -and !(Test-Path -LiteralPath $desktop) -and !(Test-Path -LiteralPath $startMenu)) 'Fresh install cleanup removes the QA registration and shortcuts.'
    Write-Output "PASS $checks isolated installer checks."
}
finally {
    if (Test-Path -LiteralPath $uninstallKey) { Invoke-FixtureUninstall $silent }
    Remove-ItemProperty -LiteralPath $runKey -Name $startupName -ErrorAction SilentlyContinue
}
