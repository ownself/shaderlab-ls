// Classify all two-way function discrepancies without serializing source spellings.
const fs = require('node:fs'), path = require('node:path');
const [dir, ...roots] = process.argv.slice(2);
const load = name => fs.readFileSync(path.join(dir, name + '.jsonl'), 'utf8').split(/\r?\n/).filter(Boolean).map(JSON.parse);
const audits = load('audits'), rows = load('independent'), counts = {}, details = [];
for (const row of rows) {
    const [alias, ...parts] = row.path.split('/');
    const source = new TextDecoder('utf-8', { fatal: true }).decode(fs.readFileSync(path.join(roots[+alias], ...parts)));
    const bindings = audits.filter(a => a.path === row.path).flatMap(a => a.audit.bindingTargets);
    for (const region of row.functions) for (const side of ['independentOnly', 'parsedOnly']) for (const cue of region[side]) {
        const nameStart = cue.nameStart ?? cue.start;
        const name = source.slice(nameStart).match(/^\w+/)?.[0] || '';
        let category;
        if (side === 'parsedOnly') category = ['if', 'for', 'while', 'switch'].includes(name) ? 'keyword-misparsed-as-function' : 'parsed-only-macro-or-recovery';
        else {
            const binding = bindings.find(b => b.start === nameStart);
            category = cue.kind === 'prototype' ? (binding ? 'lexical-call-or-macro-cue' : 'prototype-cue-needs-review') : cue.upperName ? 'macro-body-cue' : 'body-cue-needs-review';
        }
        if (category === 'prototype-cue-needs-review') {
            if (/^[A-Z_0-9]+$/.test(name)) category = 'uppercase-declaration-macro-cue';
            else if (name === 'return') category = 'keyword-cross-line-cue';
        }
        counts[category] = (counts[category] || 0) + 1;
        details.push({ path: row.path, sha256: row.sha256, side, category, ...cue });
    }
}
fs.writeFileSync(path.join(dir, 'function-discrepancies.json'), JSON.stringify({ classification: 'signal categories, not defect counts', counts, details }, null, 2));
console.log(JSON.stringify(counts));
