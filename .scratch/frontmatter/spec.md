# Document properties in Markdown frontmatter

Status: design confirmed

## Goal

Preserve selected Word document properties in YAML frontmatter when converting a Source document to a Markdown result, and restore them when converting a Markdown document to a Word result. Properties remain metadata: for example, a title must not be inserted into the document body as a heading.

The existing domain terms are defined in `GLOSSARY.md`. This plan does not change the Source document or include the Reference document's body in the Word result.

## Scope and metadata contract

Support these built-in Word properties, using these top-level YAML keys:

| YAML key | Word property |
| --- | --- |
| `title` | Title |
| `author` | Author |
| `subject` | Subject |
| `manager` | Manager |
| `company` | Company |
| `category` | Category |
| `keywords` | Keywords |
| `comments` | Comments |
| `link_base` | Link base |
| `template` | Template |

These are the complete built-in-property scope for this version. Other built-in properties, including creation and modification timestamps, are not added to frontmatter.

Store custom properties under `custom_properties`, with an explicit type and value for each property. The representation must retain the supported Word value kind, not just its broad semantic category. For example, an integer and floating-point value must not become indistinguishable. The following illustrates the shape; document the final type identifiers and value encoding as part of implementation:

```yaml
---
title: Project overview
author: Example Author
custom_properties:
  Approved:
    type: boolean
    value: true
  ReviewCount:
    type: i4
    value: 3
---
```

Support ordinary Word custom property types: text, date/time, integer, floating-point, and yes/no. Preserve their precise supported Word storage kinds and values, including numeric precision and date/time semantics. Define and document the accepted type identifiers and value representations, including string escaping and date/time format. Reject unsupported Word custom-property types and malformed or incompatible frontmatter values with an actionable error rather than dropping or stringifying them.

On extraction, omit empty built-in properties and omit `custom_properties` when empty. Do not emit an otherwise empty frontmatter block. On Markdown-to-Word conversion, an absent supported property is unset in the Word result rather than inherited from the Reference document; an explicitly empty value also clears the corresponding property. The template property follows the separate template rules below.

## Frontmatter behavior

- Use a YAML mapping between `---` delimiters at the start of the Markdown document or result.
- Preserve unrelated YAML keys and values. When updating a template or deduplicating keys, preserve unrelated comments, order, and formatting wherever possible; preserve the Markdown body and its line endings and encoding.
- Automatically resolve duplicate keys at every mapping level by retaining the last value and removing earlier occurrences. Report the affected keys and the resolution to the user. Other malformed YAML, incompatible supported-property values, and unsupported custom types stop conversion with an actionable error and do not rewrite the Markdown file.
- Distinguish frontmatter from ordinary Markdown, including documents starting with a horizontal rule. Document and test how ambiguous or unterminated delimiters are handled; never silently discard body content.
- Exclude frontmatter from the formatted preview and from the body passed to Word conversion. Keep it available in the Markdown text. Existing Markdown without frontmatter must continue to preview and convert normally.
- Do not let Pandoc independently interpret or duplicate these properties: use one application-controlled mapping in each direction and verify the resulting Word package and Markdown body.

## Reference document and template

The `template` frontmatter value is a path or recorded template name. Resolve a relative path against the Markdown document's directory.

1. If frontmatter identifies an existing, supported, usable file, use it as the Reference document, even when the app has another Reference document configured.
2. If the frontmatter value is absent or cannot be resolved, use the app's configured Reference document. Preserve the existing default behavior: when the automatic default is missing, Pandoc may use built-in formatting; a configured or existing default Reference document that is unusable fails visibly.
3. If the frontmatter path resolves to an existing but unreadable, unsupported, corrupt, or Pandoc-incompatible file, fail with an actionable error instead of silently falling back. Do not treat access errors as proof that a file is absent.
4. Show the actual Reference document or built-in-formatting fallback in the conversion confirmation before it is used. Make fallback from an unresolved frontmatter value visible.
5. When a file is used, update `template` in the Markdown frontmatter to identify the file actually used, including when a missing frontmatter template caused fallback. Store a path relative to the Markdown document where possible; use an absolute path when it cannot be made relative. Set the Word result's template document property accordingly.
6. When no Reference document file is used, do not invent a template path. Preserve an existing unresolved `template` value in the Markdown frontmatter and inform the user that built-in formatting was used.

The Word template document property is distinct from an attached-template relationship. Record the property without adding a new attachment or changing the attachment as a side effect of this feature.

When extracting a Source document's template property, preserve an unresolvable name or path exactly rather than guessing its location. If a relative template path resolves relative to the Source document, rebase it relative to the saved Markdown output's directory. Handle different drives and other cases where a relative path cannot be formed by recording an absolute path. Account for the destination not being known until save time, for editable Markdown results, and for batch output destinations; do not overwrite subsequent user edits to frontmatter.

## Conversion and file-safety requirements

### Word to Markdown

