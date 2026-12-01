#!/usr/bin/env bash
# The Makefile targets for a machine with Docker but no make, JDK, Maven or
# .NET SDK. Each toolchain runs in its own container (Maven/JDK 21, the .NET 10
# SDK, Node 22); see steps.sh.
#
#   scripts/docker.sh test
#   SKIP_CODEGEN=1 scripts/docker.sh test
#   IMPL=csharp scripts/docker.sh run -o out/api.json ../../fixtures/operations.yaml
#
# Paths given to `run` are relative to tools/upgrade-3-1/ and must stay inside the
# repository, which is all the containers can see.
DOCKER=1 exec "$(dirname "${BASH_SOURCE[0]}")/steps.sh" "$@"
