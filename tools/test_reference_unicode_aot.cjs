// Public synthetic exact-range smoke. Own child only; no project inventory.
const { spawn } = require('node:child_process');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const root = fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'references-unicode-native-'));
const child = spawn(path.resolve(process.argv[2] || 'artifacts/references-batch-v3-candidate/ShaderLab.LanguageServer.exe'), [], { stdio: ['pipe', 'pipe', 'inherit'] });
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
(async () => {
  await request('initialize',{initializationOptions:{workspaceIndex:{roots:[root],strategy:'onDemand',performanceTest:true}}});send('initialized',{});
  let checked=0;
  for (const [name,kind] of [['café','parameter'],['éclair','parameter'],['café٢','local'],['变量','local'],['café','function']]) {
    const uri=pathToFileURL(path.join(root,`case${checked}.hlsl`)).href;
    const text=kind==='parameter' ? `float f(float ${name}){return ${name};}` : kind==='local' ? `float f(){float ${name}=1;return ${name};}` : `float ${name}(){return 1;} float f(){return ${name}();}`;
    send('textDocument/didOpen',{textDocument:{uri,languageId:'hlsl',version:1,text}});
    const definition=text.indexOf(name),use=text.lastIndexOf(name);
    for (const site of [definition,use]) for (let c=0;c<name.length;c++) for (const includeDeclaration of [false,true]) {
      const query={textDocument:{uri},position:{line:0,character:site+c},context:{includeDeclaration}};
      const response=await request('textDocument/references',query);
      assert.ok(!response.error,JSON.stringify(response));
      const expected=(includeDeclaration ? [definition,use] : [use]).map(offset=>({uri,range:{start:{line:0,character:offset},end:{line:0,character:offset+name.length}}}));
      assert.deepEqual(response.result,expected);checked++;
    }
    for (const offset of [definition+name.length,use+name.length]) {
      const response=await request('textDocument/references',{textDocument:{uri},position:{line:0,character:offset},context:{includeDeclaration:true}});
      assert.deepEqual(response.result,[]);checked++;
    }
  }
  await request('shutdown',null);send('exit',null);child.stdin.end();
  console.log(`Native Unicode exact identifier/boundary sets: ${checked} passed`);
})().catch(error=>{console.error(error);process.exitCode=1;child.kill();}).finally(()=>{clearTimeout(timer);fs.rmSync(root,{recursive:true,force:true});});
