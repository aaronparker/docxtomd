# Add batch conversion

Status: resolved

## Problem

Converting multiple Word documents requires opening and converting each file separately.

## Proposed behavior

- Allow selecting multiple `.docx` files in the Open picker.
- Allow selecting a source folder and discovering supported `.docx` files.
- Show a queue with source, status, destination, and failure details.
- Preserve the existing confirmation and destination behavior for each output.
- Stop, skip, retry, and continue operations without losing the queue.
- Do not alter or overwrite a source document.

## Acceptance

- Multiple documents can be selected and converted in one operation.
- Folder discovery does not recurse unless that option is explicitly selected.
- Existing assets and Markdown output replacement safeguards remain enforced.
- Cancellation stops pending work and retains completed results.
- The existing 54 core tests continue to pass, plus focused batch tests.

## Agreed design

- Selecting Word files or adding a folder populates a conversion list; only Convert starts conversion. Folder discovery excludes subfolders unless explicitly enabled.
- The list stays in the left pane before, during, and after conversion. Use the native ListView styling in `../list-view.md`: a rounded card, standard selection treatment, 32-DIP document icons, bold filenames, right-aligned statuses, source size and modification date, destination, and warnings or errors. Show full paths to distinguish matching filenames.
- Open and Ctrl+O are disabled until the list is cleared. While idle, Add files and Add folder append sources without duplicates; Remove and Clear manage the list.
- Convert processes pending files sequentially. Preserve per-file destination confirmation and existing output-replacement safeguards. A declined prompt skips that file; a conversion/save error fails it. Continue with the remaining files.
- Stop cancels current work and leaves the interrupted file pending, retaining completed results. Skip excludes a pending file; Retry makes failed, skipped, or cancelled work pending. Neither action starts conversion.
- Protect earlier list entries' saved Markdown and extracted assets from collisions. Choose another destination or skip; do not silently rename or replace another entry's output.
- Select the first added file automatically, then retain the user's selection. The right pane shows only the selected entry's formatted preview, or its status when no completed result exists. Completed entries remain selectable during conversion.
- Results are saved automatically and are preview-only in the conversion workspace. Edit saved Markdown in an external editor. To use the existing read-only Markdown viewing/search workflow, clear the list and open a saved Markdown file. To reconvert a successful source, remove and re-add it.
- Keep Files/Preview tabs in compact layouts and side-by-side panes in wide layouts. Directly opened Markdown retains its existing behavior.

## Answer

Implemented the retained conversion list, explicit Convert action, and selected-file preview. File and folder selection, skip/retry, stop/resume, per-file failures, and output-collision protection use the existing converter and save safeguards. Updated the README and glossary.

Verification: the ARM64 app builds without warnings or errors, all 61 core tests pass, and all eight native UI regression checks pass. The UI regression now selects two files in one picker operation, converts both, checks that selection remains stable, and selects the second completed entry. Separate UI checks covered folder discovery, opt-in recursion, compact tabs, removal, and clearing. Screenshots were reviewed.

## Comments

- 2026-12-16: Design confirmed through the grill-with-docs interview. Implementation includes folder discovery, explicit retry/skip, and collision protection as well as the retained file list.
- 2026-12-16: Confirmed that result editing is outside this change. Reopening Markdown in the app remains read-only; use an external editor for edits.
- 2026-12-16: Implementation and verification complete. Native UI checks ran locally because Windows Sandbox is not enabled. The regression script temporarily enables search when needed and restores the user's preference.
- 2026-12-16: Fixed a trimmed Release startup crash by enabling C#/WinRT's generated projections for the conversion list and its items. The WinRT generator requires unsafe code to emit these projections.
- 2026-12-16: Superseded the shared-workspace navigation decisions: Markdown restores its original single-file workflow; Convert has the retained batch list and preview. Both states survive page switches, navigation is disabled during conversion, and the Convert actions are in its top command bar.
- 2026-12-16: Batch conversion now confirms one destination for all pending files before starting. Cancelling leaves them pending; output replacement and collision safeguards still require individual decisions.
