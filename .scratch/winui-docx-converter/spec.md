# WinUI DOCX-to-Markdown converter

Status: design confirmed

The user confirmed the original conversion design and two-phase scope on 2026-12-12. The conversion workflow was subsequently revised and confirmed on the same date: conversion now saves output before review. This records the agreed design; it does not authorize implementation, commits, or publication.

## Goal

Create a .NET application in C# using WinUI 3 and Fluent design for Windows 11.

Phase 1 builds the application shell and a read-only viewer for existing Markdown documents. Phase 2 adds local Word `.docx` conversion with Pandoc, editing of converted Markdown results, and saving output.

Use the terms in the root `GLOSSARY.md`. Conversion, editing, and saving never modify the source document.

## Shared application shell

- Use one application window with a Mica background. Accept the solid-color fallback required by Windows, including when transparency is unavailable.
- Do not display or render the Word document.
- Show plain Markdown on the left and its formatted preview on the right.
- Start with equal-width panes and allow the user to resize the split.
- Give each pane independent scrolling and support accessible keyboard operation.
- Include same-window Settings, theme selection, About, and a status bar from Phase 1.
- Keep errors visible and provide useful details rather than relying solely on a transient status message.

## Phase 1: Markdown viewer

Open one existing `.md` or `.markdown` file through a file picker. The plain-text pane is read-only, selectable, copyable, monospaced, and wrapped. Render a GitHub-Flavored Markdown preview on the right.

Provide Open and explicit Reload commands. Reload reads changes made outside the application; do not watch files or reload automatically.

- Read common Unicode text encodings and report unreadable input explicitly.
- Load and reload asynchronously while keeping the window and Settings responsive.
- Temporarily disable further Open/Reload commands while a load is active.
- Preserve the previous document view if opening or reloading fails.
- Show the opened Markdown filename and loading/error state in the status bar.
- Returning from Settings preserves the opened document and its view.
- Do not modify the opened Markdown file or its images.

Phase 1 has no editing, Save, Save As, unsaved-work prompts, DOCX opening, conversion commands, extracted assets, or Pandoc dependency. Do not bundle Pandoc or show a Pandoc version in About.

### Phase 1 preview resources

Apply the shared preview restrictions below. Relative image references may resolve only within the opened Markdown document's directory or its descendants. Reject absolute image paths and references that resolve outside that directory tree; this includes escapes through filesystem links.

Show missing or blocked images as unavailable. Do not load remote images or arbitrary local files.

If WebView2 is missing or preview initialization fails, keep plain-text opening/viewing and Settings usable. Clearly mark the preview unavailable, provide actionable dependency guidance, and offer explicit preview retry after the problem is repaired. Do not install software automatically or claim preview success.

## Phase 2: Conversion workspace

Retain Phase 1 Markdown viewing as a read-only workspace mode. Editing and Save / Save As apply only to converted Markdown results, not opened Markdown documents.

- Make the left pane editable for converted results and update the preview as the user edits.
- Provide Open, Convert, Save, Save As, and Cancel commands, with accessible keyboard operation.
- Use a file picker to select one `.docx` at a time, including local files, files in sync folders, and files on network shares. Immediately show a conversion confirmation; selecting a file alone does not start conversion or save output.
- Show the destination folder in the confirmation and allow the user to change it for this conversion. Prefill the saved default when set; otherwise require the user to choose a folder.
- Start conversion only after explicit confirmation. Cancelling leaves the current workspace intact.
- Include a status bar showing the source document name, saved destination when present, conversion state, and unsaved changes.
- Use a context-sensitive Convert split button. Its primary action converts a Word source to Markdown or an opened Markdown document to Word. Its menu always lists Convert to Markdown and Convert to Word, disabling unavailable directions.
- Only an opened, read-only Markdown document is eligible for Markdown-to-Word conversion. An editable Markdown result from Word conversion is not.
- Confirm the Markdown-to-Word destination using the existing default-folder behavior. Propose `<markdown-name>.docx` and obtain explicit confirmation before replacing an existing output.
- After successful Markdown-to-Word conversion, keep the Markdown document and formatted preview open, report the output location, and provide an explicit action to open the Word result. Do not launch Word automatically.

## Phase 2: Conversion

Bundle a Pandoc executable beginning in Phase 2. Invoke it as a local process; do not use a cloud service or require a separately installed Pandoc.

