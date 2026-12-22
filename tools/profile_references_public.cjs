// Public synthetic exact-range smoke. Own child only; no project inventory.
const { spawn } = require('node:child_process');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const root = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'references-dependency-metadata-native-'));
const child = spawn(path.resolve(process.argv[2] || 'artifacts/references-open-queue-fixed-candidate/ShaderLab.LanguageServer.exe'), [], { stdio: ['pipe', 'pipe', 'pipe'] });
child.stderr.on('data', data=>process.stderr.write(data));
let ready=false, readyResolve; const discoveryReady=new Promise(resolve=>readyResolve=resolve);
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
    if(message.method==='shaderlab/indexProgress' && message.params.state==='discoveryReady'){ready=true;readyResolve();}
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
const timer = setTimeout(() => { console.error('Native Unicode timeout'); child.kill(); process.exitCode = 1; }, 180000);
(async()=>{
  for(let i=0;i<60;i++) fs.writeFileSync(path.join(root,`h${i}.hlsl`),
    ''+Array.from({length:67},(_,j)=>`#define K${i}_${j} 1
`).join(''));
  const text=Array.from({length:60},(_,i)=>`#include "h${i}.hlsl"\n`).join('')+'#pragma multi_compile _ FEATURE\nfloat helper(){return 1;} float other(){return 2;} float use(){return helper()+other();}';
  for(let i=0;i<36;i++)fs.writeFileSync(path.join(root,`main${i}.hlsl`),text);
  const closureUnits = text.length + Array.from({length:60},(_,i)=>fs.readFileSync(path.join(root,`h${i}.hlsl`),'utf8').length).reduce((a,b)=>a+b,0);
  assert.ok(text.length + 2 * closureUnits < 8 * 1024 * 1024, 'metadata input cap');
  assert.ok(2 * (4020 + 60 * 2 + 3) < 16384, 'metadata trace event cap');
  console.log(JSON.stringify({openDocuments:25,consumers:36,headers:60,defines:4020,closureUnits}));
  const uri=pathToFileURL(path.join(root,'main0.hlsl')).href;
  const pos=offset=>{const lines=text.slice(0,offset).split('\n');return {line:lines.length-1,character:lines.at(-1).length};};
  await request('initialize',{initializationOptions:{diagnostics:false,workspaceIndex:{roots:[root],strategy:'onDemand',performanceTest:true}}});send('initialized',{});
  for(let i=0;i<25;i++)send('textDocument/didOpen',{textDocument:{uri:pathToFileURL(path.join(root,`main${i}.hlsl`)).href,languageId:'hlsl',version:1,text}});
  let checked=0;
  async function query(name,status,label){
    const anchor=text.indexOf(name),use=text.lastIndexOf(name);
    const args={textDocument:{uri},position:pos(anchor),context:{includeDeclaration:true}},start=performance.now();
    const response=await request(status?'workspace/executeCommand':'textDocument/references',status?{command:'shaderlab.referenceStatus',arguments:[args]}:args);
    assert.ok(!response.error,JSON.stringify(response));
    if(status){assert.equal(response.result.count,2);assert.ok(!response.result.rejectionDetails.some(d=>/preprocessing|structureAndBinding/.test(d.stage)),JSON.stringify(response.result));}
    else assert.deepEqual(response.result,[anchor,use].map(offset=>({uri,range:{start:pos(offset),end:pos(offset+name.length)}})));
    console.log(JSON.stringify({label,kind:status?'status':'references',elapsedMs:performance.now()-start,ready}));checked++;
  }
  await query('helper',false,'cold');
  await discoveryReady;
  await query('helper',false,'ready-first');
  await query('helper',false,'ready-repeat');
  await query('helper',true,'ready-status');
  await query('other',false,'different-spelling');
  await query('other',true,'different-status');
  await request('shutdown',null);send('exit',null);child.stdin.end();
  console.log(`Public profile fixture exact sets: ${checked} passed`);
})().catch(error=>{console.error(error);process.exitCode=1;child.kill();}).finally(()=>{clearTimeout(timer);fs.rmSync(root,{recursive:true,force:true});});
