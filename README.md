# DocxToMd

DocxToMd is a Windows 11 x64 / arm64 app for viewing Markdown and converting documents between Word and Markdown. Conversions run locally with a bundled Pandoc executable - no uploading your documents to random conversion sites.

![DocxToMd screenshot](img/docxtomd.png)

## Open and view documents

The status bar shows the source or document path, saved destination, and unsaved state; Settings can switch full paths to file names, show or hide the search box, set a default conversion folder, and choose a persistent **Reference document**. The default conversion folder is the user's Documents folder; clearing a chosen folder restores that default. The folder is confirmed for each conversion or batch; choosing another folder does not change the default. Status bar file path, search box, theme, **Light preview**, window placement, pane split, default destination, and Reference document preferences persist, but documents and edits are not restored. The preview follows the app theme unless **Light preview** is enabled. A Windows contrast theme takes precedence while active, without changing the saved **Light preview** preference.
On the **Markdown** page, open a `.md` or `.markdown` file to view the source and formatted preview. The lock icon marks a read-only Markdown document: you can select and copy text, but it cannot be edited.

Open one `.docx` file on Markdown to convert it to an editable Markdown result. For multiple files, select the **Convert** page and use **Add files** or **Add folder** to populate the conversion list. Each row shows the source path, modification date, file size, status, and output destination. Select **Convert** to convert and save pending files; selecting files never starts conversion.

Drop a single `.docx`, `.md`, or `.markdown` file onto the app to open it. You can also launch `DocxToMd.exe` with one file path. The app rejects multiple or unsupported dropped files without opening any of them, and prompts to Save, Discard, or Cancel when the current Markdown result has unsaved edits. MSIX builds register these file types in the package manifest; ZIP builds register for per-user file activation when launched. Windows controls the default-app choice.

Use **Reload file** to refresh a Markdown document after it changes outside the app.
Switching between Markdown and Convert retains each page's document or conversion list. Navigation is unavailable while a conversion is running.

Select **Show recent documents** on the command bar to revisit recently opened, added, converted, or saved files in the Document or Files pane. The list stores up to 20 paths and timestamps in an app-local file, separately for packaged and unpackaged builds; it does not store document contents or edits. Existing history is migrated automatically. In Settings, use **Clear history** to remove the list.

Packaged installations also show recent documents in the Windows Jump List. Choosing one opens it in the most recently active DocxToMd window, or starts a window if none is open. Clearing history also clears these shortcuts. Unpackaged installations do not support the Windows Jump List.

### Workspace view

The **View** menu controls the workspace layout:

- **Auto** shows Document (or Files during Word conversion) and Preview side by side when the window has enough room, and uses tabs otherwise.
- **Tabs** always shows one pane at a time.

Drag the divider in split view to resize the panes. The pane layout and split position are saved. The selected tab is not restored. Preview displays Markdown, not the Word source.

The default conversion folder is the user's Documents folder. Clearing a chosen folder restores this default. For an individual conversion, you can confirm a different destination without changing the saved default.

The status bar shows the source or document path, saved destination, and unsaved state. In Settings, you can show file names instead of full paths, set a default conversion folder, and choose a persistent Reference document.

The status bar path, theme, **Light preview**, window position, pane split, default destination, and Reference document are persisted. Documents and edits are not restored after closing the app.

## Convert documents

### Word to Markdown

On the **Convert** page, select **Convert** to process pending files in the conversion list sequentially. Conversion preserves common headings, paragraphs, emphasis, links, lists, tables, code blocks, and embedded images where possible.

Use **Add files** to append Word files without duplicates. **Add folder** discovers `.docx` files in a folder; **Include subfolders** is off by default. Remove individual files or Clear the list while conversion is idle.

Paragraphs using the Word paragraph style named **Title** are preserved as Markdown body text. The Word document's **Title** property remains separate frontmatter metadata and is not inserted into the Markdown body.

The list remains in the left pane after conversion. Select a completed file to see its formatted preview on the right. Selection stays on the file you chose while other files convert. Pending, skipped, and failed files show their own status instead of another file's preview.

Results in the conversion list are preview-only. To view or search saved Markdown, switch to Markdown and open the `.md` file; edit saved Markdown in an external editor.

Pandoc warnings are shown during conversion. Some Word formatting cannot survive:

- Pagination and page numbers
- Fonts and font-based layout
- Floating layouts and text wrapping
- Complex tables
- Advanced shapes and charts

Floating images and text boxes are placed inline at their anchors. Unsupported floating objects, such as some shapes and charts, are replaced with a description when one is available.