Produce GitHub-Flavored Markdown and extract embedded images into session-scoped temporary storage. Do not fetch externally linked images over the network or read arbitrary linked files. Preserve image formats produced by the converter where possible; unsupported formats may be saved but shown as unavailable in the preview. The Markdown result references its extracted assets using relative links.

Read a temporary snapshot of the source for each conversion. If a change to the source is detected while copying, stop and ask the user to retry. Changes during copying cannot necessarily be detected on every filesystem; do not promise a guaranteed consistent snapshot.

Prioritize headings, paragraphs, emphasis, links, lists, ordinary tables, code blocks, and embedded images. Word pagination, fonts, floating layouts, complex tables, and other advanced formatting may not survive conversion. State these limitations and display warnings Pandoc actually produces; do not claim to detect every formatting loss. A successful conversion with warnings is saved and opened with its warnings visible.

Conversion runs asynchronously:

- Permit only one active conversion.
- Keep the preceding result visible but temporarily read-only while conversion is active.
- Keep Settings accessible.
- Provide cancellation that stops the active Pandoc process.
- Save the complete output before replacing the workspace with the new editable Markdown result and its formatted preview.
- Preserve the preceding document or result and its saved/unsaved state after conversion or save failure, or cancellation.
- Report failure or cancellation explicitly; empty output is not an error fallback.

After a successful conversion, Convert re-reads the selected source document and repeats destination and replacement confirmation. A missing, inaccessible, or unreadable source or destination produces an actionable error without replacing the preceding result or silently switching folders. Let the user retry or choose another location.

## Phase 2: Editing

Edits affect the Markdown result, not the source document. Update the formatted preview as the user edits. A newly converted result has already been saved; subsequent edits are unsaved until explicitly saved.

## Shared preview behavior

Use sanitized, locally generated HTML in WebView2. Its runtime is an explicit dependency whose absence must be handled.

- Disable preview scripts.
- Disable right-click context menus in the preview until a reviewed menu design is adopted; see issue #1.
- Block automatic remote resource loading and unapproved navigation.
- For opened Markdown documents, allow relative local images only within the document's directory tree.
- For converted Markdown results, allow local images only from the current result's extracted assets.
- Show missing images or unsupported image references as unavailable; do not read arbitrary local files to satisfy user-entered paths.
- Open explicit HTTP/HTTPS link clicks in the default browser.
- Block file, executable, and other link schemes.
- Apply the chosen application theme to the preview as well as the editor and shell.

Markdown viewing, preview, and Phase 2 conversion must work offline once prerequisites are installed.

## Phase 2: Saving

Initial conversion saves to the confirmed destination folder using the source document's basename: `Report.docx` becomes `Report.md`, with a companion `Report.assets` folder beside it when images are present. Do not create an empty assets folder when there are no extracted images. The saved Markdown must use relative image references and must not depend on temporary files.

Save updates the current destination. Save As lets the user later choose a different name or destination and rewrites image references to match.

- Treat the Markdown file and its required assets as one saved output. Prepare output before replacing existing files and clear the unsaved state only after all required files are saved successfully.
- Before initial conversion or reconversion replaces existing required files, identify those files and obtain explicit approval. Approval applies only to the identified files; if the required destination files change before writing, stop and ask again or report the conflict rather than silently replacing additional files.
- Never silently delete unrelated files, including unused images left by an earlier conversion.
- If saving fails, attempt to restore replaced files. Report the failure and identify output that may have changed if recovery is incomplete. Do not promise atomic replacement on network shares or sync folders.
- Do not automatically reload or overwrite the open result when another app or sync process changes saved files. Before an explicit save, detect external changes to the Markdown or any asset the save would replace and offer Overwrite, Save As, or Cancel. Preserve edits until a save succeeds.

## Phase 2: Leaving or replacing the workspace

Opening another source or a Markdown document, reconverting, or closing with an unsaved converted result offers Save / Discard / Cancel. A cancelled or failed save must not allow the destructive action to proceed. Read-only Markdown viewing has no unsaved-work prompts.

When opening another source or a Markdown document, or closing during conversion, first confirm cancellation and stop the active conversion. Then apply any unsaved-result prompt before proceeding. A previous conversion must never overwrite a newly opened document's workspace.

Cancel leaves the workspace intact.

## Settings and About

Use a compact navigation shell with Settings at the bottom. Settings occupies the same window; returning to the workspace preserves the opened Markdown document or the active source, result, and edits.

Include from Phase 1:

