'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const fs=require('node:fs'),os=require('node:os'),path=require('node:path');
process.env.LOCALAPPDATA=fs.mkdtempSync(path.join(os.tmpdir(),'studio-inbox-'));
const {open,create}=require('../studio/store.cjs');
const {call}=require('../studio/tools.cjs');
const {clientActions}=require('../studio/protocol.cjs');
const {sync}=require('../studio/turn-inbox.cjs');

test('assignment and handoff are claimed together; a reply racing either actor prevents an outdated question',async()=>{
 const s=open(create('Inbox race').Id);
 fs.writeFileSync(path.join(s.dir,'pause'),'fixture');
 const turn=(id,actor)=>s.db.prepare("INSERT INTO attempts(id,kind,subject,payload,started) VALUES(?,'turn',?,'[]',?)").run(id,actor,Date.now());
 const ready=()=>s.db.prepare("SELECT w.detail FROM wake w WHERE w.agent='TRAE' AND state='queued' AND NOT EXISTS(SELECT 1 FROM attempts p WHERE p.id=w.origin_turn)").all();
 const send=(actor,to,text,request=true)=>call(s,actor,'agent_message',{to,text,request});
 try{
  turn('planning','Codex');sync(s,'Codex','planning',true);
  call(s,'Codex','task_assign',{owner:'TRAE',id:'model',title:'Model'});
  assert.equal(ready().length,0);
  send('Codex','TRAE','Start the model');assert.equal(ready().length,2);
  turn('design','TRAE');
  const first=sync(s,'TRAE','design',true);
  assert.equal(first.work.length,2);assert.equal(ready().length,0);
  send('TRAE','Codex','Which colour?');
  assert.equal(send('Codex','TRAE','Green').sent,false);
  assert.ok(call(s,'Codex','turn_sync',{turn_id:'planning'}).events.some(e=>e.body==='Which colour?'));
  send('Codex','TRAE','Green',false);
  for(let i=0;i<80;i++)s.event('Desktop','log','noise');
  const old={tool:'agent_message',args:{to:'Codex',text:'Which colour again?',request:true}};
  const res=await clientActions(s.info.Id,'TRAE',[{tool:'turn_sync',args:{}},old,{tool:'task_update',args:{id:'model',status:'done'}}],'design');
  assert.equal(res.at(-1).status,'refresh_required');
  assert.equal(s.db.prepare("SELECT count(*) AS n FROM events WHERE body=?").get(old.args.text).n,0);
  assert.equal(s.db.prepare("SELECT status FROM tasks WHERE id='model'").get().status,'open');
  assert.deepEqual(call(s,'TRAE','turn_sync',{turn_id:'design'}).events.map(e=>e.body),['Green']);
  s.event('Blender','editor','Inspection complete','31 meshes','TRAE');
  assert.throws(()=>call(s,'TRAE','agent_message',{to:'Codex',text:'Old client'},'Studio TRAE'),/turn_id/);
  assert.throws(()=>call(s,'TRAE','turn_sync',{turn_id:'expired'},'Studio TRAE'),/回合/);
  const fresh=call(s,'TRAE','agent_message',{to:'Codex',text:'Green model ready',request:true,turn_id:'design'},'Studio TRAE');
  assert.equal(fresh.sent,true);
  assert.ok(call(s,'TRAE','turn_sync',{turn_id:'design'},'Studio TRAE').events.some(e=>e.actor==='Blender'));
  assert.equal(send('TRAE','Codex','Green model ready').seq,fresh.seq);
  assert.equal(s.db.prepare("SELECT count(*) AS n FROM events WHERE body='Green model ready'").get().n,1);
  assert.equal(s.db.prepare("SELECT count(*) AS n FROM wake WHERE detail LIKE '%Green model ready'").get().n,1);
  assert.throws(()=>call(s,'TRAE','turn_sync',{turn_id:'planning'}),/回合/);
  for(let i=0;i<66;i++)s.event('Desktop','message','choice','answer '+i,'TRAE');
  assert.equal(call(s,'TRAE','turn_sync',{}).more,true);
  assert.equal(send('TRAE','Codex','Need more details?').sent,false);
  const last=call(s,'TRAE','turn_sync',{});assert.equal(last.more,false);assert.equal(last.events.length,2);
  call(s,'Codex','task_assign',{owner:'TRAE',id:'new',title:'Second assignment'});assert.equal(ready().length,0);
  s.db.prepare("DELETE FROM attempts WHERE id='planning'").run();assert.equal(ready().length,1);
 }finally{s.db.close();}
});

test('opening a 0.2.1 space keeps pending deliveries and their original event numbers',{skip:!fs.existsSync(path.resolve(__dirname,'../dist/AgentDesk-Studio-0.2.1/studio/store.cjs'))},()=>{
 const legacy=require('../dist/AgentDesk-Studio-0.2.1/studio/store.cjs');
 const before=legacy.open(legacy.create('Upgrade').Id),id=before.info.Id;
 before.tx(()=>{before.event('Desktop','message','choice','Existing answer','TRAE');before.wake('TRAE','Existing answer');});
 const original=before.db.prepare("SELECT seq FROM events WHERE body='Existing answer'").get().seq;
 assert.equal(before.db.prepare('PRAGMA user_version').get().user_version,1);before.db.close();
 const after=open(id);
 try{
  assert.equal(after.db.prepare('PRAGMA user_version').get().user_version,4);
  after.db.prepare("INSERT INTO attempts(id,kind,subject,payload,started) VALUES('upgraded','turn','TRAE','[]',?)").run(Date.now());
  const inbox=sync(after,'TRAE','upgraded',true);
  assert.deepEqual(inbox.work,['Existing answer']);
  assert.ok(inbox.events.some(e=>e.seq===original && e.body==='Existing answer'));
 }finally{after.db.close();}
});
