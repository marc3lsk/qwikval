# Roadmap / ideas

- Save the *selected* text with one hotkey (send Ctrl+C after the user releases the hotkey modifiers, then read the clipboard).
- Encrypt `data.json` with DPAPI (`CryptProtectData`, per user) and optionally mask values marked as secret.
- Watch folders / globs (`C:\notes\*.md`), not only single files.
- Fuzzy matching (reuse `search.rs` from mavyex) with ranking; currently all terms must be substrings.
- Merge overlapping context blocks of neighbouring matches in one file.
- Copy only part of a file line, e.g. the value after `=` / `:` (Alt+Enter).
- Remember window size / position across restarts.
- Tags / folders for saved values; import / export.
- Images in the clipboard.
