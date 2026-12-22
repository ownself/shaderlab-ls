// Synthetic public-only process benchmark. Run after a Release build.
const { spawn } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const { performance } = require('node:perf_hooks');
const dll = path.resolve('src/ShaderLab.LanguageServer/bin/Release/net10.0/ShaderLab.LanguageServer.dll');
const samples = Number(process.argv[2] || 30);
function stats(values) {
  const a = [...values].sort((a,b) => a-b);
  return { n:a.length, p50:a[Math.ceil(a.length*.5)-1], p95:a[Math.ceil(a.length*.95)-1], max:a.at(-1) };
}
async function session(strategy, longFile = false) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'shaderlab-public-bench-'));
  fs.writeFileSync(path.join(root,'shared.hlsl'), 'float f(){return 1;}');
  fs.writeFileSync(path.join(root,'main.hlsl'), '#include "shared.hlsl"\n'
    + (longFile ? Array.from({length:50},(_,j)=>`float v${j} = ${j};`).join('\n') + '\n' : '')
    + 'float g(){return f();}');
  for(let i=0;i<202;i++) fs.writeFileSync(path.join(root,`other${i}.hlsl`), longFile
    ? Array.from({length:700},(_,j)=>`float v${j} = ${j};`).join('\n')
    : `float other${i}(){return ${i};}`);
  const child = spawn('dotnet',[dll],{stdio:['pipe','pipe','pipe']});
  const pending = new Map(); let buffer = Buffer.alloc(0), id = 0, progress = [];
  child.stderr.resume();
  child.stdout.on('data', chunk => {
    buffer = Buffer.concat([buffer,chunk]);
    while(true) {
      const end = buffer.indexOf('\r\n\r\n'); if(end<0) break;
      const length = Number(/Content-Length: (\d+)/i.exec(buffer.subarray(0,end).toString())[1]);
      if(buffer.length < end+4+length) break;
      const message = JSON.parse(buffer.subarray(end+4,end+4+length)); buffer=buffer.subarray(end+4+length);
      if(message.method==='shaderlab/indexProgress') progress.push(message.params);
      if(pending.has(message.id)) { pending.get(message.id)(message); pending.delete(message.id); }
    }
  });
  function send(method,params,request) {
    const body = Buffer.from(JSON.stringify({jsonrpc:'2.0',method,params,...(request?{id:request}:{})}));
    child.stdin.write(`Content-Length: ${body.length}\r\n\r\n`); child.stdin.write(body);
  }
  async function request(method,params) {
    const key=++id; const start=performance.now();
    const response=await new Promise((resolve,reject)=> {
      const timer=setTimeout(()=>reject(new Error(`timeout: ${method}`)),30000);
      pending.set(key,r=>{clearTimeout(timer);resolve(r);}); send(method,params,key);
    });
    if(response.error) throw new Error(JSON.stringify(response.error));
    return { ms:performance.now()-start, result:response.result };
  }
  const uri=pathToFileURL(path.join(root,'shared.hlsl')).href;
  const query={textDocument:{uri},position:{line:0,character:6},context:{includeDeclaration:true}};
  const status=()=>request('workspace/executeCommand',{command:'shaderlab.referenceStatus',arguments:[query]});
  try {
    const start=performance.now();
    await request('initialize',{initializationOptions:{includes:{projectRoot:root},workspaceIndex:{roots:[root],strategy,performanceTest:true}}});
    send('initialized',{});
    send('textDocument/didOpen',{textDocument:{uri,languageId:'hlsl',version:1,text:'float f(){return 1;}'}});
    const probes=[];
    while(!progress.some(p=>['finished','discoveryReady','stopped'].includes(p.state))) {
      probes.push((await request('textDocument/hover',{textDocument:{uri},position:{line:0,character:6}})).ms);
      await new Promise(r=>setTimeout(r,2));
    }
    const readyMs=performance.now()-start;
    const cold=await status(); const warm=[];
    for(let i=0;i<samples;i++) {
      const response=await status();
      if(response.result.count!==2) throw new Error(`wrong count: ${JSON.stringify(response.result)}`);
      warm.push(response.ms);
    }
    fs.writeFileSync(path.join(root,'main.hlsl'),'#include "shared.hlsl"\nfloat g(){return f()+1;}');
    const changed=await status();
    const end=progress.at(-1);
    await request('shutdown',null); send('exit',{});
    await new Promise(resolve=>child.once('exit',resolve));
    return {strategy,longFile,readyMs,coldMs:cold.ms,warmMs:stats(warm),discoveryProbeMs:stats(probes),endProgress:end,coldStatus:cold.result,changedState:changed.result.state};
  } finally {
    if(child.exitCode===null) { child.kill(); await new Promise(r=>child.once('exit',r)); }
    fs.rmSync(root,{recursive:true,force:true});
  }
}
(async()=>{
 const results=[];
 for(const strategy of ['onDemand','legacy']) for(const longFile of [false,true]) results.push(await session(strategy,longFile));
 console.log(JSON.stringify({runtime:process.version,platform:`${os.platform()} ${os.arch()}`,cpu:os.cpus()[0].model,samples,results},null,2));
})().catch(error=>{console.error(error);process.exitCode=1;});
