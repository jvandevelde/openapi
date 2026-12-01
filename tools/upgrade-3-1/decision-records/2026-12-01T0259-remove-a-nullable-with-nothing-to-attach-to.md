# Remove a nullable with nothing to attach to

| | |
|---|---|
| **Status** | Accepted |
| **Date** | 2026-12-01 02:59 UTC |
| **Summary** | A `nullable: true` with no `type`, `$ref` or `allOf` beside it is removed, keeping its `nullable-ignored` note; a fifth named difference from Scalar. |
| **Proposal** | [Beyond Scalar](../feature-backlog/beyond-scalar.md) |

## Background

In an `allOf` with several structural members and `nullable: true` in a marker member (the fixture's `objTwoStructural`), nothing says which member the marker qualifies, so the upgrader leaves the composition alone. It used to leave the marker's `nullable` in place too, as Scalar does, with a `nullable-ignored` note. Redocly's `struct` rule flags that keyword in 3.1.

By the specs, the keyword does nothing either way. In 3.0.3 it has no `type` beside it, so it *"has no effect"*. In 3.1.1 the Schema Object *"supports keywords from any other vocabularies, or entirely arbitrary properties"*, and JSON Schema 2020-12 treats unknown keywords as annotations. So leaving it is valid 3.1, and removing it is equally correct.

## Alternatives considered

- **✅ Chosen: remove it, keep the note.** Nothing a validator sees changes, the output passes Redocly's structural rules, and the note still tells the author the intent was unclear.
- **Rejected: leave it.** Valid 3.1, and the keyword stays visible as a marker to fix, but Redocly keeps flagging it and the tests need an exception.

## Decision

- In Scalar's last nullable branch (nothing to attach to), the upgrader removes `nullable` and writes the `nullable-ignored` note, now saying it was removed.
- `--check` still fails on a `nullable-ignored` note: the intent needs a person.
- `verify.mjs` names it in `DIFFERENCES` (`nullable-ignored`) and allows no Redocly problems.

## Impacts

- Both upgrader files, `expect.json` (`objTwoStructural` now compiles in Ajv and rejects `null`), `verify.mjs`, README.

## References

- [Redocly's spec rules in the tests](2026-12-01T0242-redocly-spec-rules-in-tests.md)
