# Controlled Resume rollback

The diagnostic trace from the failed candidate showed an `Uncertain` history hold with three saves. Resume was queued at 10 successful OCR reads. The trace reached 122 successful reads with Resume still queued, three SQLite commits and zero recoveries. It showed neither an OCR nor a storage error during the hold. The trace records counts and state, so it cannot tell whether the old anchors scrolled out of view or were visible but unreadable.

The runtime experiment required two matching, positioned Room rows with consistent displacement, including the newest trusted Room anchor, before completing Resume. No matching arrangement meant the queued request could persist across every subsequent capture. Stable commit `1cd0ad9` uses the first eligible, positioned snapshot captured after an explicit Resume to establish a fresh baseline. That snapshot contributes no journal rows. Later live appends are eligible for recording.

Both runtime experiment commits were reverted on the gameplay branch. The application, core and SQLite sources match the stable commit. The offline prototype remains available as test code. Earlier test packages and their disposable journals are separate from this build.

## Test the isolated build

1. Exit any other logger from its tray menu. In a private Transformice room, open `release/recovery-resume-rollback/TFMChatLogger.App.exe` with its adjacent `ocr` folder.
2. Grant capture and local journal consent through **Start live test**. If **History paused** appears, return to the newest chat and click **Resume**. In foreground-only mode, focus Transformice again.
3. The first readable chat view establishes the new baseline. Send two fictional messages after recording resumes and compare the new journal entries. The visible baseline and any unproven messages missed during the hold stay out of the journal.

An unavailable game or unreadable chat can still delay the baseline. Resume does not require old anchors to reappear.

## Verification

The Release build passed with zero warnings or errors. The regression harness passed 403 assertions, including four new checks for completing Resume without old anchors, leaving the baseline out of storage, preserving both identical submissions after Resume, and still holding on a later upward scroll. The published runtime probe passed, the command-line capture probe rejected missing authorization, and all 42 bundled OCR files matched their pinned SHA-256 hashes. Live verification of the rolled-back build is pending.
