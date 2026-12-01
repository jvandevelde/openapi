# Follow the author's intent over 3.0.3's letter, and say so

| | |
|---|---|
| **Status** | Accepted |
| **Date** | 2026-12-01 02:59 UTC |
| **Summary** | Keep the rewrites that read `nullable` as the author meant it, where 3.0.3's letter says the schema isn't nullable, and describe them that way: Scalar keeps the letter, this upgrader the intent. |
| **Proposal** | [Beyond Scalar](../feature-backlog/beyond-scalar.md) |

## Background

After the 0.2.0 work, a reading of 3.0.3 and the adopted [Clarify nullable proposal](https://github.com/OAI/OpenAPI-Specification/blob/main/proposals/2019-10-31-Clarify-Nullable.md) showed that, by the spec's letter, the cases this upgrader rewrites never accepted `null`:

- 3.0.3: *"A `true` value adds `"null"` to the allowed type specified by the `type` keyword, only if `type` is explicitly defined within the same Schema Object. Other Schema Object constraints retain their defined behavior, and therefore may disallow the use of `null` as a value."*
- The proposal: `nullable: true` *"operates within a single Schema Object"* and doesn't propagate through `allOf`; for an `enum`, *"While the modified `type` now allows `null`, the `enum` does not."*; with no `type`, it *"has no effect"*.
- `x-nullable` isn't part of any OpenAPI version.

So Scalar's output keeps 3.0.3's meaning in these cases. The README, notes and records had called them Scalar's bugs, said fields "lose" or "silently drop" nullability, and said `--verify` found fields that "lost `null`".

## Alternatives considered

- **✅ Chosen: intent by default, said plainly.** Keep the rewrites as built. Describe them as resolving 3.0's ambiguity toward what the author wrote, quote the spec, and say when to prefer Scalar's.
- **Rejected: intent by default plus a `--strict-3.0.3` mode.** More code in both languages, for documents that Scalar's upgrader already serves.
- **Rejected: the letter by default, intent opt-in.** Spec-faithful, but makes the tool's main difference from Scalar opt-in.

## Decision

- The rules don't change.
- The README opens with the intent framing and has a section, *Intent, and the letter of 3.0.3*, with the quotes above. The comparison table's columns are "the letter of 3.0.3" (Scalar's) and "the author's intent" (ours).
- The check counts schemas the 3.0 document *marks* nullable; `nullable-lost` messages say "marked nullable in 3.0". The test reports Scalar's output as rejecting `null` at schemas marked nullable, not as losing it.
- The first 0.2.0 record is retitled [Read nullable by intent, by default](2026-12-01T0242-read-nullable-by-intent-by-default.md); none of this had been merged.

## Impacts

- README, both upgrader files' doc comments and `nullable-lost` messages, `verify.mjs` output, the proposal and the other records' wording.

## References

- [Read nullable by intent, by default](2026-12-01T0242-read-nullable-by-intent-by-default.md)
- [Check nullable intent on every upgrade](2026-12-01T0242-check-nullable-on-every-upgrade.md)
