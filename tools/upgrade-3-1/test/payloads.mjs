// Known payloads through three JSON Schema validators, against each upgraded
// fixture. Two steps, run by ../scripts/steps.sh around the Java and .NET
// validators:
//
//   node payloads.mjs prepare   payload files + upgraded documents → out/payloads/cases.json
//   node payloads.mjs check     Ajv here, networknt and JsonSchema.Net from their
//                               results files; every payload must be accepted or
//                               rejected as its file says, by all three
//
// Payload files: test/payloads/<tool|fixtures>/<fixture name>.yaml, a list of
//
//   - schema: /components/schemas/Pet       a JSON Pointer into the document
//     why: what the case shows              optional
//     accept: [payload, ...]
//     reject: [payload, ...]
//     known:                                validator disagreements, each with a reason
//       - { payload: ..., validator: networknt, result: accept, reason: ... }
//
// The tool's own fixture takes its payloads from expect.json (each Account
// property's samples), so they live in one place.
//
// Each case is checked against our upgrade (pass or fail) and against Scalar's
// (a report only: where reading nullable by the letter of 3.0.3 gives a
// different answer). A case's schema is the one at its pointer, with every
// `#/components/schemas/...` $ref rewritten to `#/$defs/...` and the document's
// schemas copied into $defs, so each validator gets the same self-contained
// draft 2020-12 schema.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import yaml from 'js-yaml';
import Ajv2020 from 'ajv/dist/2020.js';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const TOOL = path.resolve(HERE, '..');
const OUT = path.join(TOOL, 'out');
const DIR = path.join(OUT, 'payloads');
const VALIDATORS = ['ajv', 'networknt', 'jsonschema-net'];
const SOURCES = ['ours', 'scalar'];

// -- prepare ----------------------------------------------------------------

function prepare() {
  const files = payloadFiles();
  const cases = [];
  const expectations = [];
  for (const { name, entries } of files) {
    const docs = {
      ours: readJson(path.join(OUT, 'java', `${name}.json`)),
      scalar: readJson(path.join(OUT, 'scalar', `${name}.json`)),
    };
    entries.forEach((entry, index) => {
      const payloads = [...(entry.accept ?? []), ...(entry.reject ?? [])];
      const expected = [...(entry.accept ?? []).map(() => true), ...(entry.reject ?? []).map(() => false)];
      if (!payloads.length) throw new Error(`${name} ${entry.schema}: no payloads`);
      for (const source of SOURCES) {
        const id = caseId(name, source, index, entry.schema);
        cases.push({ id, schema: caseSchema(docs[source], entry.schema, `${name} (${source})`), payloads });
      }
      expectations.push({ name, index, pointer: entry.schema, why: entry.why, payloads, expected, known: entry.known ?? [] });
    });
  }
  fs.rmSync(DIR, { recursive: true, force: true });
  fs.mkdirSync(DIR, { recursive: true });
  fs.writeFileSync(path.join(DIR, 'cases.json'), JSON.stringify(cases, null, 2));
  fs.writeFileSync(path.join(DIR, 'expectations.json'), JSON.stringify(expectations, null, 2));
  const count = expectations.reduce((n, e) => n + e.payloads.length, 0);
  console.log(`payloads: ${count} in ${expectations.length} cases, from ${files.length} fixtures`);
}

/** Every payload file, plus the tool fixture's cases from expect.json; each must name a corpus document. */
function payloadFiles() {
  const files = [];
  for (const prefix of ['tool', 'fixtures']) {
    const dir = path.join(HERE, 'payloads', prefix);
    if (!fs.existsSync(dir)) continue;
    for (const file of fs.readdirSync(dir).filter((f) => f.endsWith('.yaml')).sort()) {
      const name = `${prefix}~${file.replace(/\.yaml$/, '')}`;
      if (!fs.existsSync(path.join(OUT, 'corpus', `${name}.json`))) throw new Error(`payloads/${prefix}/${file}: no corpus document ${name}`);
      files.push({ name, entries: yaml.load(fs.readFileSync(path.join(dir, file), 'utf8')) });
    }
  }
  const expect = readJson(path.join(HERE, 'expect.json'));
  const name = `tool~${expect.fixture.replace(/\.(ya?ml|json)$/, '')}`;
  files.unshift({
    name,
    entries: Object.entries(expect.properties).map(([prop, want]) => {
      const sample = expect.samples[want.kind];
      const accept = [sample.valid, ...(want.accepts ?? [])];
      const reject = [sample.junk];
      (want.null === 'accept' ? accept : reject).push(null);
      return { schema: `/components/schemas/Account/properties/${prop}`, why: `expect.json: null ${want.null}`, accept, reject };
    }),
  });
  return files;
}

/** The schema at `pointer`, self-contained: the document's schemas in $defs, refs rewritten to them. */
function caseSchema(doc, pointer, label) {
  const target = resolve(doc, pointer);
  if (target === undefined) throw new Error(`${label}: nothing at ${pointer}`);
  const rewrite = (node) => {
    if (Array.isArray(node)) return node.map(rewrite);
    if (!node || typeof node !== 'object') return node;
    const out = {};
    for (const [key, value] of Object.entries(node)) {
      if (key === '$ref' && typeof value === 'string') {
        if (!value.startsWith('#/components/schemas/')) throw new Error(`${label}: a $ref outside components/schemas: ${value}`);
        out[key] = `#/$defs/${value.slice('#/components/schemas/'.length)}`;
      } else {
        out[key] = rewrite(value);
      }
    }
    return out;
  };
  const schema = typeof target === 'boolean' ? { allOf: [target] } : rewrite(target);
  return {
    $schema: 'https://json-schema.org/draft/2020-12/schema',
    ...schema,
    $defs: { ...(schema.$defs ?? {}), ...rewrite(doc.components?.schemas ?? {}) },
  };
}

