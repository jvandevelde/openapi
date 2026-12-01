# Redocly's spec rules in the tests

| | |
|---|---|
| **Status** | Accepted |
| **Date** | 2026-12-01 02:42 UTC |
| **Summary** | `@redocly/openapi-core` with the `spec` ruleset lints every upgraded corpus document; the README recommends `redocly lint` after an upgrade. |
| **Proposal** | [Beyond Scalar](../feature-backlog/beyond-scalar.md), part 2 |

## Background

The tests checked "valid 3.1" only with Scalar's own parser, relative to Scalar's output. A validator from a third party makes the claim stronger. Redocly can't run inside the Java or C# file, and it can't see the 3.0 input, so it complements the nullable check rather than replacing it.

## Alternatives considered

- **✅ Chosen: `@redocly/openapi-core` as a library, `spec` ruleset.** Structural rules only: it fails on invalid 3.1, not on style choices the input made.
- **Rejected: the `recommended` ruleset.** Would fail on missing descriptions or operationIds in the test documents, which the upgrader shouldn't fix.
- **Rejected: `@redocly/cli` as a command per document.** The same checks, a heavier install, slower over 51 documents.

## Decision

- `test/package.json` adds `@redocly/openapi-core` 2.78.0. `verify.mjs check` lints every upgraded document and fails on any problem. A document Redocly can't read as 3.0 input either (a `$ref` to itself) is skipped and listed.
- The README shows `npx @redocly/cli lint --extends spec` as the step after an upgrade.

## Impacts

- Redocly's `struct` rule flagged a `nullable` the upgrader left in place (the several-structural-members case). That is stricter than the spec: 3.1 allows unknown keywords in a Schema Object. The upgrader now removes that keyword ([Remove a nullable with nothing to attach to](2026-12-01T0259-remove-a-nullable-with-nothing-to-attach-to.md)), and the test allows no Redocly problems.

## References

- [Beyond Scalar](../feature-backlog/beyond-scalar.md)
