// Three steps, run by ../scripts/steps.sh around the two CLIs:
//
//   node verify.mjs corpus   every 3.0 document we have → out/corpus/<name>.json
//   node verify.mjs check    the CLIs' output in out/{java,csharp}/ against
//                            each other, Scalar (plus our named differences),
//                            two 3.1 validators (Scalar's and Redocly's), and
//                            expect.json; writes Scalar's output to out/scalar/
//   node verify.mjs verify   the CLIs' --verify of Scalar's output: the nullable
//                            check finds exactly what the strict validator does
//   node verify.mjs scalar   only Scalar's output, to out/scalar/ (for make payloads)
//
// The corpus is this tool's fixture plus the repository's shared fixtures/:
// every OpenAPI 3.0 document either holds. It is converted to JSON here, by
// js-yaml, so that both CLIs and Scalar read the same bytes and a difference
// can only come from the upgrade.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import yaml from 'js-yaml';
import Ajv2020 from 'ajv/dist/2020.js';
import { upgradeFromThreeToThreeOne } from '@scalar/openapi-upgrader/3.0-to-3.1';
import { validate } from '@scalar/openapi-parser';
import { createConfig, lintFromString } from '@redocly/openapi-core';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const TOOL = path.resolve(HERE, '..');
const REPO = path.resolve(TOOL, '..', '..');
const OUT = path.join(TOOL, 'out');
const IMPLEMENTATIONS = ['java', 'csharp'];


// -- corpus -----------------------------------------------------------------

function corpus() {
  const sources = [
    ...list(path.join(HERE, 'fixtures'), 'tool'),
    ...list(path.join(REPO, 'fixtures'), 'fixtures'),
  ];
  const dir = path.join(OUT, 'corpus');
  fs.rmSync(dir, { recursive: true, force: true });
  fs.mkdirSync(dir, { recursive: true });
  const skipped = [];
  for (const { file, prefix } of sources) {
    const name = `${prefix}~${path.basename(file).replace(/\.(ya?ml|json)$/, '')}`;
    let doc;
    try {
      doc = yaml.load(fs.readFileSync(file, 'utf8'));
      if (typeof doc?.openapi !== 'string' || !doc.openapi.startsWith('3.0')) {
        skipped.push(`${name}: openapi ${doc?.openapi ?? doc?.swagger ?? 'missing'}`);
        continue;
      }
      fs.writeFileSync(path.join(dir, `${name}.json`), JSON.stringify(doc, null, 2));
    } catch (error) {
      // A recursive YAML anchor has no JSON form.
      skipped.push(`${name}: ${error.message.split('\n')[0]}`);
    }
  }
  console.log(`corpus: ${fs.readdirSync(dir).length} documents, ${skipped.length} skipped`);
  for (const line of skipped) console.log(`  skipped ${line}`);
}

// A missing directory is an error: a corpus that quietly shrinks still passes.
function list(dir, prefix) {
  return fs.readdirSync(dir)
    .filter((f) => /\.(ya?ml|json)$/.test(f))
    .sort()
    .map((f) => ({ file: path.join(dir, f), prefix }));
}

// -- check ------------------------------------------------------------------

