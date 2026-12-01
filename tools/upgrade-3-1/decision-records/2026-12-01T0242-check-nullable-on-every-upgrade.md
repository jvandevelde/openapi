# Check nullable intent on every upgrade

| | |
|---|---|
| **Status** | Accepted |
| **Date** | 2026-12-01 02:42 UTC |
| **Summary** | Every upgrade checks that each 3.0 nullable schema accepts `null` in the result; `--check` exits 1 on a problem, and `--verify` checks another tool's output. |
| **Proposal** | [Beyond Scalar](../feature-backlog/beyond-scalar.md), part 2 |

## Background

The failures the tool exists to prevent are silent: the 3.1 document is valid and a field just stops accepting `null`. A 3.1 linter can't find them, because it never sees the 3.0 input. Only the upgrader has both.

## Alternatives considered

- **✅ Chosen: always run; `--check` makes it fail the CLI.** Every upgrade writes a `nullable-lost` note per failure; `--check` exits 1 on a `nullable-lost` or `nullable-ignored` note.
- **Rejected: only with `--check`.** Cheaper on huge documents, but most users would never see a failure.

## Decision

- `checkNullable(original, upgraded)` / `CheckNullable`, public, in both upgrader files. A schema is marked nullable when it says `nullable: true` (or `x-nullable: true` with no `nullable`), or is a nullable `allOf` the rule rewrites (the members it folds are skipped). The upgraded schema at the same pointer (`x-webhooks` mapped to `webhooks`) must accept `null` by `type`, `enum`, `const`, `$ref` (within the document; outside or cyclic counts as yes), `allOf`, `anyOf`, `oneOf` and `not`.
- `upgrade` runs it on its own result. `Note.PROBLEMS` / `UpgradeNote.Problems` are `nullable-ignored` and `nullable-lost`, which `--check` fails on.
- `--verify <upgraded> <input>` runs the check on a document another tool produced, and exits 1 when a schema lost `null`. Added during implementation: it is how the tests show the check finds exactly what a strict validator finds in Scalar's output.

## Impacts

- Both upgrader files and CLIs; `steps.sh` runs `--verify` over Scalar's output for the whole corpus and tests `--check`'s exit codes.
- On the corpus, Scalar's output rejects `null` at 30 schemas the author marked nullable, in 3 of 51 documents; ours at none. "Marked nullable" is intent, not 3.0.3's letter ([Follow the author's intent](2026-12-01T0259-intent-over-the-letter-of-3-0-3.md)).

## References

- [Beyond Scalar](../feature-backlog/beyond-scalar.md)
