# Standard tool targets: install, test, run (see the repo root README).
# Needs JDK 21 with Maven, the .NET 10 SDK and Node 22. Without them,
# scripts/docker.sh runs the same targets in containers.
.PHONY: install build test run dist payloads

IMPL ?= java

install:
	@scripts/steps.sh install

build:
	@scripts/steps.sh build

test:
	@scripts/steps.sh test

# Paths in ARGS are resolved relative to this directory. IMPL=csharp runs the C# CLI.
run:
	@IMPL=$(IMPL) scripts/steps.sh run $(ARGS)

# The release files in dist/ (see docs/releasing.md).
dist:
	@scripts/steps.sh dist

# Known payloads through Ajv, networknt and JsonSchema.Net against each upgraded
# fixture, on its own. `make test` runs it too, unless SKIP_PAYLOADS=1.
payloads:
	@scripts/steps.sh payloads