async function check() {
  const failures = [];
  const fail = (message) => failures.push(message);
  const names = fs.readdirSync(path.join(OUT, 'corpus')).map((f) => f.replace(/\.json$/, '')).sort();
  fs.mkdirSync(path.join(OUT, 'scalar'), { recursive: true });

  // Redocly's `spec` ruleset: the structural rules, no style rules.
  const redocly = await createConfig({ extends: ['spec'] });
  let rewrites = 0;
  const totals = {};
  const fixed = Object.fromEntries(DIFFERENCES.map((id) => [id, 0]));
  const unreadable = [];
  for (const name of names) {
    const input = readJson(path.join(OUT, 'corpus', `${name}.json`));
    const [java, csharp] = IMPLEMENTATIONS.map((impl) => readJson(path.join(OUT, impl, `${name}.json`)));
    const [javaReport, csharpReport] = IMPLEMENTATIONS.map((impl) => readJson(path.join(OUT, impl, `${name}.report.json`)));
    const javaNotes = javaReport.notes;

    // 1. The two ports agree, byte for byte once parsed, key order included,
    //    and their YAML is the same bytes and the same document as the JSON.
    if (JSON.stringify(java) !== JSON.stringify(csharp)) fail(`${name}: java and csharp output differ`);
    if (JSON.stringify(javaReport) !== JSON.stringify(csharpReport)) fail(`${name}: java and csharp reports differ`);
    const [javaYaml, csharpYaml] = IMPLEMENTATIONS.map((impl) => fs.readFileSync(path.join(OUT, impl, `${name}.yaml`), 'utf8'));
    if (javaYaml !== csharpYaml) fail(`${name}: java and csharp YAML differ`);
    if (JSON.stringify(yaml.load(javaYaml)) !== JSON.stringify(java)) fail(`${name}: the YAML output reads back differently from the JSON output`);

    // Every rule firing has a note of that rule's kind, and the other way
    // round. Each nullable idiom rewrite is finished by Scalar's 1A rule.
    const rules = javaReport.rules;
    for (const [rule, count] of Object.entries(rules)) {
      const noted = javaNotes.filter((n) => n.kind === rule).length;
      if (noted !== count) fail(`${name}: ${rule} counted ${count}, noted ${noted}`);
      totals[rule] = (totals[rule] ?? 0) + count;
    }
    const known = new Set([...Object.keys(rules), 'nullable-disputed', 'nullable-ignored', 'nullable-lost']);
    for (const n of javaNotes) if (!known.has(n.kind)) fail(`${name}: a note of unknown kind ${n.kind}`);
    const idiomNotes = javaNotes.filter((n) => n.kind === 'nullable-allof');
    const nullableRewrites = idiomNotes.filter((n) => !n.message.includes('not nullable')).length;
    if (rules['nullable-allof-wrapper'] < nullableRewrites) fail(`${name}: ${nullableRewrites} nullable rewrites but nullable-allof-wrapper fired ${rules['nullable-allof-wrapper']} times`);

    // 2. The nullable check passes on our own output.
    for (const n of javaNotes.filter((n) => n.kind === 'nullable-lost')) fail(`${name}: ${n.path}: ${n.message}`);

    // 3. Against Scalar with our named differences applied, every difference
    //    sits at a place the idiom rule reported rewriting. Anywhere else, the
    //    port must say what Scalar says.
    const scalar = upgradeFromThreeToThreeOne(structuredClone(input));
    fs.writeFileSync(path.join(OUT, 'scalar', `${name}.json`), JSON.stringify(scalar, null, 2));
    const expected = scalarWithDifferences(input, fixed);
    const rewritten = idiomNotes.map((n) => n.path);
    rewrites += rewritten.length;
    const differs = differences(java, expected);
    for (const at of differs) {
      if (!rewritten.some((p) => at === p || at.startsWith(`${p}/`))) fail(`${name}: differs from Scalar at ${at || '(root)'}, which no rewrite or named difference explains`);
    }
    for (const p of rewritten) {
      if (!differs.some((at) => at === p || at.startsWith(`${p}/`))) fail(`${name}: rewrite reported at ${p} but output equals Scalar's there`);
    }

    // 4. Valid 3.1: by Scalar's validator wherever Scalar's own output is,
    //    and by Redocly's structural rules always.
    const [ours, theirs] = await Promise.all([validate(structuredClone(java)), validate(structuredClone(scalar))]);
    if (theirs.valid && !ours.valid) fail(`${name}: Scalar's output validates as 3.1 and ours does not: ${JSON.stringify(ours.errors?.slice(0, 2))}`);
    const lint = (doc) => lintFromString({ source: JSON.stringify(doc), absoluteRef: `${name}.json`, config: redocly });
    try {
      for (const p of (await lint(java)).slice(0, 3)) fail(`${name}: Redocly ${p.ruleId}: ${p.message} at ${p.location?.[0]?.pointer}`);
    } catch (error) {
      // Some fixtures are built to break resolvers (a $ref to itself). Redocly
      // must fail on the 3.0 input the same way, or the upgrade caused it.
      const theirs = await lint(input).then(() => null, (e) => e.message);
      if (theirs !== error.message) fail(`${name}: Redocly fails on our output (${error.message}) but not on the input`);
      else unreadable.push(`${name} (${error.message})`);
    }
  }
  console.log(`checked ${names.length} documents against Scalar; ${rewrites} idiom rewrites`);
  console.log(`named differences from Scalar applied: ${Object.entries(fixed).map(([id, n]) => `${id} ${n}`).join(', ')}`);
  console.log(`Redocly (spec ruleset): no problems in ${names.length - unreadable.length} upgraded documents; ${unreadable.length} it can't read as input either: ${unreadable.join(', ') || 'none'}`);
  console.log(`rules fired across the corpus: ${Object.entries(totals).map(([rule, n]) => `${rule} ${n}`).join(', ')}`);

  checkExpectations(fail);

  if (failures.length) {
    console.log(`\n${failures.length} failure(s):`);
    for (const f of failures) console.log(`  ✗ ${f}`);
    process.exit(1);
  }
  console.log('\nall checks passed');
}

