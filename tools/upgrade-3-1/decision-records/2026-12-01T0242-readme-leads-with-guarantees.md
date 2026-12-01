# README leads with guarantees

| | |
|---|---|
| **Status** | Accepted |
| **Date** | 2026-12-01 02:42 UTC |
| **Summary** | The README opens with what the tool guarantees and moves Scalar into a compatibility section; the title stays *openapi-upgrade*. |
| **Proposal** | [Beyond Scalar](../feature-backlog/beyond-scalar.md), part 5 |

## Background

The README's first sentence was "a rule-for-rule port of Scalar's 3.0 → 3.1 upgrader", so the tool read as a copy, and its codegen and strict-validation evidence was buried under *Development*.

## Alternatives considered

- **✅ Chosen: lead with the guarantees** (nullable stays nullable, checked on every upgrade, generator-safe, valid 3.1, one file), then a before/after table of what Scalar's output loses, and a *Compatibility with Scalar* section listing the named differences.
- Title: **✅ keep *openapi-upgrade*,** the jar, dll and CLI name people type; the folder already says 3.1. Rejected: retitle to *upgrade-3-1*.

## Decision

As chosen. Claims in the README are ones the tests check, and are worded to match (for example, "without silently losing" a nullable field, since a `nullable` the upgrader can't place is left and noted).

## Impacts

- `README.md`.

## References

- [Beyond Scalar](../feature-backlog/beyond-scalar.md)
