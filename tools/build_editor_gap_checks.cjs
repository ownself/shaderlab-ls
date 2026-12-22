const fs=require('fs'),path=require('path');const project=path.resolve('artifacts/validation/phase3-gaps');for(const d of ['Assets','Packages','ProjectSettings'])fs.mkdirSync(path.join(project,d),{recursive:true});fs.writeFileSync(path.join(project,'ProjectSettings/ProjectVersion.txt'),'m_EditorVersion: '+(process.argv[4]||'2022.3.17f1')+'\n');
const exe=path.resolve(process.argv[3]||'src/ShaderLab.LanguageServer/bin/Release/net10.0/win-x64/publish/ShaderLab.LanguageServer.exe'),editor=path.resolve(process.argv[2]||'.');
const text='Shader "T"{SubShader{Pass{HLSLPROGRAM\nfloat f(float p){float local=p;return local;}\nENDHLSL\n}}}';fs.writeFileSync(path.join(project,'Assets/owned.shader'),text);
const line=text.split('\n')[1],decl=line.indexOf('local'),use=line.lastIndexOf('local');const range=c=>({start:{line:1,character:c},end:{line:1,character:c+5}});const position={line:1,character:use};
const cases=[{id:'indexed-local',file:'Assets/owned.shader',steps:[{id:'ready',method:'waitIndex',position,expect:{subset:{state:'Complete',gaps:'None',count:2}}},...[[true,[decl,use]],[false,[use]]].map(([includeDeclaration,chars])=>({id:includeDeclaration?'with-declaration':'without-declaration',method:'textDocument/references',params:{position,context:{includeDeclaration}},expect:{exact:chars.map(c=>({uri:'$URI',range:range(c)}))}}))]}];
fs.writeFileSync(path.join(project,'Assets/shared.hlsl'),'float sharedValue;\n');
fs.writeFileSync(path.join(project,'Assets/consumer.shader'),'Shader "C"{SubShader{Pass{HLSLPROGRAM\n#include "shared.hlsl"\nfloat f(){return sharedValue;}\nENDHLSL\n}}}');
cases.push({id:'indexed-cross-include',file:'Assets/shared.hlsl',steps:[{id:'ready',method:'waitIndex',position:{line:0,character:7},expect:{present:true}},{id:'cross-file-references',method:'textDocument/references',params:{position:{line:0,character:7},context:{includeDeclaration:true}},expect:{exact:[{uri:'$ROOT/Assets/shared.hlsl',range:{start:{line:0,character:6},end:{line:0,character:17}}},{uri:'$ROOT/Assets/consumer.shader',range:{start:{line:2,character:17},end:{line:2,character:28}}}]}}]});
fs.writeFileSync('artifacts/validation/phase3-index-config.json',JSON.stringify({project,isolatedRoot:project,exe,editor,workspaceIndex:{roots:[path.join(project,'Assets')],editableRoots:[path.join(project,'Assets')]},cases},null,2));
const comp='struct S{float field;float second;};\nfloat f(S data){return data.fi;}';fs.writeFileSync(path.join(project,'completion.hlsl'),comp);const col=comp.split('\n')[1].indexOf('fi;')+2;
const clean='Shader "T"{SubShader{Pass{}}}',broken='Shader "T"{SubShader{Pass{';fs.writeFileSync(path.join(project,'diagnostic.shader'),clean);
const diag={range:{start:{line:0,character:26},end:{line:0,character:26}},code:'ExpectedToken'};
const gapCases=[{id:'completion-prefix',file:'completion.hlsl',steps:[{id:'prefix-replacement-contract',method:'textDocument/completion',params:{position:{line:1,character:col}},expect:{labels:['field'],absentLabels:['second'],noTextEdit:true}}]},
{id:'diagnostic-sequence',file:'diagnostic.shader',steps:[{id:'barrier',method:'textDocument/documentSymbol',expect:{present:true}},{id:'clean',method:'diagnostics',expect:{count:0}},
{id:'broken-v2',method:'change',version:2,text:broken,expect:{count:3,subset:[diag,diag,diag]}},
{id:'broken-v3',method:'change',version:3,text:broken,expect:{count:3,subset:[diag,diag,diag]}},
{id:'restore-v4',method:'change',version:4,text:clean,expect:{count:0}},
{id:'notifications',method:'notifications',expect:{count:4,subset:[{version:1,diagnostics:[]},{version:2},{version:3},{version:4,diagnostics:[]}]}}]}];
fs.writeFileSync('artifacts/validation/phase3-gaps-config.json',JSON.stringify({project,isolatedRoot:project,exe,editor,cases:gapCases},null,2));
