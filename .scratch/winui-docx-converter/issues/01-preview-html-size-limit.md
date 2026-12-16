# Preview may fail for documents larger than the NavigateToString limit

Status: resolved in Phase 1

Investigation: commit `3ba89b2` already replaced `NavigateToString` and base64
image embedding with separately intercepted in-memory HTML and image resources.
`PreviewResponsesSupportLargeHtmlAndIsolateDocumentResources` exercises HTML
larger than 2 MiB, and `LargeImagesAreSeparateSnapshotsRefreshedOnlyOnReload`
exercises a 3 MiB image. Phase 2 keeps this delivery and its navigation and
resource restrictions; no additional preview-delivery change is needed.

## Problem

Commit `0f9d346` switched the preview from intercepted synthetic URL navigation (`WebResourceRequested`) to `CoreWebView2.NavigateToString`. WebView2 documents a limit of about 2 MB on the HTML string passed to `NavigateToString`.

The preview inlines every allowed local image as a base64 `data:` URI (`src/DocxToMd.Core/LocalImages.cs`, `AsDataUrl`), and the preview CSP only permits `img-src data:` (`src/DocxToMd/MainPage.xaml.cs`, `RenderPreview`). Base64 adds about 33% to image size, so a Markdown document with a few large images can exceed the limit. The previous `WebResourceRequested` approach had no such limit.

## Unknowns to investigate

- The exact failure mode when the limit is exceeded: does `NavigateToString` throw (shown through `ShowPreviewError`), fail in `NavigationCompleted`, or render a blank or truncated preview?
- Whether the limit is measured in characters or UTF-8 bytes, and whether it changed in recent WebView2 runtimes.
- Realistic document sizes: Phase 2 DOCX conversion extracts embedded images, so converted documents are likely to hit this more often than hand-written Markdown.

## Possible directions

- Return to serving the document through `WebResourceRequested` on a synthetic host, keeping the `NavigationStarting` allowlist that `0f9d346` intended.
- Keep `NavigateToString` for the HTML but serve images through `WebResourceRequested` or `SetVirtualHostNameToFolderMapping`, which would need a CSP change and must still honor the spec's directory-tree image restriction.
- Detect oversized output and show a clear "preview too large" message rather than failing silently.

## Reproduction idea

Open a `.md` file next to a ~2 MB PNG that it references and check whether the preview renders. The WinApp CLI UI loop used to diagnose the blank-preview regression (open through the picker, then `winapp ui search` for preview text) can assert on this.

## Comments
