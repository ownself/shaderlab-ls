// Public synthetic exact-range smoke. Own child only; no project inventory.
const { spawn } = require('node:child_process');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const root = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'references-cold-postings-native-'));
const child = spawn(path.resolve(process.argv[2] || 'artifacts/references-open-queue-fixed-candidate/ShaderLab.LanguageServer.exe'), [], { stdio: ['pipe', 'pipe', 'inherit'] });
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
  const text = '/*' + 'public padding '.repeat(10000) + '*/' + 'float helper(){return 1;} float use(){float x=0;' + 'x=x+1;'.repeat(300) + 'return helper();}';
  const uris = Array.from({length:20}, (_,i) => pathToFileURL(path.join(root,`main${i}.hlsl`)).href);
  const definition = text.indexOf('helper'), call = text.lastIndexOf('helper');
  // No fixed wait licenses a result. Every first response must already be exact;
  // the managed protocol regression separately forces discovery to remain paused.
  await request('initialize', {initializationOptions:{diagnostics:false,workspaceIndex:{roots:[root],strategy:'onDemand',performanceTest:true}}});
  send('initialized', {});
  for (const uri of uris) send('textDocument/didOpen',{textDocument:{uri,languageId:'hlsl',version:1,text}});
  let checked=0; const started=performance.now();
  for (const uri of [uris[0],uris[19],uris[0]]) for (const anchor of [definition,call]) for (const includeDeclaration of [false,true]) {
    const query={textDocument:{uri},position:{line:0,character:anchor},context:{includeDeclaration}};
    const response=await request('textDocument/references',query);
    assert.ok(!response.error,JSON.stringify(response));
    const expected=(includeDeclaration ? [definition,call] : [call]).map(offset => ({uri,range:{start:{line:0,character:offset},end:{line:0,character:offset+6}}}));
    assert.deepEqual(response.result,expected);
    const status=(await request('workspace/executeCommand',{command:'shaderlab.referenceStatus',arguments:[query]})).result;
    assert.equal(status.state,'Partial');
    assert.ok(!status.rejectionDetails.some(d=>d.reason.includes('Binding proof cap')));
    checked++;
  }
  console.log(JSON.stringify({openDocuments:20,sourceUnits:text.length,queries:checked,elapsedMs:performance.now()-started}));
  await request('shutdown',null);send('exit',null);child.stdin.end();
  console.log(`Public20-large-open first-response exact helper sets: ${checked} passed`);
})().catch(error=>{console.error(error);process.exitCode=1;child.kill();}).finally(()=>{clearTimeout(timer);fs.rmSync(root,{recursive:true,force:true});});
