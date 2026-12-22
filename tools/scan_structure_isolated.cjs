// One child per input file. No shell, no source upload, bounded output and wall time.
// node tools/scan_structure_isolated.cjs <output> <corpus-root> [...]
const fs = require('node:fs');
const path = require('node:path');
const cp = require('node:child_process');
const crypto = require('node:crypto');
const [outputArg, ...rootArgs] = process.argv.slice(2);
if (!outputArg || !rootArgs.length) throw new Error('Expected new output directory and roots');
const output = path.resolve(outputArg), roots = rootArgs.map(r => path.resolve(r));
fs.mkdirSync(output, { recursive: false });
const started = new Date().toISOString(), inputs = [], failures = [], skippedLinks = [];
const sha = file => crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const emit = (name, row) => fs.appendFileSync(path.join(output, name + '.jsonl'), JSON.stringify(row) + '\n');
const dll = path.resolve('tools/ShaderLab.Corpus/bin/Debug/net10.0/ShaderLab.Corpus.dll');
for (const name of ['manifest', 'probes', 'findings', 'audits']) fs.writeFileSync(path.join(output, name + '.jsonl'), '');
const run = { schema: 1, tool: 'scan_structure_isolated.cjs', status: 'running', started, rootAliases: roots.map((_, i) => String(i)), fileDeadlineMs: 15000, maxOutputBytes: 65536, includes: false, macroExpansion: false, seed: null, commit: cp.execFileSync('git', ['rev-parse', 'HEAD'], { encoding: 'utf8' }).trim(), dotnet: cp.execFileSync('dotnet', ['--version'], { encoding: 'utf8' }).trim(), toolSha256: crypto.createHash('sha256').update(fs.readFileSync(dll)).digest('hex') };
const save = () => fs.writeFileSync(path.join(output, 'run.json'), JSON.stringify(run, null, 2));
save();
function enumerate(dir, root, alias) {
    try {
        for (const entry of fs.readdirSync(dir, { withFileTypes: true }).sort((a,b) => a.name < b.name ? -1 : a.name > b.name ? 1 : 0)) {
            const file = path.join(dir, entry.name);
            if (entry.isSymbolicLink()) { skippedLinks.push(alias + '/' + path.relative(root, file).replaceAll('\\', '/')); continue; }
            if (entry.isDirectory()) enumerate(file, root, alias);
            else if (entry.isFile() && /\.(shader|hlsl|cginc|compute|cg)$/i.test(entry.name)) inputs.push({ file, relative: alias + '/' + path.relative(root, file).replaceAll('\\', '/') });
        }
    } catch (error) { failures.push({ category: 'enumeration-failure', rootAlias: alias, code: error.code || error.name }); }
}
for (let i = 0; i < roots.length; i++) enumerate(roots[i], roots[i], String(i));
run.filesEnumerated = inputs.length;
run.skippedLinks = skippedLinks;
if (!inputs.length) failures.push({ category: 'empty-corpus' });
for (const input of inputs) {
    try { input.sha256 = sha(input.file); } catch (error) { failures.push({ path: input.relative, category: 'inventory-read-failure', code: error.code }); }
    emit('inputs', { path: input.relative, sha256: input.sha256 });
}
run.assemblyHashes = fs.readdirSync(path.dirname(dll)).filter(n => n.endsWith('.dll')).sort().map(n => ({ name: n, sha256: sha(path.join(path.dirname(dll), n)) }));
run.runnerSha256 = sha(__filename);
run.toolSourceHashes = ['StructureScan.cs', 'StructureAudit.cs', 'Program.cs', 'ShaderLab.Corpus.csproj', 'packages.lock.json'].map(name => ({ name, sha256: sha(path.join('tools/ShaderLab.Corpus', name)) }));
run.workingDiffSha256 = crypto.createHash('sha256').update(cp.execFileSync('git', ['diff', 'HEAD', '--', 'src/', 'tools/'])).digest('hex');
save();
for (let i = 0; i < inputs.length; i++) {
    const input = inputs[i], child = path.join(output, 'workers', String(i));
    const result = cp.spawnSync('dotnet', [dll, '--structure', '--single-file', '--output', child, input.file], { timeout: 15000, maxBuffer: 65536, windowsHide: true, encoding: 'utf8' });
    let records = [], evidence = {};
    for (const name of ['manifest', 'probes', 'findings', 'audits']) {
        try {
            const rows = fs.readFileSync(path.join(child, name + '.jsonl'), 'utf8').split(/\r?\n/).filter(Boolean).map(JSON.parse);
            for (const row of rows) { row.path = input.relative; emit(name, row); }
            evidence[name] = rows;
            if (name === 'probes') records = rows;
        } catch (error) { failures.push({ path: input.relative, category: 'worker-evidence-missing', evidence: name, code: error.code || error.name }); }
    }
    const validEvidence = records.length === 1 && records[0].status === 'consistency-pass' && evidence.manifest?.length === 1 && evidence.manifest[0].sha256 === input.sha256 && records[0].sha256 === input.sha256 && evidence.audits?.length === records[0].regions && evidence.audits.every(a => a.sha256 === input.sha256) && !evidence.findings?.some(f => f.status === 'environment-failure');
    if (result.status !== 0 || result.error || !validEvidence) {
        const failure = { path: input.relative, category: 'worker-failure', exitCode: result.status, signal: result.signal, errorCode: result.error?.code, status: 'needs-review' };
        failures.push(failure); emit('findings', failure);
        if (!records.length) emit('probes', { path: input.relative, status: result.error?.code === 'ETIMEDOUT' ? 'timeout' : 'process-failure' });
    }
}
// Freeze check again after every worker has finished, not merely immediately after a file read.
const endInputs = [];
for (const input of inputs) {
    try { if (sha(input.file) !== input.sha256) failures.push({ path: input.relative, category: 'input-changed-during-run' }); }
    catch (error) { failures.push({ path: input.relative, category: 'input-unavailable-at-end', code: error.code }); }
}
function endInventory(dir, alias, root) {
    try { for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
        const f = path.join(dir, e.name);
        if (e.isSymbolicLink()) continue;
        if (e.isDirectory()) endInventory(f, alias, root);
        else if (e.isFile() && /\.(shader|hlsl|cginc|compute|cg)$/i.test(e.name)) endInputs.push(alias + '/' + path.relative(root, f).replaceAll('\\', '/'));
    } } catch(error) { failures.push({ category: 'end-enumeration-failure', rootAlias: alias, code: error.code }); }
}
roots.forEach((r,i)=>endInventory(r,String(i),r));
if (JSON.stringify(endInputs.sort()) !== JSON.stringify(inputs.map(i=>i.relative).sort())) failures.push({ category: 'input-inventory-changed' });
for (const failure of failures.filter(f => f.category !== 'worker-failure')) emit('findings', failure);
run.ended = new Date().toISOString(); run.failures = failures.length; run.status = failures.length ? 'incomplete' : 'completed'; save();
console.log(JSON.stringify({ files: inputs.length, failures: failures.length, output }));
process.exitCode = failures.length ? 1 : 0;
