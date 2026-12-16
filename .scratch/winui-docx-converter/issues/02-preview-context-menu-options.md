# Investigate Preview pane right-click menu options

Status: open
GitHub issue: #1

## Context

The Preview pane's WebView2 default right-click menu includes browser actions such as Back, Refresh, Save as, Print, and More tools. The menu is disabled for now because these actions can lead to unintended behavior.

## Investigation

- Compare keeping context menus disabled, removing selected items from WebView2's default menu, and providing a curated custom menu.
- Identify which actions, if any, are useful and safe for rendered Markdown, including behavior when right-clicking selected text, links, and images.
- Recommend an option and document accessibility and implementation tradeoffs before enabling any menu.

## Acceptance

- Record the supported options and their tradeoffs.
- Do not re-enable a context menu until its contents and behavior have been explicitly selected.