// -- check ------------------------------------------------------------------

function check() {
  const cases = readJson(path.join(DIR, 'cases.json'));
  const expectations = readJson(path.join(DIR, 'expectations.json'));
  const results = { ajv: runAjv(cases) };
  for (const validator of VALIDATORS.slice(1)) results[validator] = readJson(path.join(DIR, `${validator}.json`));

  const failures = [];
  const fail = (message) => failures.push(message);
  const differences = []; // Scalar's upgrade: payloads whose answer changes
  let checked = 0;
  let knownUsed = 0;
  const perFixture = new Map();
  for (const e of expectations) {
    const row = perFixture.get(e.name) ?? { cases: 0, payloads: 0, scalarWrong: 0, scalarErrors: 0 };
    row.cases++;
    row.payloads += e.payloads.length;
    for (const source of SOURCES) {
      const id = caseId(e.name, source, e.index, e.pointer);
      e.payloads.forEach((payload, i) => {
        const want = e.expected[i];
        const answers = VALIDATORS.map((v) => {
          const r = results[v][id];
          return typeof r === 'string' ? r : r[i] ? 'accept' : 'reject';
        });
        if (source === 'scalar') {
          // Wrong: a validator that loads the schema gives the other answer.
          // Won't load: no validator answers wrongly, but one can't load it.
          const wrong = answers.some((a) => a === (want ? 'reject' : 'accept'));
          const errors = answers.some((a) => a.startsWith('error'));
          if (wrong) row.scalarWrong++;
          else if (errors) row.scalarErrors++;
          if (wrong || errors) differences.push(`${e.name} ${e.pointer} ${JSON.stringify(payload)}: expected ${want ? 'accept' : 'reject'}; Scalar's upgrade gets ${VALIDATORS.map((v, k) => `${v} ${short(answers[k])}`).join(', ')}`);
          return;
        }
        checked++;
        VALIDATORS.forEach((v, k) => {
          if (answers[k] === (want ? 'accept' : 'reject')) return;
          const known = e.known.find((n) => n.validator === v && n.result === answers[k] && JSON.stringify(n.payload) === JSON.stringify(payload));
          if (known) {
            knownUsed++;
            return;
          }
          fail(`${e.name} ${e.pointer} ${JSON.stringify(payload)}: ${v} says ${short(answers[k])}, want ${want ? 'accept' : 'reject'}`);
        });
      });
    }
    perFixture.set(e.name, row);
  }
  // A known disagreement that no longer happens is stale.
  for (const e of expectations) {
    for (const n of e.known) {
      const i = e.payloads.findIndex((p) => JSON.stringify(p) === JSON.stringify(n.payload));
      const r = results[n.validator]?.[caseId(e.name, 'ours', e.index, e.pointer)];
      const got = i < 0 || typeof r === 'string' ? undefined : r[i] ? 'accept' : 'reject';
      if (got !== n.result) fail(`${e.name} ${e.pointer}: known ${n.validator} result ${n.result} for ${JSON.stringify(n.payload)} no longer happens (${n.reason})`);
    }
  }

  const rows = [...perFixture].map(([name, r]) => `| ${name.replace('~', '/')} | ${r.cases} | ${r.payloads} | ${r.scalarWrong || '—'} | ${r.scalarErrors || '—'} |`);
  const report = [
    `| fixture | schemas | payloads | Scalar's upgrade: other answer | Scalar's upgrade: won't load |`,
    '|---|---|---|---|---|',
    ...rows,
  ].join('\n');
  fs.writeFileSync(path.join(DIR, 'report.md'), `${report}\n\nScalar's upgrade, payload by payload:\n\n${differences.map((d) => `- ${d}`).join('\n')}\n`);
  console.log(`\npayloads through ${VALIDATORS.join(', ')}:\n${report}`);
  console.log(`\n${checked} payloads × ${VALIDATORS.length} validators on our upgrade; ${knownUsed} known validator difference(s) used`);
  const total = (key) => [...perFixture.values()].reduce((n, r) => n + r[key], 0);
  console.log(`Scalar's upgrade: ${total('scalarWrong')} payload(s) get the other answer, ${total('scalarErrors')} more a schema a validator won't load; see out/payloads/report.md`);
  if (failures.length) {
    console.log(`\n${failures.length} failure(s):`);
    for (const f of failures.slice(0, 50)) console.log(`  ✗ ${f}`);
    process.exit(1);
  }
  console.log('payload checks passed');
}

/** Ajv, draft 2020-12, formats as annotations. Ajv knows OpenAPI's `nullable` as an extension; only Scalar's output still has it. */
function runAjv(cases) {
  const results = {};
  for (const c of cases) {
    const ajv = new Ajv2020({ strict: false, validateFormats: false, allErrors: false });
    try {
      const validate = ajv.compile(c.schema);
      results[c.id] = c.payloads.map((p) => validate(p));
    } catch (error) {
      results[c.id] = `error: ${error.message}`;
    }
  }
  return results;
}

// Unique per entry: a file may list the same schema twice.
const caseId = (name, source, index, pointer) => `${name}|${source}|${index}|${pointer}`;

const short = (answer) => (answer.startsWith('error') ? `error (${answer.slice(7, 70)})` : answer);

function resolve(doc, pointer) {
  return pointer.split('/').slice(1).reduce((node, raw) => node?.[raw.replace(/~1/g, '/').replace(/~0/g, '~')], doc);
}

function readJson(file) {
  return JSON.parse(fs.readFileSync(file, 'utf8'));
}

const step = process.argv[2];
if (step === 'prepare') prepare();
else if (step === 'check') check();
else {
  console.error('usage: node payloads.mjs prepare|check');
  process.exit(2);
}
