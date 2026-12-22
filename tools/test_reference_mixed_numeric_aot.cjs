// Public synthetic exact-range smoke. Own child only; no project inventory.
const { spawn } = require('node:child_process');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const root = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'references-followup-native-'));
const child = spawn(path.resolve(process.argv[2] || 'artifacts/references-batch-candidate/ShaderLab.LanguageServer.exe'), [], { stdio: ['pipe', 'pipe', 'inherit'] });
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
const timer = setTimeout(() => { console.error('Native numeric timeout'); child.kill(); process.exitCode = 1; }, 60000);
(async () => {
  const header = 'half3 Adjust(half3 x){return x;} half2 Adjust(half2 x){return x;}';
  const pass = 'Pass { HLSLPROGRAM\n#include "shared.hlsl"\nhalf3 a(half3 v,half s){half3 local=v; return Adjust((v*1.5+0.5)*(v*v))+Adjust(local);}\nhalf2 b(half2 v){return Adjust(v*v);}\nENDHLSL\n}';
  const text = 'Shader "X" { SubShader {' + pass + pass + '}}';
  const uri = pathToFileURL(path.join(root, 'main.shader')).href;
  const headerUri = pathToFileURL(path.join(root, 'shared.hlsl')).href;
  fs.writeFileSync(path.join(root, 'shared.hlsl'), header);
  fs.writeFileSync(path.join(root, 'main.shader'), text);
  const position = (source, offset) => { const lines = source.slice(0, offset).split('\n'); return {line: lines.length - 1, character: lines.at(-1).length}; };
  const location = (uri, source, offset) => ({uri, range:{start:position(source,offset), end:position(source,offset+6)}});
  const calls = [...text.matchAll(/Adjust/g)].map(m => m.index);
  const sets = [[location(headerUri, header, header.indexOf('Adjust')), ...[0,1,3,4].map(i => location(uri,text,calls[i]))],
    [location(headerUri, header, header.lastIndexOf('Adjust')), ...[2,5].map(i => location(uri,text,calls[i]))]];
  const canonical = values => values.map(x => JSON.stringify(x)).sort();
  await request('initialize', {initializationOptions:{includes:{projectRoot:root},workspaceIndex:{roots:[root],strategy:'onDemand',performanceTest:true}}});
  send('initialized', {});
  send('textDocument/didOpen', {textDocument:{uri,languageId:'shaderlab',version:1,text}});
  let checked = 0;
  for (const set of sets) for (const anchor of set) for (const includeDeclaration of [false,true]) {
    const query = {textDocument:{uri:anchor.uri},position:anchor.range.start,context:{includeDeclaration}};
    const expected = canonical(includeDeclaration ? set : set.slice(1));
    let actual;
    for (let attempt=0; attempt<100; attempt++) {
      const response = await request('textDocument/references',query);
      assert.ok(!response.error, JSON.stringify(response));
      actual = canonical(response.result);
      if (JSON.stringify(actual) === JSON.stringify(expected)) break;
      await new Promise(resolve => setTimeout(resolve,10));
    }
    assert.deepEqual(actual,expected); checked++;
  }
  await request('shutdown', null); send('exit', null); child.stdin.end();
  console.log(`Native mixed-half/header/two-Program exact sets: ${checked} passed`);
})().catch(error => { console.error(error); process.exitCode=1; child.kill(); }).finally(() => {clearTimeout(timer);fs.rmSync(root,{recursive:true,force:true});});