/** The fixture's exact output, notes, and what a strict 2020-12 validator accepts. */
function checkExpectations(fail) {
  const expect = readJson(path.join(HERE, 'expect.json'));
  const name = `tool~${expect.fixture.replace(/\.(ya?ml|json)$/, '')}`;
  const doc = readJson(path.join(OUT, 'java', `${name}.json`));
  const scalar = readJson(path.join(OUT, 'scalar', `${name}.json`));
  const notes = readJson(path.join(OUT, 'java', `${name}.report.json`)).notes;

  for (const [prop, want] of Object.entries(expect.properties)) {
    const got = doc.components.schemas.Account.properties[prop];
    if (JSON.stringify(got) !== JSON.stringify(want.output)) fail(`expect ${prop}: got ${JSON.stringify(got)}`);
  }
  for (const [at, want] of Object.entries(expect.elsewhere)) {
    const got = resolve(doc, at);
    if (JSON.stringify(got) !== JSON.stringify(want)) fail(`expect ${at}: got ${JSON.stringify(got)}`);
  }
  const key = (n) => `${n.kind} ${n.path}`;
  const gotNotes = new Set(notes.map(key));
  const wantNotes = new Set(expect.notes.map(key));
  for (const n of wantNotes) if (!gotNotes.has(n)) fail(`expect note missing: ${n}`);
  for (const n of gotNotes) if (!wantNotes.has(n)) fail(`unexpected note: ${n}`);

  const table = [];
  const verdicts = {};
  for (const [label, document] of [['ours', doc], ['scalar', scalar]]) {
    const ajv = new Ajv2020({ strict: false, allErrors: true });
    ajv.addSchema({ $id: 'lab://doc', components: document.components });
    for (const [prop, want] of Object.entries(expect.properties)) {
      const sample = expect.samples[want.kind];
      let validateProp;
      try {
        validateProp = ajv.compile({ $ref: `lab://doc#/components/schemas/Account/properties/${prop}` });
      } catch (error) {
        verdicts[`${label} ${prop}`] = `E (${error.message})`;
        // Ajv refuses a `nullable` with no `type` beside it. Only the case the
        // upgrade deliberately leaves alone may still carry one.
        if (label === 'ours' && want.ajv !== 'compile-error') fail(`strict ${prop}: does not compile: ${error.message}`);
        continue;
      }
      if (label === 'ours' && want.ajv === 'compile-error') fail(`strict ${prop}: compiles, but expect.json says it should not`);
      const v = (value) => (validateProp(value) ? 'A' : 'R');
      const verdict = { null: v(null), valid: v(sample.valid), junk: v(sample.junk), extra: (want.accepts ?? []).map(v) };
      verdicts[`${label} ${prop}`] = verdict;
      if (label !== 'ours') continue;
      if (verdict.null !== want.null[0].toUpperCase()) fail(`strict ${prop}: null ${verdict.null === 'A' ? 'accepted' : 'rejected'}, want ${want.null}`);
      if (verdict.valid !== 'A') fail(`strict ${prop}: valid ${want.kind} rejected`);
      if (verdict.junk !== 'R') fail(`strict ${prop}: junk ${want.kind} accepted`);
      verdict.extra.forEach((r, i) => r !== 'A' && fail(`strict ${prop}: ${JSON.stringify(want.accepts[i])} rejected`));
    }
  }
  for (const prop of Object.keys(expect.properties)) {
    const fmt = (v) => (typeof v === 'string' ? v : `${v.null} ${v.valid} ${v.junk}${v.extra.length ? ` +${v.extra.join('')}` : ''}`);
    table.push(`| \`${prop}\` | ${expect.properties[prop].null} | ${fmt(verdicts[`ours ${prop}`])} | ${fmt(verdicts[`scalar ${prop}`])} |`);
  }
  const report = [
    '| property | null should be | ours: null valid junk | Scalar: null valid junk |',
    '|---|---|---|---|',
    ...table,
  ].join('\n');
  fs.writeFileSync(path.join(OUT, 'strict.md'), `${report}\n`);
  fs.writeFileSync(path.join(OUT, 'strict.json'), JSON.stringify(verdicts, null, 2));
  console.log(`\nstrict 2020-12 validation (ajv), A = accepted, R = rejected:\n${report}`);
}

