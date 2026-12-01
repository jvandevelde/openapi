# Releasing operation-ids

Each release is a GitHub release of this repository tagged `operation-ids-v<version>`, with three files:

| file | what it is |
|---|---|
| `operation-ids.mjs` | the CLI as one ES module with every dependency bundled (Node 20+): `node operation-ids.mjs …` |
| `openapi-operation-ids-<version>.tgz` | an npm package holding only that file, with no dependencies: `npx --yes <URL of the .tgz> …` |
| `SHA256SUMS` | the SHA-256 of the other two, for `sha256sum -c` |

Nothing is published to the npm registry; `npx` installs the package straight from the release's URL. The release notes give the download and usage commands (sh, PowerShell and npx) for that version, and the tool's [README](../README.md#releases) has them too.

## Cutting a release

1. **Bump the version** in a pull request: `version` in `package.json` and `VERSION` in `src/version.js` (a test keeps them equal), then `npm install` to update `package-lock.json`. Use [semantic versioning](https://semver.org): a major bump (`2.0.0`) may change the ids generated for an unchanged document, the library API or the CLI; a minor bump (`1.1.0`) adds options or support for more documents without changing existing ids; a patch bump (`1.0.1`) only fixes bugs. A version with a suffix (`1.1.0-rc.1`) is published as a pre-release.
2. **Merge it to main.**
3. **Start the release**, in either of two ways:
   - **From the Actions tab:** *operation-ids release* → *Run workflow*, on `main`, with the version (`1.0.0`, without the `v`). The workflow creates the tag on the commit it runs on.
   - **By pushing the tag:** `git tag operation-ids-v1.0.0 <commit> && git push origin operation-ids-v1.0.0`.

The [release workflow](../../../.github/workflows/operation-ids-release.yml) then:

- checks the version is well formed and equals `package.json`'s at that commit, and that neither the tag (for a manual run) nor the release exists yet; **an existing release is never replaced**, so a mistake is fixed with a new version;
- runs `make test` and builds the release files (`make dist`) on Node 20, the oldest Node the tool supports;
- checks them on their own, outside the tool's directory: against `SHA256SUMS`, that both print the version for `--version`, and that `node operation-ids.mjs` and `npx ./<the .tgz>` add the same ids to a fixture;
- creates the tag (manual run only) and the release, with download and usage instructions and the checksums in the release notes.

Releases aren't marked *Latest*, since this repository holds several tools; link to a specific tag instead.

## Building it locally

```sh
make dist            # dist/operation-ids.mjs, dist/openapi-operation-ids-<version>.tgz, dist/SHA256SUMS
node dist/operation-ids.mjs --version
npx --yes ./dist/openapi-operation-ids-1.0.0.tgz --version
```

The build is deterministic: the same commit and lockfile give the same bytes (`npm pack` gives every entry in the `.tgz` a fixed date). To check a published release, check out its tag, run `npm ci && make dist`, and compare `dist/SHA256SUMS` with the release's. `test/release.test.js` builds the files on every test run and checks that the bundle, run from a directory with no `node_modules`, gives the same output and exit code as the sources for every fixture.

The bundle starts with `#!/usr/bin/env node` and a banner naming the version, and ends with the bundled packages and their licences (`yaml`, ISC, and `pluralize`, MIT). `yaml`'s Node build is CommonJS, so the banner also defines `require` with `createRequire` for the Node built-ins it loads.
