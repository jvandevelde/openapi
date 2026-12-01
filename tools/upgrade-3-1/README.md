# openapi-upgrade

Upgrades OpenAPI 3.0 documents to 3.1, in Java and C#, **carrying every field
the author marked nullable into 3.1, and checking that it did.**

- **The author's intent, said plainly.** By the letter of 3.0.3, `nullable`
  only adds `null` to a `type` in the same schema. Authors use it more widely:
  beside an `enum`, in an `allOf` member next to a `$ref`, on a wrapper around
  a `$ref`, or as Swagger 2's `x-nullable`. Generators read those as nullable.
  An upgrader that follows the letter, as Scalar's does, turns them into 3.1
  schemas that reject `null`. This one rewrites each into a 3.1 form that says
  "or null" outright. See [Intent, and the letter of 3.0.3](#intent-and-the-letter-of-303).
- **Checked on every upgrade.** After rewriting, the upgrader checks by JSON
  Schema's rules that each schema the 3.0 document marks nullable accepts
  `null` in the result. `--check` fails the build when one doesn't, and
  `--verify` runs the same check on a document another tool upgraded.
- **Generator-safe.** A nullable reference becomes
  `anyOf: [{$ref: X}, {type: 'null'}]`, so openapi-generator types the
  property as `@Nullable Address` in Java and `Address?` in C#, reusing the
  referenced type rather than generating a wrapper model.
- **Valid 3.1.** Across a corpus of 51 documents, the output passes Redocly's
  structural rules and Scalar's validator.
- **One file, no dependencies,** to copy into a Java 21+ or .NET 8+ project,
  with CLIs that read JSON or YAML and write JSON or YAML.

Every other rewrite is the same as Scalar's upgrader's
(`@scalar/openapi-upgrader` 0.4.6), and a test holds it to that. The
differences are listed under [Compatibility with Scalar](#compatibility-with-scalar).

## What it rewrites

The common case is the two-item `allOf`, the way most hand-written 3.0
documents make a referenced schema nullable:

```yaml
billingAddress:
  allOf:
    - $ref: '#/components/schemas/Address'
    - nullable: true
      description: Address used for invoicing
```

becomes

```yaml
billingAddress:
  description: Address used for invoicing
  anyOf:
    - $ref: '#/components/schemas/Address'
    - type: 'null'
```

Scalar's upgrader leaves the member's `nullable` in place, where it does
nothing; by 3.0.3 it never did, since the member has no `type`. So the 3.1
field rejects `null`: a strict validator rejects it, openapi-generator emits
`@Nonnull Address` in Java and `Address` in C#, and Ajv refuses to compile the
schema because of the leftover keyword. The author meant "an Address, or
null", and the 3.1 document no longer says so.

| 3.0, as written | Scalar's 3.1: the letter of 3.0.3 | this upgrader's 3.1: the author's intent |
|---|---|---|
| `allOf: [$ref, {nullable: true}]` | the member keeps `nullable`; rejects `null` | `anyOf: [$ref, {type: 'null'}]` |
| `{type: object, nullable: true, allOf: [$ref]}` | `type: [object, 'null']` beside the `allOf`; the `$ref` rejects `null` | `anyOf: [$ref, {type: 'null'}]` |
| `{type: string, enum: [a, b], nullable: true}` | `type: [string, 'null']`, `enum: [a, b]`; the `enum` rejects `null` | `enum: [a, b, null]` too |
| `{enum: [a, b], nullable: true}` | unchanged; Ajv won't compile it | `enum: [a, b, null]` |
| `{type: string, x-nullable: true}` | unchanged; rejects `null` | `type: [string, 'null']` |
| `allOf: [A, B, {nullable: true}]` | the member keeps `nullable`, which does nothing | `nullable` removed, with a `nullable-ignored` note: which member it qualifies is for a person to say |
| `{nullable: true, allOf: [$ref], example: …}` | `anyOf`, with `example` not upgraded | `anyOf`, with `examples: […]` |

The `anyOf` form keeps one definition per referenced type. Java and C# reuse
`Address` or `Status` and mark the property `@Nullable` or `?`; they don't
generate a nested enum or a wrapper model. The tables under
[Development](#development) show each case through a strict validator and
openapi-generator.

## Intent, and the letter of 3.0.3

3.0.3 defines `nullable` narrowly. Its Schema Object says: *"A `true` value
adds `"null"` to the allowed type specified by the `type` keyword, only if
`type` is explicitly defined within the same Schema Object. Other Schema
Object constraints retain their defined behavior, and therefore may disallow
the use of `null` as a value."* The
[proposal that clarified it](https://github.com/OAI/OpenAPI-Specification/blob/main/proposals/2019-10-31-Clarify-Nullable.md),
adopted in 3.0.3, spells out what follows:
- *"`nullable: true` operates within a single Schema Object. It does not
  'override' or otherwise compete with supertype or subtype schemas defined
  with `allOf` or other applicators."* So a `nullable` member doesn't make the
  `allOf` nullable, and neither does a `nullable` wrapper around a `$ref`.
- An `enum` that doesn't list `null`: *"While the modified `type` now allows
  `null`, the `enum` does not."*
- With no `type`, *"`nullable: true` has no effect"*.
- `x-nullable` isn't part of any OpenAPI version.

By that reading, none of the cases in the table above accepted `null` in 3.0,
and Scalar's output keeps exactly that. But that isn't what their authors
meant: they wrote `nullable: true`, usually with prose like "or null when…",
and generators read these documents that way. 3.0 had no clean way to say
"this `$ref`, or null"; 3.1 does. So this upgrader resolves each case toward
what the author wrote, and says so in a note at every place it does.

If your documents follow 3.0.3 to the letter and you rely on these schemas
rejecting `null`, this upgrader is the wrong choice; Scalar's keeps the
letter. To keep only the marker-with-a-`type` case strict, make `isMarker` /
`IsMarker` reject a `type` key (see below).

## Requirements

| to | needs |
|---|---|
| use the Java file or CLI | Java 21+ (Maven 3.9 to build the CLI) |
| use the C# file | .NET 8+ |
| build the C# CLI | the .NET 10 SDK |
| run the tests | all of the above, plus Node 22 |

`scripts/docker.sh` runs every `make` target in containers instead (Maven/JDK
21, the .NET 10 SDK and Node 22), so Docker is enough. See
[Development](#development).

## Usage

Each implementation is **one file with no dependencies**, written to be copied
into a project. Each [release](https://github.com/jvandevelde/openapi/releases)
tagged `upgrade-3-1-v<version>` has both files and both CLIs, with checksums
([docs/releasing.md](docs/releasing.md)):

| | file | works on |
|---|---|---|
| Java 21+ | [`java/src/main/java/openapi/upgrade/OpenApi31Upgrader.java`](java/src/main/java/openapi/upgrade/OpenApi31Upgrader.java) | `Map<String, Object>` / `List<Object>` trees, the shape Jackson's `readValue(…, Map.class)` and SnakeYAML both produce. It doesn't depend on Jackson, so it works the same under Jackson 2 or 3. |
| .NET 8+ | [`csharp/OpenApiUpgrade/OpenApi31Upgrader.cs`](csharp/OpenApiUpgrade/OpenApi31Upgrader.cs) | `System.Text.Json.Nodes`, in the box |

```java
Map<String, Object> doc = mapper.readValue(json, new TypeReference<LinkedHashMap<String, Object>>() {});
List<OpenApi31Upgrader.Note> notes = new ArrayList<>();
Map<String, Object> upgraded = OpenApi31Upgrader.upgrade(doc, notes);
```

`Note` is a record: `note.path()`, `note.kind()`, `note.message()`. The Java
file uses records, pattern matching for `switch` and `instanceof`, and
sequenced collections, so it needs Java 21, the LTS before 25. The upgraded
document is built from mutable `LinkedHashMap`s and `ArrayList`s, so you can
keep editing it.

```csharp
var notes = new List<UpgradeNote>();
JsonNode upgraded = OpenApi31Upgrader.Upgrade(JsonNode.Parse(json), notes);
```

The input is never modified. A document that isn't `3.0.x` comes back as the
same instance, unchanged, as it does with Scalar. Rename the package or
namespace freely; nothing depends on it.

`notes` is optional. To count how often each rule fires, pass a map as a third
argument (`upgrade(doc, notes, rules)` / `Upgrade(doc, notes, rules)`); the ids
are in `Rule.ALL` / `UpgradeRule.All`.

Every rewrite writes a note: a JSON Pointer to the schema, a kind and a
message, so the notes are a full record of what the upgrade changed. A
rewrite's kind is its rule id (`nullable-allof`, `nullable-enum`, `example`
and so on; `Rule.ALL` / `UpgradeRule.All` list them). Three kinds aren't
rewrites:

| kind | meaning |
|---|---|
| `nullable-disputed` | two places disagree on `nullable` (an `allOf` wrapper and a member, or `nullable` and `x-nullable`); the wrapper, or `nullable`, won |
| `nullable-ignored` | a `nullable: true` had nothing to attach to: no `type`, `$ref` or `allOf` beside it, or it sat in one member of an `allOf` with several. It has no effect in 3.0.3 or 3.1, so it was removed. Say where `null` belongs by hand. |
| `nullable-lost` | the check found a schema the 3.0 document marks nullable that rejects `null` after the upgrade. Not seen in our corpus; report it as a bug. |

`nullable-ignored` and `nullable-lost` are the problems a check fails on
(`Note.PROBLEMS` / `UpgradeNote.Problems`).

### The nullable check

Every upgrade ends with `checkNullable` / `CheckNullable`. For each schema the
3.0 document marks nullable (`nullable: true`, `x-nullable: true`, or a
nullable `allOf` the rule rewrites), it evaluates whether the upgraded schema
accepts `null`: by `type`, `enum`, `const`, `$ref`, `allOf`, `anyOf`, `oneOf`
and `not`, following `$ref`s within the document. Each one that doesn't is a
`nullable-lost` note. "Marks nullable" is the author's intent, as above, not
3.0.3's letter. The check is public, so it can check any upgrader's output:

```java
List<Note> lost = OpenApi31Upgrader.checkNullable(original30, upgraded31);
```

```csharp
IReadOnlyList<UpgradeNote> lost = OpenApi31Upgrader.CheckNullable(original30, upgraded31);
```

On Scalar's output for this repository's corpus, it finds 30 schemas, in 3 of
the 51 documents, that the author marked nullable and that reject `null` in
3.1; on ours, none. Scalar's output keeps 3.0.3's letter there.

### CLI

Both CLIs take JSON or YAML. They write JSON, or YAML when `-o` ends in
`.yaml`/`.yml` or with `--format yaml` (needed for stdout). The YAML keeps the
input's key order, so an upgrade reviews as a small diff; comments are not
kept. They print the notes and a `rules fired:` summary to stderr.
`--report report.json` writes both:

```json
{
  "rules": { "nullable-allof": 21, "x-nullable": 0, "nullable-type": 2, "nullable-enum": 1, "nullable-ref": 0,
             "nullable-allof-wrapper": 22, "nullable-union-arm": 0, "exclusive-bound": 0, "example": 1,
             "format-binary": 0, "format-base64": 0, "x-webhooks": 0 },
  "notes": [ { "path": "/components/schemas/Account/properties/obj1B", "kind": "nullable-allof", "message": "..." } ]
}
```

Every rule is listed, including those that never fired. Run it over every
document your generator produces: a rule that stays at zero is one your house
format doesn't need. Each `nullable-allof` rewrite is finished by Scalar's 1A
rule, so it also counts under `nullable-allof-wrapper`.

From the repo root, `make run` builds the CLI first if its sources have changed.
`ARGS` paths are relative to `tools/upgrade-3-1/`:

```bash
make run TOOL=upgrade-3-1 ARGS="-o $PWD/out.json --report $PWD/report.json $PWD/api.yaml"
make run TOOL=upgrade-3-1 IMPL=csharp ARGS="-o $PWD/out.json $PWD/api.yaml"
make run TOOL=upgrade-3-1 ARGS="--check -o $PWD/api.3.1.yaml $PWD/api.yaml"
make run TOOL=upgrade-3-1 ARGS="--version"
```

| option | does |
|---|---|
| `-o <file>` | write there instead of stdout; YAML when the name ends in `.yaml`/`.yml` |
| `--format json\|yaml` | the output format, whatever the file name |
| `--report <file>` | rule counts and every note, as JSON |
| `--check` | exit 1 when the upgrade leaves a problem: a `nullable-ignored` or `nullable-lost` note. The output is still written |
| `--verify <upgraded>` | upgrade nothing; check a document another tool upgraded from the input, and exit 1 when a nullable schema rejects `null` |
| `-q`, `--quiet` | no notes or summary on stderr |
| `--version` | the version |

Run the upgraded document through a 3.1 linter as well, for problems the
input already had. Redocly's structural rules, which the tests use, are
`npx @redocly/cli lint --extends spec api.3.1.json`. The linter can't see the
3.0 input, so it can't tell that a field marked nullable now rejects `null`;
that's what `--check` is for.

Or call a built CLI directly, from `tools/upgrade-3-1/`. Give it `-` as the input
to read from stdin:

```bash
java -jar java/target/openapi-upgrade.jar -o out.json --report report.json api.yaml
```

```bash
dotnet csharp/publish/openapi-upgrade.dll -o out.json --report report.json api.yaml
```

The CLIs carry the I/O dependencies: Jackson for Java, YamlDotNet for C#. The
C# YAML reader resolves plain scalars by the YAML 1.2 core schema. It doesn't
apply merge keys (`<<`), and an anchor that contains itself is an error,
because it has no JSON form.

## Rules

### Nullable enums

`nullable: true` beside a `type` becomes `type: [X, 'null']`, as in Scalar.
When the schema has an `enum` without `null`, `null` is added to it, since an
`enum` rejects every value it doesn't list (`nullable-enum`). An `enum` with
`nullable: true` and no `type` gets `null` added and loses the `nullable`: the
list is the whole constraint.

### `x-nullable`

Swagger 2 converters and some generators write `x-nullable: true`. Before
anything else, it's read as `nullable: true` in its place, when the schema has
no `nullable`, and removed (`x-nullable`). `x-nullable: false` is removed. With
both keywords present, `nullable` wins, and a `nullable-disputed` note says so
when they disagree.

### What the nullable `allOf` rule matches

Every 3.0 spelling of a nullable `allOf` becomes `anyOf: [X, {type: 'null'}]`:

| 3.0 | where the `nullable` is | Scalar alone |
|---|---|---|
| `allOf: [X, {nullable: true, description}]` | in a member (1B) | leaves `nullable` in the member, where 3.1 ignores it |
| `{nullable: true, allOf: [X]}` | on the wrapper (1A) | already `anyOf` |
| `{type: object, nullable: true, allOf: [X]}` | on a typed wrapper (Redocly) | `type: [object, 'null']` beside the `allOf`; null still fails X |
| `{nullable: true, allOf: [X, {description}]}` | on the wrapper, prose in a member | `anyOf` with the prose member buried in the non-null branch |

The members split into two kinds:
- **Structural members**, usually the `$ref`, though any schema counts.
- **Markers:** nothing but `nullable`, at most a plain `type`, annotations
  (`title`, `description`, `deprecated`, `default`, `example`, `examples`,
  `externalDocs`, `readOnly`, `writeOnly`) and `x-` extensions.

Markers fold into the wrapper. Their `type` is dropped, since the structural
member already says what the value is. The wrapper may hold only `allOf`,
`nullable`, a plain `type`, annotations and extensions. Anything else on it,
such as its own `properties`, means it's more than a wrapper, and it's left to
Scalar's rules.

A **wrapper `type`** is dropped when the one structural member is a `$ref`, so
the non-null branch is the referenced type itself and generators reuse it.
Otherwise it moves into the non-null branch, `anyOf: [{type, allOf: [...]},
{type: 'null'}]`, where it still constrains the members.

| case | result |
|---|---|
| `nullable: false` in the member | annotations hoisted, `allOf: [X]` kept, not nullable |
| annotation on both wrapper and member | the wrapper's wins: prose on the position is about this use |
| `nullable` on both, disagreeing | the wrapper's wins, with a `nullable-disputed` note |
| several structural members, `nullable` on the wrapper | `anyOf: [{allOf: [...]}, {type: 'null'}]`, with markers folded into the wrapper |
| several structural members, `nullable` only in a member | left alone: this is composition, and nothing says which member the marker qualifies. The marker's `nullable`, which has no effect, is removed with a `nullable-ignored` note |
| inside `example`, `default`, `enum`, `const` | left alone, by the same data-value guard Scalar uses |

**A marker with a `type` counts as the idiom.** That's the Redocly style,
`{type: object, nullable: true}`. A strict reader treats it as composition,
because the `$ref` member still rejects `null`, so the property isn't nullable.
The explorer this tool came from reads it that way. But the author wrote
`nullable: true`, and the upgrader's job is to carry intent into a syntax that
can finally express it. To exclude it, make `isMarker` / `IsMarker` reject a
`type` key.

The rule applies wherever a schema appears: properties, list `items`,
dictionary `additionalProperties`, components, parameter schemas and response
bodies.

## Compatibility with Scalar

Every rule but the ones above is a port of Scalar's upgrader
(`upgradeFromThreeToThreeOne`, `@scalar/openapi-upgrader` 0.4.6):
- `type: [X, 'null']` for typed `nullable`.
- `nullable` beside a bare `$ref`, and the nullable-only union arm.
- Boolean `exclusiveMinimum`/`exclusiveMaximum`.
- `example` → `examples`.
- `binary`/`byte`/`base64` formats.
- `x-webhooks`.
- The data-value and named-map guards.

The output differs from Scalar's in exactly these ways, where Scalar keeps
3.0.3's letter and this upgrader the author's intent
([Intent, and the letter of 3.0.3](#intent-and-the-letter-of-303)). Each is
named in the test that compares the two ([`test/verify.mjs`](test/verify.mjs),
`DIFFERENCES`), so any other difference fails it:

| rule id | Scalar | this upgrader |
|---|---|---|
| `nullable-allof` | leaves the nullable `allOf` spellings it doesn't recognize | rewrites every one to `anyOf: [X, {type: 'null'}]` |
| `nullable-enum` | keeps the `enum` as it was | adds `null` to it |
| `x-nullable` | ignores it | reads it as `nullable` |
| `nullable-ignored` | leaves a `nullable: true` that has nothing to attach to | removes it, with a note; it has no effect in 3.0.3 or 3.1 |
| `example` | skips `example` beside a nullable `$ref` or `allOf` (its rule returns early) | converts it like everywhere else |

One Scalar quirk is kept: a `nullable` beside a `type` that is already an
array nests, `[[a, b], 'null']`. That can't arise from a valid 3.0 document.

## Development

```bash
make test TOOL=upgrade-3-1                 # from the repo root, with the toolchains installed
tools/upgrade-3-1/scripts/docker.sh test   # the same, with only Docker
```

Both run [`scripts/steps.sh`](scripts/steps.sh). The Docker route runs each
toolchain in its own container (Maven/JDK 21, the .NET 10 SDK and Node 22) and
caches dependencies under `.cache/`. `SKIP_CODEGEN=1` skips the
openapi-generator step. `make build` builds both CLIs without testing them, and
`make dist` builds the release files ([docs/releasing.md](docs/releasing.md)).
The test checks these things:

1. **The C# and Java builds.** The C# library builds for `net8.0` and
   `net10.0`, and the Java one with `--release 21`. Both treat warnings as
   errors.
2. **The corpus.** It is this tool's fixture plus every OpenAPI 3.0 document
   in the repository's shared [`fixtures/`](../../fixtures/), 51 documents in
   all. js-yaml converts each document to JSON once, so every implementation
   reads the same bytes.
3. **Java = C#.** Output, notes and rule counts must match exactly once parsed,
   key order included, and the YAML output must be the same bytes. Each
   rule's count must equal its notes.
4. **YAML output** must read back (js-yaml) as exactly the JSON output.
5. **Scalar, plus the named differences.** The test applies `DIFFERENCES`
   ([Compatibility with Scalar](#compatibility-with-scalar)) to Scalar's input
   or output. After that, every place our output differs must be at a path
   where we reported a `nullable-allof` rewrite, and every reported rewrite
   must actually differ. Anywhere else, the port has to say exactly what
   Scalar says. That came to 30 rewrites across the corpus.
   **Gap:** three rules never fire anywhere in the corpus: `nullable-ref`,
   `format-binary` and `x-webhooks`. Their ports were written from Scalar's
   source, but the parity check has not exercised them.
6. **Valid 3.1.** `@scalar/openapi-parser` must accept our output wherever it
   accepts Scalar's. Redocly's `spec` ruleset (`@redocly/openapi-core`, its
   structural rules only) must find no problem in our output. One fixture, a `$ref` to itself, is skipped because Redocly can't read the
   3.0 input either.
7. **The nullable check.** No `nullable-lost` note on any corpus document.
   `--check` exits 1 on the fixture (its `objTwoStructural` gets a
   `nullable-ignored` note) and 0 on a clean document. `--verify` on Scalar's output must
   flag exactly the `Account` properties the strict validator finds Scalar's
   output rejecting `null` at, and both CLIs must agree on every document.
8. **[`test/expect.json`](test/expect.json)** gives the fixture's exact
   output per property, the expected notes, and what a strict 2020-12 validator
   (Ajv) must accept: `null`, a valid instance, and an invalid one.
9. **YAML input.** Both CLIs reading the fixture as YAML must produce what they
   produce from JSON.
10. **Codegen.** openapi-generator 7.27.0 (java okhttp-gson, csharp
   generichost) runs on our output and on Scalar's. Each property must be
   nullable exactly when the fixture says, and typed with the referenced
   component, not a synthesized model.
11. **Payloads, through three validators.** Known JSON payloads must be
    accepted or rejected as expected by each of the most-used 2020-12
    validators for JavaScript, Java and .NET. See below.

The fixture,
[`test/fixtures/nullable-refs.3.0.yaml`](test/fixtures/nullable-refs.3.0.yaml), covers
each kind of thing a property can reference: an object, an enum, a list
component and a dictionary component. Each comes plain, as 1B, as 1B with a
typed member, as 1A, and as 1A with a typed wrapper. There are also inline
nullable lists and dictionaries, lists and dictionaries of nullable
references, an untyped wrapper with its prose in a member, and a typed wrapper
over inline members. Last come the other cases where Scalar keeps 3.0.3's letter: a nullable inline enum,
typed and untyped, `x-nullable` on a wrapper and on a string, and an `example`
beside a nullable `$ref`.

Results from the last run:

| property | `null` should be | ours, Ajv: null valid junk | Scalar, Ajv | ours: java | ours: csharp | Scalar: java | Scalar: csharp |
|---|---|---|---|---|---|---|---|
| `objPlain` | reject | R A R | R A R | `@Nonnull Address` | `Address` | `@Nonnull Address` | `Address` |
| `obj1B` | accept | A A R | won't compile | `@Nullable Address` | `Address?` | `@Nonnull Address` ✗ | `Address` ✗ |
| `obj1BTyped` | accept | A A R | R A R ✗ | `@Nullable Address` | `Address?` | `@Nonnull AccountObj1BTyped` ✗ | `AccountObj1BTyped` ✗ |
| `obj1BNotNullable` | reject | R A R | won't compile | `@Nonnull Address` | `Address` | `@Nonnull Address` | `Address` |
| `obj1BWrapperDescription` | accept | A A R | won't compile | `@Nullable Address` | `Address?` | `@Nonnull Address` ✗ | `Address` ✗ |
| `obj1BReadOnly` | accept | A A R | won't compile | `@Nullable Address` | `Address?` | `@Nonnull Address` ✗ | `Address` ✗ |
| `obj1A` | accept | A A R | A A R | `@Nullable Address` | `Address?` | `@Nullable Address` | `Address?` |
| `objTwoStructural` | reject | R A R (marker's `nullable` removed) | won't compile | `@Nonnull AccountObjTwoStructural` | `AccountObjTwoStructural` | same | same |
| `objViaAlias` | accept | A A R | won't compile | `@Nullable MaybeAddress` | `MaybeAddress?` | `@Nonnull MaybeAddress` ✗ | `MaybeAddress` ✗ |
| `objTypedWrapper` | accept | A A R | R A R ✗ | `@Nullable Address` | `Address?` | `@Nonnull Address` ✗ | `Address` ✗ |
| `obj1AMemberProse` | accept | A A R | A A R | `@Nullable Address` | `Address?` | `@Nullable Address` | `Address?` |
| `objTypedWrapperInline` | accept | A A R | R A R ✗ | `@Nullable AccountObjTypedWrapperInline` | `AccountObjTypedWrapperInline?` | `@Nonnull AccountObjTypedWrapperInline` ✗ | `AccountObjTypedWrapperInline` ✗ |
| `enumPlain` | reject | R A R | R A R | `@Nonnull Status` | `Status` | `@Nonnull Status` | `Status` |
| `enum1B` | accept | A A R | won't compile | `@Nullable Status` | `Status?` | `@Nonnull Status` ✗ | `Status` ✗ |
| `enum1BTyped` | accept | A A R | R A R ✗ | `@Nullable Status` | `Status?` | `@Nonnull Status` ✗ | `Status` ✗ |
| `enum1A` | accept | A A R | A A R | `@Nullable Status` | `Status?` | `@Nullable Status` | `Status?` |
| `enumTypedWrapper` | accept | A A R | R A R ✗ | `@Nullable Status` | `Status?` | `@Nonnull Status` ✗ | `Status` ✗ |
| `listPlain` | reject | R A R | R A R | `@Nonnull List<Address>` | `List<Address>` | same | same |
| `list1B` | accept | A A R | won't compile | `@Nullable List<Address>` | `List<Address>?` | `@Nonnull List<Address>` ✗ | `List<Address>` ✗ |
| `list1BTyped` | accept | A A R | R A R ✗ | `@Nullable List<Address>` | `List<Address>?` | `@Nonnull List` ✗ | `List` ✗ |
| `listInline` | accept | A A R | A A R | `@Nullable List<Address>` | `List<Address>?` | same | same |
| `listOfNullable` | reject; `[null]` accept | R A R, `[null]` A | won't compile | `@Nonnull List<Address>` | `List<Address>` | same | same |
| `listTypedWrapper` | accept | A A R | R A R ✗ | `@Nullable List<Address>` | `List<Address>?` | `@Nullable List<Object>` ✗ | `List<Object>?` ✗ |
| `mapPlain` | reject | R A R | R A R | `@Nonnull Map<String, Address>` | `Dictionary<string, Address>` | same | same |
| `map1B` | accept | A A R | won't compile | `@Nullable Map<String, Address>` | `Dictionary<string, Address>?` | `@Nonnull Map<String, Address>` ✗ | `Dictionary<string, Address>` ✗ |
| `mapInline` | accept | A A R | A A R | `@Nullable Map<String, Address>` | `Dictionary<string, Address>?` | same | same |
| `mapOfNullable` | reject; `{home: null}` accept | R A R, `{home: null}` A | won't compile | `@Nonnull Map<String, Address>` | `Dictionary<string, Address>` | same | same |
| `mapTypedWrapper` | accept | A A R | R A R ✗ | `@Nullable Map<String, Address>` | `Dictionary<string, Address>?` | `@Nonnull Map<String, Address>` ✗ | `Dictionary<string, Address>` ✗ |
| `enumInlineNullable` | accept | A A R | R A R ✗ | `@Nullable EnumInlineNullableEnum` | `EnumInlineNullableEnum?` | `@Nullable EnumInlineNullableEnum` | `EnumInlineNullableEnum?` |
| `enumUntypedNullable` | accept | A A R | won't compile | `@Nullable EnumUntypedNullableEnum` | `EnumUntypedNullableEnum?` | `@Nonnull EnumUntypedNullableEnum` ✗ | `EnumUntypedNullableEnum` ✗ |
| `objXNullable` | accept | A A R | R A R ✗ | `@Nullable Address` | `Address?` | `@Nullable Address` | `Address?` |
| `textXNullable` | accept | A A R | R A R ✗ | `@Nullable String` | `string?` | `@Nullable String` | `string?` |
| `obj1AExample` | accept | A A R | A A R | `@Nullable Address` | `Address?` | `@Nullable Address` | `Address?` |

"Won't compile" means Ajv refuses the schema: `"nullable" cannot be used
without "type"`. `make test` regenerates both tables in `out/strict.md` and
`out/codegen/report.md`.

**Generators read some intent that validators don't.** openapi-generator
treats `x-nullable` as nullable and marks an enum nullable from its `type`
array, so Scalar's output for `objXNullable`, `textXNullable` and
`enumInlineNullable` still generates nullable types. A validator, a mock
server or a gateway reading the same document rejects `null` there.

**Nullable items and values aren't visible in the generated code.**
`listOfNullable` and `mapOfNullable` upgrade correctly, and the validator
accepts `[null]` and `{home: null}`. But neither generator writes
`List<@Nullable Address>` or `List<Address?>`; both emit the same type as for a
plain list. That is a limit of the generators, not of the upgrade.

### Payloads through three validators

[`test/payloads/`](test/payloads/) holds a file per fixture: 27 of the shared
fixtures (those with `nullable`, `allOf`, `anyOf` or `oneOf`). The tool's own
fixture takes its payloads from `expect.json`. Each file lists schemas by
JSON Pointer, with payloads to accept and to reject:

```yaml
- schema: /components/schemas/Node/properties/billing
  why: "1B: nullable in the allOf member beside the $ref"
  accept: [null, { line1: Main St 1 }]
  reject: [{ city: Ghent }, Main St 1]
```

[`test/payloads.mjs`](test/payloads.mjs) takes the schema at each pointer from
the upgraded document. It copies the document's `components/schemas` into
`$defs` and rewrites the `$ref`s to point there, so every validator gets the
same self-contained draft 2020-12 schema. Every payload then goes through:

| validator | language | version |
|---|---|---|
| [Ajv](https://ajv.js.org) | JavaScript | 8.20.0 |
| [networknt json-schema-validator](https://github.com/networknt/json-schema-validator) | Java | 3.0.9 ([`test/validators/java`](test/validators/java)) |
| [JsonSchema.Net](https://docs.json-everything.net/schema/basics/) | .NET | 9.7.0 ([`test/validators/dotnet`](test/validators/dotnet)) |

All three treat `format` as an annotation, the 2020-12 default. On our
upgrade, every validator must give every payload the expected answer. A
disagreement fails the test, unless the payload's entry lists it under
`known:` with the validator, its result and a reason. A `known` entry that no
longer happens fails too. There are none today: across 460 payloads in 107
schemas, the three validators agree.

The same payloads also go through Scalar's upgrade, as a report and not a
check: 28 get the other answer, and 45 more hit a schema a validator won't
load (Ajv refuses a `nullable` with no `type`). Expectations follow the
author's intent, so these are the cases where Scalar keeps 3.0.3's letter
([Intent, and the letter of 3.0.3](#intent-and-the-letter-of-303)).
`out/payloads/report.md` lists them payload by payload.

`make test` runs this step last but one, before codegen; `SKIP_PAYLOADS=1`
skips it. `make payloads` runs it on its own, upgrading the corpus with the
Java CLI first, and CI runs it as a separate `payloads` job.

## Layout

```
java/       OpenApi31Upgrader.java (the copyable unit), Cli.java, pom.xml
csharp/     OpenApiUpgrade/ (the copyable unit, as a library), OpenApiUpgrade.Cli/
test/       fixtures/ (the 3.0 fixture), expect.json, verify.mjs (corpus, parity,
            Redocly and strict validation, --verify), codegen.mjs,
            payloads/ and payloads.mjs (known payloads), validators/ (the
            networknt and JsonSchema.Net runners)
scripts/    steps.sh (build, verify, payloads, codegen, dist), docker.sh (the same in containers)
docs/       releasing.md
feature-backlog/  proposals; PLAN.md lists them
decision-records/ decisions, one per file
Makefile    install, build, test, run, dist, payloads
```
