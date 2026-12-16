# Implement title bar Markdown search

Status: open

## Acceptance

- Implement the confirmed design in `../spec.md`, retaining the app title and window controls.
- Verify matching, navigation, replacement and edit behavior, and build the app.

## Comments

- Implemented the search and added focused core tests. The full test suite passed (54 tests), and the x64 app build passed without warnings after restoring the missing runtime target.
- Local UI checks confirmed disabled search with no document, opening a read-only Markdown document, Ctrl+F, live suggestions, match counts, button navigation and wrapping. Visual inspection exposed an off-screen reveal problem; the scroll fix was verified. A theme-aware unfocused-selection highlight was subsequently added and built, but has not been visually reverified.
- Follow-up, 2026-12-15: the app previously inspected (PID 12728) was built at 00:14:15, before the unfocused-selection XAML was saved at 00:14:56. `TextBox.SelectionHighlightColorWhenNotFocused` is a real property; the restored WinUI theme maps `TextControlSelectionHighlightColor` to the accent selection brush (system brush in contrast theme). No additional highlight implementation was needed.
- Avoided replacing the suggestion items on navigation and explicitly closed the list after restoring focus. Fresh local `winapp run` x64 build succeeded with zero warnings/errors; PID 13488, HWND 263498. All 54 unit tests passed.
- `verify-fixes.ps1` and `fix-results.json` record six passing local UI checks, including read-only status, live matches, Escape, Enter/Shift+Enter and button wrapping, suggestion activation, and no-match state. Screen captures using `--capture-screen` visually confirmed the popup closed after Escape, keyboard navigation, buttons, and suggestion selection, and reopened on typing. The source highlight is visible with search focused (`fix-keyboard-selection.png`, `fix-second-suggestion.png`); selecting the second suggestion showed 2 of 19 and another Enter showed 3 of 19. The UIA selection text also matched.
- Limitations: Windows Sandbox was unavailable. The follow-up used a read-only Markdown document in the current light theme; editable result changes, replacement/reset, resizing, dark and contrast themes were not reverified. Down alone after Escape did not reopen the list in this local check; typing did. Visual results require reviewing the saved screen captures, not just the UIA assertions.
- Reviewed the final keyboard and suggestion-selection screen captures: the source match is visibly highlighted while search retains focus, and suggestions are dismissed after navigation. Transient scripts, JSON results and screenshots were moved out of the repository to this Copilot session's `files/title-search-evidence/` directory; the spec and issue remain here.
