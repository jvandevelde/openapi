#!/usr/bin/env bash
# The tool's build and checks, one subcommand per Makefile target:
#
#   scripts/steps.sh install   npm, Maven and NuGet dependencies
#   scripts/steps.sh build     both CLIs
#   scripts/steps.sh test      build, upgrade the corpus with both, check, codegen
#   scripts/steps.sh run ...   one CLI: IMPL=java (the default) or IMPL=csharp
#   scripts/steps.sh version   the tool's version, from java/pom.xml
#   scripts/steps.sh dist      the release files in dist/ (see docs/releasing.md)
#   scripts/steps.sh payloads  known payloads through Ajv, networknt and JsonSchema.Net
#                              against each upgraded fixture, on its own (make test
#                              runs it too, after the other checks)
#
# Each step runs with the toolchain it needs: on the host by default (JDK 21 and
# Maven, the .NET 10 SDK, Node 22), or one container per toolchain with
# DOCKER=1, which is what scripts/docker.sh sets. SKIP_CODEGEN=1 skips the
# openapi-generator step of `test`, and SKIP_PAYLOADS=1 its payload step. Output lands in out/ (gitignored).
set -euo pipefail

TOOL="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
REPO="$(cd "$TOOL/../.." && pwd)"
cd "$TOOL"

JAR=java/target/openapi-upgrade.jar
DLL=csharp/publish/openapi-upgrade.dll
FIXTURE=test/fixtures/nullable-refs.3.0.yaml
GENERATOR_VERSION=7.27.0
GENERATOR_JAR=.cache/openapi-generator-cli-$GENERATOR_VERSION.jar

# with <java|dotnet|node> <command> [args...]: run a command in this directory
# with that toolchain.
if [ "${DOCKER:-0}" = 1 ]; then
  # The whole repository is mounted so the corpus can read ../../fixtures.
  # Dependency caches live under .cache/, so a container doesn't refetch them.
  with() {
    local image
    case "$1" in
      java) image=maven:3.9-eclipse-temurin-21 ;;
      dotnet) image=mcr.microsoft.com/dotnet/sdk:10.0 ;;
      node) image=node:22-alpine ;;
    esac
    shift
    mkdir -p .cache/m2 .cache/nuget .cache/npm
    local cache=/repo/tools/upgrade-3-1/.cache
    docker run --rm ${STDIN:+-i} -v "$REPO":/repo -w /repo/tools/upgrade-3-1 --user "$(id -u):$(id -g)" \
      -e HOME=/tmp -e MAVEN_CONFIG=/tmp/.m2 -e MAVEN_ARGS="-Dmaven.repo.local=$cache/m2" \
      -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 -e NUGET_PACKAGES="$cache/nuget" \
      -e npm_config_cache="$cache/npm" -e npm_config_update_notifier=false \
      "$image" "$@"
  }
else
  with() { shift; "$@"; }
fi

install_node() { with node sh -c 'cd test && npm ci --no-audit --no-fund'; }

install() {
  install_node
  with java mvn -q -B -f java/pom.xml dependency:go-offline
  with java mvn -q -B -f test/validators/java/pom.xml dependency:go-offline
  with dotnet dotnet restore test/validators/dotnet/Validate.csproj -v q
  with dotnet sh -c 'dotnet restore csharp/OpenApiUpgrade/OpenApiUpgrade.csproj -v q && dotnet restore csharp/OpenApiUpgrade.Cli/OpenApiUpgrade.Cli.csproj -v q'
}

build_java() { with java mvn -q -B -f java/pom.xml package; }

build_csharp() {
  # The library builds for net8.0 and net10.0; the CLI for net10.0.
  with dotnet sh -c 'dotnet build csharp/OpenApiUpgrade/OpenApiUpgrade.csproj -c Release -v q -nologo \
    && dotnet publish csharp/OpenApiUpgrade.Cli/OpenApiUpgrade.Cli.csproj -c Release -o csharp/publish -v q -nologo'
}

build() {
  echo "== build java"
  build_java
  echo "== build csharp"
  build_csharp
}

# True when an artifact is missing or older than any of the sources given.
stale() { local artifact="$1"; shift; [ ! -f "$artifact" ] || [ -n "$(find "$@" -newer "$artifact" -print -quit)" ]; }

