# openapi-upgrade

Upgrades OpenAPI 3.0 documents to 3.1, in C# and in Java.

It is a rule-for-rule port of Scalar's 3.0 → 3.1 upgrader
(`upgradeFromThreeToThreeOne`, `@scalar/openapi-upgrader` 0.4.6) plus one rule
Scalar lacks: **every nullable `allOf` comes out as
`anyOf: [X, {type: 'null'}]`**, whether the `nullable` sits on the wrapper or in
a member. The common case is the two-item `allOf`, the way most hand-written
3.0 documents make a referenced schema nullable:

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

Scalar leaves the member's `nullable` in place. 3.1 has no `nullable` keyword,
so the field silently stops being nullable: a strict validator rejects `null`,
openapi-generator emits `@Nonnull Address` in Java and `Address` in C#, and Ajv
refuses to compile the schema at all. A `type` on the wrapper
(`{type: object, nullable: true, allOf: [$ref]}`) fails the same way: Scalar
writes `type: [object, 'null']` beside the `allOf`, and the `$ref` still
rejects `null`. The tables under [Development](#development) show this.

The `anyOf` form keeps one definition per referenced type. Java and C# reuse
`Address` or `Status` and mark the property `@Nullable` or `?`; they don't
generate a nested enum or a wrapper model.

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

Each note is a JSON Pointer plus one of three kinds:

| kind | meaning |
|---|---|
| `nullable-allof` | a nullable `allOf` was rewritten |
| `nullable-disputed` | the wrapper and a member disagree on `nullable`; the wrapper won |
| `nullable-ignored` | a `nullable: true` had nothing to attach to and was left in place, where 3.1 ignores it. Worth fixing by hand. |

### CLI

Both CLIs take JSON or YAML and write JSON. They print the notes and a
`rules fired:` summary to stderr. `--report report.json` writes both:

```json
{
  "rules": { "nullable-allof": 21, "nullable-type": 2, "nullable-ref": 0, "nullable-allof-wrapper": 22,
             "nullable-union-arm": 0, "exclusive-bound": 0, "example": 1, "format-binary": 0,
             "format-base64": 0, "x-webhooks": 0 },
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
make run TOOL=upgrade-3-1 ARGS="--version"
```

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
| several structural members, `nullable` only in a member | left alone. This is composition, and nothing says which member the marker qualifies. The marker gets a `nullable-ignored` note |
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

### Scalar's behaviour, kept

Everything else is Scalar's, quirks included, and the parity check holds the
port to that:
- `type: [X, 'null']` for typed `nullable`.
- `nullable` beside a bare `$ref`, and the nullable-only union arm.
- Boolean `exclusiveMinimum`/`exclusiveMaximum`.
- `example` → `examples`.
- `binary`/`byte`/`base64` formats.
- `x-webhooks`.
- The data-value and named-map guards.

Two quirks are worth knowing:
- The nullable-`$ref`/`allOf` rule returns early, so an `example` on the same
  schema stays `example` rather than becoming `examples`. 3.1 still accepts
  `example`.
- A `nullable` beside a `type` that is already an array nests:
  `[[a, b], 'null']`. That can't arise from a valid 3.0 document.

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
   key order included. The `nullable-allof` count must equal its notes.
4. **Port = Scalar.** Every place our output differs from Scalar's must be at
   a path where we reported a `nullable-allof` rewrite. Every reported rewrite
   must actually differ from Scalar. Anywhere else, the port has to say exactly
   what Scalar says. That came to 30 rewrites across the corpus.
   **Gap:** three rules never fire anywhere in the corpus: `nullable-ref`,
   `format-binary` and `x-webhooks`. Their ports were written from Scalar's
   source, but the parity check has not exercised them.
5. **Valid 3.1.** `@scalar/openapi-parser` must accept our output wherever it
   accepts Scalar's.
6. **[`test/expect.json`](test/expect.json)** gives the fixture's exact
   output per property, the expected notes, and what a strict 2020-12 validator
   (Ajv) must accept: `null`, a valid instance, and an invalid one.
7. **YAML input.** Both CLIs reading the fixture as YAML must produce what they
   produce from JSON.
8. **Codegen.** openapi-generator 7.27.0 (java okhttp-gson, csharp
   generichost) runs on our output and on Scalar's. Each property must be
   nullable exactly when the fixture says, and typed with the referenced
   component, not a synthesized model.

The fixture,
[`test/fixtures/nullable-refs.3.0.yaml`](test/fixtures/nullable-refs.3.0.yaml), covers
each kind of thing a property can reference: an object, an enum, a list
component and a dictionary component. Each comes plain, as 1B, as 1B with a
typed member, as 1A, and as 1A with a typed wrapper. There are also inline
nullable lists and dictionaries, lists and dictionaries of nullable
references, an untyped wrapper with its prose in a member, and a typed wrapper
over inline members.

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
| `objTwoStructural` | reject | won't compile (left alone) | won't compile | `@Nonnull AccountObjTwoStructural` | `AccountObjTwoStructural` | same | same |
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

"Won't compile" means Ajv refuses the schema: `"nullable" cannot be used
without "type"`. `make test` regenerates both tables in `out/strict.md` and
`out/codegen/report.md`.

**Nullable items and values aren't visible in the generated code.**
`listOfNullable` and `mapOfNullable` upgrade correctly, and the validator
accepts `[null]` and `{home: null}`. But neither generator writes
`List<@Nullable Address>` or `List<Address?>`; both emit the same type as for a
plain list. That is a limit of the generators, not of the upgrade.

## Layout

```
java/       OpenApi31Upgrader.java (the copyable unit), Cli.java, pom.xml
csharp/     OpenApiUpgrade/ (the copyable unit, as a library), OpenApiUpgrade.Cli/
test/       fixtures/ (the 3.0 fixture), expect.json, verify.mjs (corpus, parity,
            strict validation), codegen.mjs
scripts/    steps.sh (build, verify, codegen, dist), docker.sh (the same in containers)
docs/       releasing.md
Makefile    install, build, test, run, dist
```
