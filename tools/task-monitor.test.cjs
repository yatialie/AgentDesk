'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),os=require('node:os');
const {PassThrough}=require('node:stream');
process.env.LOCALAPPDATA=fs.mkdtempSync(path.join(os.tmpdir(),'agentdesk-monitor-'));
const {create,open}=require('../studio/store.cjs'),{call}=require('../studio/tools.cjs');
const {captureCodexOutput}=require('../studio/agent-activity.cjs');

test('counted work, percent-only updates, handoff, return and event attribution survive refresh and reopen',()=>{
 const info=create('Reports',null,'desk'),s=open(info.Id);
 try{
  s.member('Writer','');s.member('Reviewer','');
  const assign={id:'report',owner:'Writer',title:'整理报告',requires_review:true};
  call(s,'Desktop','task_assign',assign);
  const update=(args,actor='Writer')=>call(s,actor,'task_update',{id:'report',status:'active',...args});
  const row=()=>call(s,'Writer','workspace_inspect',{}).tasks[0];
  const count=s.db.prepare("SELECT COUNT(*) AS n FROM events WHERE task_id='report'");
  const spec={work:{completed:2,total:5,unit:'张表'},note:'已核对销售与库存'};
  update(spec);const seq=count.get().n;update(spec);assert.equal(count.get().n,seq);
  assert.equal(row().progress,40);
  const revision=call(s,'Writer','workspace_delta',{}).revision;
  update({work:{completed:4,total:10,unit:'张表'}});
  const change=call(s,'Writer','workspace_delta',{revision});
  assert.equal(change.tasks[0].total_units,10);assert.ok(change.tasks[0].updated_at);
  assert.equal(change.events.at(-1).task_id,'report');assert.match(change.events.at(-1).body,/4 \/ 10 张表/);
  assert.throws(()=>update({work:{completed:6,total:5,unit:'张表'}}),/总量/);
  update({status:'blocked',note:'等待新版本'});assert.equal(row().completed_units,4);
  update({owner:'Reviewer'});assert.equal(row().progress,null);assert.equal(row().unit,null);assert.equal(row().progress_note,null);
  update(spec,'Reviewer');update({progress:63},'Reviewer');assert.equal(row().unit,null);
  update(spec,'Reviewer');update({status:'done',note:'已交付'},'Reviewer');
  call(s,'Desktop','task_review',{id:'report',submission:row().submission,decision:'return',note:'复核总计'});
  assert.equal(row().completed_units,null);assert.equal(row().feedback,'复核总计');
  update({work:{completed:5,total:5,unit:'张表'}},'Reviewer');assert.equal(row().status,'active');assert.equal(row().progress,100);
  assert.throws(()=>update({status:'done',...spec},'Reviewer'),/全部完成/);
  const delivery={status:'done',work:{completed:5,total:5,unit:'张表'},note:'五张表已核对'};
  update(delivery,'Reviewer');const submission=row().submission;
  update(delivery,'Reviewer');assert.equal(row().submission,submission);assert.equal(row().status,'review');
  assert.equal(row().completed_units,5);
  const reopened=open(info.Id);
  try{assert.equal(call(reopened,'Reviewer','workspace_delta',{}).tasks[0].total_units,5);}finally{reopened.db.close();}
 }finally{s.db.close();}
});

test('Codex operations appear before stdout closes, keep raw logs and omit arguments and model text from activity',async()=>{
 const s=open(create('Activity',null,'desk').Id),stream=new PassThrough(),file=path.join(s.dir,'records','fixture.jsonl');
 const raw=[];
 function emit(type,item){const line=JSON.stringify({type,item})+'\r\n';raw.push(line);stream.write(line);}
 const capture=captureCodexOutput(s,'turn-test',stream,file);
 try{
  emit('item.started',{type:'mcp_tool_call',server:'agentdesk',tool:'workspace_inspect',arguments:{text:'PRIVATE'}});
  await new Promise(resolve=>setImmediate(resolve));
  assert.equal(s.db.prepare("SELECT title FROM events WHERE kind='activity'").get().title,'工具调用开始');
  emit('item.completed',{type:'command_execution',command:'npm test PRIVATE',exit_code:1,aggregated_output:'PRIVATE'});
  emit('item.completed',{type:'file_change',changes:[{path:path.join(s.info.Project,'brief.md'),kind:'update'}]});
  emit('item.completed',{type:'reasoning',text:'PRIVATE'});emit('item.completed',{type:'agent_message',text:'PRIVATE'});
  stream.end();await capture;
  const events=s.db.prepare("SELECT title,body,turn_id FROM events WHERE kind='activity' ORDER BY seq").all();
  assert.equal(events.length,3);assert.doesNotMatch(JSON.stringify(events),/PRIVATE/);
  assert.match(events[1].body,/npm.*退出码 1/);assert.equal(events[2].body,'brief.md');
  assert.ok(events.every(e=>e.turn_id==='turn-test'));assert.equal(fs.readFileSync(file,'utf8'),raw.join(''));
 }finally{stream.end();await capture;s.db.close();}
});
