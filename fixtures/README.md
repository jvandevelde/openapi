# Shared fixtures

OpenAPI 3.0 documents that any tool may read as test input. They cover shapes
that are hard to get right: recursion and cycles, diamonds, deep nesting,
unions, `allOf` with annotations, nullable idioms, examples, and two large
"enterprise" documents (400 and 1,000 schemas).

- **Tools read them; they never write to them.** A tool that needs a document
  pinned to its own behaviour, with expected output to match, keeps it in its
  own `test/fixtures/`.
- **A failing check means the tool is wrong, not the document.** Changing a
  document here changes the input of every tool that reads it, so a change
  needs a reason that holds for all of them.
- All of them are OpenAPI 3.0.x and convert to JSON (no self-referencing YAML
  anchors).

## Where they came from

All 50 were copied from the openapi-explorer repository, as of its commit
`a8c12c7`: 49 from its `fixtures/` and `ref-siblings.3.0.yaml` from
`schema-lab/specs/`. They are the documents `tools/upgrade-3-1` used as its corpus
there. The explorer's 3.1, Swagger 2 and recursive-anchor documents were left
behind because nothing here reads them yet.

## Used by

| tool | how |
|---|---|
| [`upgrade-3-1`](../tools/upgrade-3-1/) | its corpus: every document is upgraded by both implementations and checked against Scalar's upgrader |