run() {
  case "${IMPL:-java}" in
    java)
      if stale "$JAR" java/pom.xml java/src; then build_java >&2; fi
      STDIN=1 with java java -jar "$JAR" "$@" ;;
    csharp)
      if stale "$DLL" csharp/OpenApiUpgrade csharp/OpenApiUpgrade.Cli -name '*.cs' -o -name '*.csproj'; then build_csharp >&2; fi
      STDIN=1 with dotnet dotnet "$DLL" "$@" ;;
    *) echo "IMPL must be java or csharp, not '$IMPL'" >&2; exit 2 ;;
  esac
}

# The project's own <version> in java/pom.xml (the one at two spaces' indent; a
# plugin's or dependency's is deeper).
version() { sed -n 's#^  <version>\(.*\)</version>$#\1#p' java/pom.xml; }

# The C# CLI's <Version> must equal pom.xml's: both CLIs print it for --version.
check_versions() {
  local java csharp
  java=$(version)
  csharp=$(sed -n 's#.*<Version>\(.*\)</Version>.*#\1#p' csharp/OpenApiUpgrade.Cli/OpenApiUpgrade.Cli.csproj)
  if [ -z "$java" ] || [ "$java" != "$csharp" ]; then
    echo "✗ version: java/pom.xml says '$java', the C# CLI's project says '$csharp'" >&2; exit 1
  fi
  echo "version $java in both projects"
}

# The release files: the two single-file upgraders, the Java CLI (one jar with
# its dependencies, Java 21+), the C# CLI (a zip of its publish folder, .NET 10
# runtime; run as `dotnet openapi-upgrade.dll`, so the platform-specific
# launcher is left out), and SHA256SUMS over all four.
dist() {
  check_versions
  build
  local v; v=$(version)
  rm -rf dist && mkdir -p dist
  cp java/src/main/java/openapi/upgrade/OpenApi31Upgrader.java csharp/OpenApiUpgrade/OpenApi31Upgrader.cs dist/
  cp "$JAR" dist/openapi-upgrade-$v.jar
  (cd csharp/publish && rm -f ../../dist/openapi-upgrade-$v-dotnet.zip && zip -qrX ../../dist/openapi-upgrade-$v-dotnet.zip . -x '*.pdb' -x openapi-upgrade)
  (cd dist && sha256sum OpenApi31Upgrader.java OpenApi31Upgrader.cs openapi-upgrade-$v.jar openapi-upgrade-$v-dotnet.zip > SHA256SUMS)
  echo "dist/:"; ls -1 dist | sed 's/^/  /'
}