Word-generated tables of contents use entries saved in the source document. Update the table in Word before conversion if it is out of date. Supported table of contents entries become nested links and do not include page numbers.

Entries without a usable heading target remain as text and produce a warning. Unsupported table of contents field layouts also produce a warning. Heading links work in the formatted preview.

![DocxToMd screenshot for Word conversion](img/docxtomd-word.png)

### Markdown to Word

On the Markdown page, the context-sensitive Convert split button also converts an opened, read-only Markdown document to a Word result.

Markdown-to-Word conversion uses GitHub-Flavored Markdown with raw HTML disabled. The app proposes `<markdown-name>.docx` in the confirmed destination folder and asks before replacing an existing file. The Markdown file's frontmatter will be updated when needed, such as to record the effective Reference document `template` path.

When a Reference document is used, conversion records its path in `template` relative to the Markdown file when possible, adding frontmatter if necessary or replacing an existing template path. Existing frontmatter is rewritten and may be reordered or reformatted; duplicate keys are resolved as described below. The Markdown body is preserved.

Only local raster image formats supported by the preview are embedded. The app omits:

- Images outside the Markdown document's directory tree
- Remote images
- SVG and unsupported formats
- Unavailable files

Pandoc reports omitted images with warnings.

Before conversion, the app checks whether the Markdown document changed outside the app. Reload it before retrying if the text changed. A successful conversion keeps the Markdown document open and updates its frontmatter when needed. Select **Open Word result** to open it explicitly; the app does not launch Word automatically.

Markdown and Word conversions preserve supported Word document properties in YAML frontmatter at the beginning of the Markdown file:

```yaml
---
title: Project overview
author: Example Author
subject: Quarterly report
custom_properties:
  Approved:
    type: boolean
    value: true
  ReviewCount:
    type: i4
    value: 3
---
```

Supported built-in keys are `title`, `author`, `subject`, `manager`, `company`, `category`, `keywords`, `comments`, `link_base`, and `template`. Custom property types are `text`, `boolean`, `i1`, `i2`, `i4`, `i8`, `r4`, `r8`, `decimal`, `cy`, and `datetime`. Date/time values use ISO 8601 round-trip format. Unsupported custom types and incompatible values stop conversion with an error.

Frontmatter is excluded from the formatted preview and Word body. Duplicate mapping keys use the last value and produce a warning. The `template` value identifies a Reference document; relative paths resolve from the Markdown file.

## Reference documents

**Settings → Conversion** shows the effective Reference document path. By default, it is `%AppData%\Microsoft\Templates\Normal.dotm`.

Browse for `.docx`, `.docm`, `.dotm`, or `.dotx` files. Reset restores the default.

A Reference document contributes styles and page formatting to a Word result. It does not contribute body content or macros.

- A missing automatic `Normal.dotm` uses Pandoc's built-in formatting.
- An existing but unusable default Reference document, or an unusable custom selection, causes conversion to fail with an error.
- When no Reference document is used, conversion isolates Pandoc's data directory so a separately installed Pandoc `reference.docx` does not affect the output.

## Save and close behavior

Confirm one destination for all pending files when starting a batch. Change the destination without changing the saved default. Cancelling leaves the files pending. Conversion saves each source-named Markdown file before making its formatted preview available.

**Skip** excludes a pending file. Declining output replacement also skips that file, and conversion continues with the remaining files. A conversion or save error marks the file Failed and retains its details.

**Retry** marks a failed or skipped file Pending; it does not start conversion. Select **Convert** to run pending files. Completed files are not reconverted unless removed and re-added.

**Stop** cancels the current conversion and stops pending work. Completed outputs and previews remain available, and the interrupted file becomes Pending so the next Convert resumes it.

The source is copied to temporary storage for conversion. If it changes while being copied, conversion stops and asks you to retry.

Each saved Markdown file includes a companion `<name>.assets` folder when needed. Before replacing output, the app identifies the exact required files and asks for approval. It never removes unrelated files or unused images. If an output would replace another entry's saved Markdown or extracted assets, choose a different folder or skip that file.

The app checks output for external changes, stages output before replacement, and attempts to restore replaced files if a save fails. If recovery is incomplete, the app reports which output may have changed.

Replacement may not be atomic on network shares or sync folders. The app removes converted assets and the extracted executable from temporary storage when they are no longer needed or when the app exits normally.

During Word conversion, **Stop** appears in the toolbar. An indeterminate progress bar and status messages identify the current file, while the completed count and individual rows show overall progress.

**Clear** confirms before removing the conversion list. It does not remove source documents or saved output. The list is not restored after exiting the app.

## Keyboard shortcuts

