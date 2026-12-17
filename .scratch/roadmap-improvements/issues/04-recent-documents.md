# Add recent documents and conversion history

Status: resolved

## Problem

The app does not provide shortcuts to recently opened or converted documents.

## Proposed behavior

- Add a Recent list with file name, parent folder, type, and last-used time.
- Add a Jump List or pinned recent-documents entry where supported.
- Store only paths and timestamps; do not persist document text or unsaved edits.
- Remove stale entries and handle renamed, moved, or inaccessible files safely.
- Optional conversion history may show source, destination, status, and timestamp.

## Acceptance

- Recent entries are persisted separately for packaged and unpackaged builds.
- Opening an entry follows the normal validation and unsaved-change flow.
- Missing files can be removed without crashing or blocking the app.
- A privacy-safe clear-history action removes all persisted entries.
- Existing preference isolation behavior is preserved.
