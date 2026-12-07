'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const fs=require('node:fs'),os=require('node:os'),path=require('node:path'),net=require('node:net'),cp=require('node:child_process');
const {once}=require('node:events');
process.env.LOCALAPPDATA=fs.mkdtempSync(path.join(os.tmpdir(),'studio-scheduler-'));
process.env.AGENTDESK_BLENDER=process.execPath; // Only the space-scoped test socket receives editor calls.
const {create,open,atomic}=require('../studio/store.cjs');
const {call,schedulerPath}=require('../studio/tools.cjs');
const wait=ms=>new Promise(r=>setTimeout(r,ms));
async function until(read,timeout=30000){
 const until=Date.now()+timeout;
 do{const value=read();if(value)return value;await wait(15);}while(Date.now()<until);
 throw Error('Timed out waiting for scheduler');
}
function host(id){return cp.spawn(schedulerPath(),['--studio-scheduler',id,'once'],{windowsHide:true,stdio:'ignore'});}
test('50 jobs, single editor, interrupted C# scheduler and recovered Agent turn',{timeout:60000},async()=>{
 const s=open(create('Queue recovery').Id);s.member('QA','tester');
 const pause=path.join(s.dir,'pause');fs.writeFileSync(pause,'test');
 const seen=new Map();let active=0,peak=0,firstSeen,allowFirst;
 const started=new Promise(r=>firstSeen=r),release=new Promise(r=>allowFirst=r);
 const server=net.createServer(socket=>{
  let input='';
  socket.on('data',async chunk=>{
   input+=chunk;if(!input.includes('\n'))return;
   const req=JSON.parse(input);active++;peak=Math.max(peak,active);
   seen.set(req.asset,(seen.get(req.asset)||0)+1);
   if(req.asset==='asset-0'){firstSeen();await release;}else await wait(5);
   fs.writeFileSync(req.fbx,'test geometry '+req.asset);
   active--;socket.end(JSON.stringify({ok:true,data:{bounds:[1,1,1],meshes:1,triangles:12}})+'\n');
  });
 });
 server.listen(0,'127.0.0.1');await once(server,'listening');
 atomic(path.join(s.dir,'blender-live.json'),{port:server.address().port,token:'fixture'});
 const req=i=>({asset:'asset-'+i,request_id:'build-'+i,parts:[{name:'base',shape:'box',size:[1,1,1],center:[0,0,.5],color:[1,0,0]}]});
 const ids=[];
 try{
  for(let i=0;i<50;i++)ids.push(call(s,'QA','blender_build',req(i)).job_id);
  assert.equal(call(s,'QA','blender_build',req(0)).job_id,ids[0]);
  fs.unlinkSync(pause);
  const owner=host(s.info.Id),closed=once(owner,'exit');await started;
  assert.equal(s.db.prepare('SELECT pid FROM jobs WHERE id=?').get(ids[0]).pid,owner.pid);
  owner.kill();await closed;
  const replacement=host(s.info.Id);replacement.unref();
  await until(()=>s.db.prepare('SELECT recovery_started FROM attempts WHERE subject=?').get(ids[0])?.recovery_started);
  await wait(80);allowFirst();
  await until(()=>s.db.prepare("SELECT count(*) AS n FROM jobs WHERE status='done'").get().n===50);
  assert.equal(seen.size,50);assert.equal(peak,1);assert.ok([...seen.values()].every(n=>n===1));
  const first=call(s,'QA','job_get',{id:ids[0]});assert.ok(first.recovery_ms>=70 && first.execution_ms>0);
  const stats=call(s,'QA','queue_stats',{});assert.equal(stats.execution_ms.count,50);assert.equal(stats.recovery_ms.count,1);
  console.log('50 serialized stub editor jobs',JSON.stringify(stats),'peak editor calls',peak);
  // Exercise the real TRAE file adapter and MCP actions with a local receipt, without a model service.
  const h=fakeSharedHost();
  call(s,'QA','agent_message',{to:'TRAE',text:'Reply to QA',request:true});
  const pending=await until(()=>{try{return lastRequest(s);}catch{}});
  atomic(path.join(h.folder,pending.reply),{summary:'fixture completed',actions:[{tool:'agent_message',args:{to:'QA',text:'verified turn'}}]});
  await until(()=>s.db.prepare("SELECT 1 FROM wake WHERE state='done' AND agent='TRAE'").get());
  assert.equal(s.db.prepare("SELECT COUNT(*) AS n FROM events WHERE actor='TRAE' AND body='verified turn'").get().n,1);
 }finally{allowFirst();server.close();s.db.close();}
});
function fakeSharedHost(){
 const h=require('../studio/trae-host.cjs').layout();
 atomic(path.join(h.root,'host.json'),{ready:true,protocol:4,pid:process.pid,at:Date.now()});return h;
}
function lastRequest(s){
 const dir=path.join(s.dir,'records');
 const q=fs.readdirSync(dir).filter(f=>f.endsWith('.request.json')).map(f=>JSON.parse(fs.readFileSync(path.join(dir,f)))).sort((a,b)=>b.created-a.created);
 return q[0];
}
test('Desk managed turn receives the general handbook and forwards a file delivery',async()=>{
 const s=open(create('Desk report',null,'desk').Id),h=fakeSharedHost();
 try{
  call(s,'Desktop','task_assign',{id:'report',owner:'TRAE',title:'编辑工作简报',requires_review:true});
  const request=await until(()=>lastRequest(s));
  assert.equal(request.task,'report');
  assert.ok(request.prompt.includes(s.info.Project));
  assert.doesNotMatch(request.prompt,/blender_build|asset_review|Prefab/);
  const progressFile=path.join(h.folder,request.reply.replace(/\.json$/,'.progress.jsonl'));
  assert.ok(request.prompt.includes(request.id+'.progress.jsonl'));
  fs.writeFileSync(path.join(s.dir,'records',request.id+'.sent'),'delivered');
  fs.writeFileSync(progressFile,'{"note":"核对输入文件"}\n{"task_id":"report",','utf8');
  await until(()=>s.db.prepare("SELECT 1 FROM events WHERE actor='TRAE' AND body='核对输入文件'").get());
  fs.appendFileSync(progressFile,'"note":"已编辑摘要","work":{"completed":1,"total":3,"unit":"段"}}\n','utf8');
  await until(()=>s.db.prepare("SELECT 1 FROM task_tracking WHERE task='report' AND completed_units=1 AND progress=33").get());
  assert.ok(!fs.existsSync(path.join(h.folder,request.reply)));
  assert.equal(s.db.prepare("SELECT count(*) AS n FROM events WHERE actor='TRAE' AND body='核对输入文件'").get().n,1);
  fs.writeFileSync(path.join(s.info.Project,'brief.txt'),'季度工作简报');
  atomic(path.join(h.folder,request.reply),{summary:'已编辑简报',actions:[{tool:'task_update',args:{id:'report',status:'done',note:'brief.txt'}}]});
  await until(()=>s.db.prepare("SELECT 1 FROM tasks WHERE id='report' AND status='review'").get());
  const {submission}=s.db.prepare("SELECT submission FROM task_tracking WHERE task='report'").get();
  call(s,'Desktop','task_review',{id:'report',submission,decision:'accept'});
  assert.equal(s.db.prepare("SELECT status FROM tasks WHERE id='report'").get().status,'done');
  await until(()=>s.db.prepare("SELECT 1 FROM wake WHERE agent='TRAE' AND state='done'").get());
 }finally{s.db.close();}
});
test('old 0.2 workspace recovers an existing raw receipt and flags missing evidence',async()=>{
 const original=path.resolve(__dirname,'../dist/AgentDesk-Studio-0.2.0/studio/store.cjs');
 const legacy=fs.existsSync(original)?require(original):require('../studio/store.cjs');
 const s=legacy.open(legacy.create('Old workspace recovery').Id);
 try{
  const dir=path.join(s.info.Project,'Art','old');fs.mkdirSync(dir,{recursive:true});for(const file of ['old.fbx','old.blend','preview.png'])fs.writeFileSync(path.join(dir,file),'old asset');
  const insert=s.db.prepare("INSERT INTO jobs VALUES(?,'QA','blender_build','old','{}',?,'running',0,NULL,NULL,?)");
  for(const id of ['legacy-ok','legacy-unknown'])insert.run(id,id,new Date().toISOString());
  atomic(path.join(s.dir,'records','legacy-ok.out.json'),{ok:true,data:{meshes:1,bounds:[1,1,1]}});
  const proc=host(s.info.Id);const [exit]=await once(proc,'exit');assert.equal(exit,0);
  const rows=s.db.prepare('SELECT j.id,j.status,j.error,t.* FROM jobs j JOIN job_times t ON j.id=t.id ORDER BY j.id').all();
  assert.equal(rows.length,2);assert.equal(rows[0].status,'done');assert.equal(rows[1].status,'failed');assert.match(rows[1].error,/待核对/);
  assert.ok(rows.every(r=>r.queue_ms===null&&r.execution_ms===null&&r.recovery_ms>=0));
  console.log('Legacy receipt reconciliation ms',rows.map(r=>r.recovery_ms));
 }finally{s.db.close();}
});

