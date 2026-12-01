# A note for every rewrite, and YAML output

| | |
|---|---|
| **Status** | Accepted |
| **Date** | 2026-12-01 02:42 UTC |
| **Summary** | Each rewrite is a note whose kind is its rule id; the CLIs write YAML for a `.yaml`/`.yml` `-o` or `--format yaml`. |
| **Proposal** | [Beyond Scalar](../feature-backlog/beyond-scalar.md), parts 3 and 4 |

## Background

Only the nullable rules wrote notes; the others were only counted, so there was no record of what an upgrade changed. And the CLIs read YAML but wrote only JSON, so an upgraded YAML document reviewed as a full rewrite.

## Alternatives considered

Note kinds:

- **✅ Chosen: the rule id is the kind** (`exclusive-bound`, `example`, `nullable-enum`, …), matching the `rules fired` counts; `nullable-disputed`, `nullable-ignored` and `nullable-lost` stay as they are.
- **Rejected: one `rewrite` kind with a `rule` field.** A shorter kind list, but an extra field.

Choosing YAML:

- **✅ Chosen: by the `-o` extension, with `--format json|yaml` to override** (and for stdout).
- **Rejected: `--format` only.** `-o out.yaml` writing JSON would surprise.
- **Rejected: the same format as the input.** Reads well, but stdin has no name.

## Decision

- Every rule firing adds a note with the rule's id as its kind and a fixed message (no numbers, so Java and C# write the same bytes). Each rule's count equals its notes.
- Both CLIs carry their own YAML writer, not Jackson's or YamlDotNet's, so the two write the same bytes: block style, the tree's key order, two-space indents; a string is plain only when nothing could read it as another type, multi-line strings are literal blocks, anything else is double-quoted with JSON escapes. Comments are not kept.

## Impacts

- The tests check the YAML from both CLIs is the same bytes and reads back as the JSON output, on all 51 documents.

## References

- [Beyond Scalar](../feature-backlog/beyond-scalar.md)
