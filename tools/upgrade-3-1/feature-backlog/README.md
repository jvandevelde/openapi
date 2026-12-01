# Feature backlog: detailed proposals

One file per proposed feature or design. [PLAN.md](../PLAN.md#backlog) keeps a short entry for each one (what it does and why it's worth having), and this directory holds the details: background, options, sketches, choices so far and open questions. The convention is the repository's ([CLAUDE.md](../../../CLAUDE.md), *Feature proposals and designs*).

- **File names:** `<slug>.md`, named after the feature.
- **Header table:** **Status**, **Summary**, **Value / effort** and **Plan entry** (a link back to PLAN.md).
- **Status:** *Idea* (not scheduled), *Planned*, *Built* (link the decision records) or *Dropped* (say why). Keep PLAN.md and the table below in step.
- A proposal isn't a decision. When work starts, its choices are asked again and recorded as decision records, which the proposal then links to.

| Proposal | Status | Summary |
|---|---|---|
| [Beyond Scalar](beyond-scalar.md) | Built (0.2.0) | Read nullable enums and `x-nullable` by the author's intent where Scalar keeps 3.0.3's letter, convert the skipped `example`, check the result (nullable intent kept; valid 3.1 by Redocly), a note for every rewrite, YAML output, and a README that leads with what the tool guarantees. |
| [Payloads through three validators](payloads-through-three-validators.md) | Built | Known payloads per fixture against the upgraded schemas, through Ajv, networknt (Java) and JsonSchema.Net (.NET), each accepted or rejected as expected by all three. |
