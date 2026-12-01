// The release files: built with scripts/bundle.js and run from a directory with
// no node_modules, the bundled CLI must behave exactly like the sources.

import { test, before, after } from 'node:test';
import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { createHash } from 'node:crypto';
import { copyFileSync, mkdtempSync, readFileSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import { BUNDLE_NAME, bundle, tarballName } from '../scripts/bundle.js';
import { VERSION } from '../src/version.js';

const run = promisify(execFile);
const root = fileURLToPath(new URL('../', import.meta.url));
const fixtures = join(root, 'test', 'fixtures');
const cli = join(root, 'bin', 'cli.js');

let dir = '';

before(async () => {
  const built = mkdtempSync(join(tmpdir(), 'operation-ids-bundle-'));
  await bundle(built);
  // Run it from somewhere else, so it can't find the tool's node_modules.
  dir = mkdtempSync(join(tmpdir(), 'operation-ids-release-'));
  for (const f of readdirSync(built)) copyFileSync(join(built, f), join(dir, f));
  rmSync(built, { recursive: true });
});

after(() => rmSync(dir, { recursive: true, force: true }));

async function exec(file, argv) {
  try {
    const r = await run(process.execPath, [file, ...argv], { cwd: dir, env: {} });
    return { code: 0, out: r.stdout, err: r.stderr };
  } catch (e) {
    return { code: e.code, out: e.stdout, err: e.stderr };
  }
}

test('VERSION matches package.json', () => {
  assert.equal(VERSION, JSON.parse(readFileSync(join(root, 'package.json'), 'utf8')).version);
});

test('dist holds the bundle, the npm package and their SHA-256s', () => {
  assert.deepEqual(readdirSync(dir).sort(), ['SHA256SUMS', tarballName(), BUNDLE_NAME].sort());
  const text = readFileSync(join(dir, BUNDLE_NAME), 'utf8');
  assert.ok(text.startsWith('#!/usr/bin/env node\n'));
  assert.doesNotMatch(text, /^import .* from ["'](?!node:)/m, 'only node: built-ins are imported');
  assert.match(text, /^\/\/ {3}yaml \S+ \(ISC\)$/m);
  assert.match(text, /^\/\/ {3}pluralize \S+ \(MIT\)$/m);
  const sha = (f) => createHash('sha256').update(readFileSync(join(dir, f))).digest('hex');
  assert.equal(
    readFileSync(join(dir, 'SHA256SUMS'), 'utf8'),
    `${sha(BUNDLE_NAME)}  ${BUNDLE_NAME}\n${sha(tarballName())}  ${tarballName()}\n`,
  );
});

test('building twice gives the same bytes', async () => {
  const again = mkdtempSync(join(tmpdir(), 'operation-ids-bundle-'));
  try {
    await bundle(again);
    assert.equal(readFileSync(join(again, 'SHA256SUMS'), 'utf8'), readFileSync(join(dir, 'SHA256SUMS'), 'utf8'));
  } finally {
    rmSync(again, { recursive: true });
  }
});

test('the bundle prints the version', async () => {
  assert.deepEqual(await exec(join(dir, BUNDLE_NAME), ['--version']), { code: 0, out: `${VERSION}\n`, err: '' });
});

test('the bundle gives the same output and exit code as the sources', async () => {
  const cases = [['--help'], ['--bogus']];
  for (const f of readdirSync(fixtures)) {
    const input = join(fixtures, f);
    cases.push([input], [input, '--dry-run'], [input, '--check'], [input, '--case', 'snake', '--format', 'json']);
  }
  for (const argv of cases) {
    const [b, s] = [await exec(join(dir, BUNDLE_NAME), argv), await exec(cli, argv)];
    assert.deepEqual(b, s, argv.join(' '));
  }
});
