# Add drag and drop and shell integration

Status: resolved

## Problem

Users must use the Open dialog even when starting from File Explorer or other apps.

## Proposed behavior

- Accept dragged `.docx`, `.md`, and `.markdown` files.
- Confirm before discarding unsaved Markdown edits.
- Support command-line file arguments on launch and activation.
- Register supported file associations where appropriate for packaged and unpackaged builds.
- Do not add shell commands that mutate or delete source files.

## Acceptance

- Dropping one supported file opens or converts it according to existing workspace rules.
- Mixed or unsupported drop sets produce a clear status and do not open partial state.
- Unsaved edits trigger the existing Save, Discard, or Cancel choice.
- Launching from the shell with a file path opens the file or shows an actionable error.
- Packaged and ZIP builds are tested with their supported activation paths.
