# upgrade-3-1: plan

What the tool does today is in the [README](README.md). This file tracks what comes next.

## Backlog

Short entries only; each links to its proposal in [feature-backlog/](feature-backlog/README.md).

| Idea | Why it's worth having | Value / effort | Status |
|---|---|---|---|
| [Beyond Scalar](feature-backlog/beyond-scalar.md): read nullable enums, `x-nullable` and the nullable `allOf` by the author's intent where Scalar keeps 3.0.3's letter, and convert the skipped `example`; check the result (nullable intent kept, valid 3.1 by Redocly); a note per rewrite; YAML output; a README led by guarantees | The tool read as a copy of Scalar's with one patch. These make it the upgrader that keeps nullable fields nullable, and checks that it did | high / medium | Built (0.2.0) |
| [Payloads through three validators](feature-backlog/payloads-through-three-validators.md): known payloads per fixture through Ajv, networknt and JsonSchema.Net | Checks, payload by payload, that upgraded schemas accept and reject what the author meant, in the validators Java and .NET users run | high / medium | Built |
