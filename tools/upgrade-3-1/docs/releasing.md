# Releasing upgrade-3-1

Each release is a GitHub release of this repository tagged `upgrade-3-1-v<version>`, with five files:

| file | what it is |
|---|---|
| `OpenApi31Upgrader.java` | the Java upgrader, one file with no dependencies (Java 21+) |
| `OpenApi31Upgrader.cs` | the C# upgrader, one file with no dependencies (.NET 8+) |
| `openapi-upgrade-<version>.jar` | the Java CLI, with its dependencies (Java 21+): `java -jar openapi-upgrade-<version>.jar …` |
| `openapi-upgrade-<version>-dotnet.zip` | the C# CLI's publish folder (the .NET 10 runtime): `dotnet openapi-upgrade.dll …` |
| `SHA256SUMS` | the SHA-256 of the other four, for `sha256sum -c` |

Nothing is published to Maven Central or NuGet. A project that copies an upgrader file can take it from a release and record the version it came from.

## Cutting a release

1. **Bump the version** in a pull request: `<version>` in `java/pom.xml` and `<Version>` in `csharp/OpenApiUpgrade.Cli/OpenApiUpgrade.Cli.csproj` (`make test` fails if they differ). Use [semantic versioning](https://semver.org): before 1.0, a minor bump (`0.2.0`) may change what the upgrader writes, its API or the CLI, and a patch bump (`0.1.1`) only fixes bugs. A version with a suffix (`0.2.0-rc.1`) is published as a pre-release.
2. **Merge it to main.**
3. **Start the release**, in either of two ways:
   - **From the Actions tab:** *upgrade-3-1 release* → *Run workflow*, on `main`, with the version (`0.1.0`, without the `v`). The workflow creates the tag on the commit it runs on.
   - **By pushing the tag:** `git tag upgrade-3-1-v0.1.0 <commit> && git push origin upgrade-3-1-v0.1.0`.

The [release workflow](../../../.github/workflows/upgrade-3-1-release.yml) then:

- checks the version is well formed and equals `java/pom.xml`'s at that commit, and that neither the tag (for a manual run) nor the release exists yet; **an existing release is never replaced**, so a mistake is fixed with a new version;
- runs `make test`, builds the release files (`make dist`), and checks them on their own, outside the tool's directory: against `SHA256SUMS`, that both CLIs print the version for `--version`, and that both upgrade a fixture to the same 3.1 document;
- creates the tag (manual run only) and the release, with download instructions and the checksums in the release notes.

Releases aren't marked *Latest*, since this repository holds several tools; link to a specific tag instead.

## Building it locally

```sh
make dist                                   # dist/, from tools/upgrade-3-1
java -jar dist/openapi-upgrade-*.jar --version
scripts/steps.sh version                    # the version in java/pom.xml
```

`make dist` needs the same toolchains as `make test` (JDK 21 with Maven and the .NET 10 SDK), plus `zip`.
