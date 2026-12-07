'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const fs=require('node:fs'),os=require('node:os'),path=require('node:path'),cp=require('node:child_process');
process.env.LOCALAPPDATA=fs.mkdtempSync(path.join(os.tmpdir(),'agentdesk-modes-'));
const directory=path.resolve(__dirname,'../studio');
const {connect}=require('./studio-wire.cjs');
const {open,create}=require('../studio/store.cjs');
const books=require('../studio/handbook.cjs');
const cli=(...args)=>JSON.parse(cp.execFileSync(process.execPath,[path.join(directory,'studio.cjs'),...args],{encoding:'utf8'}));

test('Desk workspace runs a shared file handoff and limits MCP, settings and prompts to collaboration',async()=>{
 const folder=fs.mkdtempSync(path.join(os.tmpdir(),'desk-project-'));
 const info=cli('new','Office',folder,'desk');
 assert.equal(info.Mode,'desk');
 assert.notEqual(info.Studio,true);
 assert.deepEqual(fs.readdirSync(folder),[]);
 assert.equal(cli('new','Reopen',folder,'studio').Id,info.Id);
 assert.equal(cli('list').filter(r=>r.Project===info.Project).length,1);
 const s=open(info.Id),writer=await connect(directory,info.Id,'Writer'),reviewer=await connect(directory,info.Id,'Reviewer');
 try{
  const names=(await writer.rpc('tools/list',{})).value.tools;
  assert.deepEqual(names.map(t=>t.name).sort(),['workspace_inspect','workspace_delta','handbook_read','agent_join','inbox_read','turn_sync','agent_message','task_assign','task_update','task_review'].sort());
  assert.equal(names.find(t=>t.name==='task_assign').inputSchema.properties.software,undefined);
  await assert.rejects(writer.call('blender_build',{}),/Unknown tool/);
  await assert.rejects(writer.call('task_assign',{id:'bad',title:'bad',software:['unity']}),/software/);
  await writer.call('task_assign',{id:'report',title:'编辑季度销售报告',owner:'Writer',requires_review:true});
  await writer.call('task_assign',{id:'verify',title:'核对合计',owner:'Reviewer',depends:['report']});
  await writer.call('task_update',{id:'report',status:'active',progress:50});
  fs.writeFileSync(path.join(info.Project,'sales.csv'),'region,total\nEast,42\n');
  await writer.call('agent_message',{to:'Reviewer',text:'sales.csv 可供核对'});
  assert.ok((await reviewer.call('inbox_read',{after:0})).events.some(e=>e.body.includes('sales.csv')));
  await writer.call('task_update',{id:'report',status:'done',note:'sales.csv，区域汇总已生成'});
  await assert.rejects(reviewer.call('task_update',{id:'verify',status:'active'}),/Dependencies/);
  const snapshot=await reviewer.call('workspace_inspect',{});
  for(const key of ['jobs','assets','editors'])assert.equal(snapshot[key],undefined);
  const submission=snapshot.tasks.find(t=>t.id==='report').submission;
  require('../studio/tools.cjs').call(s,'Desktop','task_review',{id:'report',submission,decision:'accept'});
  const resources=await reviewer.rpc('resources/read',{uri:'agentdesk://spaces/'+s.info.Id});
  const project=JSON.parse(resources.value.contents[0].text).space.Project;
  assert.match(fs.readFileSync(path.join(project,'sales.csv'),'utf8'),/East,42/);
  await reviewer.call('task_update',{id:'verify',status:'done',note:'已核对 CSV'});
  const delta=await writer.call('workspace_delta',{});
  assert.equal(delta.tasks.filter(t=>t.status==='done').length,2);
  assert.equal(delta.editors,undefined);
  const book=books.compose(s,'TRAE',{work:['Unity 文档']});
  const prompt=books.render(s,'TRAE',{snapshot,events:[],work:[]},'turn',book);
  assert.ok(prompt.includes(info.Project));assert.doesNotMatch(prompt,/blender_build|asset_review|游戏用途|Prefab/);
  assert.deepEqual(book.software,[]);
  const edit=[{id:'executor',body:'通用交付标准',rev:0}];
  books.save(s.info.Id,'global',edit,'desk');
  assert.equal(books.catalog(null,'desk').find(m=>m.id==='executor').effective,edit[0].body);
  assert.notEqual(books.catalog(null).find(m=>m.id==='executor').effective,edit[0].body);
 }finally{await writer.close();await reviewer.close();s.db.close();}
});

test('spaces saved before modes retain the collaboration and game tool sets after reopening',async()=>{
 const info=create('Existing game');
 delete info.Mode;
 fs.writeFileSync(path.join(require('../studio/store.cjs').root,info.Id,'run.json'),JSON.stringify(info));
 const member=await connect(directory,info.Id,'Artist');
 try{
  const tools=(await member.rpc('tools/list',{})).value.tools;
  for(const name of ['agent_message','task_assign','task_review','blender_build','unity_inspect','unreal_review'])assert.ok(tools.some(t=>t.name===name));
  assert.ok(tools.find(t=>t.name==='task_assign').inputSchema.properties.software);
  assert.match((await member.call('handbook_read',{software:['unity']})).text,/Prefab/);
 }finally{await member.close();}
});
