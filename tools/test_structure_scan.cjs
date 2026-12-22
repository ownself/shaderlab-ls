// Deterministic tool checks; synthetic sources only, no commercial input.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const cp = require('node:child_process');
const root = fs.mkdtempSync(path.join(os.tmpdir(), 'shader-structure-'));
const runner = path.resolve('tools/scan_structure_isolated.cjs');
const load = (dir, name) => fs.readFileSync(path.join(dir, name + '.jsonl'), 'utf8').split(/\r?\n/).filter(Boolean).map(JSON.parse);
const scan = (out, inputs) => cp.spawnSync(process.execPath, [runner, out, inputs], { encoding: 'utf8', timeout: 60000 });
try {
    const output = path.join(root, 'fixtures');
    assert.equal(scan(output, path.resolve('tools/validation-fixtures/structure')).status, 0);
    const audits = load(output, 'audits');
    const scopeSource = fs.readFileSync('tools/validation-fixtures/structure/pass-isolation.shader', 'utf8');
    const scopes = audits.filter(x => x.path.endsWith('/pass-isolation.shader'));
    assert.equal(scopes.length, 2);
    let exact = 0;
    for (const { audit } of scopes) {
        assert.equal(audit.foreignCandidates, 0); assert.equal(audit.localScopeEscapes, 0);
        const start = audit.regionStart, end = start + audit.regionLength;
        const text = scopeSource.slice(start, end);
        const firstParameter = start + text.indexOf('float p') + 'float '.length;
        const local = start + text.indexOf('float local') + 'float '.length;
        const shared = start + text.indexOf('float shared') + 'float '.length;
        for (const binding of audit.bindingTargets) {
            const spelling = scopeSource.slice(binding.start, binding.start + binding.length);
            let expected;
            if (spelling === 'shared') expected = shared;
            else if (spelling === 'local') expected = local;
            else if (spelling === 'p') {
                const inner = text.indexOf('{ float p');
                const innerStart = inner < 0 ? -1 : start + inner;
                expected = innerStart >= 0 && binding.start > innerStart && binding.start < start + text.indexOf('}', inner) ? innerStart + '{ float '.length : firstParameter;
            } else continue;
            assert.deepEqual(binding.targets.map(t => t.start), [expected]); exact++;
            assert(binding.targets.every(t => t.start >= start && t.start < end));
        }
    }
    // Six expression uses in Pass 1, three in Pass 2; declarations are not binding probes.
    assert.equal(exact, 9);
    const { inventory, cues } = require('./structure_independent.cjs');
    const physical = inventory(scopeSource);
    assert.equal(physical.markers.length, 4); assert.equal(physical.blocks.filter(b => b.kind === 'Pass').length, 2);
    assert.deepEqual(inventory('Pass { HLSLPROGRAM\nENDCG\n} Pass { CGPROGRAM\n').markers.map(m => m.kind), ['HLSLPROGRAM', 'ENDCG', 'CGPROGRAM']);
    assert.equal(inventory('// HLSLPROGRAM\n"ENDHLSL"\nHLSLPROGRAM\nENDHLSL').markers.length, 2);
    assert.equal(cues('Texture2D<float4> Build();', 0, 26)[0].genericReturn, true);
    const conditionalCast = audits.find(x => x.path.endsWith('/conditional-cast-default.hlsl')).audit;
    assert.equal(conditionalCast.orphanBlocks.length, 0);
    assert.equal(conditionalCast.functions[0].parameterSymbols, 1);
    const interpolation = audits.find(x => x.path.endsWith('/interpolation-modifier.hlsl')).audit;
    assert.equal(interpolation.orphanBlocks.length, 0);
    const keywordRecovery = audits.find(x => x.path.endsWith('/keyword-function-recovery.hlsl')).audit;
    assert.equal(keywordRecovery.functions.length, 1);
    const macro = audits.find(x => x.path.endsWith('/macro-prefix.hlsl')).audit;
    assert.equal(macro.functions.length, 1);
    assert.equal(macro.functions.filter(f => f.bodyStart !== null).length, 1);
    const conditional = audits.find(x => x.path.endsWith('/conditional-signature.hlsl')).audit;
    assert.equal(conditional.orphanBlocks.length, 1);
    const defaults = audits.find(x => x.path.endsWith('/default-parameter.hlsl')).audit;
    assert.equal(defaults.orphanBlocks.length, 0);
    assert.equal(defaults.functions[0].completeSignature, false); // Structure survives; signature metadata explicitly degrades.
    const voidFunction = audits.find(x => x.path.endsWith('/void-parameter.hlsl')).audit.functions[0];
    assert.equal(voidFunction.namedParameterNodes, 0); assert.equal(voidFunction.parameterSymbols, 0);
    const faults = path.join(root, 'faults'); fs.mkdirSync(faults);
    fs.writeFileSync(path.join(faults, 'a-oversize.hlsl'), ' '.repeat(4 * 1024 * 1024 + 1));
    fs.writeFileSync(path.join(faults, 'b-valid.hlsl'), 'float Good(float p) { return p; }');
    const faultOutput = path.join(root, 'fault-output');
    assert.equal(scan(faultOutput, faults).status, 1);
    const probes = load(faultOutput, 'probes');
    assert.equal(probes.length, 2); assert.equal(probes[0].status, 'failure'); assert.equal(probes[1].status, 'consistency-pass');
    assert.equal(JSON.parse(fs.readFileSync(path.join(faultOutput, 'run.json'))).status, 'incomplete');
    const missingOutput = path.join(root, 'missing-output');
    assert.equal(scan(missingOutput, path.join(root, 'absent')).status, 1);
    assert.equal(JSON.parse(fs.readFileSync(path.join(missingOutput, 'run.json'))).status, 'incomplete');
    console.log(JSON.stringify({ status: 'passed', syntheticExactBindings: exact, checks: ['two-pass-isolation', 'shadowing', 'conditional-orphan-evidence', 'simple-default-parameter-structure', 'void-parameter-not-missing', 'oversize-worker-failure-continues', 'enumeration-failure-incomplete', 'physical-boundary-inventory', 'generic-return-cue', 'conditional-cast-recovery-evidence', 'interpolation-recovery-evidence', 'keyword-function-false-positive-evidence', 'macro-prefix-survival'] }));
} finally { fs.rmSync(root, { recursive: true, force: true }); }
