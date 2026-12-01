# Read nullable by intent, by default

| | |
|---|---|
| **Status** | Accepted |
| **Date** | 2026-12-01 02:42 UTC |
| **Summary** | Nullable enums get `null`, `x-nullable` is read as `nullable`, and `example` beside a nullable `$ref` is converted; no option to turn these off, and the parity test names each difference. |
| **Proposal** | [Beyond Scalar](../feature-backlog/beyond-scalar.md), part 1 |

## Background

The upgrader was a rule-for-rule port of Scalar's, plus the nullable `allOf` rule, and its tests held every other rule to Scalar's output, quirks included. A probe found three more places where Scalar's output (`@scalar/openapi-upgrader` 0.4.6 itself) doesn't carry what the author meant: a nullable `enum` keeps rejecting `null`, `x-nullable` is ignored, and an `example` beside a nullable `$ref` or `allOf` isn't converted because that rule returns early. Changing them means the output stops matching Scalar's. (These were first called Scalar's bugs; checking 3.0.3 afterwards showed that Scalar keeps the spec's letter in the first two. See [Follow the author's intent over 3.0.3's letter](2026-12-01T0259-intent-over-the-letter-of-3-0-3.md).)

## Alternatives considered

- **✅ Chosen: on by default, no switch.** The tests still compare with Scalar, with each intended difference applied to Scalar's side and named by rule id.
- **Rejected: on by default plus a `--scalar-compatible` mode.** More code to keep in step in two languages, for an output nobody should want.
- **Rejected: opt-in.** Safest for existing users, but the difference stays hidden, which is what made the tool read as a copy.

Within these (asked 2026-12-01):

- **Untyped nullable enum** (`{enum: [a, b], nullable: true}`): **✅ add `null` to the `enum`** and drop `nullable`, since the list is the whole constraint. Rejected: leave it with a `nullable-ignored` note.
- **`nullable` and `x-nullable` disagreeing:** **✅ `nullable` wins**, `x-nullable` is dropped, with a `nullable-disputed` note. Rejected: nullable if either says so.

## Decision

- New rules `nullable-enum` (add `null` to the `enum` of a schema that becomes nullable; for an untyped one, drop `nullable` too) and `x-nullable` (before the other rules, `x-nullable: true` becomes `nullable: true` in its place when there's no `nullable`; `x-nullable: false` and any `x-nullable` beside `nullable` are removed).
- The nullable-`$ref`/`allOf` branch no longer returns early, so the steps after it (the `example` rule among them) apply.
- `test/verify.mjs` lists the differences (`DIFFERENCES`) and applies them to Scalar's input or output before comparing.
- Version 0.2.0, since the output changes.

## Impacts

- Both upgrader files, the fixture (five new `Account` properties), `expect.json`, `verify.mjs`, `codegen.mjs`.
- README: the *What gets lost* table and *Compatibility with Scalar*.

## References

- [Beyond Scalar](../feature-backlog/beyond-scalar.md)