1. Read properties from the same Source document snapshot used by conversion. Map core, extended, and custom Word package properties to the agreed frontmatter contract; do not mutate the Source document.
2. Generate or merge frontmatter without changing the converted body, table of contents, extracted assets, or existing conversion diagnostics. Surface unsupported custom types before presenting the conversion as successful.
3. Carry enough information through the editable Markdown result and save flow to rebase a resolvable source template for the actual destination. Respect user edits and existing destination-replacement and batch safeguards.

### Markdown to Word

1. Parse and validate the opened Markdown document, deduplicate mappings, resolve the Reference document, and prepare the proposed frontmatter update. Show the selected Reference document and disclose that conversion can update the Markdown file.
2. Retain the existing confirmation for replacing a Word output. Check that the opened Markdown document still matches the file on disk before writing; if it changed externally, stop and tell the user to reopen it. Recheck the relevant source and output snapshots at commit time to avoid overwriting changes made while conversion was running.
3. Generate the Word result in temporary storage using the selected Reference document. Apply the supported metadata explicitly and remove inherited supported properties that are absent from frontmatter. Validate the generated package before replacing user files.
4. Stage the updated Markdown and Word result, protect existing files from partial writes, and report success only after both required saves succeed. On cancellation or failure, preserve or restore the original files wherever possible. If rollback or cleanup fails, report precisely which paths may have changed; do not claim the operation was atomic across two files.
5. Preserve the original Markdown encoding, byte-order mark, and line-ending style when rewriting it. If no frontmatter change is needed, avoid rewriting the source unnecessarily.
6. Reload the open Markdown document and refresh its formatted preview after a successful update. Report duplicate-key resolutions, unresolved-template fallback, and other relevant conversion warnings through the existing diagnostics/UI.

## Implementation sequence

1. **Frontmatter and property model:** Add a shared, testable representation for supported built-in and typed custom properties. Select a YAML parser/editing approach that can validate mappings, identify duplicates, and preserve unrelated YAML trivia where possible. Add a dependency only if needed, and document the resulting format.
2. **Word package metadata:** Implement reading and writing of the selected core, extended, and custom package properties. Use exact property mappings, preserve supported value kinds, reject unsupported types, and keep the template property separate from the attached-template relationship.
3. **Word-to-Markdown integration:** Extend `src\DocxToMd.Core\Conversion.cs` and the result/save pipeline to populate frontmatter from the source snapshot and handle destination-dependent template rebasing, including batch conversion.
4. **Preview and Markdown-to-Word integration:** Update `src\DocxToMd.Core\MarkdownDocument.cs` and `src\DocxToMd.Core\MarkdownToWord.cs` so preview and Pandoc consume only the body, while metadata parsing, Reference document selection, Word property writing, and diagnostics share the same contract. Reuse the existing Reference document validator and source/output snapshot safeguards.
5. **Confirmation and coordinated saving:** Update `src\DocxToMd\MainPage.xaml.cs` and the existing save flow to resolve and display the Reference document before confirmation, warn that the Markdown file will change, stage both outputs, protect against concurrent edits, refresh the document, and report failures and warnings accurately.
6. **Documentation:** Update `README.md` and any directly affected user-facing descriptions to explain the schema, supported custom types, template precedence and path rules, source-file updates, warnings, and limitations. Include examples for regular and custom properties.

## Verification and acceptance

- Round-trip every listed built-in property and each supported custom-property kind, including empty and absent values, exact numeric kinds, representative precision boundaries, dates, Unicode, and property names requiring YAML quoting.
- Verify that unsupported custom types, malformed YAML, and incompatible values fail visibly without changing the source or destination. Verify duplicate keys at top level and in nested mappings retain the last value and produce a notice.
- Verify unrelated metadata, comments, ordering, Markdown body, encoding, byte-order mark, and line endings survive template updates. Verify ordinary Markdown with no frontmatter, including leading horizontal rules, remains usable.
- Verify frontmatter never appears in the formatted preview or Word body and that a title property does not create a heading. Existing headings, links, images, tables, table-of-contents handling, and extracted assets continue to work.
- Exercise a valid frontmatter template overriding the configured Reference document; missing or absent values falling back; no available Reference document; relative and absolute paths; different-drive paths; and existing but unreadable, unsupported, corrupt, or incompatible template files. Verify the Word template property and that no new attachment is introduced.
- Verify Word-to-Markdown template rebasing for single and batch outputs, an unresolved original template, and an edited Markdown result saved to a different directory.
- Exercise confirmation, destination replacement, external changes before and during conversion, read-only source files, cancellation, write and rollback failures, and successful refresh. Check that errors identify affected paths and never report success for a partial save.
- Add focused coverage in the existing Core test suite, especially `ConversionTests.cs`, `MarkdownToWordTests.cs`, `DocumentTests.cs`, and batch tests as applicable. Run the relevant tests and build; verify the changed confirmation, warnings, and refresh flow in the WinUI app using the repository's WinApp CLI workflow.