- System, Light, and Dark theme choices. Default to System, persist the choice, and apply changes immediately throughout the application.
- About with the application version, project link, and license information for dependencies actually shipped.

Add the bundled Pandoc version and its license information to About in Phase 2.

In Phase 2, let the user set, change, or clear a persistent default destination folder. Choosing a one-off destination in the conversion confirmation does not change the default.

In Phase 2, provide an application-wide Reference document setting under Conversion. Display its effective full path in a read-only, copyable control. Browse accepts `.docx`, `.docm`, `.dotm`, and `.dotx`; Reset restores `%AppData%\Microsoft\Templates\Normal.dotm`. The setting applies only to Markdown-to-Word conversion; do not add a per-conversion reference picker.

Do not include advanced Pandoc options or custom conversion rules in either phase.

## Persistence and dependencies

Persist the theme preference and the optional default destination folder, but do not restore documents, Markdown edits, or conversion history after exit.

In Phase 2, keep temporary source snapshots and extracted assets scoped to the active session and clean them up when no longer needed. Cleanup must not affect saved output or conceal save or recovery failures. Phase 1 does not create or clean up extracted assets.

Unsupported inputs, password-protected documents, missing dependencies, and conversion errors produce actionable messages. Do not remove passwords, bypass protection, automatically install software, or fabricate an empty successful result. Document prerequisite installation and let the user retry after resolving a dependency problem.

Meet the applicable redistribution requirements for dependencies shipped in each phase, including license notices and corresponding-source obligations where required. Pandoc obligations apply when it is bundled in Phase 2. About notices alone are not assumed to satisfy every obligation.

Markdown-to-Word conversion uses the opened Markdown text with GitHub-Flavored Markdown and raw HTML disabled. It uses only bundled Pandoc. The Reference document supplies styles and page formatting; its body and any macros are excluded from an ordinary macro-free `.docx` Word result. Validate selected reference formats with the bundled Pandoc; extension filtering alone does not establish compatibility. If the automatic `Normal.dotm` is absent, use Pandoc's built-in reference formatting while isolating its data directory from user-installed reference files. An existing unusable default, or a missing or unusable custom Reference document, fails clearly without changing the saved setting.

Embed only the local image formats supported by the preview, and only when they are inside the Markdown document's directory tree. Do not download remote images or read image resources outside that boundary; show warnings for omitted images. Recheck the Markdown text against the opened document before conversion and require an explicit reload or cancellation after external changes. Never modify the Markdown input. Preserve the workspace and existing destination on cancellation or failure, staging the Word result and replacing its destination only after successful conversion.

## Delivery milestones

Deliver Phase 1 as a locally runnable Markdown viewer with documented build/run instructions and explicit WebView2 prerequisite handling. It must run without Pandoc installed or bundled.

Deliver Phase 2 as an extension of that application with the agreed conversion, editing, and saving behavior. Do not silently make opened Markdown documents editable.

The exact .NET/Windows App SDK versions, preview library, and internal code structure are implementation choices, not product decisions made in this interview. Verify compatible supported versions and APIs when implementation starts.

## Out of scope

- Windows 10 support.
- Word document rendering.
- Batch conversion and multiple simultaneous documents.
- Drag-and-drop and recent-file history.
- Synchronized editor/preview scrolling.
- Syntax highlighting and a user-selectable wrap control.
- Editing or saving existing Markdown documents.
- Autosave and crash recovery.
- Accounts and cloud conversion.
- Custom conversion rules and advanced Pandoc settings.
- MSIX, installer signing, Store publication, and automatic updates.

## Phase 1 acceptance scenarios

1. Open an existing `.md` or `.markdown` file and see copyable, wrapped plain text on the left and a GFM preview on the right. The file remains unchanged and no editing or saving commands are available.
2. Open Markdown containing relative images inside its directory tree. Those images render; absolute paths, traversal or filesystem-link escapes, remote images, scripts, and other unapproved requests remain blocked.
3. Modify a file externally. The view changes only after explicit Reload. A failed Open or Reload preserves the previous document view and reports the error.
4. Load or reload a document while accessing Settings. The window stays responsive and additional Open/Reload commands are temporarily disabled.
5. Resize the split and scroll each pane independently. Navigate to Settings and back without losing the opened document.
6. Select System, Light, or Dark and observe the shell, text pane, and preview update. The choice persists after restart; the document does not reopen automatically.
7. Run without Pandoc. Markdown viewing works and About has no Pandoc dependency information.
8. Encounter a missing or failed WebView2 runtime. Plain-text viewing and Settings remain usable; the preview shows an actionable unavailable state and can be retried after repair.
9. Follow an explicit HTTP/HTTPS link in the preview. It opens in the default browser; file and other schemes are blocked.

