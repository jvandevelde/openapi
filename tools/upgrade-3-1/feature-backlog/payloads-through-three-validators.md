# Payloads through three validators

| | |
|---|---|
| **Status** | Built: see the [decision record](../decision-records/2026-12-01T0315-payloads-through-three-validators.md) |
| **Summary** | For each fixture, known JSON payloads against the upgraded schemas, through Ajv, networknt (Java) and JsonSchema.Net (.NET); each must be accepted or rejected as expected by all three. |
| **Value / effort** | high / medium |
| **Plan entry** | [PLAN.md, *Backlog*](../PLAN.md#backlog) |

## Background

The tests checked the upgraded documents' structure (Redocly, Scalar's validator) and, for one fixture, what Ajv accepts for each `Account` property. Nothing checked, across the corpus, that real payloads are accepted or rejected as the author meant, or that validators other than Ajv agree. The upgrader's users validate in Java and .NET.

## What it does

- A payload file per fixture, `test/payloads/<tool|fixtures>/<name>.yaml`: schemas by JSON Pointer, each with payloads to accept and to reject, an optional `why`, and optional `known` validator disagreements with a reason. The tool's own fixture uses `expect.json`'s samples instead, so they live in one place.
- `test/payloads.mjs prepare` builds, for our upgrade and Scalar's, a self-contained draft 2020-12 schema per entry: the schema at the pointer, with the document's `components/schemas` copied into `$defs` and `$ref`s rewritten to them. Every validator gets the same JSON.
- Ajv runs in Node; networknt 3.0.9 and JsonSchema.Net 9.7.0 run from small runners in `test/validators/`. Formats are annotations in all three.
- `payloads.mjs check` fails on any wrong answer on our upgrade, unless listed under `known`, and on a stale `known` entry. Scalar's upgrade is a report: payloads that get the other answer, or hit a schema a validator won't load.

## Decisions

Asked and answered 2026-12-01: [Payloads through three validators](../decision-records/2026-12-01T0315-payloads-through-three-validators.md).

## Later

- Payload files for the shared fixtures with enums only (`description-batch`, `enum-schema`, `example-constraints`, `operations`, `response-groups`), and the rest of the corpus.
- Payloads for request and response bodies by path, not only components.
