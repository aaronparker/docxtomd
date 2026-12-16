# Investigate combining conversion and replacement confirmations

Status: open

## Context

Conversion confirmation and the later required-files replacement prompt can lead to consecutive dialogs. `src\DocxToMd\MainPage.xaml.cs` contains both the conversion confirmations and `ConfirmReplacementAsync`.

## Investigation

- Determine when the destination's exact replacement list is available for each conversion workflow.
- Where the list is known, consider presenting the conversion summary and replacement decision together to reduce consecutive dialogs.
- Account for destination changes and files changing after confirmation; preserve the existing overwrite safeguards.

## Acceptance

- Record the recommended approach and any cases where separate prompts remain necessary.
- Retain an explicit list of files to be replaced and a cancel option.

## Comments