## Phase 2 acceptance scenarios

1. Select a `.docx` from a local, sync, or network folder. Confirm conversion and a destination, then see the saved source-named Markdown result and formatted preview. Cancelling confirmation leaves the prior workspace intact; the Word source remains unchanged.
2. Set a default destination, convert using it, and override it for another conversion without changing the saved default. Clear the default and verify that the next conversion requires a folder choice.
3. Convert a document containing embedded images. Confirm the saved Markdown references the companion assets folder rather than temporary storage. A document without images creates no empty assets folder. External linked images are not fetched or read.
4. Convert with warnings and verify that the saved result opens with the actual warnings visible. Unsupported preview image formats remain unavailable without implying that their saved files are missing.
5. Edit the saved result and observe the live preview and unsaved indicator. Save clears the indicator only after the entire output is saved; Save As can choose a different name or folder.
6. Open another source, reconvert, or close with an edited unsaved result. Verify Save / Discard / Cancel, including a cancelled or failed save preventing data loss.
7. Cancel or fail a conversion while a prior document or result exists. The prior workspace and its saved/unsaved state remain intact. If saving partially fails, report any incomplete recovery and affected output.
8. Convert into a destination with existing required files. Identify them and obtain approval before replacement; preserve unrelated files and unused images from earlier conversions. Detect changed destination files before writing and ask again or report the conflict.
9. Modify the saved Markdown or an asset externally, then save an edited result. Offer Overwrite, Save As, or Cancel, and retain edits until a save succeeds. Do not automatically reload external changes.
10. Leave the workspace during conversion. Confirm cancellation, stop the process, and prevent its result from reaching another document's workspace.
11. Change theme in Settings and return to the intact workspace. The shell, editor, and preview reflect the choice; it persists after restart.
12. Reference a remote image or an arbitrary local image in edited Markdown. Neither loads automatically. Explicit HTTP/HTTPS links open externally; other schemes remain blocked.
13. Encounter a protected or unreadable source, inaccessible destination, detected source change during copying, or missing dependency. Show an actionable error without bypassing protection, silently switching destinations, or replacing the prior result.
14. Exit after saving an image-bearing result. Temporary cleanup does not break the saved Markdown or remove its assets.
15. Open an existing Markdown document after conversion support is added. It remains read-only and uses its directory-tree image boundary, not the converted-result extracted-assets boundary.
16. The Convert split button selects Word-to-Markdown for a Word source and Markdown-to-Word only for an opened, read-only Markdown document. Both menu actions remain visible, with unavailable directions disabled; editable Markdown results cannot be converted to Word.
17. Set, change, and reset the Reference document in Settings. A selection is persisted only after it is readable and structurally usable by bundled Pandoc; failures keep the previous setting. Verify `.docx`, `.docm`, `.dotm`, and `.dotx` compatibility, formatting preservation, body exclusion, and macro-free output.
18. Convert with a missing default Normal.dotm and confirm Pandoc's built-in formatting is used without loading a user-installed reference.docx. An existing unusable default or missing/unusable custom reference fails clearly and never silently falls back.
19. Convert Markdown with allowed local images, remote images, unsupported formats, and paths outside its directory tree. Only allowed local images are embedded, omitted-image warnings are visible, and no remote or outside resource is read.
20. Change the Markdown file externally after opening. Conversion requires reload or cancellation and never exports the changed text silently. Cancellation, conversion failure, or declined overwrite preserves both the opened workspace and any existing Word result.

## Sources

- [Microsoft: Guidelines for app settings](https://learn.microsoft.com/en-us/windows/apps/design/app-settings/guidelines-for-app-settings)
- [Microsoft: Mica material](https://learn.microsoft.com/en-us/windows/apps/design/style/mica)
- [Microsoft: Using local content in WebView2](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/working-with-local-content)
- [Microsoft: Distribute your app and the WebView2 Runtime](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution)
- [Microsoft: Windows App SDK deployment architecture](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/deployment-architecture)
- [Pandoc manual](https://pandoc.org/MANUAL.html)
- [Pandoc installation](https://pandoc.org/installing.html)
- [Pandoc license](https://github.com/jgm/pandoc/blob/main/COPYING.md)
