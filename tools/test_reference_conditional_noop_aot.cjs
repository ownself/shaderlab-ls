// Public synthetic exact-range smoke. Own child only; no project inventory.
const { spawn } = require('node:child_process');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const root = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'references-dependency-metadata-native-'));
const child = spawn(path.resolve(process.argv[2] || 'artifacts/references-batch-v4-candidate/ShaderLab.LanguageServer.exe'), [], { stdio: ['pipe', 'pipe', 'inherit'] });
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
const timer = setTimeout(() => { console.error('Native Unicode timeout'); child.kill(); process.exitCode = 1; }, 60000);
(async()=>{
  fs.writeFileSync(path.join(root,'nested.hlsl'),'#pragma once\n#undef FETCH\n#define FETCH 1\n');
  fs.writeFileSync(path.join(root,'shared.hlsl'),'#ifndef SHARED\n#define SHARED\n#include "nested.hlsl"\n#endif\n');
  const text="#define OPTIONAL 1\n#include \"shared.hlsl\"\n#ifdef FEATURE\n#include \"shared.hlsl\"\n#endif\n#pragma multi_compile FEATURE OTHER\n#ifdef OPTIONAL\n#pragma shader_feature _ C1 C2 C3\n#pragma multi_compile _ C4\n#endif\nfloat helper(){return 1;} float use(){return helper();}";
  const uri=pathToFileURL(path.join(root,'main.hlsl')).href;
  const pos=offset=>{const lines=text.slice(0,offset).split('\n');return {line:lines.length-1,character:lines.at(-1).length};};
  const definition=text.indexOf('helper'),use=text.lastIndexOf('helper');
  await request('initialize',{initializationOptions:{workspaceIndex:{roots:[root],strategy:'onDemand',performanceTest:true}}});send('initialized',{});
  send('textDocument/didOpen',{textDocument:{uri,languageId:'hlsl',version:1,text}});
  let checked=0;
  for(const anchor of [definition,use]) for(const includeDeclaration of [false,true]){
    const response=await request('textDocument/references',{textDocument:{uri},position:pos(anchor),context:{includeDeclaration}});
    assert.ok(!response.error,JSON.stringify(response));
    assert.deepEqual(response.result,(includeDeclaration?[definition,use]:[use]).map(offset=>({uri,range:{start:pos(offset),end:pos(offset+6)}})));checked++;
  }
  await request('shutdown',null);send('exit',null);child.stdin.end();
  console.log(`Native conditional no-op keyword exact sets: ${checked} passed`);
})().catch(error=>{console.error(error);process.exitCode=1;child.kill();}).finally(()=>{clearTimeout(timer);fs.rmSync(root,{recursive:true,force:true});});
