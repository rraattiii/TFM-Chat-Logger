# TFM Chat Logger privacy

TFM Chat Logger runs OCR locally and saves the journal on your PC. The logger has no app account, telemetry, cloud sync, or automatic chat uploads. The **Support on Patreon** link, when included in the build, opens Patreon in your default browser only when clicked. The browser and external site handle that visit under their own policies.

## What capture processes

The app checks for a verified Transformice window. After you allow capture, it takes an in-memory image of that window to find the visible chat panel. It crops the image to the detected message list before OCR. The capture can include parts of the game client outside the chat area during layout detection. The app excludes the composer from its intended OCR region and suspends when the window or layout cannot be verified. OCR and layout detection can make mistakes. The app uses window capture and does not intercept typing, read game memory, modify the client, or intercept network traffic. The regular journal does not save frame images.

First-run approval enables saving and automatic background capture. Pause stops normal capture and recording, and **Withdraw capture consent** turns off capture and the recording permissions. Granting capture again after withdrawal requires re-enabling saving and recording separately. Private-message saving is off by default. Visible whispers in the approved region can still reach local OCR, including in **OCR Test**. The channel choices control what is saved. OCR diagnostics can display recognition text temporarily while you use them.

## What stays on disk

- The SQLite journal under `%LOCALAPPDATA%\TFMChatLogger` can contain names, message text, observation timestamps, channel and direction when available, conversation data, original OCR text, user corrections, bookmarks, game session times, and preferences including consent. SQLite may use local transaction files. The live journal is not encrypted by the app. Windows account permissions control access, and programs with access to your files may be able to read it.
- Lifecycle diagnostics in the same profile record timestamps, process and run identifiers, build and state, shutdown stages, exit codes, and exception type and error code when available. They omit chat text and frame images. The app rotates the log at approximately 256 KiB and keeps one previous copy.
- Plain text, CSV, and JSON exports contain journal data in the file you choose. The encrypted backup action writes a password-protected snapshot. Restoring a backup to a separate SQLite file creates a readable copy. The app leaves exported and backup files where you saved them. Copying a message puts it on the Windows clipboard. Clipboard history, synchronization, shared folders, and backup tools may retain copies depending on your Windows settings.

## Retention and deletion

Saved messages are kept until deletion unless you set a retention limit in **Settings → Local data**. Journal deletion removes saved records from the application. It does not guarantee physical erasure from storage, temporary database data, or copies made by Windows, exports, or backups. Uninstall leaves the local profile and files you exported intact. [Installation and removal instructions](INSTALL.md)
