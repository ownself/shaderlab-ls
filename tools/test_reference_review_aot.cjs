// Synthetic exact-range smoke; starts and stops only its own child.
const { spawn } = require('node:child_process');
const assert = require('node:assert/strict');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const child = spawn(path.resolve(process.argv[2] || 'artifacts/reference-review-aot/ShaderLab.LanguageServer.exe'), [], { stdio: ['pipe', 'pipe', 'inherit'] });
let buffer = Buffer.alloc(0), id = 0;
const pending = new Map();
child.stdout.on('data', data => {
  buffer = Buffer.concat([buffer, data]);
  while (true) {
    const split = buffer.indexOf('\r\n\r\n');
    if (split < 0) return;
    const length = Number(/Content-Length: (\d+)/i.exec(buffer.subarray(0, split).toString())[1]);
    if (buffer.length < split + 4 + length) return;
    const message = JSON.parse(buffer.subarray(split + 4, split + 4 + length));
    buffer = buffer.subarray(split + 4 + length);
    if (pending.has(message.id)) { pending.get(message.id)(message); pending.delete(message.id); }
  }
});
function send(method, params, request) {
  const data = Buffer.from(JSON.stringify({ jsonrpc: '2.0', method, params, ...(request ? { id: request } : {}) }));
  child.stdin.write(`Content-Length: ${data.length}\r\n\r\n`); child.stdin.write(data);
}
function request(method, params) {
  return new Promise(resolve => { const key = ++id; pending.set(key, resolve); send(method, params, key); });
}
const timer = setTimeout(() => { console.error('AOT smoke timeout'); child.kill(); process.exitCode = 1; }, 20000);
(async () => {
  await request('initialize', {}); send('initialized', {});
  const uri = pathToFileURL(path.resolve('synthetic-reference-review.hlsl')).href;
  send('textDocument/didOpen', { textDocument: { uri, languageId: 'hlsl', version: 1, text: 'float f(float x){return x;}' } });
  const result = await request('textDocument/references', { textDocument: { uri }, position: { line: 0, character: 14 }, context: { includeDeclaration: true } });
  assert.deepEqual(result.result, [14, 24].map(start => ({ uri, range: { start: { line: 0, character: start }, end: { line: 0, character: start + 1 } } })));
  await request('shutdown', null); send('exit', null); child.stdin.end();
  console.log('AOT exact local references: passed');
})().catch(error => { console.error(error); process.exitCode = 1; child.kill(); }).finally(() => clearTimeout(timer));
