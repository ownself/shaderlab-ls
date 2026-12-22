const fs=require('fs'),path=require('path');const project=path.resolve('artifacts/validation/phase4-isolated');for(const d of ['Assets','Packages','ProjectSettings'])fs.mkdirSync(path.join(project,d),{recursive:true});fs.writeFileSync(path.join(project,'ProjectSettings/ProjectVersion.txt'),'m_EditorVersion: '+(process.argv[4]||'2022.3.17f1')+'\n');
const exe=path.resolve(process.argv[3]||'src/ShaderLab.LanguageServer/bin/Release/net10.0/win-x64/native/ShaderLab.LanguageServer.exe'),editor=path.resolve(process.argv[2]||'.');
const original='float f(float input){float local=input;return local;}\n';fs.writeFileSync(path.join(project,'local.hlsl'),original);
const edited='// 😀 中文\r\nfloat f(float input){float renamed=input;return renamed;}\r\n';
const r=(line,col,len)=>({start:{line,character:col},end:{line,character:col+len}});
function def(id,text,name,line=0){const row=text.split('\n')[line],decl=row.indexOf(name),use=row.lastIndexOf(name);return {id,method:'textDocument/definition',params:{position:{line,character:use+1}},expect:{exact:[{uri:'$URI',range:r(line,decl,name.length)}]}};}
const cases=[{id:'local-edit',file:'local.hlsl',steps:[def('initial',original,'local'),def('repeat',original,'local'),{id:'edit',method:'change',version:2,text:edited,expect:{count:0}},def('after-utf16-edit',edited,'renamed',1),{id:'restore',method:'change',version:3,text:original,expect:{count:0}},def('restored',original,'local')] }];
fs.writeFileSync(path.join(project,'leaf.hlsl'),'float shared;\n');fs.writeFileSync(path.join(project,'middle.hlsl'),'#include "leaf.hlsl"\n');
for(const [id,inc] of [['direct','leaf.hlsl'],['indirect','middle.hlsl']]){
const file=id+'.hlsl';fs.writeFileSync(path.join(project,file),'#include "'+inc+'"\nfloat f(){return shared;}');
const query=(id,line,col)=>({id,method:'textDocument/definition',params:{position:{line:1,character:18}},expect:{exact:[{uri:'$ROOT/leaf.hlsl',range:r(line,col,6)}]}});
cases.push({id,file,steps:[query('initial',0,6),{id:'overlay',method:'overlay',file:'leaf.hlsl',text:'// 😀 shifted\n\nfloat shared;',expect:{present:true}},query('overlay-target',2,6),{id:'close-overlay',method:'overlay',file:'leaf.hlsl',close:true,expect:{present:true}},query('disk-restored',0,6)]});
}
fs.writeFileSync('artifacts/validation/phase4-config.json',JSON.stringify({project,isolatedRoot:project,exe,editor,cases},null,2));
