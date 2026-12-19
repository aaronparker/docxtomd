# Export conversion diagnostics

Status: resolve

## Problem

Pandoc and conversion warnings are visible only in the current status UI and are not readily preserved or shared.

## Proposed behavior

- Add a Copy diagnostics action and optional Save diagnostics as `.txt`.
- Include source and destination paths, conversion direction, timestamp, app/Pandoc version, warnings, and errors.
- Redact or avoid collecting document contents and user credentials.
- Add an empty-state and unavailable-preview report when preview generation fails.
- Preserve the existing in-app warning behavior.

## Acceptance

- Diagnostics can be copied and saved after a successful or failed conversion.
- Diagnostic text identifies cancellation separately from conversion failures.
- Export does not include Markdown or Word document body content.
- Saving diagnostics respects normal file-picker cancellation behavior.
- Paths and environment details are represented without leaking unexpected application secrets.
