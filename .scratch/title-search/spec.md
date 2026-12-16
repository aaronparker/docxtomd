# Title bar Markdown search

Status: design confirmed

Search the current Markdown document or Markdown result, including unsaved edits, as literal case-insensitive text. Do not search the formatted preview or change the read-only status of an opened Markdown document.

Use a tall title bar with a centered search box. Show up to 20 line-numbered snippets as suggestions, and navigate all occurrences with wrapping Previous and Next actions. Typing does not move the source selection. Display a match count or No matches. Ctrl+F focuses search, Enter and Shift+Enter navigate, and Escape dismisses suggestions without clearing the query. Clear the query when content is replaced; preserve and refresh it on edits. Disable search without a Markdown document or result.

Rapid clicks on search navigation controls must not maximize, restore, or drag the window. Ordinary title-bar gestures and caption buttons retain their window-management behavior.
