# TFM Chat Logger 1.0.0

An unofficial Windows x64 journal for visible Transformice chat. This release is based on the approved 1.0.0-rc.2 build.

- Local Tesseract OCR and a SQLite journal with conversations, search, channel filters, bookmarks, corrections, export, retention, and encrypted backup.
- Explicit capture approval, Pause and Resume in the main window and tray, and background capture of the verified game window while its chat is available.
- Consistent brown styling, simpler Settings, local shutdown diagnostics, and a per-user installer. Windows startup and private-message saving are off on fresh profiles.
- Existing installed profiles keep their journals and preferences. Automatic missed-message recovery and experimental recognition are outside this release.
- The OCR worker includes an upstream Leptonica security fix. The installer removes the obsolete curl, SSH and GIF libraries from earlier candidates. The draft includes the native source bundle and third-party notices.

## Known limits

OCR can miss messages or misread names, punctuation, wrapped lines, and accented text. The bundled model is English. The app can suspend when a chat layout or scroll transition is uncertain and cannot read a minimized game. Reestablishing a live baseline after a history hold can leave messages from that interval unsaved. The journal records when a message was observed. Its results may differ from the text and order you see in the game.

[Install and update](INSTALL.md) · [Privacy](PRIVACY.md) · [Third-party notices](eng/THIRD_PARTY_RUNTIME.md)
