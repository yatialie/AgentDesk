'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),os=require('node:os'),path=require('node:path'),cp=require('node:child_process'),readline=require('node:readline');
const tmp=fs.mkdtempSync(path.join(os.tmpdir(),'agentdesk-wire-'));
process.env.LOCALAPPDATA=tmp;
const {create,open}=require('../studio/store.cjs');
const script=path.resolve(__dirname,'../studio/studio.cjs');
async function client(space,name){
 const child=cp.spawn(process.execPath,[script,'mcp',space,name],{stdio:['pipe','pipe','inherit'],windowsHide:true});
 const lines=readline.createInterface({input:child.stdout})[Symbol.asyncIterator]();let id=0;
 async function rpc(method,params){child.stdin.write(JSON.stringify({jsonrpc:'2.0',id:++id,method,params})+'\n');let res=JSON.parse((await lines.next()).value);assert.equal(res.id,id);assert.equal(res.error,undefined);return res.result;}
 const init=await rpc('initialize',{protocolVersion:'2025-11-25',capabilities:{},clientInfo:{name:'integration',version:'1'}});
 assert.equal(init.protocolVersion,'2025-11-25');child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
 return {rpc,call:async(n,a)=>{let r=await rpc('tools/call',{name:n,arguments:a});if(r.isError)throw Error(r.content[0].text);return r.structuredContent;},
 close:()=>{child.stdin.end();return new Promise(r=>child.once('exit',r));}};
}
test('two independent MCP clients share tasks and messages, isolate workspaces and preserve checkpoints',async()=>{
 const a=create('Protocol test'),b=create('Isolation test');
 const x=await client(a.Id,'Art'),y=await client(a.Id,'QA'),z=await client(b.Id,'Observer');
 try{
  const catalog=await x.rpc('tools/list',{});assert.ok(catalog.tools.some(t=>t.name==='unity_inspect'));
  const res=await x.rpc('resources/list',{});assert.ok((await x.rpc('resources/read',{uri:res.resources[0].uri})).contents[0].text.includes(a.Id));
  await x.call('agent_join',{role:'美术'});await y.call('agent_join',{role:'质量'});
  await x.call('task_assign',{id:'design',title:'Design',owner:'Art'});
  await x.call('task_assign',{id:'check',title:'Inspect',owner:'QA',depends:['design']});
  await assert.rejects(y.call('task_update',{id:'check',status:'done'}),/Dependencies/);
  const wait=y.call('inbox_read',{after:(await x.call('workspace_inspect',{})).events.at(-1).seq,wait_ms:4000});
  await x.call('agent_message',{to:'QA',text:'Units?',request:true});assert.equal((await wait).events[0].body,'Units?');
  await y.call('agent_message',{to:'Art',text:'Metres.'});
  await x.call('task_update',{id:'design',status:'active',owner:'QA'});
  await y.call('task_update',{id:'design',status:'done'});await y.call('task_update',{id:'check',status:'done'});
  assert.equal((await z.call('workspace_inspect',{})).tasks.length,0);
  await x.call('task_assign',{id:'backlog',title:'可自由认领'});
  const claims=await Promise.allSettled([[x,'Art'],[y,'QA']].map(([client,owner])=>client.call('task_update',{id:'backlog',status:'active',owner})));
  assert.equal(claims.filter(c=>c.status==='fulfilled').length,1);
  await assert.rejects(x.call('blender_build',{asset:'../outside',parts:[],request_id:'a'}),/Invalid/);
  const times=[];for(let i=0;i<60;i++){let start=performance.now();await x.call('workspace_inspect',{after:1000});times.push(performance.now()-start);}
  times.sort((a,b)=>a-b);console.log('Local warm stdio round trip, 60 calls; p50 '+times[29].toFixed(2)+' ms, p95 '+times[56].toFixed(2)+' ms');
 }finally{await Promise.all([x.close(),y.close(),z.close()]);}
 const db=open(a.Id);assert.equal(db.db.prepare("SELECT count(*) n FROM tasks WHERE status='done'").get().n,2);db.db.close();
});

