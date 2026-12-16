# Domain Docs

How engineering skills should consume this repo's domain documentation.

## Before exploring, read these

- **`GLOSSARY.md`** at the repo root, or
- **`GLOSSARY-MAP.md`** at the repo root if it exists.
- **`docs/adr/`** for architectural decisions that touch the area being worked on.

If these files do not exist, proceed silently. Do not flag their absence or suggest creating them upfront. The `/domain-modeling` skill creates domain documents lazily when terms or decisions are resolved.

## File structure

Single-context repo:

```text
/
├── GLOSSARY.md
├── docs/adr/
│   └── 0001-example.md
└── src/
```

## Use the glossary's vocabulary

Use terms exactly as defined in `GLOSSARY.md` rather than introducing synonyms.

If a needed concept is absent, treat that as a possible gap for `/domain-modeling` rather than silently inventing project terminology.

## Flag ADR conflicts

If an implementation conflicts with an existing ADR, surface that explicitly instead of silently overriding it.
