# Add Find and Replace

Status: resolved

## Problem

Title-bar search can find text but cannot replace it.

## Proposed behavior

- Add Replace and Replace All actions to the existing search workflow.
- Restrict replacement to editable Markdown results, matching current unsaved-edit rules.
- Preserve or refresh the active query when text changes.
- Preview replacement scope and result count before Replace All.
- Use literal, case-insensitive matching consistent with the existing search service.

## Acceptance

- Replace and Replace All are unavailable for read-only Markdown documents.
- Replace All is undoable through the existing editor undo workflow.
- Navigation and match counts remain accurate after each replacement.
- Closing or opening documents retains the existing unsaved-change confirmation behavior.
- Core search tests cover overlap, wrapping, case, and replacement updates.