/** Scalar's upgrade of every corpus document to out/scalar/, which `check` also writes; for `make payloads` alone. */
function writeScalar() {
  const names = fs.readdirSync(path.join(OUT, 'corpus')).map((f) => f.replace(/\.json$/, ''));
  fs.mkdirSync(path.join(OUT, 'scalar'), { recursive: true });
  for (const name of names) {
    const scalar = upgradeFromThreeToThreeOne(readJson(path.join(OUT, 'corpus', `${name}.json`)));
    fs.writeFileSync(path.join(OUT, 'scalar', `${name}.json`), JSON.stringify(scalar, null, 2));
  }
  console.log(`Scalar's upgrade of ${names.length} documents in out/scalar/`);
}

// -- verify -----------------------------------------------------------------

/**
 * The CLIs' `--verify` of Scalar's output (out/verify/<impl>/<name>.txt, its
 * stderr). Both CLIs agree; on the fixture, the schemas it says lost null are
 * exactly the Account properties that should accept null and that the strict
 * validator finds Scalar's output rejecting (or can't compile); and the whole
 * corpus gets a count.
 */
function verifyScalar() {
  const failures = [];
  const fail = (message) => failures.push(message);
  const names = fs.readdirSync(path.join(OUT, 'corpus')).map((f) => f.replace(/\.json$/, '')).sort();
  const lost = (impl, name) => fs.readFileSync(path.join(OUT, 'verify', impl, `${name}.txt`), 'utf8')
    .split('\n').map((line) => /^nullable-lost at (\S*): /.exec(line)?.[1]).filter((p) => p !== undefined);

  let total = 0;
  let documents = 0;
  for (const name of names) {
    const [java, csharp] = IMPLEMENTATIONS.map((impl) => lost(impl, name));
    if (JSON.stringify(java) !== JSON.stringify(csharp)) fail(`${name}: java and csharp --verify disagree`);
    total += java.length;
    if (java.length) documents++;
  }

  const expect = readJson(path.join(HERE, 'expect.json'));
  const name = `tool~${expect.fixture.replace(/\.(ya?ml|json)$/, '')}`;
  const verdicts = readJson(path.join(OUT, 'strict.json'));
  const prefix = '/components/schemas/Account/properties/';
  // Flagged at the property, or at the component a plain $ref property points
  // to (objViaAlias): the check reports where the 3.0 document said nullable.
  const fixtureLost = lost('java', name);
  const input = readJson(path.join(OUT, 'corpus', `${name}.json`)).components.schemas.Account.properties;
  const found = new Set(Object.keys(input).filter((prop) =>
    fixtureLost.includes(`${prefix}${prop}`) || fixtureLost.includes(input[prop].$ref?.slice(1))));
  const rows = [];
  for (const [prop, want] of Object.entries(expect.properties)) {
    const strict = verdicts[`scalar ${prop}`];
    const rejects = want.null === 'accept' && (typeof strict === 'string' || strict.null !== 'A');
    rows.push(`| \`${prop}\` | ${rejects ? 'rejects or fails' : '—'} | ${found.has(prop) ? 'lost' : '—'} |`);
    if (rejects && !found.has(prop)) fail(`--verify missed ${prop}: Scalar's output rejects null there`);
    if (!rejects && found.has(prop)) fail(`--verify flagged ${prop}, which Scalar's output keeps as it should`);
  }
  console.log(`--verify of Scalar's output, Account properties:\n| property | strict validator | --verify |\n|---|---|---|\n${rows.join('\n')}`);
  console.log(`\nScalar's output rejects null at ${total} schema(s) marked nullable, in ${documents} of ${names.length} documents; ours at none`);
  if (failures.length) {
    console.log(`\n${failures.length} failure(s):`);
    for (const f of failures) console.log(`  ✗ ${f}`);
    process.exit(1);
  }
  console.log('verify checks passed');
}

// -- Scalar plus our named differences --------------------------------------

/**
 * Where this upgrader differs from Scalar's on purpose, by rule id. Each is
 * applied to Scalar's input or output by `scalarWithDifferences`, so the
 * comparison with Scalar still fails on any difference not named here (or
 * made by the nullable allOf rule).
 *
 *   x-nullable     read x-nullable as nullable, before Scalar runs
 *   nullable-enum  add null to the enum of a nullable schema
 *   example        convert example beside a nullable $ref or allOf, where
 *                  Scalar's rule returns before its example rule
 *   nullable-ignored  remove a nullable: true with nothing to attach to,
 *                  which has no effect in 3.0.3 or 3.1
 */
