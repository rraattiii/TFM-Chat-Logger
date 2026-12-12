<p align="center">
  <img src="docs/images/cheese-journal.png" alt="" width="76" height="76">
</p>

<h1 align="center">TFM Chat Logger</h1>

<p align="center">Save Transformice chat and find it again later. Your journal stays on your PC.</p>

<p align="center">
  <a href="https://github.com/rraattiii/TFM-Chat-Logger/releases/download/v1.0.0/TFMChatLogger-1.0.0-win-x64-Setup.exe"><img src="docs/images/download-for-windows.png" alt="Download for Windows" width="248" height="50"></a>
</p>

<p align="center"><strong>Version 1.0.0</strong> · Windows 11, 64-bit (x64) · Free</p>

The download becomes available when v1.0.0 is published. This is an unofficial community app for Transformice.

![TFM Chat Logger showing conversations, bookmarks and fictional messages](docs/screenshots/journal.png)

<details>
<summary>More screenshots</summary>

![Search and filters in the journal](docs/screenshots/journal-filters.png)

![Recording and privacy options in Settings](docs/screenshots/settings.png)

All screenshots show the Windows app with fictional chat.

</details>

## Install in three steps

1. Click **Download for Windows** to get the installer.
2. Double-click the downloaded file and follow Setup. You can choose to add a desktop shortcut.
3. Open **TFM Chat Logger** from the Start menu. Review the capture prompt, then choose whether to allow recording. Open Transformice and keep the in-game chat panel visible.

## Use the journal

- **Save chat.** After you approve capture, messages the app reads appear in your journal automatically. Use the Pause control whenever you want a break.
- **Find a message.** Search for a name or phrase, or narrow the journal by conversation, channel, or date. Bookmark messages you want to revisit.
- **Play with the logger in the background.** When background recording is enabled, the logger can keep reading visible game chat while you use another app. It suspends when Transformice is minimized. The tray icon shows the recording state and lets you pause, resume, or exit.

## Privacy and accuracy

The logger uses an image of the Transformice window to locate the chat panel. It reads the message area on your PC using OCR, which turns text in an image into text you can search. Your journal stays on your PC.

Private-message saving is off by default. Visible whispers can still be processed by OCR while the app reads the chat panel. You can pause recording, withdraw capture permission, set how long messages are kept, or delete saved history in Settings. [Privacy details](https://github.com/rraattiii/TFM-Chat-Logger/blob/release/v1.0.0/PRIVACY.md)

OCR can miss messages or misread names, accents, or punctuation. The bundled reader is designed for English. You can correct saved text in the journal.

## FAQ

**Do I need to install anything else?**

Setup includes the components the logger needs. You can open it directly from the Start menu.

**Why does Windows show a warning?**

This installer is unsigned. Windows may show a SmartScreen warning for an unrecognized download. The release includes a SHA-256 checksum to verify your copy. [Installation guide](https://github.com/rraattiii/TFM-Chat-Logger/blob/release/v1.0.0/INSTALL.md)

**What if recording pauses while I scroll through old chat?**

Return to the newest messages in Transformice and choose **Resume from latest chat**.

**Will uninstalling remove my chats?**

The uninstaller keeps your journal and settings. You can delete your saved history in **Settings → Local data**. [Update and uninstall instructions](https://github.com/rraattiii/TFM-Chat-Logger/blob/release/v1.0.0/INSTALL.md#update-and-uninstall)

<!-- After Atelier 801 approves the optional support link, enable this line in the README:
[Support on Patreon](https://www.patreon.com/cw/Strelok933)
-->

[Release notes](https://github.com/rraattiii/TFM-Chat-Logger/blob/release/v1.0.0/RELEASE_NOTES.md) · [Developer, QA, and licensing documentation](docs/README.md)
