# Install TFM Chat Logger 1.0.0

TFM Chat Logger is an unofficial Windows x64 community journal for Transformice. The installer was tested on Windows 11 x64 and includes the Windows Desktop runtime, SQLite, and Tesseract. Windows 10, Windows on Arm, and 32-bit Windows are outside this release's tested configurations.

## Install and open

1. Download `TFMChatLogger-1.0.0-win-x64-Setup.exe` and its SHA-256 checksum from the same release.
2. Double-click the installer and follow Setup. It installs for your Windows account. You can add a desktop shortcut.
3. Open **TFM Chat Logger** from the Start menu or desktop shortcut. Review the capture notice and choose whether to allow capture.
4. Open Transformice and keep the in-game chat panel visible. After first-run approval the app can save authorized chat while the game is in the background. It suspends capture when the game is minimized. Windows startup and private-message saving are off on a fresh profile.

This build is unsigned. Windows may show a publisher warning. To verify your copy, calculate its SHA-256 and compare it with the checksum published with the installer. This command is optional for verification. Setup and the app open by double-click.

```powershell
Get-FileHash -Algorithm SHA256 .\TFMChatLogger-1.0.0-win-x64-Setup.exe
```

Use the tray icon to open, pause, resume, or exit the logger. Closing the window leaves it in the tray. **Exit** ends recording and closes the process. See [Privacy](PRIVACY.md) for how the app processes visible chat and stores the journal.

## Update and uninstall

For an update, choose **Exit** from the logger tray menu and run the new installer. The app keeps the installed journal and settings in `%LOCALAPPDATA%\TFMChatLogger`. Earlier isolated testing profiles stay separate.

To uninstall, choose **Exit** from the tray. Open **Windows Settings → Apps → Installed apps → TFM Chat Logger → Uninstall**. Uninstall removes the program and shortcuts. The journal, settings, exports, and backups remain available. To delete local chat history, use **Settings → Local data** in the app and confirm deletion. To remove the entire local profile, first exit the app and then delete `%LOCALAPPDATA%\TFMChatLogger` in File Explorer. Remove any exported files and backup copies separately.
