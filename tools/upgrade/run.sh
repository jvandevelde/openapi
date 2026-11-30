#!/usr/bin/env bash
# Builds both upgraders and verifies them. Everything runs in containers; there
# is no node, java or dotnet on the host PATH.
#
#   ./run.sh            build, run both CLIs over the corpus, check, codegen
#   SKIP_CODEGEN=1 ./run.sh    without the openapi-generator step
#
# Output lands in out/ (gitignored). Dependencies cache under .cache/.
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(cd "$HERE/.." && pwd)"
MAVEN=maven:3.9-eclipse-temurin-21
DOTNET=mcr.microsoft.com/dotnet/sdk:10.0
NODE=node:22-alpine
GENERATOR_VERSION=7.27.0

# The repository is mounted so the corpus can include ../fixtures and ../schema-lab/specs.
run_in() {
  local image="$1"; shift
  docker run --rm -v "$REPO":/repo -w /repo/openapi-upgrade --user "$(id -u):$(id -g)" \
    -e HOME=/tmp -e MAVEN_CONFIG=/tmp/.m2 -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 -e NUGET_PACKAGES=/repo/openapi-upgrade/.cache/nuget \
    -e npm_config_cache=/repo/openapi-upgrade/.cache/npm -e npm_config_update_notifier=false \
    "$image" "$@"
}

mkdir -p "$HERE/.cache/m2" "$HERE/.cache/nuget"

echo "== build java"
run_in "$MAVEN" mvn -q -B -f java/pom.xml -Dmaven.repo.local=/repo/openapi-upgrade/.cache/m2 package

echo "== build csharp (library for net8.0 and net10.0, CLI for net10.0)"
run_in "$DOTNET" sh -c 'dotnet build csharp/OpenApiUpgrade/OpenApiUpgrade.csproj -c Release -v q -nologo \
  && dotnet publish csharp/OpenApiUpgrade.Cli/OpenApiUpgrade.Cli.csproj -c Release -o csharp/publish -v q -nologo' \
  | grep -v -e '^$' -e 'verifying workloads' || true
test -f "$HERE/csharp/publish/openapi-upgrade.dll"

echo "== corpus"
[ -d "$HERE/verify/node_modules" ] || run_in "$NODE" sh -c 'cd verify && npm $([ -f package-lock.json ] && echo ci || echo install) --no-audit --no-fund --silent'
run_in "$NODE" node verify/verify.mjs corpus

echo "== upgrade the corpus with both CLIs"
rm -rf "$HERE/out/java" "$HERE/out/csharp" "$HERE/out/yaml"
mkdir -p "$HERE/out/java" "$HERE/out/csharp" "$HERE/out/yaml"
# One container per implementation; the loop is inside it.
run_in "$MAVEN" sh -c 'for f in out/corpus/*.json; do n=$(basename "$f" .json);
  java -jar java/target/openapi-upgrade.jar -q -o "out/java/$n.json" --report "out/java/$n.report.json" "$f"; done
  java -jar java/target/openapi-upgrade.jar -q -o out/yaml/java.json fixtures/nullable-refs.3.0.yaml'
run_in "$DOTNET" sh -c 'for f in out/corpus/*.json; do n=$(basename "$f" .json);
  dotnet csharp/publish/openapi-upgrade.dll -q -o "out/csharp/$n.json" --report "out/csharp/$n.report.json" "$f"; done
  dotnet csharp/publish/openapi-upgrade.dll -q -o out/yaml/csharp.json fixtures/nullable-refs.3.0.yaml'

echo "== check"
run_in "$NODE" node verify/verify.mjs check
# The YAML readers: the fixture read as YAML must upgrade to what it does as JSON.
run_in "$NODE" node -e '
  const fs = require("fs"), read = (f) => JSON.stringify(JSON.parse(fs.readFileSync(f, "utf8")));
  const want = read("out/java/tool~nullable-refs.3.0.json");
  for (const impl of ["java", "csharp"]) {
    if (read(`out/yaml/${impl}.json`) !== want) { console.log(`✗ ${impl}: YAML input upgrades differently from JSON`); process.exit(1); }
  }
  console.log("YAML input: both CLIs match their JSON-input output");'

[ "${SKIP_CODEGEN:-0}" = 1 ] && exit 0

echo "== codegen (openapi-generator $GENERATOR_VERSION)"
JAR=".cache/openapi-generator-cli-$GENERATOR_VERSION.jar"
if [ ! -f "$HERE/$JAR" ]; then
  curl -sSfLo "$HERE/$JAR" "https://repo1.maven.org/maven2/org/openapitools/openapi-generator-cli/$GENERATOR_VERSION/openapi-generator-cli-$GENERATOR_VERSION.jar"
fi
rm -rf "$HERE/out/codegen"
run_in "$MAVEN" sh -c "set -e
  gen() { java -jar $JAR generate -g \"\$1\" -i \"\$2\" -o \"\$3\" --global-property models,modelDocs=false,modelTests=false \$4 > \"\$3.log\" 2>&1 || { echo \"generator failed: \$3\"; tail -20 \"\$3.log\"; exit 1; }; }
  mkdir -p out/codegen
  for src in ours scalar; do
    spec=out/java/tool~nullable-refs.3.0.json; [ \$src = scalar ] && spec=out/scalar/tool~nullable-refs.3.0.json
    gen java \"\$spec\" out/codegen/\$src-java ''
    gen csharp \"\$spec\" out/codegen/\$src-csharp '--additional-properties nullableReferenceTypes=true'
  done"
run_in "$NODE" node verify/codegen.mjs
