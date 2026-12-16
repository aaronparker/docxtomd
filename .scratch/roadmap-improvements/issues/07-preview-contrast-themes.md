# Support Windows contrast themes in the preview

Status: open

## Problem

The formatted preview uses fixed app-theme colors and may be difficult to read in Windows contrast themes.

## Proposed behavior

- Detect Windows contrast-theme requests at the WinUI and WebView2 boundaries.
- Use system contrast colors or a documented high-contrast preview palette.
- Cover text, headings, links, code blocks, tables, blockquotes, selection, and horizontal rules.
- Rerender the preview when theme or contrast settings change while the app is open.
- Preserve the existing Light preview override as an explicit user choice.

## Acceptance

- Preview remains readable in available Windows contrast modes.
- Theme changes update native and preview surfaces without reopening the document.
- Text, links, code, table boundaries, and blockquotes meet practical contrast targets.
- Keyboard and accessibility focus remain usable.
- Automated or WinApp UI verification covers at least light, dark, and a contrast mode.
