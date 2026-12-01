# Decision records

One file per decision, oldest first, in the format api-diff uses ([its README](../../api-diff/decision-records/README.md)): a status, background, the alternatives considered, the decision and its impacts. Copy [TEMPLATE.md](TEMPLATE.md) for a new record.

**File names:** `<YYYY-MM-DDTHHMM>-<slug>.md`, in UTC, so files sort chronologically.

**Statuses:** *Proposed*, *Accepted*, or *Superseded* (linking the record that replaced it). To change a decision, add a record that supersedes the old one and change only the old record's status line.

| Date (UTC) | Decision | Status | Summary |
|---|---|---|---|
| 2026-12-01 02:42 | [Read nullable by intent, by default](2026-12-01T0242-read-nullable-by-intent-by-default.md) | Accepted | Nullable enums get `null`, `x-nullable` is read as `nullable`, and `example` beside a nullable `$ref` is converted; no option to turn these off, and the parity test names each difference. |
| 2026-12-01 02:42 | [Check nullable intent on every upgrade](2026-12-01T0242-check-nullable-on-every-upgrade.md) | Accepted | Every upgrade checks that each 3.0 nullable schema accepts `null` in the result; `--check` exits 1 on a problem, and `--verify` checks another tool's output. |
| 2026-12-01 02:42 | [Redocly's spec rules in the tests](2026-12-01T0242-redocly-spec-rules-in-tests.md) | Accepted | `@redocly/openapi-core` with the `spec` ruleset lints every upgraded corpus document; the README recommends `redocly lint` after an upgrade. |
| 2026-12-01 02:42 | [A note for every rewrite, and YAML output](2026-12-01T0242-notes-per-rewrite-and-yaml-output.md) | Accepted | Each rewrite is a note whose kind is its rule id; the CLIs write YAML for a `.yaml`/`.yml` `-o` or `--format yaml`. |
| 2026-12-01 02:42 | [README leads with guarantees](2026-12-01T0242-readme-leads-with-guarantees.md) | Accepted | The README opens with what the tool guarantees and moves Scalar into a compatibility section; the title stays *openapi-upgrade*. |
| 2026-12-01 02:59 | [Follow the author's intent over 3.0.3's letter, and say so](2026-12-01T0259-intent-over-the-letter-of-3-0-3.md) | Accepted | Keep the intent rewrites, and describe them as such: by 3.0.3's letter those schemas never accepted `null`, and Scalar keeps the letter. |
| 2026-12-01 02:59 | [Remove a nullable with nothing to attach to](2026-12-01T0259-remove-a-nullable-with-nothing-to-attach-to.md) | Accepted | A `nullable: true` with no `type`, `$ref` or `allOf` beside it is removed, keeping its `nullable-ignored` note. |
| 2026-12-01 03:15 | [Payloads through three validators](2026-12-01T0315-payloads-through-three-validators.md) | Accepted | Known payloads per fixture through Ajv, networknt and JsonSchema.Net; a disagreement fails unless listed with a reason; in `make test` and its own CI job. |
