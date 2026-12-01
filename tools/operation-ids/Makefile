# Standard tool targets: install, test, run (see the repo root README), plus dist.
.PHONY: install test run dist

node_modules: package.json package-lock.json
	npm ci
	@touch node_modules

install: node_modules

test: node_modules
	npm test

# Paths in ARGS are resolved relative to this directory.
run: node_modules
	@node bin/cli.js $(ARGS)

# The release files: dist/operation-ids.mjs, dist/openapi-operation-ids-<version>.tgz
# and dist/SHA256SUMS (see docs/releasing.md).
dist: node_modules
	node scripts/bundle.js
