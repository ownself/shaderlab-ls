'use strict';
// Phase3 read-only commercial requests; mutations require an explicitly isolated root.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process'),crypto=require('node:crypto');
const {pathToFileURL}=require('node:url');
const hash=b=>crypto.createHash('sha256').update(b).digest('hex');
function subset(actual, expected){
 if(Array.isArray(expected))return Array.isArray(actual)&&expected.every((v,i)=>subset(actual[i],v));
 if(expected&&typeof expected==='object')return actual&&Object.entries(expected).every(([k,v])=>subset(actual[k],v));
 return actual===expected;
}
function checks(value,expect){
 const errors=[];
 if(expect.present!==undefined&&expect.present!==(value!=null&&(!Array.isArray(value)||value.length>0)))errors.push('presence');
 if(expect.subset&&!subset(value,expect.subset))errors.push('subset');
 if(expect.exact!==undefined&&JSON.stringify(value)!==JSON.stringify(expect.exact))errors.push('exact');
 const list=Array.isArray(value)?value:value?.items;
 if(expect.count!==undefined&&list?.length!==expect.count)errors.push('count');
 for(const label of expect.labels||[])if(!list?.some(i=>i.label===label))errors.push('missing-label:'+label);
 for(const label of expect.absentLabels||[])if(list?.some(i=>i.label===label))errors.push('unexpected-label:'+label);
 if(expect.hoverIncludes&&!value?.contents?.value?.includes(expect.hoverIncludes))errors.push('hover-content');
 if(expect.allowedErrorOrResult&&!(value?.error?.startsWith('-32800:')||value?.error?.startsWith('-32801:')||Array.isArray(value?.result)))errors.push('unexpected-interleave-response');
 if(expect.cancelled&& !value?.error?.startsWith('-32800:'))errors.push('not-cancelled');
 if(expect.noDuplicates&&Array.isArray(value)&&new Set(value.map(v=>JSON.stringify(v))).size!==value.length)errors.push('duplicate-items');
 if(expect.noTextEdit&&list?.some(i=>i.textEdit!==undefined||i.insertText!==undefined))errors.push('explicit-replacement');
 if(expect.renameEdits!==undefined){const edits=value?.documentChanges?.flatMap(d=>d.edits)||[];if(edits.length!==expect.renameEdits)errors.push('rename-edit-count');}
 if(expect.symbols){const flat=[];const walk=a=>{for(const s of a||[]){flat.push(s);walk(s.children);}};walk(value);
  for(const s of expect.symbols)if(!flat.some(v=>subset(v,s)))errors.push('missing-symbol:'+s.name);
  for(const s of flat){const r=s.range,q=s.selectionRange;if(!r||!q||cmp(r.start,q.start)>0||cmp(q.end,r.end)>0)errors.push('symbol-range');}
 }
 return errors;
}
function cmp(a,b){return a.line-b.line||a.character-b.character;}
class Client{
 constructor(exe){this.pending=new Map();this.id=0;this.buffer=Buffer.alloc(0);this.diagnostics=[];this.stderrBytes=0;
 this.proc=cp.spawn(exe,[],{stdio:['pipe','pipe','pipe'],windowsHide:true});
 this.proc.stdin.on('error',e=>this.fail(e));this.proc.on('error',e=>this.fail(e));this.proc.on('exit',()=>this.fail(Error('server-exited')));
 this.proc.stderr.on('data',b=>{this.stderrBytes+=b.length;if(this.stderrBytes>65536){this.fail(Error('stderr-limit'));this.proc.kill();}});
 this.proc.stdout.on('data',b=>{try{this.buffer=Buffer.concat([this.buffer,b]);if(this.buffer.length>16*1024*1024)throw Error('stdout-limit');
 while(true){let end=this.buffer.indexOf('\r\n\r\n');if(end<0)break;let n=Number(this.buffer.subarray(0,end).toString().match(/Content-Length:\s*(\d+)/i)?.[1]);if(!Number.isSafeInteger(n)||n>16*1024*1024)throw Error('bad-frame');if(this.buffer.length<end+4+n)break;
 const m=JSON.parse(this.buffer.subarray(end+4,end+4+n));this.buffer=this.buffer.subarray(end+4+n);
 if(m.method==='textDocument/publishDiagnostics')this.diagnostics.push(m.params);
 if(m.method&&m.id!==undefined)this.send({jsonrpc:'2.0',id:m.id,result:m.method==='workspace/configuration'?(m.params.items||[]).map(()=>null):null});
 else if(this.pending.has(m.id)){const p=this.pending.get(m.id);this.pending.delete(m.id);clearTimeout(p.timer);m.error?p.reject(Error(m.error.code+':'+m.error.message)):p.resolve(m.result);}
 }}catch(e){this.fail(e);this.proc.kill();}});
 }
 fail(e){for(const p of this.pending.values()){clearTimeout(p.timer);p.reject(e);}this.pending.clear();}
 send(m){const b=Buffer.from(JSON.stringify(m));this.proc.stdin.write('Content-Length: '+b.length+'\r\n\r\n');this.proc.stdin.write(b);}
 notify(method,params){this.send({jsonrpc:'2.0',method,params});}
 request(method,params){return new Promise((resolve,reject)=>{const id=++this.id;const timer=setTimeout(()=>{this.pending.delete(id);this.notify('$/cancelRequest',{id});reject(Error('request-timeout'));},15000);this.pending.set(id,{resolve,reject,timer});this.send({jsonrpc:'2.0',id,method,params});});}
}
async function run(configPath,out){const bytes=fs.readFileSync(configPath),config=JSON.parse(bytes);fs.mkdirSync(out,{recursive:true});
 const report={started:new Date().toISOString(),configHash:hash(bytes),exeHash:hash(fs.readFileSync(config.exe)),cases:[]};
 for(const c of config.cases){const client=new Client(config.exe);const row={id:c.id,checks:[]};report.cases.push(row);
 try{
 await client.request('initialize',{processId:process.pid,rootUri:pathToFileURL(config.project).href,capabilities:{textDocument:{documentSymbol:{hierarchicalDocumentSymbolSupport:true}}},initializationOptions:{diagnostics:true,logLevel:'warning',unity:{editorPaths:[config.editor]},...(config.workspaceIndex?{workspaceIndex:config.workspaceIndex}:{})}});client.notify('initialized',{});
 const file=path.resolve(config.project,c.file),uri=pathToFileURL(file).href,text=fs.readFileSync(file,'utf8');row.sourceHash=hash(text);
 for(const h of c.hosts||[]){const f=path.resolve(config.project,h);client.notify('textDocument/didOpen',{textDocument:{uri:pathToFileURL(f).href,languageId:'shaderlab',version:1,text:fs.readFileSync(f,'utf8')}});}
 client.notify('textDocument/didOpen',{textDocument:{uri,languageId:file.endsWith('.shader')?'shaderlab':'hlsl',version:1,text}});
 for(const step of c.steps){const entry={id:step.id,method:step.method};row.checks.push(entry);const start=performance.now();
 try{
 let value;
 if(step.method==='disk'){
 if(!config.isolatedRoot)throw Error('disk-requires-isolation');
 const changes=[];
 for(const item of step.files){const dep=path.resolve(config.project,item.file);if(!dep.startsWith(path.resolve(config.isolatedRoot)+path.sep))throw Error('disk-outside-isolation');
 const existed=fs.existsSync(dep);if(item.text===null)fs.rmSync(dep,{force:true});else fs.writeFileSync(dep,item.text);
 changes.push({uri:pathToFileURL(dep).href,type:item.text===null?3:existed?2:1});}
 client.notify('workspace/didChangeWatchedFiles',{changes});value=await client.request('workspace/executeCommand',{command:'shaderlab.environmentStatus',arguments:[uri]});
 }else if(step.method==='watch'){
 if(!config.isolatedRoot)throw Error('watch-requires-isolation');
 client.notify('workspace/didChangeWatchedFiles',{changes:step.changes||[]});value=await client.request('workspace/executeCommand',{command:'shaderlab.environmentStatus',arguments:[uri]});
 }else if(step.method==='configure'){
 client.notify('workspace/didChangeConfiguration',{settings:step.settings});value=await client.request('workspace/executeCommand',{command:'shaderlab.environmentStatus',arguments:[uri]});
 }else if(step.method==='command')value=await client.request('workspace/executeCommand',{command:step.command,arguments:step.arguments||[]});
 else if(step.method==='interleave'){
 if(!config.isolatedRoot||!file.startsWith(path.resolve(config.isolatedRoot)+path.sep))throw Error('interleave-requires-isolation');
 const pending=client.request('textDocument/definition',{textDocument:{uri},position:step.position}).then(result=>({result}),error=>({error:error.message}));
 if(step.cancel)client.notify('$/cancelRequest',{id:client.id});
 for(const edit of step.edits)client.notify('textDocument/didChange',{textDocument:{uri,version:edit.version},contentChanges:[{text:edit.text}]});
 value=await pending;await client.request('workspace/executeCommand',{command:'shaderlab.environmentStatus',arguments:[uri]});
 }else if(step.method==='overlay'){
 if(!config.isolatedRoot)throw Error('overlay-requires-isolation');
 const dep=path.resolve(config.project,step.file);if(!dep.startsWith(path.resolve(config.isolatedRoot)+path.sep))throw Error('overlay-outside-isolation');
 const depUri=pathToFileURL(dep).href;
 if(step.close)client.notify('textDocument/didClose',{textDocument:{uri:depUri}});
 else client.notify('textDocument/didOpen',{textDocument:{uri:depUri,languageId:dep.endsWith('.shader')?'shaderlab':'hlsl',version:step.version||1,text:step.text}});
 value=await client.request('workspace/executeCommand',{command:'shaderlab.environmentStatus',arguments:[uri]});
 }else if(step.method==='waitIndex'){
 const params={textDocument:{uri},position:step.position,context:{includeDeclaration:true}};
 const deadline=Date.now()+10000;let attempts=0;
 do{value=await client.request('workspace/executeCommand',{command:'shaderlab.referenceStatus',arguments:[params]});attempts++;if(value.state!=='Building')break;await new Promise(resolve=>setTimeout(resolve,25));}while(Date.now()<deadline);
 entry.attempts=attempts;
 }else if(step.method==='notifications')value=client.diagnostics.filter(d=>d.uri===uri).map(d=>({version:d.version,diagnostics:d.diagnostics}));
 else if(step.method==='change'){
 if(!config.isolatedRoot||!file.startsWith(path.resolve(config.isolatedRoot)+path.sep))throw Error('mutation-outside-isolation');
 client.notify('textDocument/didChange',{textDocument:{uri,version:step.version},contentChanges:[{text:step.text}]});
 // The executeCommand request is a protocol barrier; no sleeps.
 await client.request('workspace/executeCommand',{command:'shaderlab.environmentStatus',arguments:[uri]});
 value=client.diagnostics.filter(d=>d.uri===uri&&d.version===step.version).at(-1)?.diagnostics;
 }else if(step.method==='diagnostics')value=client.diagnostics.filter(d=>d.uri===uri).at(-1)?.diagnostics;
 else{
 if(step.method==='textDocument/rename'&&(!config.isolatedRoot||!file.startsWith(path.resolve(config.isolatedRoot)+path.sep)))throw Error('rename-outside-isolation');
 value=await client.request(step.method,{textDocument:{uri},...(step.params||{})});
 }
 const expected=JSON.parse(JSON.stringify(step.expect).split('$URI').join(uri).split('$ROOT').join(pathToFileURL(path.resolve(config.project)).href));entry.errors=checks(value,expected);entry.outcome=entry.errors.length?'mismatch':'pass';
 // Commercial reports omit labels/signatures/messages; exact assertions run before sanitizing.
 if(step.method==='textDocument/rename'&&value?.documentChanges){
  const edit=value.documentChanges[0];if(edit?.textDocument?.uri!==uri)entry.errors.push('rename-foreign-uri');
  let changed=text;const offset=p=>{const lines=text.split('\n');return lines.slice(0,p.line).reduce((n,l)=>n+l.length+1,0)+p.character;};
  for(const e of [...(edit?.edits||[])].sort((a,b)=>offset(b.range.start)-offset(a.range.start)))changed=changed.slice(0,offset(e.range.start))+e.newText+changed.slice(offset(e.range.end));
  entry.appliedInMemoryHash=hash(changed);entry.outcome=entry.errors.length?'mismatch':'pass';
 }
 entry.actual=config.isolatedRoot?value:{present:value!=null,count:Array.isArray(value)?value.length:value?.items?.length,range:value?.range,signatureCount:value?.signatures?.length,activeParameter:value?.activeParameter};
 }catch(e){entry.outcome=step.expectedError&&e.message.startsWith(step.expectedError)?'expected-rejection':'request-error';entry.error=e.message;}
 entry.elapsedMs=Math.round(performance.now()-start);
 }
 if(row.sourceHash!==hash(fs.readFileSync(file,'utf8')))row.inputChanged=true;
 }catch(e){row.error=e.message;}finally{try{await client.request('shutdown',null);client.notify('exit');}catch{}client.proc.kill();}
 fs.writeFileSync(path.join(out,'run.json'),JSON.stringify(report,null,2));
 }
 report.finished=new Date().toISOString();report.counts={};for(const c of report.cases)for(const s of c.checks)report.counts[s.outcome]=(report.counts[s.outcome]||0)+1;
 fs.writeFileSync(path.join(out,'run.json'),JSON.stringify(report,null,2));console.log(JSON.stringify(report.counts));
}
module.exports={checks};
if(require.main===module)run(process.argv[2],process.argv[3]).catch(e=>{console.error(e);process.exitCode=1;});
