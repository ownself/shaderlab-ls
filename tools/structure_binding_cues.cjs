// Narrow independent expected-use denominator. No source spellings emitted.
const fs = require('node:fs'), path = require('node:path'), { mask } = require('./structure_independent.cjs');
const [dir, ...roots] = process.argv.slice(2);
const rows = fs.readFileSync(path.join(dir,'audits.jsonl'),'utf8').split(/\r?\n/).filter(Boolean).map(JSON.parse);
const probes = [], skipped = {};
for (const row of rows) {
    const [alias,...parts] = row.path.split('/');
    const text = mask(new TextDecoder('utf-8',{fatal:true}).decode(fs.readFileSync(path.join(roots[+alias],...parts))));
    for (const f of row.audit.functions) {
        if (f.bodyStart === null) continue;
        const head = text.slice(f.start,f.bodyStart), body = text.slice(f.bodyStart,f.start+f.length);
        if (/^\s*#/m.test(head+body) || row.audit.unknowns.some(u=>u.start>=f.start&&u.start<f.start+f.length)) { skipped.recoveredOrConditional = (skipped.recoveredOrConditional||0)+1;continue; }
        const matches=[...head.matchAll(/\b(?:float[1-4]?|half[1-4]?|int[1-4]?|uint[1-4]?|bool)\s+([A-Za-z_]\w*)\s*(?=[,):])/g)];
        for (const m of matches) {
            const name=m[1], declaration=f.start+m.index+m[0].lastIndexOf(name);
            if (declaration===f.nameStart) continue;
            const occurrences=[...body.matchAll(new RegExp('\\b'+name+'\\b','g'))];
            // Reject same-spelling declarations and potential member spellings, not just choose the binder's answer.
            if (new RegExp('\\b[A-Za-z_]\\w*\\s+'+name+'\\b').test(body.replace(/\breturn\s+/g,''))) { skipped.ambiguousDeclaration=(skipped.ambiguousDeclaration||0)+1;continue; }
            for (const use of occurrences) {
                if (/\.\s*$/.test(body.slice(0,use.index))) continue;
                const start=f.bodyStart+use.index, actual=row.audit.bindingTargets.find(b=>b.start===start);
                const targets=actual?.targets.map(t=>t.start)||[];
                probes.push({path:row.path,sha256:row.sha256,start,expected:declaration,actual:targets,status:targets.length===1&&targets[0]===declaration?'lexical-cue-match':targets.length?'different-target':'missing-binding'});
            }
        }
    }
}
const counts={};for(const p of probes)counts[p.status]=(counts[p.status]||0)+1;
fs.writeFileSync(path.join(dir,'binding-cues.json'),JSON.stringify({basis:'independent narrow scalar/vector parameter use cues; no directives/Unknown; not full HLSL proof',counts,skipped,probes},null,2));
console.log(JSON.stringify({counts,skipped}));
