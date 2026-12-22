const fs=require('fs'),path=require('path');
if(process.argv.length!==5)throw Error('Usage: node tools/build_definition_boundaries.cjs <editor-dir> <server-exe> <unity-version>');
const root=path.resolve('artifacts/validation/phase2-isolated');fs.mkdirSync(root,{recursive:true});
for(const d of ['Assets','Packages','ProjectSettings'])fs.mkdirSync(path.join(root,d),{recursive:true});
fs.writeFileSync(path.join(root,'ProjectSettings/ProjectVersion.txt'),'m_EditorVersion: '+process.argv[4]+'\n');
const probes=[];
function put(f,text){fs.writeFileSync(path.join(root,f),text);return text;}
function pos(text,anchor,name){const offset=text.indexOf(anchor);if(offset<0)throw Error(anchor);const at=offset+anchor.indexOf(name),prefix=text.slice(0,at).split('\n');return {line:prefix.length-1,character:prefix.at(-1).length};}
function target(file,text,anchor,name){const start=pos(text,anchor,name);return {file,range:{start,end:{line:start.line,character:start.character+name.length}}};}
function add(id,file,text,use,name,targets,category,extra={}){probes.push({id,file,line:pos(text,use,name).line+1,identifier:name,position:{...pos(text,use,name),character:pos(text,use,name).character+1},category,evidence:'independent-lexical',basis:'Isolated explicitly written scope/ownership and exact target anchors, independent of LS output.',expected:targets,...extra});}
const text=put('scope.hlsl',`float value;
float helper(float x){return x;}
float helper(float x,float y){return x+y;}
float use(float input){
 float value=1;
 {float value=2; value+=input;}
 {float sibling=3;}
 value+=input;
 float before=later;
 float later=4;
 return helper(value);
}
float outside(){return sibling;}
float overload(){return helper(1,2);}
`);
add('shadow-inner','scope.hlsl',text,'value+=input','value',[target('scope.hlsl',text,'float value=2','value')],'shadowing');
add('shadow-outer','scope.hlsl',text,'\n value+=input','value',[target('scope.hlsl',text,'float value=1','value')],'shadowing');
add('sibling-exclusion','scope.hlsl',text,'return sibling','sibling',[],'scope',{expectedEmptyReason:'Sibling local cannot escape its block/function.'});
add('declaration-order','scope.hlsl',text,'before=later','later',[],'order',{expectedEmptyReason:'Use precedes local declaration and no earlier global exists.'});
add('overload-one','scope.hlsl',text,'helper(value)','helper',[target('scope.hlsl',text,'float helper(float x)','helper')],'overload');
add('overload-two','scope.hlsl',text,'helper(1,2)','helper',[target('scope.hlsl',text,'float helper(float x,float y)','helper')],'overload');
const dep=put('dep.hlsl','float shared;\nfloat imported(float x){return x;}\n');
const inc=put('include.hlsl','#include "dep.hlsl"\nfloat f(){return shared;}\nfloat g(){return imported(1);}\n');
add('include-global','include.hlsl',inc,'return shared','shared',[target('dep.hlsl',dep,'float shared','shared')],'cross-include');
add('include-function','include.hlsl',inc,'imported(1)','imported',[target('dep.hlsl',dep,'float imported','imported')],'cross-include');
add('include-directive','include.hlsl',inc,'"dep.hlsl"','dep', [{file:'dep.hlsl',range:{start:{line:0,character:0},end:{line:0,character:0}}}],'include');
const passes=put('passes.shader',`Shader "Synthetic"{SubShader{
Pass{HLSLPROGRAM
float same;
float f(){return same;}
ENDHLSL
}
Pass{HLSLPROGRAM
float same;
float g(){return same;}
ENDHLSL
}
}}`);
add('pass-first','passes.shader',passes,'float f(){return same','same',[target('passes.shader',passes,'float same;','same')],'pass-isolation');
const secondAt=passes.lastIndexOf('float same;'), prefix=passes.slice(0,secondAt).split('\n');
add('pass-second','passes.shader',passes,'float g(){return same','same',[{file:'passes.shader',range:{start:{line:prefix.length-1,character:6},end:{line:prefix.length-1,character:10}}}],'pass-isolation');
const cond=put('conditional.hlsl','#if CUSTOM\nfloat item;\n#else\nfloat item;\n#endif\nfloat use(){return item;}\n');
const first=target('conditional.hlsl',cond,'float item','item');const second={file:'conditional.hlsl',range:{start:{line:3,character:6},end:{line:3,character:10}}};
add('conditional-candidates','conditional.hlsl',cond,'return item','item',[first,second],'conditional');
put('macros.hlsl','#define DECL(x) float generated;\n#define FLAG\n');
const header=put('header.hlsl','struct S{\nFLAG\nDECL(TEXCOORD7)\n};\n');
const shader='#include "macros.hlsl"\n#include "header.hlsl"\n';
put('host.shader','Shader "T"{SubShader{Pass{HLSLPROGRAM\n'+shader+'ENDHLSL\n}}}');
put('host2.shader','Shader "U"{SubShader{Pass{HLSLPROGRAM\n'+shader+'ENDHLSL\n}}}');
const macro=fs.readFileSync(path.join(root,'macros.hlsl'),'utf8');
add('header-no-host','header.hlsl',header,'DECL(TEX','DECL',[],'host-context',{expectedEmptyReason:'No literal path to macro definition.'});
add('header-one-host','header.hlsl',header,'DECL(TEX','DECL',[target('macros.hlsl',macro,'#define DECL','DECL')],'host-context',{hosts:['host.shader']});
add('header-two-hosts','header.hlsl',header,'DECL(TEX','DECL',[],'host-context',{hosts:['host.shader','host2.shader'],expectedEmptyReason:'Multiple consumers must not be arbitrarily selected.',expectedStatus:'ContextAmbiguous'});
const share=put('shared.shader','Shader "T"{SubShader{HLSLINCLUDE\nfloat helper(float x){return x;}\nfloat caller(){return helper(1);}\nENDHLSL\nPass{HLSLPROGRAM\nfloat f(){return caller();}\nENDHLSL\n}}}');
add('shared-function','shared.shader',share,'helper(1)','helper',[target('shared.shader',share,'float helper','helper')],'shared-include');
const negative=put('negative.hlsl','float outer;\nfloat order(){float x=outer; float outer=2; return outer;}\nfloat sibling(){ {float inner=1;} {return inner;} }\n');
add('future-local-global','negative.hlsl',negative,'x=outer','outer',[target('negative.hlsl',negative,'float outer;','outer')],'order');
add('sibling-block-exclusion','negative.hlsl',negative,'return inner','inner',[],'scope',{expectedEmptyReason:'Local from sibling block is not visible.'});
const missing=put('missing.hlsl','#include "absent.hlsl"\nfloat missingUse(){return absentValue;}\n');
add('missing-dependency','missing.hlsl',missing,'return absentValue','absentValue',[],'dependency-failure',{expectedEmptyReason:'Missing include must not manufacture a declaration.'});
const mac=put('macro.hlsl','#if UNKNOWN_FLAG\n#define TOKEN 1\n#else\n#define TOKEN 2\n#endif\nfloat f(){return TOKEN;}\n');
add('macro-condition','macro.hlsl',mac,'return TOKEN','TOKEN',[target('macro.hlsl',mac,'#define TOKEN 1','TOKEN'),target('macro.hlsl',mac,'#define TOKEN 2','TOKEN')],'macro');
const fields=put('fields.hlsl','struct A{float member;};\nstruct B{float member;};\nfloat f(A a,B b){return a.member;}\nfloat g(A a,B b){return b.member;}\n');
add('field-owner-a','fields.hlsl',fields,'a.member','member',[target('fields.hlsl',fields,'struct A{float member','member')],'field-owner');
add('field-owner-b','fields.hlsl',fields,'b.member','member',[target('fields.hlsl',fields,'struct B{float member','member')],'field-owner');
const plainMacro=put('plain-macro.hlsl','#define VALUE 1\n#define APPLY(x) (x)\nfloat f(){return VALUE;}\nfloat g(){return APPLY(1);}\n');
add('macro-object','plain-macro.hlsl',plainMacro,'return VALUE','VALUE',[target('plain-macro.hlsl',plainMacro,'#define VALUE','VALUE')],'macro');
add('macro-function','plain-macro.hlsl',plainMacro,'return APPLY','APPLY',[target('plain-macro.hlsl',plainMacro,'#define APPLY','APPLY')],'macro');
const utf=put('utf.hlsl','// 😀 中文\r\nfloat f(float param){float local=param; return local;}\r\n');
add('utf16-param','utf.hlsl',utf,'local=param','param',[target('utf.hlsl',utf,'float param','param')],'utf16');
add('utf16-local','utf.hlsl',utf,'return local','local',[target('utf.hlsl',utf,'float local','local')],'utf16');
for(const id of ['header-no-host','header-one-host','header-two-hosts']){const p=probes.find(p=>p.id===id);probes.push({...p,id:id+'-token-start',position:{...p.position,character:p.position.character-1}});}
const self=put('self.hlsl','float global;\nstruct Item{float field;};\nfloat func(float param){float local=param;return local;}\n');
for(const [name,anchor] of [['global','float global'],['Item','struct Item'],['field','float field'],['func','float func'],['param','float param'],['local','float local']])add('self-'+name,'self.hlsl',self,anchor,name,[target('self.hlsl',self,anchor,name)],'declaration-self');
const passive=put('pass-local.shader','Shader "T"{SubShader{\nPass{HLSLPROGRAM\nfloat f(float arg){float local=arg;return local;}\nENDHLSL\n}\nPass{HLSLPROGRAM\nfloat f(float arg){float local=arg;return local;}\nENDHLSL\n}\n}}');
add('pass-local-first','pass-local.shader',passive,'return local','local',[target('pass-local.shader',passive,'float local','local')],'pass-isolation');
const line7=passive.split('\n')[6], idx= line7.indexOf('local');
probes.push({...probes.at(-1),id:'pass-local-second',position:{line:6,character:line7.indexOf('return local')+8},line:7,expected:[{file:'pass-local.shader',range:{start:{line:6,character:idx},end:{line:6,character:idx+5}}}]});
const budget=put('budget.hlsl',Array.from({length:140},()=> 'float many();').join('\n')+'\nfloat use(){return many();}\n');
add('candidate-exhaustion','budget.hlsl',budget,'return many','many',[],'budget',{expectedEmptyReason:'More than candidate cap must not publish arbitrary prefix.'});
fs.writeFileSync('artifacts/validation/phase2-boundary-config.json',JSON.stringify({schemaVersion:1,project:root,editor:path.resolve(process.argv[2]),serverExe:path.resolve(process.argv[3]),probes},null,2));
console.log(probes.length+' isolated probes');
