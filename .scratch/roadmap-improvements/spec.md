# Product roadmap improvements

Status: proposed

This effort adds eight improvements to DocxToMd:

1. Batch Word and Markdown conversion
2. Find-and-replace support
3. Drag-and-drop and shell integration
4. Recent documents and conversion history
5. Conversion diagnostics export
6. Automated test execution in release CI
7. Windows contrast-theme preview support
8. WinApp CLI UI automation coverage

## Goals

- Preserve the app's local-only conversion model.
- Keep document and edit state explicit and avoid silently restoring unsaved content.
- Preserve existing save, overwrite, cancellation, and external-change safeguards.
- Prioritize small, usable workflows over feature completeness.

## Constraints

- Markdown files remain subject to the existing read-only/editable-result rules.
- Preview resources and local image restrictions must not be weakened.
- A conversion must retain cancellation and confirmation behavior.
- Release changes must not publish unsigned or unvalidated assets.