test('a reply arriving mid-turn prevents a forwarded repeat and a fresh turn processes it once',async()=>{
 const s=open(create('Late reply recovery').Id);s.member('QA','tester');
 const records=path.join(s.dir,'records');
 const h=fakeSharedHost();
 const pending=async old=>until(()=>{try{const p=lastRequest(s);return p.id!==old&&p;}catch{}});
 const respond=(p,text,actions)=>atomic(path.join(h.folder,p.reply),{summary:text,actions});
 try{
  call(s,'QA','agent_message',{to:'TRAE',text:'Pick a colour',request:true});
  const first=await pending(null);
  call(s,'QA','agent_message',{to:'TRAE',text:'Use green',request:false});
  respond(first,'asking again',[{tool:'agent_message',args:{to:'QA',text:'Still waiting for colour',request:true}}]);
  const next=await pending(first.id);
  assert.ok(next.prompt.includes('Use green'));
  respond(next,'choice read',[{tool:'agent_message',args:{to:'QA',text:'Using green'}}]);
  await until(()=>s.db.prepare("SELECT count(*) n FROM events WHERE actor='TRAE' AND kind='report'").get().n===2);
  assert.equal(s.db.prepare("SELECT count(*) n FROM events WHERE body='Still waiting for colour'").get().n,0);
  assert.equal(s.db.prepare("SELECT count(*) n FROM events WHERE body='Using green'").get().n,1);
  assert.equal(s.db.prepare("SELECT count(*) n FROM wake WHERE state!='done'").get().n,0);
  assert.ok(s.db.prepare("SELECT seq FROM inbox_checkpoints WHERE agent='TRAE'").get().seq>=s.db.prepare("SELECT seq FROM events WHERE body='Use green'").get().seq);
 }finally{s.db.close();}
});
