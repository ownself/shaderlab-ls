// Exact URI/UTF-16 oracle runner. Manifest is local input, never infer expected
// references by spelling. Do not commit private manifests or commercial source.
const fs = require('fs');
const cp = require('child_process');
const { pathToFileURL } = require('url');
const [exe, manifestPath] = process.argv.slice(2);
if (!exe || !manifestPath) throw new Error('Usage: node tools/check_reference_matrix.cjs <server> <manifest.json>');
const manifest = JSON.parse(fs.readFileSync(manifestPath, 'utf8'));
if (!manifest.cases?.length) throw new Error('Manifest must contain nonempty cases');
const child = cp.spawn(exe, [], { stdio: ['pipe', 'pipe', 'pipe'] });
let buffer = Buffer.alloc(0), nextId = 0;
const waiting = new Map();
function send(message) {
    const body = Buffer.from(JSON.stringify({ jsonrpc: '2.0', ...message }));
    child.stdin.write(`Content-Length: ${body.length}\r\n\r\n`); child.stdin.write(body);
}
function request(method, params) {
    return new Promise((resolve, reject) => {
        const id = ++nextId;
        const timer = setTimeout(() => { waiting.delete(id); reject(new Error(`Request timeout: ${method}`)); }, manifest.requestTimeoutMs || 30000);
        waiting.set(id, { resolve, reject, timer }); send({ id, method, params });
    });
}
child.stdout.on('data', chunk => {
    buffer = Buffer.concat([buffer, chunk]);
    for (;;) {
        const end = buffer.indexOf('\r\n\r\n'); if (end < 0) return;
        const header = /Content-Length: (\d+)/i.exec(buffer.subarray(0, end).toString());
        if (!header) throw new Error('Invalid LSP header');
        const length = Number(header[1]); if (buffer.length < end + 4 + length) return;
        const message = JSON.parse(buffer.subarray(end + 4, end + 4 + length));
        buffer = buffer.subarray(end + 4 + length);
        const item = waiting.get(message.id);
        if (item) { waiting.delete(message.id); clearTimeout(item.timer); item.resolve(message); }
    }
});
child.stderr.resume();
child.on('exit', code => {
    for (const item of waiting.values()) { clearTimeout(item.timer); item.reject(new Error(`Server exited: ${code}`)); }
    waiting.clear();
});
function key(location) {
    const { start, end } = location.range;
    return `${location.uri}|${start.line}:${start.character}-${end.line}:${end.character}`;
}
function exact(actual, expected) {
    if (!Array.isArray(actual)) return false;
    const a = actual.map(key).sort(), b = expected.map(key).sort();
    // Duplicates fail rather than disappearing under Set conversion.
    return new Set(a).size === a.length && a.length === b.length && a.every((value, i) => value === b[i]);
}
(async () => {
    await request('initialize', { rootUri: manifest.rootUri, capabilities: {}, initializationOptions: manifest.initializationOptions });
    send({ method: 'initialized', params: {} });
    for (const file of manifest.files) {
        const uri = pathToFileURL(file).href;
        send({ method: 'textDocument/didOpen', params: { textDocument: { uri, languageId: 'shaderlab', version: 1, text: fs.readFileSync(file, 'utf8') } } });
    }
    if (manifest.waitMs) await new Promise(resolve => setTimeout(resolve, manifest.waitMs));
    let passed = 0;
    for (const test of manifest.cases) {
        if (!Array.isArray(test.expected)) throw new Error(`Missing explicit oracle: ${test.id}`);
        const attempts = [];
        let ok = false;
        for (let i = 0; i < (manifest.maximumAttempts || 1); i++) {
            const answer = await request('textDocument/references', test.params);
            ok = !answer.error && exact(answer.result, test.expected);
            attempts.push({ exact: ok, count: answer.result?.length, error: answer.error });
            if (ok) break;
        }
        // Only after the case: status must not prewarm its first reference query.
        const status = (await request('workspace/executeCommand', { command: 'shaderlab.referenceStatus', arguments: [test.params] })).result;
        console.log(JSON.stringify({ id: test.id, passed: ok, attempts, state: status?.state, gaps: status?.gaps, details: status?.rejectionDetails }));
        if (ok) passed++;
    }
    console.log(JSON.stringify({ total: manifest.cases.length, passed, failed: manifest.cases.length - passed, waitMs: manifest.waitMs || 0, maximumAttempts: manifest.maximumAttempts || 1 }));
    process.exitCode = passed === manifest.cases.length ? 0 : 1;
    await request('shutdown', null); send({ method: 'exit' }); child.stdin.end();
})().catch(error => { console.error(error); process.exitCode = 1; child.kill(); });