test_() {
  [ -d test/node_modules ] || install_node
  check_versions
  build

  echo "== corpus"
  with node node test/verify.mjs corpus

  echo "== upgrade the corpus with both CLIs, to JSON and to YAML"
  rm -rf out/java out/csharp out/yaml
  mkdir -p out/java out/csharp out/yaml
  # One container per implementation; the loop is inside it.
  with java sh -c 'set -e; for f in out/corpus/*.json; do n=$(basename "$f" .json);
    java -jar '"$JAR"' -q -o "out/java/$n.json" --report "out/java/$n.report.json" "$f";
    java -jar '"$JAR"' -q -o "out/java/$n.yaml" "$f"; done
    java -jar '"$JAR"' -q -o out/yaml/java.json '"$FIXTURE"'
    # --check: exit 1 on the fixture, whose objTwoStructural keeps an ignored nullable; 0 on a clean document.
    java -jar '"$JAR"' -q --check -o /dev/null '"$FIXTURE"' && { echo "--check passed the fixture"; exit 1; } || [ $? = 1 ]
    java -jar '"$JAR"' -q --check -o /dev/null ../../fixtures/nullable-idiom.yaml'
  with dotnet sh -c 'set -e; for f in out/corpus/*.json; do n=$(basename "$f" .json);
    dotnet '"$DLL"' -q -o "out/csharp/$n.json" --report "out/csharp/$n.report.json" "$f";
    dotnet '"$DLL"' -q -o "out/csharp/$n.yaml" "$f"; done
    dotnet '"$DLL"' -q -o out/yaml/csharp.json '"$FIXTURE"'
    dotnet '"$DLL"' -q --check -o /dev/null '"$FIXTURE"' && { echo "--check passed the fixture"; exit 1; } || [ $? = 1 ]
    dotnet '"$DLL"' -q --check -o /dev/null ../../fixtures/nullable-idiom.yaml'

  echo "== check"
  with node node test/verify.mjs check

  echo "== --verify Scalar's output with both CLIs"
  rm -rf out/verify
  mkdir -p out/verify/java out/verify/csharp
  # Exit 1 means it found a lost nullable, which is expected here; 2 is an error.
  with java sh -c 'for f in out/corpus/*.json; do n=$(basename "$f" .json);
    java -jar '"$JAR"' --verify "out/scalar/$n.json" "$f" 2> "out/verify/java/$n.txt"; [ $? -le 1 ] || exit 1; done'
  with dotnet sh -c 'for f in out/corpus/*.json; do n=$(basename "$f" .json);
    dotnet '"$DLL"' --verify "out/scalar/$n.json" "$f" 2> "out/verify/csharp/$n.txt"; [ $? -le 1 ] || exit 1; done'
  with node node test/verify.mjs verify
  # The YAML readers: the fixture read as YAML must upgrade to what it does as JSON.
  with node node -e '
    const fs = require("fs"), read = (f) => JSON.stringify(JSON.parse(fs.readFileSync(f, "utf8")));
    const want = read("out/java/tool~nullable-refs.3.0.json");
    for (const impl of ["java", "csharp"]) {
      if (read(`out/yaml/${impl}.json`) !== want) { console.log(`✗ ${impl}: YAML input upgrades differently from JSON`); process.exit(1); }
    }
    console.log("YAML input: both CLIs match their JSON-input output");'

  [ "${SKIP_PAYLOADS:-0}" = 1 ] || payloads_run

  [ "${SKIP_CODEGEN:-0}" = 1 ] && return 0

  echo "== codegen (openapi-generator $GENERATOR_VERSION)"
  if [ ! -f "$GENERATOR_JAR" ]; then
    mkdir -p .cache
    curl -sSfLo "$GENERATOR_JAR" "https://repo1.maven.org/maven2/org/openapitools/openapi-generator-cli/$GENERATOR_VERSION/openapi-generator-cli-$GENERATOR_VERSION.jar"
  fi
  rm -rf out/codegen
  with java sh -c "set -e
    gen() { java -jar $GENERATOR_JAR generate -g \"\$1\" -i \"\$2\" -o \"\$3\" --global-property models,modelDocs=false,modelTests=false \$4 > \"\$3.log\" 2>&1 || { echo \"generator failed: \$3\"; tail -20 \"\$3.log\"; exit 1; }; }
    mkdir -p out/codegen
    for src in ours scalar; do
      spec=out/java/tool~nullable-refs.3.0.json; [ \$src = scalar ] && spec=out/scalar/tool~nullable-refs.3.0.json
      gen java \"\$spec\" out/codegen/\$src-java ''
      gen csharp \"\$spec\" out/codegen/\$src-csharp '--additional-properties nullableReferenceTypes=true'
    done"
  with node node test/codegen.mjs
}

# The payload step: payloads/*.yaml (and expect.json's samples) against our
# upgrade and Scalar's, through Ajv (in Node), networknt (Java) and
# JsonSchema.Net (.NET). Needs out/corpus, out/java and out/scalar.
payloads_run() {
  echo "== payloads through three validators"
  with java mvn -q -B -f test/validators/java/pom.xml package
  with dotnet dotnet publish test/validators/dotnet/Validate.csproj -c Release -o test/validators/dotnet/publish -v q -nologo
  with node sh -c 'cd test && node payloads.mjs prepare'
  with java java -jar test/validators/java/target/validate-networknt.jar out/payloads/cases.json out/payloads/networknt.json
  with dotnet dotnet test/validators/dotnet/publish/validate-jsonschema-net.dll out/payloads/cases.json out/payloads/jsonschema-net.json
  with node sh -c 'cd test && node payloads.mjs check'
}

# The payload step on its own: the corpus upgraded by the Java CLI (make test
# checks the C# CLI gives the same), Scalar's upgrade, then the payloads.
payloads() {
  [ -d test/node_modules ] || install_node
  build_java
  with node node test/verify.mjs corpus
  rm -rf out/java && mkdir -p out/java
  with java sh -c 'set -e; for f in out/corpus/*.json; do
    java -jar '"$JAR"' -q -o "out/java/$(basename "$f")" "$f"; done'
  with node node test/verify.mjs scalar
  payloads_run
}

step="${1:-}"
[ $# -gt 0 ] && shift
case "$step" in
  install) install ;;
  build) build ;;
  test) test_ ;;
  run) run "$@" ;;
  version) version ;;
  dist) dist ;;
  payloads) payloads ;;
  *) echo "usage: scripts/steps.sh install|build|test|run|version|dist|payloads [args...]" >&2; exit 2 ;;
esac
