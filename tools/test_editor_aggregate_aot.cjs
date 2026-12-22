// Synthetic exact-range smoke; starts and stops only its own child.
const { spawn } = require('node:child_process');
const assert = require('node:assert/strict');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const fs = require('node:fs');
const os = require('node:os');
const root = fs.mkdtempSync(path.join(os.tmpdir(), 'editor-variant-native-'));
const child = spawn(path.resolve(process.argv[2] || 'artifacts/editor-aggregate-candidate/ShaderLab.LanguageServer.exe'), [], { stdio: ['pipe', 'pipe', 'inherit'] });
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
const timer = setTimeout(() => { console.error('AOT smoke timeout'); child.kill(); process.exitCode = 1; }, 60000);
(async () => {
  const header = "struct AggregateData { float x; float y; };\nstatic const AggregateData data = {1,2};\nstatic const float table[2][2] = {{1,2},{3,4}}, other[2][2] = {{5,6},{7,8}};\n#if defined(INSTANCING_ON)\n#define UNITY_INSTANCING_ENABLED 1\n#endif\n#if defined(UNITY_INSTANCING_ENABLED) && SHADER_TARGET < 30\n#error derived target\n#endif\n#if defined(DOTS_INSTANCING_ON) && SHADER_TARGET < 45\n#error target\n#endif\n#if defined(PROCEDURAL_INSTANCING_ON) && !defined(UNITY_INSTANCING_PROCEDURAL_FUNC)\n#error function\n#endif\nfloat f(){return 1;}\n";
  fs.writeFileSync(path.join(root, 'shared.hlsl'), header);
  const pass = "Pass { HLSLPROGRAM\n#pragma multi_compile _ FEATURE\n#include \"shared.hlsl\"\n#if defined(FEATURE) && FEATURE != 0\n#error selected\n#endif\nfloat g(){return f();}\nENDHLSL\n}";
  const text = 'Shader "X" { SubShader {' + pass + pass + '}}';
  const uri = pathToFileURL(path.join(root, 'main.shader')).href;
  const headerUri = pathToFileURL(path.join(root, 'shared.hlsl')).href;
  function position(source, offset) { const lines = source.slice(0, offset).split('\n'); return { line: lines.length - 1, character: lines.at(-1).length }; }
  function location(uri, source, offset) { return { uri, range: { start: position(source, offset), end: position(source, offset + 1) } }; }
  const query = { textDocument: { uri }, position: position(text, text.indexOf('f();')), context: { includeDeclaration: true } };
  const expected = [location(headerUri, header, header.indexOf('f()')), location(uri, text, text.indexOf('f();'))];
  const sort = values => values.sort((a,b) => JSON.stringify(a).localeCompare(JSON.stringify(b)));
  await request('initialize', { initializationOptions: { includes: { projectRoot: root } } }); send('initialized', {});
  send('textDocument/didOpen', { textDocument: { uri, languageId: 'shaderlab', version: 1, text } });
  assert.deepEqual(sort((await request('textDocument/references', query)).result), sort([...expected]), 'default closed editor');
  const cases = [
    ['closed base', {}, true],
    ['derived instancing accepted', { definedMacros: { INSTANCING_ON: 1, SHADER_TARGET: 30 } }, true],
    ['derived instancing target error', { definedMacros: { INSTANCING_ON: 1, SHADER_TARGET: 20 } }, false],
    ['dots target error', { definedMacros: { DOTS_INSTANCING_ON: 1, SHADER_TARGET: 30 } }, false],
    ['dots target override', { definedMacros: { DOTS_INSTANCING_ON: 1, SHADER_TARGET: 45 } }, true],
    ['target assumption', { definedMacros: { SHADER_TARGET: 45 } }, true],
    ['numeric zero group override', { definedMacros: { SHADER_TARGET: 45, FEATURE: 0 } }, true],
    ['numeric seven group override', { definedMacros: { SHADER_TARGET: 45, FEATURE: 7 } }, false],
    ['symbolic', { mode: 'symbolic' }, false],
    ['procedural missing function', { definedMacros: { SHADER_TARGET: 45, PROCEDURAL_INSTANCING_ON: 1 } }, false],
    ['recovered selected environment', { platform: 'desktop', definedMacros: { SHADER_TARGET: 45, FEATURE: 0 } }, true],
  ];
  for (const [name, variant, accepted] of cases) {
    const setting = await request('workspace/executeCommand', { command: 'shaderlab.setAnalysisVariant', arguments: [variant] });
    assert.ok(!setting.error, JSON.stringify(setting));
    const result = await request('textDocument/references', query);
    assert.deepEqual(sort(result.result), sort(accepted ? [...expected] : []), name);
  }
  const profile = await request('workspace/executeCommand', { command: 'shaderlab.setAnalysisProfile', arguments: ['vulkan'] });
  assert.equal(profile.result.analysisPlatform, 'desktop');
  assert.equal(profile.result.variantDefinedMacros.FEATURE, 0);
  assert.equal(profile.result.variantDefinedMacros.SHADER_TARGET, 45);
  assert.deepEqual(sort((await request('textDocument/references', query)).result), sort([...expected]));
  const invalid = await request('workspace/executeCommand', { command: 'shaderlab.setAnalysisVariant', arguments: [{ undefinedMacros: [null] }] });
  assert.equal(invalid.error.code, -32602);
  assert.deepEqual(sort((await request('textDocument/references', query)).result), sort([...expected]));
  await request('shutdown', null); send('exit', null); child.stdin.end();
  console.log('AOT aggregate initializer matrix: 14 exact References sets passed');
})().catch(error => { console.error(error); process.exitCode = 1; child.kill(); }).finally(() => { clearTimeout(timer); fs.rmSync(root, { recursive: true }); });
