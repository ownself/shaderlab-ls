// Independent lightweight physical-source cues, not an HLSL grammar or semantic oracle.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
function mask(source) {
    return source.replace(/\/\*[\s\S]*?\*\/|\/\/[^\r\n]*|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'/g, s => s.replace(/[^\r\n]/g, ' '));
}
function inventory(source) {
    const text = mask(source), markers = [];
    const re = /\b(CGPROGRAM|HLSLPROGRAM|CGINCLUDE|HLSLINCLUDE|ENDCG|ENDHLSL)\b/g;
    for (const m of text.matchAll(re)) markers.push({ start: m.index, length: m[0].length, kind: m[0] });
    const blocks = [], stack = [];
    for (const m of text.matchAll(/\b(Pass|SubShader)\s*\{|[{}]/g)) {
        if (m[0].endsWith('{')) stack.push({ start: m.index, kind: m[1] || 'other' });
        else if (m[0] === '}') { const b = stack.pop(); if (b && b.kind !== 'other') blocks.push({ ...b, end: m.index + 1 }); }
    }
    return { text, markers, blocks };
}
function cues(text, start, length) {
    const result = [], region = text.slice(start, start + length);
    const re = /\b([A-Za-z_]\w*)(?:\s*<[^;{}\n]+>)?\s+([A-Za-z_]\w*)\s*\(/g;
    for (const m of region.matchAll(re)) {
        if (['return', 'else', 'case', 'new', 'define'].includes(m[1]) || ['if', 'for', 'while', 'switch', 'catch'].includes(m[2])) continue;
        const nameStart = start + m.index + m[0].lastIndexOf(m[2]);
        let p = m.index + m[0].length, depth = 1;
        for (; p < region.length && depth; p++) { if (region[p] === '(') depth++; if (region[p] === ')') depth--; }
        if (depth) continue;
        let q = p;
        while (/\s/.test(region[q] || '') && q < region.length) q++;
        if (region[q] === ':') { q++; while (q < region.length && !/[;{}]/.test(region[q])) q++; }
        if (!['{', ';'].includes(region[q])) continue;
        result.push({ start: nameStart, kind: region[q] === '{' ? 'body' : 'prototype', directiveCrossing: /^\s*#/m.test(region.slice(m.index, q)), genericReturn: m[0].includes('<'), upperName: /^[A-Z_0-9]+$/.test(m[2]) });
    }
    return result;
}
module.exports = { mask, inventory, cues };
if (require.main === module) {
    const [dir, ...roots] = process.argv.slice(2);
    const load = n => fs.readFileSync(path.join(dir, n + '.jsonl'), 'utf8').split(/\r?\n/).filter(Boolean).map(JSON.parse);
    const probes = load('probes'), audits = load('audits'), manifests = load('manifest');
    const reports = [];
    for (const file of manifests) {
        const [alias, ...parts] = file.path.split('/');
        const bytes = fs.readFileSync(path.join(roots[+alias], ...parts));
        if (crypto.createHash('sha256').update(bytes).digest('hex') !== file.sha256) throw new Error('Source hash changed');
        const source = new TextDecoder('utf-8', { fatal: true }).decode(bytes), inv = inventory(source);
        const regions = audits.filter(a => a.path === file.path).map(a => a.audit);
        const regionSignals = [], functions = [];
        if (file.extension === '.shader') {
            const starts = inv.markers.filter(m => !m.kind.startsWith('END'));
            for (const m of starts) {
                const region = regions.find(r => r.regionStart === m.start + m.length);
                const end = region && inv.markers.find(e => e.start === region.regionStart + region.regionLength);
                if (!region || !end || end.kind !== (m.kind.startsWith('CG') ? 'ENDCG' : 'ENDHLSL')) regionSignals.push({ start: m.start, category: 'independent-region-boundary' });
                const pass = inv.blocks.filter(b => b.kind === 'Pass' && b.start < m.start && b.end > m.start).sort((a,b)=>b.start-a.start)[0];
                const actualOwner = probes.find(p => p.path === file.path)?.regionOwners?.find(o => o.regionStart === region?.regionStart);
                if (actualOwner && (actualOwner.passStart ?? null) !== (pass?.start ?? null)) regionSignals.push({ start: m.start, category: 'pass-owner-mismatch' });
                if (region && pass && region.regionStart + region.regionLength > pass.end) regionSignals.push({ start: m.start, category: 'region-crosses-physical-pass' });
            }
            if (starts.length !== regions.length) regionSignals.push({ category: 'region-count-mismatch', expected: starts.length, actual: regions.length });
            const probe = probes.find(p => p.path === file.path);
            const passes = inv.blocks.filter(b => b.kind === 'Pass').length;
            if (passes !== (probe?.counts?.['shaderlab.Pass'] || 0)) regionSignals.push({ category: 'pass-count-mismatch', expected: passes, actual: probe?.counts?.['shaderlab.Pass'] || 0 });
        }
        for (const region of regions) {
            const signals = cues(inv.text, region.regionStart, region.regionLength), parsed = region.functions;
            functions.push({ regionStart: region.regionStart, independent: signals.length,
                independentOnly: signals.filter(c => !parsed.some(f => f.nameStart === c.start)),
                parsedOnly: parsed.filter(f => !signals.some(c => c.start === f.nameStart)).map(f => ({ start: f.start, nameStart: f.nameStart, bodyStart: f.bodyStart, length: f.length })),
                directiveCrossing: signals.filter(c => c.directiveCrossing).length,
                genericReturns: signals.filter(c => c.genericReturn).length });
        }
        reports.push({ path: file.path, sha256: file.sha256, regionSignals, functions });
    }
    fs.writeFileSync(path.join(dir, 'independent.jsonl'), reports.map(r=>JSON.stringify(r)).join('\n')+'\n');
    console.log(JSON.stringify({ files: reports.length, boundarySignals: reports.reduce((n,r)=>n+r.regionSignals.length,0), independentOnly: reports.reduce((n,r)=>n+r.functions.reduce((n,f)=>n+f.independentOnly.length,0),0), parsedOnly: reports.reduce((n,r)=>n+r.functions.reduce((n,f)=>n+f.parsedOnly.length,0),0) }));
}
