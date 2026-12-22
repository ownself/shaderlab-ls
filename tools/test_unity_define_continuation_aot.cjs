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
const fs = require('node:fs');
const root = fs.mkdtempSync(require('node:os').tmpdir() + '/source-admission-native-');
const performanceTest = true;
const mode = process.argv[3] || 'symbolic';
for (const dir of ['Assets', 'Packages', 'ProjectSettings']) fs.mkdirSync(path.join(root, dir));
fs.writeFileSync(path.join(root, 'ProjectSettings', 'ProjectVersion.txt'), 'm_EditorVersion: 2022.3.1f1');
const timer = setTimeout(() => { console.error('AOT smoke timeout'); child.kill(); process.exitCode = 1; }, 20000);
(async () => {
  await request('initialize', { rootUri: pathToFileURL(root).href, initializationOptions: { unity: { analysisVariant: { mode } }, workspaceIndex: { roots: [root], strategy: 'onDemand', performanceTest } } }); send('initialized', {});
  const uri = pathToFileURL(path.join(root, 'synthetic.shader')).href;
  const body = "Shader \"X\" { SubShader { Pass { HLSLPROGRAM\nfloat same(){return 1;} float first(){return same();}\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat same(){return 2;} float second(){return same();}\nENDHLSL\n} } }";
  const nl = String.fromCharCode(10), slash = String.fromCharCode(92);
  const macro = '#define FIELDS' + slash + nl + 'float4 a;' + slash + nl + 'float4 b;' + slash + nl + 'float4 c;' + nl;
  const text = body.replaceAll('float same()', macro + 'cbuffer Buffer { float4 before; FIELDS' + nl + 'float after; };' + nl + 'float same()');
  send('textDocument/didOpen', { textDocument: { uri, languageId: 'shaderlab', version: 1, text } });
  const sites = [...text.matchAll(/same/g)].map(m => m.index);
  function pos(offset) { const lines = text.slice(0, offset).split(String.fromCharCode(10)); return {line: lines.length - 1, character: lines.at(-1).length}; }
  function location(offset) { return {uri, range: { start: pos(offset), end: pos(offset + 4) }}; }
  for (const includeDeclaration of [true, false]) for (let i=0; i<4; i++) {
    const query = {textDocument:{uri}, position:pos(sites[i]), context:{includeDeclaration}};
    let status;
    for (let retry=0; retry<100; retry++) {
      status = (await request('workspace/executeCommand', {command:'shaderlab.referenceStatus', arguments:[query]})).result;
      if (status.state !== 'Building') break;
      await new Promise(r=>setTimeout(r,10));
    }
    assert.equal(status.defineContinuationPolicy, 'UnityObjectDefineContinuation');
    const response = await request('textDocument/references', query);
    const owner = i < 2 ? 0 : 2;
    const expected = performanceTest ? sites.slice(owner + (includeDeclaration ? 0 : 1), owner + 2).map(location) : [];
    assert.deepEqual(response.result, expected);
    if (!performanceTest) {
      assert.ok(status.rejectionDetails.some(d=>d.stage === 'sourceAdmission' && d.reason.includes('units='+text.length) && d.reason.includes('limit=32768')));
      assert.ok(!status.rejectionDetails.some(d=>d.stage === 'candidateSelection'));
    }
  }
  await request('shutdown', null); send('exit', null); child.stdin.end();
  console.log('Native source admission exact two-Program matrix: passed; performanceTest=' + performanceTest);
})().catch(error => { console.error(error); process.exitCode = 1; child.kill(); }).finally(() => { clearTimeout(timer); fs.rmSync(root, {recursive:true, force:true}); });
