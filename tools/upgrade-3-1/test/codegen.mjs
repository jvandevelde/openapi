// Reads the Account model that openapi-generator wrote for each upgraded
// fixture (ours and Scalar's; ../scripts/steps.sh generates them) and checks what a Java
// or C# client would actually get for each property: whether it is nullable,
// and whether it is typed with the referenced component or with a model the
// generator had to synthesize.
//
// The regexes are schema-lab's (harness/extract.mjs): the generators'
// templates are regular enough that a parser would add a toolchain and nothing
// else.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const OUT = path.resolve(HERE, '..', 'out', 'codegen');
const expect = JSON.parse(fs.readFileSync(path.join(HERE, 'expect.json'), 'utf8'));

// What each kind of reference should be typed as. A list or dictionary
// component is inlined by the generators, so its element type is the check.
const TYPES = {
  java: { address: /^Address$/, status: /^Status$/, list: /^List<Address>$/, map: /^Map<String, Address>$/, text: /^String$/ },
  csharp: { address: /^Address\??$/, status: /^Status\??$/, list: /^List<Address>\??$/, map: /^Dictionary<string, Address>\??$/, text: /^string\??$/ },
};
// Real composition, a reference to an alias component, or an inline enum: what
// the generator names these is its own business, so only nullability is checked.
const TYPE_UNCHECKED = new Set(['objTwoStructural', 'objViaAlias', 'objTypedWrapperInline', 'enumInlineNullable', 'enumUntypedNullable']);

const failures = [];
const rows = [];
const results = {};
for (const source of ['ours', 'scalar']) {
  for (const lang of ['java', 'csharp']) {
    results[`${source} ${lang}`] = (lang === 'java' ? extractJava : extractCsharp)(path.join(OUT, `${source}-${lang}`));
  }
}

for (const [prop, want] of Object.entries(expect.properties)) {
  const cells = [];
  for (const source of ['ours', 'scalar']) {
    for (const lang of ['java', 'csharp']) {
      const got = results[`${source} ${lang}`][prop];
      if (!got) {
        cells.push('—');
        if (source === 'ours') failures.push(`${lang} ${prop}: no property in the generated Account`);
        continue;
      }
      const nullableOk = got.nullable === (want.null === 'accept');
      const typeOk = TYPE_UNCHECKED.has(prop) || TYPES[lang][want.kind].test(got.bare);
      cells.push(`\`${got.shown}\` ${nullableOk && typeOk ? '✓' : '✗'}`);
      if (source !== 'ours') continue;
      if (!nullableOk) failures.push(`${lang} ${prop}: ${got.shown} is ${got.nullable ? '' : 'not '}nullable, want null ${want.null}`);
      if (!typeOk) failures.push(`${lang} ${prop}: ${got.shown} is not typed with the referenced ${want.kind}`);
    }
  }
  rows.push(`| \`${prop}\` | ${want.null} | ${cells.join(' | ')} |`);
}

const report = [
  '| property | null should be | ours: java | ours: csharp | Scalar: java | Scalar: csharp |',
  '|---|---|---|---|---|---|',
  ...rows,
].join('\n');
fs.writeFileSync(path.join(OUT, 'report.md'), `${report}\n`);
console.log(`\ngenerated Account types (openapi-generator java, csharp):\n${report}`);
if (failures.length) {
  console.log(`\n${failures.length} failure(s):`);
  for (const f of failures) console.log(`  ✗ ${f}`);
  process.exit(1);
}
console.log('\ncodegen checks passed');

// okhttp-gson annotates each field @Nullable or @Nonnull.
function extractJava(dir) {
  const text = fs.readFileSync(find(dir, 'Account.java'), 'utf8');
  const props = {};
  for (const m of text.matchAll(/((?:^[ \t]*@[\w.]+(?:\([^)]*\))?[ \t]*\n)*)^[ \t]*private\s+(.+?)\s+(\w+)\s*(?:=[^;]*)?;/gm)) {
    const [, annotations, type, name] = m;
    if (/^[A-Z_]+$/.test(name)) continue;
    const nullable = /\.Nullable\b|@Nullable\b/.test(annotations);
    const nonnull = /\.Nonnull\b|@Nonnull\b/.test(annotations);
    props[name] = { bare: type, shown: `${nullable ? '@Nullable ' : nonnull ? '@Nonnull ' : ''}${type}`, nullable };
  }
  return props;
}

// generichost writes `public Address? Obj1B { get; set; }`; the trailing ? is
// the nullability.
function extractCsharp(dir) {
  const text = fs.readFileSync(find(dir, 'Account.cs'), 'utf8');
  const props = {};
  for (const m of text.matchAll(/^[ \t]*public\s+(?!class|enum|static|override|virtual|partial)(.+?)\s+(\w+)\s*\{\s*get/gm)) {
    const [, type, name] = m;
    props[name[0].toLowerCase() + name.slice(1)] = { bare: type, shown: type, nullable: /\?$/.test(type) };
  }
  return props;
}

function find(dir, file) {
  for (const entry of fs.readdirSync(dir, { withFileTypes: true, recursive: true })) {
    if (entry.isFile() && entry.name === file && /[\\/]model[\\/]?/i.test(entry.parentPath ?? entry.path)) {
      return path.join(entry.parentPath ?? entry.path, entry.name);
    }
  }
  throw new Error(`no ${file} under ${dir}`);
}
