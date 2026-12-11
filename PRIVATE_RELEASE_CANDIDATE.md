# TFM Chat Logger 1.0.0-rc.2

Private Windows x64 candidate for the unofficial Transformice journal. Public distribution remains blocked pending publisher permission and final gameplay verification. The candidate keeps the QA-approved recorder and Tesseract configuration. Automatic recovery and the spatial-recognition experiment are excluded from the application.

## Install, update or uninstall

1. Choose **Exit** from the current logger's tray menu before installing or updating.
2. Double-click `TFMChatLogger-1.0.0-rc.2-win-x64-Setup.exe`. Setup installs per user, bundles the .NET, SQLite and OCR dependencies, and creates a Start menu shortcut and a selectable desktop shortcut. Use the shortcut to open the logger after setup.
3. For updates, run the new setup over the previous installation. To uninstall, open **Settings → Apps → Installed apps → TFM Chat Logger → Uninstall**. Setup removes installed program files and its shortcuts.

The installer leaves `%LOCALAPPDATA%\TFMChatLogger\tfm-chat-logger.db` in place. It contains the installed journal and settings, including consent, Pause and channel choices. The application opens that profile on launch and applies its normal SQLite migrations. Uninstall also leaves journals, settings, exports and backups in place. When the Windows startup entry points to the removed executable, uninstall clears that entry. Launching the reinstalled app reapplies the saved **Launch with Windows** choice. Earlier isolated testing profiles, including `%LOCALAPPDATA%\TFMChatLogger.WoodenGameplay`, remain separate. There is no automatic profile merge.

The installer and application are unsigned. Keep the package private. The locally generated installer hash can be used to verify a copy.

With a fresh profile, first-run approval turns on **Save chat on this PC**, **Record automatically** and **Record when Transformice is in the background**. Private saving and Windows startup remain off. Existing profiles keep their recording and Windows startup choices. If you previously withdrew consent, granting capture again leaves journal saving and both recording options off until you re-enable them.

## Shutdown diagnostics

The application records UTC time, a per-launch run ID, process ID, build, lifecycle event, and when applicable, stage, exit code, exception type and HRESULT. It writes a heartbeat once per minute with recorder state. Logs live under `%LOCALAPPDATA%\TFMChatLogger\diagnostics`. The app rotates `lifecycle.jsonl` near 256 KiB and keeps one `lifecycle.previous.jsonl` file. These logs omit captured text, images, conversation identifiers, exception messages and command lines.

Tray Exit, window close-to-tray, Windows session-ending notifications and handled or fatal managed exceptions have distinct events. After an unexpected exit, inspect the last run ID and whether it wrote `shutdown-complete`. The last heartbeat bounds the last time the dispatcher was responsive. A missing completion is evidence of interrupted shutdown and cannot identify every external kill, native crash or power loss. The historical four-minute exit remains unexplained. [QA follow-up](QA_TRIAGE.md)

## Known recognition limits

- Small text, varied colors, low contrast, wraps, accents, punctuation and compact layouts can cause omissions or recognition errors. The bundled English model was used for all languages in QA. On 14 fictional corpus cases, 4 usernames and 2 bodies matched exactly, 13 channels matched, and overall character error rate was 10.3%. In the compact-layout matrix, 13 of 16 submissions were recorded. These fixture results do not establish live gameplay accuracy. [QA measurements](QA_REPORT.md)
- In a 900-frame fictional label replay, Tesseract reproduced 891 labels exactly, dropped a leading digit eight times, and added a comma once. Parser output and stored rows mapped one-to-one. Similar OCR strings can therefore represent distinct submissions. [Label investigation](QA_TRIAGE.md)
- Ambiguous channel or viewport evidence can interrupt intake. Minimized Transformice is unsupported. Resume can establish a fresh live baseline without importing visible history, so messages in an uncertain interval may remain missing. Private-message saving remains opt-in and can omit messages with weak classification evidence.

## Rebuild privately

Use Windows x64, PowerShell 7.4 or later, the SDK pinned in `global.json`, and a verified copy of Inno Setup Compiler 7.1.1. Supply a fresh output directory. The archive cache can be reused across builds and is checked against the pinned manifest.

```powershell
./eng/Build-PrivateRc.ps1 -Iscc 'C:\Tools\InnoSetup\ISCC.exe' `
    -ArchiveCache './release/ocr-archives' -OutputDirectory './release/private-rc2'
```

The build produces `app/TFMChatLogger.App.exe` with its `ocr/` directory and the private setup executable under `installer/`. Runtime dependency and artwork notices are staged under `app/Notices/`. [Official Inno Setup downloads](https://jrsoftware.org/isdl.php)
