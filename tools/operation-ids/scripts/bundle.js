// Builds the release files in dist/:
//
//   operation-ids.mjs                     the CLI as one ES module with every dependency
//                                         bundled: `node operation-ids.mjs openapi.yaml`
//   openapi-operation-ids-<version>.tgz   an npm package holding only that file, so
//                                         `npx <url of the .tgz> openapi.yaml` runs it
//                                         without fetching anything from the npm registry
//   SHA256SUMS                            the SHA-256 of both, for `sha256sum -c`
//
//   node scripts/bundle.js [--outdir <dir>]
//
// The output is deterministic: the same sources and lockfile give the same
// bytes (npm pack gives every entry a fixed date), so a release can be rebuilt
// from its tag and checked against the published SHA256SUMS.

import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';
import { build } from 'esbuild';
import { VERSION } from '../src/version.js';

export const BUNDLE_NAME = 'operation-ids.mjs';
export const PACKAGE_NAME = 'openapi-operation-ids';
export const tarballName = (version = VERSION) => `${PACKAGE_NAME}-${version}.tgz`;

const root = fileURLToPath(new URL('../', import.meta.url));
const repo = 'https://github.com/jvandevelde/openapi';

/** Builds the release files into `outdir`; returns their paths and SHA-256s. */
export async function bundle(outdir) {
  mkdirSync(outdir, { recursive: true });
  const file = resolve(outdir, BUNDLE_NAME);
  const result = await build({
    absWorkingDir: root,
    entryPoints: ['bin/cli.js'],
    outfile: file,
    bundle: true,
    platform: 'node',
    format: 'esm',
    target: 'node20',
    // The entry point's own `#!/usr/bin/env node` line is kept as the first line.
    // yaml's Node build is CommonJS and require()s Node built-ins ('process'),
    // which an ES module can only do through a require made by createRequire.
    banner: {
      js: [
        `// openapi-operation-ids ${VERSION}, built from tools/operation-ids in ${repo}.`,
        '// The bundled packages and their licences are listed at the end of this file.',
        "import { createRequire as __createRequire } from 'node:module';",
        'const require = __createRequire(import.meta.url);',
      ].join('\n'),
    },
    legalComments: 'eof',
    metafile: true,
    charset: 'utf8',
    logLevel: 'warning',
    write: true,
  });
  if (result.errors.length > 0) throw new Error('esbuild failed');
  writeFileSync(file, `${readFileSync(file, 'utf8')}${notice(Object.keys(result.metafile.inputs))}`);

  const tgz = resolve(outdir, tarballName());
  pack(readFileSync(file), outdir);

  const sums = [BUNDLE_NAME, tarballName()].map((name) => ({ name, sha256: sha256(resolve(outdir, name)) }));
  writeFileSync(resolve(outdir, 'SHA256SUMS'), sums.map((s) => `${s.sha256}  ${s.name}\n`).join(''));
  return { file, tgz, sums };
}

/** Packs the bundle as an npm package with no dependencies, into `outdir`. */
function pack(bundleBytes, outdir) {
  const own = JSON.parse(readFileSync(resolve(root, 'package.json'), 'utf8'));
  const stage = mkdtempSync(join(tmpdir(), 'operation-ids-pack-'));
  try {
    writeFileSync(join(stage, BUNDLE_NAME), bundleBytes, { mode: 0o755 });
    const manifest = {
      name: PACKAGE_NAME,
      version: VERSION,
      description: own.description,
      type: 'module',
      bin: { [PACKAGE_NAME]: BUNDLE_NAME },
      files: [BUNDLE_NAME, 'README.md'],
      engines: own.engines,
      repository: { type: 'git', url: `git+${repo}.git`, directory: 'tools/operation-ids' },
    };
    writeFileSync(join(stage, 'package.json'), `${JSON.stringify(manifest, null, 2)}\n`);
    writeFileSync(join(stage, 'README.md'), readme());
    const npm = process.platform === 'win32' ? 'npm.cmd' : 'npm';
    execFileSync(npm, ['pack', '--silent', '--pack-destination', outdir], {
      cwd: stage,
      stdio: ['ignore', 'ignore', 'inherit'],
      shell: process.platform === 'win32',
    });
  } finally {
    rmSync(stage, { recursive: true, force: true });
  }
}

function readme() {
  return `# openapi-operation-ids ${VERSION}

Fills in missing \`operationId\`s in an OpenAPI 3.0, 3.1 or 3.2 document (JSON or YAML).
This package is the release build: one file, \`${BUNDLE_NAME}\`, with every dependency bundled.
Needs Node.js 20 or later.

\`\`\`sh
openapi-operation-ids openapi.yaml --dry-run   # list the ids that would be added
openapi-operation-ids openapi.yaml --write     # add them to the file
openapi-operation-ids --help
\`\`\`

Documentation: ${repo}/blob/operation-ids-v${VERSION}/tools/operation-ids/README.md
`;
}

/** A comment naming every bundled package with its version and licence, sorted by name. */
export function notice(inputs) {
  const names = new Set();
  for (const input of inputs) {
    const m = /(?:^|\/)node_modules\/((?:@[^/]+\/)?[^/]+)\//.exec(input);
    if (m) names.add(m[1]);
  }
  const lines = [...names].sort().map((name) => {
    const pkg = JSON.parse(readFileSync(resolve(root, 'node_modules', name, 'package.json'), 'utf8'));
    return `//   ${name} ${pkg.version} (${pkg.license ?? 'see its package'})`;
  });
  return `\n// Bundled packages:\n${lines.join('\n')}\n`;
}

function sha256(path) {
  return createHash('sha256').update(readFileSync(path)).digest('hex');
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const { values } = parseArgs({ options: { outdir: { type: 'string', default: resolve(root, 'dist') } } });
  const r = await bundle(resolve(values.outdir));
  process.stdout.write(r.sums.map((s) => `${s.sha256}  ${s.name}\n`).join(''));
}
