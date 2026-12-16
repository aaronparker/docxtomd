# Keep search navigation out of window drag regions

Status: resolved

## Acceptance

- Rapid clicks on Previous match and Next match navigate matches without maximizing or restoring the window.
- Keep normal title-bar dragging and caption-button behavior.

## Comments

- Reproduced with real double-click input: both navigation buttons could change the window from Normal to Maximized.
- The match counter changes the layout of the search controls. The TitleBar control does not refresh its drag regions on every layout pass by default. Testing its supported AutoRefreshDragRegions option.
- Enabled `TitleBar.AutoRefreshDragRegions`, keeping the interactive regions aligned with the controls after layout changes instead of treating parts of the buttons as window chrome.
- The original double-click reproduction passed after rebuilding. `verify-button-double-click.ps1 -AppPid <running-app-pid>` then passed 12 repeated double-click checks across both buttons in normal and maximized states. Run it with a Markdown search active and navigation enabled.
- A double-click still advanced two matches, and double-clicking the ordinary title text still toggled the window state. The app build succeeded without warnings or errors; the final source selection and layout were visually checked.
