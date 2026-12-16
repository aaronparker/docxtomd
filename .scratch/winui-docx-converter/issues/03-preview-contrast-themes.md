# Investigate contrast-theme support in the formatted preview

Status: open

## Context

`RenderPreview` in `src\DocxToMd\MainPage.xaml.cs` selects fixed foreground, background, link, and code colors based on the app's light or dark theme. These colors may make Markdown content difficult to read in Windows contrast themes.

Microsoft recommends testing critical workflows in contrast themes: [Windows app best practices](https://learn.microsoft.com/windows/apps/get-started/best-practices).

## Investigation

- Determine how WebView2 renders the formatted preview in Windows contrast themes and whether its colors honor the selected system palette.
- Identify a contrast-theme treatment for the preview, including text, links, code blocks, tables, and blockquotes. Consider theme changes while the app is open and the light preview toggle.
- Test the preview workflow with Windows contrast themes and document the findings and recommended approach.

## Acceptance

- Record the observed behavior and a recommendation for making the preview readable in contrast themes.
- Identify how the recommended treatment and theme-change behavior can be verified.

## Comments
