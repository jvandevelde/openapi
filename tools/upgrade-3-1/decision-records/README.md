# Decision records

One file per decision, oldest first, in the format api-diff uses ([its README](../../api-diff/decision-records/README.md)): a status, background, the alternatives considered, the decision and its impacts. Copy [TEMPLATE.md](TEMPLATE.md) for a new record.

**File names:** `<YYYY-MM-DDTHHMM>-<slug>.md`, in UTC, so files sort chronologically.

**Statuses:** *Proposed*, *Accepted*, or *Superseded* (linking the record that replaced it). To change a decision, add a record that supersedes the old one and change only the old record's status line.

| Date (UTC) | Decision | Status | Summary |
|---|---|---|---|
| 2026-12-01 02:42 | [Fix Scalar's nullable bugs, by default](2026-12-01T0242-fix-scalars-nullable-bugs-by-default.md) | Accepted | Nullable enums get `null`, `x-nullable` is read as `nullable`, and `example` beside a nullable `$ref` is converted; no option to turn the fixes off, and the parity test names each difference. |
| 2026-12-01 02:42 | [Check nullable intent on every upgrade](2026-12-01T0242-check-nullable-on-every-upgrade.md) | Accepted | Every upgrade checks that each 3.0 nullable schema accepts `null` in the result; `--check` exits 1 on a problem, and `--verify` checks another tool's output. |
| 2026-12-01 02:42 | [Redocly's spec rules in the tests](2026-12-01T0242-redocly-spec-rules-in-tests.md) | Accepted | `@redocly/openapi-core` with the `spec` ruleset lints every upgraded corpus document; the README recommends `redocly lint` after an upgrade. |
| 2026-12-01 02:42 | [A note for every rewrite, and YAML output](2026-12-01T0242-notes-per-rewrite-and-yaml-output.md) | Accepted | Each rewrite is a note whose kind is its rule id; the CLIs write YAML for a `.yaml`/`.yml` `-o` or `--format yaml`. |
| 2026-12-01 02:42 | [README leads with guarantees](2026-12-01T0242-readme-leads-with-guarantees.md) | Accepted | The README opens with what the tool guarantees and moves Scalar into a compatibility section; the title stays *openapi-upgrade*. |
