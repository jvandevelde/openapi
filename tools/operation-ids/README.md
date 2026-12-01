# openapi-operation-ids

Fills in **missing** `operationId`s in an OpenAPI **3.0, 3.1 or 3.2** document (JSON or YAML).

- **Short**: names are built from the route, like `listUsers` or `getUser`, and only get longer when two operations would otherwise share a name.
- **Deterministic**: the same input always gives the same ids, whatever order the keys are in.
- **Idempotent**: running it on its own output changes nothing.
- **Non-destructive**: existing `operationId`s are never changed. YAML comments and key order are kept.

## Requirements

Node.js 20 or later. The only dependencies are [`yaml`](https://www.npmjs.com/package/yaml) and [`pluralize`](https://www.npmjs.com/package/pluralize); the release file has them bundled.

## Releases

Each [release](https://github.com/jvandevelde/openapi/releases) (tagged `operation-ids-v<version>`) has the CLI as one file with every dependency bundled, `operation-ids.mjs`, the same file as an npm package for `npx`, and `SHA256SUMS`. Nothing else is needed but Node 20+, and no clone. Pick a version and run it with npx, straight from the release:

```sh
npx --yes https://github.com/jvandevelde/openapi/releases/download/operation-ids-v0.1.0/openapi-operation-ids-0.1.0.tgz openapi.yaml --dry-run
```

Or download it once, check it and run it with `node`:

```sh
url=https://github.com/jvandevelde/openapi/releases/download/operation-ids-v0.1.0
curl -fsSLO "$url/operation-ids.mjs" -O "$url/SHA256SUMS"
sha256sum -c --ignore-missing SHA256SUMS
node operation-ids.mjs openapi.yaml --dry-run
node operation-ids.mjs openapi.yaml --write
```

In PowerShell (the release notes give the expected SHA-256):

```powershell
$url = "https://github.com/jvandevelde/openapi/releases/download/operation-ids-v0.1.0"
Invoke-WebRequest "$url/operation-ids.mjs" -OutFile operation-ids.mjs
(Get-FileHash operation-ids.mjs -Algorithm SHA256).Hash
node operation-ids.mjs openapi.yaml --dry-run
```

`node operation-ids.mjs` and `npx --yes <URL of the .tgz>` take every option in [Usage](#usage). In CI, `--check` fails the build when an operation has no `operationId`. How releases are made: [docs/releasing.md](docs/releasing.md).

## Running from a clone with npx

Pick whichever matches where you are:

```sh
# 1. From the repo root. No install needed; npx installs the tool's dependencies itself.
npx ./tools/operation-ids openapi.yaml --dry-run

# 2. From any other directory or project, pointing at a clone of this repo:
npx /path/to/openapi/tools/operation-ids ./openapi.yaml --write

# 3. Inside this directory, after `npm install` (or `make install`), by name:
npx openapi-operation-ids openapi.yaml --dry-run
```

Any of the options below work with every form, for example
`npx openapi-operation-ids openapi.yaml --case snake -o out.yaml`.

> `npx github:<owner>/<repo>` can't run a tool from a subdirectory, so it won't work here.
> To run the tool without a clone, use a [release](#releases): `npx --yes <URL of the release's .tgz>`.

## Usage

```sh
# examples run from the repo root; `npx openapi-operation-ids` or
# `node tools/operation-ids/bin/cli.js` work the same way
npx ./tools/operation-ids openapi.yaml            # print the result to stdout
npx ./tools/operation-ids openapi.yaml --write    # update the file in place
npx ./tools/operation-ids openapi.json -o out.json
npx ./tools/operation-ids openapi.yaml --dry-run  # list what would be added
npx ./tools/operation-ids openapi.yaml --check    # exit 1 if any are missing (CI)
cat openapi.yaml | npx ./tools/operation-ids -    # read stdin
```

| Option | Description |
|---|---|
| `-o, --output <file>` | Write the result to a file |
| `-w, --write` | Overwrite the input file |
| `--case <style>` | `camel` (default), `pascal`, `snake` or `kebab` |
| `--format <fmt>` | Force `json` or `yaml` (default: detected from the file extension, then the content) |
| `--dry-run` | Print `METHOD path -> id` for each id that would be added, and change nothing |
| `--check` | Exit with code 1 if any operation has no `operationId` |
| `-q, --quiet` | Don't print warnings or the summary |
| `-v, --version` | Print the version |

### As a library

```js
import { fillOperationIds, fillOperationIdsInText, planOperationIds } from 'openapi-operation-ids';

const { spec, added, warnings } = fillOperationIds(parsedSpec, { case: 'camel' }); // input is not changed
const { text } = fillOperationIdsInText(yamlOrJsonString);                     // keeps formatting
const { added } = planOperationIds(parsedSpec);                                 // plan only
```

## Naming rules

### Base name (shortest)

The name is `verb + resource`. The **resource** is the last fixed (non-parameter) path segment, split into words on `-`, `_`, `.` and camelCase.

| Method | Path ends in `{param}` | Path ends in a fixed segment |
|---|---|---|
| GET | `get` + singular | `list` + resource if the word is plural, otherwise `get` + resource |
| POST | `create` + singular | `create` + singular |
| PUT | `replace` + singular | `replace` + resource |
| PATCH | `update` + singular | `update` + resource |
| DELETE | `delete` + singular | `delete` + resource |
| HEAD, OPTIONS, TRACE, QUERY, custom methods | method name, e.g. `head`, `query`, `link` | same |

| Route | Id |
|---|---|
| `GET /users` | `listUsers` |
| `POST /users` | `createUser` |
| `GET /users/{userId}` | `getUser` |
| `PUT /users/{userId}` | `replaceUser` |
| `PATCH /users/{userId}` | `updateUser` |
| `DELETE /users/{userId}` | `deleteUser` |
| `GET /users/me` | `getMe` |
| `GET /health` | `getHealth` |
| `POST /users/{userId}/activate` | `createActivate` |
| `GET /` | `getRoot` |
| `GET /{id}` | `getById` |

Paths are named mechanically. The tool does not guess that a segment such as `activate` is a verb. If you want a different name, set the `operationId` yourself and the tool will leave it alone.

### Widening (only when names collide)

When two or more operations get the same name, or a name matches an existing `operationId`, **every** operation in that clash moves up one level. This repeats until all names are unique.

1. **Parent segments**: add the fixed segments above the resource, one at a time, nearest first. A parent followed by a `{param}` is made singular.
   `GET /orgs/{o}/members/{u}` → `getOrgMember`, `GET /teams/{t}/members/{u}` → `getTeamMember`
2. **Path parameters**: add `By<Param>And<Param>…`.
   `GET /reports/{year}` → `getReportByYear`, `GET /reports/{year}/{month}` → `getReportByYearAndMonth`
3. **Required query parameters**: add `With<Param>And<Param>…`, sorted by name.
4. **Hash fallback**: add `_` and 4 hex characters of a SHA-1 of the operation's location, such as `listUsers_3f2a`. This is only needed for routes that are otherwise identical, such as `/users` and `/users/`.

If one operation in a clash has nothing left to add at a level, its name stays the same. For example, `GET /users` and `GET /orgs/{orgId}/users` both start as `listUsers`. After widening they become `listUsers` and `listOrgUsers`.

### Why the ids are stable

- Operations are sorted into a fixed order before naming, and every member of a clash is treated the same way. The result depends only on which operations exist, not on the order they appear in the file.
- Names are compared **case-insensitively**, so `getUser` and `GetUser` count as a clash. Many code generators would otherwise create clashing method names.
- Existing ids are never touched. If you add an endpoint to a spec that has already been processed, the new endpoint is the one that widens, so ids from earlier runs never change.

### Webhooks and callbacks

- **Webhooks** (3.1+) are named `verb + webhook name + Webhook`, so the `newPet` webhook with POST becomes `createNewPetWebhook`.
- **Callback operations** are named after their parent operation's id plus the callback name, such as `createSubscriptionOnEvent`. If that collides, the HTTP method and then the callback expression are added. Nested callbacks are supported.

### What is skipped (with a warning)

- **Path items, callbacks or operations that are shared**, either through `$ref` or YAML aliases. Writing an id into a shared object would give the same id to every place that uses it. Inline them first if you want ids generated.
- **Reusable `components.pathItems` and `components.callbacks`**. Their existing ids are still counted, so generated ids won't clash with them.
- **Swagger 2.0 and OpenAPI 4.x** are rejected.

## Development

```sh
make install                     # npm ci
make test                        # node:test (or `make test TOOL=operation-ids` from the repo root)
make run ARGS="test/fixtures/simple-3.0.json --dry-run"
make dist                        # the release files in dist/ (see docs/releasing.md)
```

CI runs `make test` on Node 20 and 22. It is set up in [`.github/workflows/operation-ids.yml`](../../.github/workflows/operation-ids.yml).

**Releasing:** bump the version, merge, then tag or run the release workflow; see [docs/releasing.md](docs/releasing.md).

Source layout:

| File | Purpose |
|---|---|
| `bin/cli.js` | Argument parsing and file I/O |
| `src/version.js` | The version `--version` prints, kept equal to `package.json`'s by a test |
| `scripts/bundle.js` | Builds the release files (`make dist`) |
| `src/index.js` | Public API, plus inserting ids into JSON and YAML while keeping formatting |
| `src/collect.js` | Finds operations in paths, webhooks, callbacks and 3.2 `additionalOperations` |
| `src/naming.js` | Builds each operation's list of names from shortest to widest |
| `src/resolve.js` | Collision resolution by widening every member of a clash |
| `src/tokenize.js` | Word splitting, path parsing and casing |
