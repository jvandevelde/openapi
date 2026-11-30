// Two steps, run by ../run.sh around the two CLIs:
//
//   node verify.mjs corpus   every 3.0 document we have → out/corpus/<name>.json
//   node verify.mjs check    the CLIs' output in out/{java,csharp}/ against
//                            each other, Scalar, a 3.1 validator, expect.json
//
// The corpus is this tool's fixture plus the explorer's fixtures and
// schema-lab's specs: everything in the repository that is OpenAPI 3.0. It is
// converted to JSON here, by js-yaml, so that both CLIs and Scalar read the
// same bytes and a difference can only come from the upgrade.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import yaml from 'js-yaml';
import Ajv2020 from 'ajv/dist/2020.js';
import { upgradeFromThreeToThreeOne } from '@scalar/openapi-upgrader/3.0-to-3.1';
import { validate } from '@scalar/openapi-parser';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const TOOL = path.resolve(HERE, '..');
const REPO = path.resolve(TOOL, '..');
const OUT = path.join(TOOL, 'out');
const IMPLEMENTATIONS = ['java', 'csharp'];

const step = process.argv[2];
if (step === 'corpus') corpus();
else if (step === 'check') await check();
else {
  console.error('usage: node verify.mjs corpus|check');
  process.exit(2);
}

// -- corpus -----------------------------------------------------------------

function corpus() {
  const sources = [
    ...list(path.join(TOOL, 'fixtures'), 'tool'),
    ...list(path.join(REPO, 'fixtures'), 'explorer'),
    ...list(path.join(REPO, 'schema-lab', 'specs'), 'schema-lab'),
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

function list(dir, prefix) {
  if (!fs.existsSync(dir)) return [];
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

  let rewrites = 0;
  const totals = {};
  for (const name of names) {
    const input = readJson(path.join(OUT, 'corpus', `${name}.json`));
    const [java, csharp] = IMPLEMENTATIONS.map((impl) => readJson(path.join(OUT, impl, `${name}.json`)));
    const [javaReport, csharpReport] = IMPLEMENTATIONS.map((impl) => readJson(path.join(OUT, impl, `${name}.report.json`)));
    const javaNotes = javaReport.notes;

    // 1. The two ports agree, byte for byte once parsed, key order included.
    if (JSON.stringify(java) !== JSON.stringify(csharp)) fail(`${name}: java and csharp output differ`);
    if (JSON.stringify(javaReport) !== JSON.stringify(csharpReport)) fail(`${name}: java and csharp reports differ`);

    // The rule counts agree with the notes: every idiom rewrite is one
    // nullable-allof, and each nullable one is finished by Scalar's 1A rule.
    const rules = javaReport.rules;
    const idiomNotes = javaNotes.filter((n) => n.kind === 'nullable-allof');
    if (rules['nullable-allof'] !== idiomNotes.length) fail(`${name}: nullable-allof counted ${rules['nullable-allof']}, noted ${idiomNotes.length}`);
    const nullableRewrites = idiomNotes.filter((n) => !n.message.includes('not nullable')).length;
    if (rules['nullable-allof-wrapper'] < nullableRewrites) fail(`${name}: ${nullableRewrites} nullable rewrites but nullable-allof-wrapper fired ${rules['nullable-allof-wrapper']} times`);
    for (const [rule, count] of Object.entries(rules)) totals[rule] = (totals[rule] ?? 0) + count;

    // 2. Against Scalar, every difference sits at a place the idiom rule
    //    reported rewriting. Anywhere else, the port must say what Scalar says.
    const scalar = upgradeFromThreeToThreeOne(structuredClone(input));
    fs.writeFileSync(path.join(OUT, 'scalar', `${name}.json`), JSON.stringify(scalar, null, 2));
    const rewritten = javaNotes.filter((n) => n.kind === 'nullable-allof').map((n) => n.path);
    rewrites += rewritten.length;
    for (const at of differences(java, scalar)) {
      if (!rewritten.some((p) => at === p || at.startsWith(`${p}/`))) fail(`${name}: differs from Scalar at ${at || '(root)'}, which no rewrite explains`);
    }
    for (const p of rewritten) {
      if (!differences(java, scalar).some((at) => at === p || at.startsWith(`${p}/`))) fail(`${name}: rewrite reported at ${p} but output equals Scalar's there`);
    }

    // 3. Valid 3.1 wherever Scalar's own output is.
    const [ours, theirs] = await Promise.all([validate(structuredClone(java)), validate(structuredClone(scalar))]);
    if (theirs.valid && !ours.valid) fail(`${name}: Scalar's output validates as 3.1 and ours does not: ${JSON.stringify(ours.errors?.slice(0, 2))}`);
  }
  console.log(`checked ${names.length} documents against Scalar; ${rewrites} idiom rewrites`);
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
  console.log(`\nstrict 2020-12 validation (ajv), A = accepted, R = rejected:\n${report}`);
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
