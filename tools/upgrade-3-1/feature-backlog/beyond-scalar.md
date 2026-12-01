# Beyond Scalar: correct where Scalar isn't, checked, and said so

| | |
|---|---|
| **Status** | Built (0.2.0): see the [decision records](#decisions) |
| **Summary** | Make the tool more than a port of Scalar's upgrader: fix the nullable bugs Scalar has (nullable enums, `x-nullable`, the lost `example`), check the result (nullable intent kept, valid 3.1, with Redocly as an outside validator), write a note for every rewrite, write YAML, and rewrite the README to lead with what the tool guarantees. |
| **Value / effort** | high / medium |
| **Plan entry** | [PLAN.md, *Backlog*](../PLAN.md#backlog) |

## Background

The README opens with "a rule-for-rule port of Scalar's 3.0 → 3.1 upgrader … plus one rule Scalar lacks". It differs in one rule, the nullable `allOf`, and the test suite holds every other rule to Scalar's output, quirks included. To a reader it looks like a copy with one patch.

The tool already has more than it says: the `allOf` rule, a strict 2020-12 check with Ajv, and an openapi-generator check that shows `@Nullable Address` / `Address?` from our output where Scalar's gives the wrong types. Those are buried under *Development*.

A probe (2026-12-01) found three more places where Scalar's output is wrong, all reproduced with `@scalar/openapi-upgrader` 0.4.6 itself, not just the port:

```yaml
Status:   {type: string, enum: [active, inactive], nullable: true}
Legacy:   {type: string, x-nullable: true}
WithExample:
  nullable: true
  allOf: [{$ref: '#/components/schemas/Status'}]
  example: active
```

| schema | Scalar (and ours today) | the problem |
|---|---|---|
| `Status` | `type: [string, 'null']`, `enum: [active, inactive]` | `enum` still rejects `null`, so the schema isn't nullable in 3.1: the same silent loss as the `allOf` case, and more common |
| `Legacy` | unchanged | `x-nullable` (Swagger 2 conversions, some generators) has no effect in 3.0 tools that ignore it, nor in 3.1 |
| `WithExample` | `example` kept | the nullable-`$ref` rule returns early, so `example` never becomes `examples` (the README lists it as a quirk) |

## What it would do

### 1. Fix Scalar's bugs, by default

Agreed already (2026-12-01): the fixes are the default, with no option to turn them off. The parity check keeps comparing with Scalar, but each intended difference is listed by rule id, with a reason and a test case, so "Scalar's output, except these N fixes" stays a tested claim.

- **Nullable enum:** add `null` to `enum` when `nullable: true` makes the type nullable, unless it's already there.
- **`x-nullable`:** read `x-nullable: true` as `nullable: true` when there's no `nullable`, and remove it. Both together and disagreeing: `nullable` wins, with a note.
- **`example` beside the nullable `$ref`/`allOf`:** convert it to `examples` like everywhere else.

These change output, so the release is 0.2.0.

### 2. Check the result

Two different checks:

- **Nullable intent kept** (in both upgrader files, so it ships with the library): every location the 3.0 document made nullable accepts `null` in the output, and no `nullable` or `x-nullable` keyword is left where 3.1 ignores it. Only the upgrader can do this, because it needs the 3.0 input. Exposed as `--check` on the CLIs (non-zero exit on a failure) and as a result or exception in the API.
- **Valid 3.1** (structure): writing a 3.1 schema validator into a dependency-free Java or C# file is a lot of code to keep in step with the spec. Instead:
  - **Redocly in the test suite.** Add `@redocly/openapi-core` to `test/package.json` and lint every corpus output with Redocly's recommended rules for 3.1 alongside the Scalar parser and Ajv. A validator that isn't Scalar's own makes "valid 3.1" a claim checked by a third party.
  - **Redocly in the docs.** The README shows `npx @redocly/cli lint out.json` as the step after an upgrade. Redocly can't run inside the Java or C# file, and it can't see the 3.0 input, so it can't replace the nullable check above.

### 3. A note for every rewrite

Today only the nullable rules write notes at a JSON Pointer; the other rules only count. A note for every rewrite (rule id, pointer, before → after) gives a full record of an upgrade, which a reviewer of a 2,000-schema document needs. `--quiet` keeps stderr quiet, and `--report` gets every note.

### 4. YAML output

The CLIs read YAML but write only JSON. Write YAML when `-o` ends in `.yaml`/`.yml` (or with `--format yaml`), in the input's key order, so an upgraded YAML document reviews as a small diff. Comments are lost: neither Jackson nor YamlDotNet keeps them through a tree. Java: Jackson's YAML writer. C#: a small writer over `JsonNode`, or YamlDotNet's serializer.

### 5. Rewrite the README around what it guarantees

Lead with the promise (nullable intent kept, generator-safe output, checked), the before/after table for each fix, and the codegen table. Move "port of Scalar" into a *Compatibility with Scalar* section listing the intended differences. Possibly retitle from *openapi-upgrade*.

## Order

1 and 5 first: the enum fix alone is a clear "this gets it right, Scalar doesn't", and the README can then say so. Then 2 (Redocly in the tests is cheap; the nullable check is the bigger part), then 3 and 4.

## Decisions

Asked and answered 2026-12-01, when work started:

- [Read nullable by intent, by default](../decision-records/2026-12-01T0242-read-nullable-by-intent-by-default.md)
- [Check nullable intent on every upgrade](../decision-records/2026-12-01T0242-check-nullable-on-every-upgrade.md) (which also added `--verify`)
- [Redocly's spec rules in the tests](../decision-records/2026-12-01T0242-redocly-spec-rules-in-tests.md)
- [A note for every rewrite, and YAML output](../decision-records/2026-12-01T0242-notes-per-rewrite-and-yaml-output.md)
- [README leads with guarantees](../decision-records/2026-12-01T0242-readme-leads-with-guarantees.md)
- [Follow the author's intent over 3.0.3's letter, and say so](../decision-records/2026-12-01T0259-intent-over-the-letter-of-3-0-3.md): checking 3.0.3 afterwards showed that by its letter the cases called "Scalar's bugs" below never accepted `null`; Scalar keeps the letter, this upgrader the intent. The proposal's wording is kept as first written.
- [Remove a nullable with nothing to attach to](../decision-records/2026-12-01T0259-remove-a-nullable-with-nothing-to-attach-to.md)

## Open questions (as first written)

- Nullable enum without a `type` (`{enum: [a, b], nullable: true}`): add `null` to `enum` too, or leave it with a `nullable-ignored` note as today?
- `x-nullable` and `nullable` both present and disagreeing: which wins?
- Does the nullable check run on every upgrade (a note when it fails) or only with `--check`?
- Redocly: `@redocly/openapi-core` (library) or `@redocly/cli` (the command) in the tests, and which ruleset (`spec` only or `recommended`)?
- Notes for every rewrite: one note kind per rule, or one kind with the rule id inside?
- YAML: chosen by the `-o` extension, a `--format` flag, or both? Same key order as the input, or a fixed OpenAPI order?
- README title: keep *openapi-upgrade* or rename?
