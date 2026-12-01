# Payloads through three validators

| | |
|---|---|
| **Status** | Accepted |
| **Date** | 2026-12-01 03:15 UTC |
| **Summary** | Known payloads per fixture, checked against our upgraded schemas by Ajv, networknt (Java) and JsonSchema.Net (.NET); a disagreement fails unless listed with a reason; part of `make test` and its own CI job. |
| **Proposal** | [Payloads through three validators](../feature-backlog/payloads-through-three-validators.md) |

## Background

The user asked for a test pipeline that passes known payloads against each fixture's upgraded spec through several validators, Ajv and two other top ones, and confirms they are accepted and rejected as expected.

## Alternatives considered

Validators besides Ajv:

- **✅ Chosen: networknt json-schema-validator (Java) and JsonSchema.Net (.NET).** The most used 2020-12 validators in the two ecosystems the upgrader ships for.
- **Rejected: Hyperjump and python-jsonschema.** Reference-grade compliance, but not what Java or C# users run, and Python adds a toolchain.
- **Rejected: Hyperjump and @cfworker (Node only).** No new toolchain, but three JavaScript validators.

Scope:

- **✅ Chosen: the tool fixture plus the shared fixtures with `nullable`, `allOf`, `anyOf` or `oneOf`** (27 of 50).
- **Rejected: all 51 documents now.** Many would only test plain types.
- **Rejected: the tool fixture only.**

Validators disagreeing:

- **✅ Chosen: fail, unless the entry lists it under `known` with a reason.**
- **Rejected: always fail.** Could block on a validator bug we can't fix.
- **Rejected: report only, Ajv decides.**

Running it:

- **✅ Chosen: part of `make test`, plus its own CI job.** `make payloads` runs it alone; CI's `test` job sets `SKIP_PAYLOADS=1` and a `payloads` job runs `make payloads`.
- **Rejected: a separate target only.** **Rejected: inside `make test` only.**

## Decision

As chosen. Made during implementation:

- The tool fixture's payloads come from `expect.json`'s samples (`valid`, `junk`, extra `accepts`, and `null` as its `null` says), not a second file.
- Each case is one self-contained draft 2020-12 schema (`components/schemas` in `$defs`), so the three validators get the same input without each one's way of registering documents.
- Versions at least two weeks old: networknt 3.0.9, JsonSchema.Net 9.7.0; Ajv stays at 8.20.0.
- Scalar's upgrade goes through the same payloads, as a report only.

## Impacts

- `test/payloads.mjs`, `test/payloads/`, `test/validators/`, `scripts/steps.sh` (`payloads`), `Makefile` (`payloads`), `.github/workflows/upgrade-3-1.yml` (`payloads` job), README.
- On 460 payloads in 107 schemas, the three validators agree on our upgrade, with no `known` entries.

## References

- [Payloads through three validators](../feature-backlog/payloads-through-three-validators.md)