const DIFFERENCES = ['x-nullable', 'nullable-enum', 'example', 'nullable-ignored'];

function scalarWithDifferences(input, counts) {
  const doc = structuredClone(input);
  walkSchemas(doc, (node) => {
    if (typeof node['x-nullable'] !== 'boolean') return;
    // In place of x-nullable, as the upgrader writes it; nullable wins.
    const xNullable = node['x-nullable'];
    const hasNullable = typeof node.nullable === 'boolean';
    const entries = Object.entries(node);
    for (const key of Object.keys(node)) delete node[key];
    for (const [key, value] of entries) {
      if (key !== 'x-nullable') node[key] = value;
      else if (!hasNullable && xNullable) node.nullable = true;
    }
    counts['x-nullable']++;
  });
  const out = upgradeFromThreeToThreeOne(doc);
  walkSchemas(out, (node) => {
    const hasNull = (values) => values.includes(null);
    if (Array.isArray(node.type) && node.type.includes('null') && Array.isArray(node.enum) && !hasNull(node.enum)) {
      node.enum.push(null);
      counts['nullable-enum']++;
    } else if (node.nullable === true && Array.isArray(node.enum) && !('type' in node) && !('$ref' in node) && !('allOf' in node)) {
      delete node.nullable;
      if (!hasNull(node.enum)) node.enum.push(null);
      counts['nullable-enum']++;
    }
    if (node.nullable === true) {
      delete node.nullable;
      counts['nullable-ignored']++;
    }
    const last = Array.isArray(node.anyOf) ? node.anyOf[node.anyOf.length - 1] : undefined;
    if ('example' in node && last && JSON.stringify(last) === '{"type":"null"}') {
      const example = node.example;
      delete node.example;
      node.examples = [example];
      counts.example++;
    }
  });
  return out;
}

/**
 * Calls `visit` on every object under `node` that may be a schema: everything
 * but the values of data keywords. Close enough to the upgrader's own path
 * rules for the corpus; a mismatch shows up as an unexplained difference.
 */
function walkSchemas(node, visit, parentKey = '') {
  if (Array.isArray(node)) {
    for (const item of node) if (item && typeof item === 'object') walkSchemas(item, visit, parentKey);
    return;
  }
  if (!node || typeof node !== 'object') return;
  for (const [key, value] of Object.entries(node)) {
    const named = ['properties', 'patternProperties', 'schemas', '$defs'].includes(parentKey);
    if (!named && ['example', 'examples', 'default', 'enum', 'const'].includes(key)) continue;
    if (value && typeof value === 'object') walkSchemas(value, visit, key);
  }
  visit(node);
}

// -- helpers ----------------------------------------------------------------

/**
 * JSON Pointers to the shallowest places two values differ. Object key order
 * is ignored: Scalar's port of `Object.entries` order (integer-like keys
 * first) is a JavaScript engine detail, not part of the upgrade.
 */
function differences(a, b, at = '', out = []) {
  if (a === b) return out;
  const objects = a && b && typeof a === 'object' && typeof b === 'object' && Array.isArray(a) === Array.isArray(b);
  if (!objects || (Array.isArray(a) && a.length !== b.length)) {
    out.push(at);
    return out;
  }
  const keys = new Set([...Object.keys(a), ...Object.keys(b)]);
  const shallow = [...keys].some((k) => !(k in a) || !(k in b));
  if (shallow) {
    out.push(at);
    return out;
  }
  for (const k of keys) differences(a[k], b[k], `${at}/${String(k).replace(/~/g, '~0').replace(/\//g, '~1')}`, out);
  return out;
}

function resolve(doc, pointer) {
  return pointer.split('/').slice(1).reduce((node, raw) => node?.[raw.replace(/~1/g, '/').replace(/~0/g, '~')], doc);
}

function readJson(file) {
  return JSON.parse(fs.readFileSync(file, 'utf8'));
}

// Last, so every declaration above is initialized.
const step = process.argv[2];
if (step === 'corpus') corpus();
else if (step === 'check') await check();
else if (step === 'verify') verifyScalar();
else if (step === 'scalar') writeScalar();
else {
  console.error('usage: node verify.mjs corpus|check|verify|scalar');
  process.exit(2);
}
