# Add WinApp CLI UI automation coverage

Status: resolved

## Problem

Core conversion behavior has good unit coverage, but critical WinUI interactions are not automatically exercised end to end.

## Proposed behavior

- Add a repeatable WinApp CLI UI test workflow for the main app surface.
- Cover open, Word-to-Markdown conversion, save, reload, search, Markdown-to-Word conversion, and close/cancel flows.
- Capture screenshots and UI-tree evidence on failure.
- Keep automation deterministic by using bundled example documents and temporary output folders.
- Document prerequisites and commands in the repository README or test script.

## Acceptance

- Automated UI tests cover the primary happy paths and at least one cancellation path.
- Tests assert user-visible results, not only process exit.
- Tests clean up temporary documents and outputs.
- Failure output includes enough UI state to diagnose the issue.
- Core tests remain independent of a running desktop session.