| Shortcut | Action |
| -- | -- |
| **Ctrl+O** | Open a document on Markdown, or add Word files on Convert |
| **Ctrl+S** | Save an editable Markdown result on Markdown |
| **F5** | Reload an opened Markdown document on Markdown |
| **F6** | Move between navigation and the visible workspace panes |
| **Shift+F6** | Move in reverse |

In Settings, **F6** moves between navigation and settings controls.

These shortcuts follow the same availability and confirmation rules as the toolbar. They work while native app controls have focus. WebView2 content captures keyboard input; use **Tab** or **Shift+Tab** to return to a native control before using an app shortcut.

Browser-specific shortcuts are disabled so that a browser shortcut cannot save or reload the generated preview instead of the Markdown document.

## Releases

Releases include x64 and ARM64 MSIX packages and standalone ZIP archives. Extract the appropriate ZIP and run `DocxToMd.exe`; the accompanying files are required.

The archives include the .NET and Windows App SDK runtimes, but the preview still requires the WebView2 Runtime.

ZIP builds do not require package identity. Their preferences are stored separately from the MSIX application's preferences.

The MSIX packages are unsigned and require signing with a trusted certificate before installation. The workflow runs on `v*` tags. A manual run uses the selected tag or, for a branch run, the highest version-sorted `v*` tag.

## Preview and security

The preview disables scripts and network requests. Raw HTML is not executed. HTTP and HTTPS links open in the default browser.

Opened Markdown documents can reference raster images inside their directory tree. Converted results can reference only their extracted assets. Missing or blocked images are shown as unavailable.

The preview blocks filesystem-image links and does not support SVG or other unsupported image types.

Text must be UTF-8 or BOM-marked UTF-16/UTF-32. Invalid text produces an error.

The preview serves generated HTML and validated images as separate in-memory WebView2 resources. It does not embed base64 images in `NavigateToString`, whose HTML limit is 2 MiB.

Images over 2 MiB retain their original bytes. The app does not introduce an application-defined image size limit or temporary image files. Images are snapshots taken on Open or Reload, so external image changes appear only after Reload. Available memory still limits the amount of content that can be loaded.

## Conversion runtime

Conversion uses the bundled Pandoc 3.14 executable locally. It does not require a separate Pandoc installation or cloud service.

The first conversion extracts the executable to temporary storage and requires approximately 230 MiB of free space. Pandoc's x64 executable runs under Windows x64 emulation on ARM64.

## Prerequisites

- Windows 11, x64 or ARM64
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [WinApp CLI 0.8 or later](https://github.com/microsoft/WinAppCli)
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)

Enable Developer Mode for development deployment. If WebView2 is unavailable or fails, directly opened Markdown still displays its text, and conversion results remain saved on disk. Install or repair WebView2, then choose **Retry preview**.

The project uses Windows App SDK 2.7.2 and restores its NuGet dependencies during build. The WinApp CLI uses a development package identity to launch the app.

## Build and run

From the repository root in PowerShell:

```powershell
dotnet build .\src\DocxToMd\DocxToMd.csproj -p:Platform=ARM64
winapp run .\src\DocxToMd\DocxToMd.csproj --arch arm64
dotnet test .\src\DocxToMd.Tests\DocxToMd.Tests.csproj
```

On an x64 machine, replace `ARM64` with `x64` and `arm64` with `x64`. Use `--detach` with `winapp run` to return immediately after launch.

## UI automation

The WinApp CLI UI batch can exercise opening, conversion, search, reload, and cancellation locally:

```powershell
.\.github\scripts\Test-UI.ps1 -Target local
```

Use `-AppPid` and `-AppScope local` to attach to an already-running local app. For Windows Sandbox, enable and start the Sandbox first, then run:

```powershell
.\.github\scripts\Test-UI.ps1 -Target sandbox
```

The batch writes screenshots and structured results under `.github\scripts\ui-test-artifacts` by default.

## Licenses

This project is distributed under [GPL-3.0](LICENSE). See [third-party notices](src/THIRD-PARTY-NOTICES.md).

The bundled Pandoc distribution includes its copyright and license notices in `Dependencies\Pandoc`. Pandoc 3.14 source is available on [GitHub](https://github.com/jgm/pandoc/tree/3.14) and [Hackage](https://hackage.haskell.org/package/pandoc-3.14).

Before redistributing the binary, verify the corresponding-source obligations for Pandoc and its bundled dependencies. Windows App SDK and WebView2 components are subject to Microsoft's [Windows App SDK license](https://github.com/microsoft/WindowsAppSDK/blob/main/LICENSE) and [WebView2 terms](https://developer.microsoft.com/microsoft-edge/webview2/).
