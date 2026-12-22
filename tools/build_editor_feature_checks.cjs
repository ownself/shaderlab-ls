const fs=require('fs'),path=require('path');
const project=path.resolve('artifacts/validation/phase3-isolated');for(const d of ['Assets','Packages','ProjectSettings'])fs.mkdirSync(path.join(project,d),{recursive:true});fs.writeFileSync(path.join(project,'ProjectSettings/ProjectVersion.txt'),'m_EditorVersion: '+(process.argv[4]||'2022.3.17f1')+'\n');
const exe=path.resolve(process.argv[3]||'src/ShaderLab.LanguageServer/bin/Release/net10.0/win-x64/publish/ShaderLab.LanguageServer.exe'),editor=path.resolve(process.argv[2]||'.');
const cases=[];
function pos(text,anchor,name){let at=text.indexOf(anchor)+anchor.indexOf(name);if(text.indexOf(anchor)<0)throw Error(anchor);let p=text.slice(0,at).split('\n');return {line:p.length-1,character:p.at(-1).length};}
function range(text,anchor,name){let start=pos(text,anchor,name);return {start,end:{line:start.line,character:start.character+name.length}};}
function test(id,text,steps,file=id+'.hlsl'){fs.writeFileSync(path.join(project,file),text);const c={id,file,steps:steps(text)};cases.push(c);}
const req=(id,method,position,expect,extra={})=>({id,method:'textDocument/'+method,params:{position,...extra},expect});
test('ordinary','struct S{float field;};\nfloat sum(float left,float right){return left+right;}\nfloat f(float input){\n float local=input;\n S data;\n return sum(local,data.field);\n}\n',t=>[
req('hover','hover',pos(t,'sum(local','local'),{present:true,hoverIncludes:'float',subset:{range:range(t,'sum(local','local')}}),
req('completion','completion',pos(t,'data.field','field'),{labels:['field'],absentLabels:['left','right']}),
req('signature-first','signatureHelp',pos(t,'sum(local','local'),{present:true,subset:{activeParameter:0,signatures:[{parameters:[{label:'float left'},{label:'float right'}]}]}}),
req('signature-second','signatureHelp',pos(t,'data.field','data'),{present:true,subset:{activeParameter:1}}),
req('symbols','documentSymbol',undefined,{symbols:[{name:'S',selectionRange:range(t,'struct S','S')},{name:'sum',selectionRange:range(t,'float sum','sum')},{name:'f'}]}),
req('references','references',pos(t,'sum(local','local'),{exact:[{uri:'$URI',range:range(t,'float local','local')},{uri:'$URI',range:range(t,'sum(local','local')}]},{context:{includeDeclaration:true}}),
req('prepare','prepareRename',pos(t,'sum(local','local'),{present:true}),
req('rename','rename',pos(t,'sum(local','local'),{subset:{changes:{'$URI':[{range:range(t,'float local','local'),newText:'renamed'},{range:range(t,'sum(local','local'),newText:'renamed'}]}}},{newName:'renamed'}),
{ id:'diagnostics',method:'diagnostics',expect:{count:0}}
]);
test('nested','float helper(float a,float b){return a+b;}\nfloat f(){return helper(helper(1,2),3);}\n',t=>[
req('inner-signature','signatureHelp',pos(t,'helper(1,2)','2'),{present:true,subset:{activeParameter:1}}),
req('outer-signature','signatureHelp',pos(t,',3','3'),{present:true,subset:{activeParameter:1}})
]);
test('overloads','float helper(float a){return a;}\nfloat helper(float a,float b){return a+b;}\nfloat f(){return helper(1,2);}',t=>[req('overload-signature','signatureHelp',pos(t,'helper(1,2)','2'),{present:true,subset:{activeParameter:1,signatures:[{parameters:[{label:'float a'},{label:'float b'}]}]}})]);
test('incomplete','float helper(float a,float b){return a+b;}\nfloat f(){return helper(1, );}',t=>[req('incomplete-signature','signatureHelp',pos(t,', )',')'),{present:true,subset:{activeParameter:1}})]);
test('scope','float f(float p){\n {float hidden=1;}\n float visible=p;\n return visible;\n}',t=>[req('scope-completion','completion',pos(t,'return visible','visible'),{labels:['visible','p'],absentLabels:['hidden']}),req('references-no-decl','references',pos(t,'return visible','visible'),{count:1},{context:{includeDeclaration:false}})]);
test('conditional','#if SWITCH\nstruct S{float field;};\n#else\nstruct S{int field;};\n#endif\nfloat f(S input){return input.field;}',t=>[req('conditional-hover','hover',pos(t,'input.field','field'),{present:true}),req('conditional-completion','completion',pos(t,'input.field','field'),{labels:['field']})]);
test('diagnostic','float f(){return 1;}\n',t=>[
{ id:'clean',method:'diagnostics',expect:{count:0}},
{ id:'broken',method:'change',version:2,text:'float f( {\n',expect:{present:true}},
{ id:'restored',method:'change',version:3,text:t,expect:{count:0}}
]);
// Supported Rename universe is an owned Shader Program with simple scalar syntax.
test('owned','Shader "T"{SubShader{Pass{HLSLPROGRAM\nfloat f(float p){float local=p;return local;}\nENDHLSL\n}}}',t=>[
req('owned-hover','hover',pos(t,'return local','local'),{present:true,hoverIncludes:'float',subset:{range:range(t,'return local','local')}}),
req('owned-references','references',pos(t,'return local','local'),{count:2},{context:{includeDeclaration:true}}),
req('owned-prepare','prepareRename',pos(t,'return local','local'),{present:true}),
req('owned-rename','rename',pos(t,'return local','local'),{subset:{documentChanges:[{textDocument:{uri:'$URI',version:1},edits:[{range:range(t,'float local','local'),newText:'renamed'},{range:range(t,'return local','local'),newText:'renamed'}]}]}},{newName:'renamed'}),
req('owned-symbols','documentSymbol',undefined,{symbols:[{name:'Shader "T"'},{name:'SubShader 1'},{name:'Pass 1'}]})
],'owned.shader');
// Diagnostics contract is ShaderLab structural diagnostics, not compiler HLSL errors.
test('shader-diagnostic','Shader "T"{SubShader{Pass{}}}',t=>[
req('barrier','documentSymbol',undefined,{present:true}),
{ id:'clean',method:'diagnostics',expect:{count:0}},
{ id:'broken',method:'change',version:2,text:'Shader "T"{SubShader{Pass{',expect:{present:true,noDuplicates:true}},
{ id:'restored',method:'change',version:3,text:t,expect:{count:0}}
],'diagnostic.shader');
test('scalar-call','float sum(float left,float right){return left+right;}\nfloat f(float input){float local=input;return sum(local,input);}',t=>[req('scalar-signature','signatureHelp',pos(t,'sum(local','local'),{present:true,subset:{activeParameter:0}})]);
test('rename-collision','Shader "T"{SubShader{Pass{HLSLPROGRAM\nfloat f(float p){float local=p;return local;}\nENDHLSL\n}}}',t=>[req('collision','rename',pos(t,'return local','local'),{present:false},{newName:'p'})],'rename-collision.shader');
test('lexical-diagnostic','float f(){return 1;}\n',t=>[req('barrier','documentSymbol',undefined,{count:0}),{id:'unterminated-comment',method:'change',version:2,text:'/* open',expect:{present:true,count:1,subset:[{code:'HlslUnterminatedComment'}]}},{id:'lexical-restored',method:'change',version:3,text:t,expect:{count:0}}]);
for(const c of cases){for(const s of c.steps){if(c.id==='ordinary'&&s.id==='rename'||c.id==='rename-collision')s.expectedError='-32602:';}}
fs.writeFileSync('artifacts/validation/phase3-isolated-config.json',JSON.stringify({project,isolatedRoot:project,exe,editor,cases},null,2));
