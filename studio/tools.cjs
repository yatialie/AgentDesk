'use strict';
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const {key,uid,now,safe}=require('./store.cjs');
const {toolsFor,validate}=require('./schema.cjs');
const {hasGameTools}=require('./workspace-mode.cjs');
const inbox=require('./turn-inbox.cjs');
function snapshot(s,after,includeActivity=true){
 const history=includeActivity?'events':"(SELECT * FROM events WHERE kind!='activity')";
 const events=after===undefined?s.db.prepare('SELECT * FROM (SELECT * FROM '+history+' ORDER BY seq DESC LIMIT 60) ORDER BY seq').all():s.db.prepare('SELECT * FROM '+history+' WHERE seq>? ORDER BY seq LIMIT 200').all(after);
 return {space:s.info,members:s.db.prepare('SELECT * FROM members ORDER BY name').all(),tasks:s.db.prepare('SELECT t.*,p.roles,p.software,k.requires_review,k.progress,k.progress_note,k.completed_units,k.total_units,k.unit,k.updated_at,k.delivery,k.submission,k.decision,k.feedback FROM tasks t LEFT JOIN task_handbooks p ON p.task=t.id LEFT JOIN task_tracking k ON k.task=t.id').all().map(t=>({...t,depends:JSON.parse(t.deps),roles:JSON.parse(t.roles||'[]'),software:JSON.parse(t.software||'[]')})),
   ...(hasGameTools(s.info)?{jobs:s.db.prepare('SELECT id,kind,asset,status,agent,created,error FROM jobs ORDER BY rowid DESC LIMIT 50').all(),
   assets:s.db.prepare('SELECT * FROM assets ORDER BY id').all().map(a=>({id:a.id,...JSON.parse(a.data)})),
   editors:require('./editor.cjs').binaries()}:{}),events,drivers:s.db.prepare('SELECT agent,state,count(*) AS count FROM wake WHERE state!=? GROUP BY agent,state').all('done')};
}
function schedulerPath(){
 const packaged=path.join(__dirname,'..','AgentDesk.exe');
 const development=path.join(__dirname,'..','src','bin','Release','net8.0-windows','AgentDesk.exe');
 const exe=[process.env.AGENTDESK_HOST,packaged,development].find(p=>p&&fs.existsSync(p));
 if(!exe)throw Error('请先生成 AgentDesk C# 调度程序');
 return exe;
}
const starting=new Set();
function runDriver(s,linger=false){
 if(starting.has(s.info.Id))return;
 const exe=schedulerPath();starting.add(s.info.Id);
 const socket=require('node:net').connect('\\\\.\\pipe\\agentdesk-driver-'+s.info.Id);
 socket.on('connect',()=>{starting.delete(s.info.Id);socket.end();});
 socket.once('error',()=>{
  const child=cp.spawn(exe,['--studio-scheduler',s.info.Id,linger?'linger':'once'],{detached:true,stdio:'ignore',windowsHide:true});
  child.on('error',e=>fs.appendFileSync(path.join(s.dir,'records','scheduler.log'),e.message+'\n'));
  child.once('exit',()=>starting.delete(s.info.Id));
  child.once('error',()=>starting.delete(s.info.Id));
  const retry=setTimeout(()=>starting.delete(s.info.Id),300);retry.unref();
  child.unref();
 });
}
function call(s,actor,tool,args,channel='MCP',boundTurn=null){
 const spec=toolsFor(s.info).find(t=>t.name===tool);if(!spec)throw Error('Unknown tool '+tool);validate(spec.inputSchema,args);
 key(actor);const member=n=>{if(!s.db.prepare('SELECT 1 FROM members WHERE name=?').get(key(n)))throw Error('Member has not joined: '+n);};
 const task=id=>s.db.prepare('SELECT * FROM tasks WHERE id=?').get(key(id));
 const asset=id=>JSON.parse(s.db.prepare('SELECT data FROM assets WHERE id=?').get(key(id))?.data||'{}');
 const a=args;
 if(boundTurn&&a.turn_id&&boundTurn!==a.turn_id)throw Error('回合标识不匹配');
 const turnId=boundTurn||a.turn_id;
 if(channel==='Studio TRAE' && (tool==='turn_sync'||tool==='agent_message') && !turnId)
  throw Error('此连接跨回合复用。请在参数 turn_id 中填写当前提示的回合标识。');
 if(tool==='handbook_read'){
  const manuals=require('./handbook.cjs');
  if(!a.roles&&!a.software){
   const archived=manuals.currentTurnBook(s,actor,inbox.activeTurn(s,actor,turnId)?.id);
   if(archived)return archived;
  }
  const h=manuals.compose(s,actor,a);return {actor,roles:h.roles,software:h.software,version:h.version,text:h.text};
 }
 if(tool==='turn_sync')return inbox.sync(s,actor,turnId);
 if(tool==='workspace_delta')return require('./delta.cjs').delta(s,a);
 if(tool==='workspace_inspect')return snapshot(s,a.after);
 if(tool==='inbox_read')return readInbox(s,actor,a.after||0,a.wait_ms||0);
 if(tool==='editor_selection')return require('./editor.cjs').selection(s,a.editor);
 if(tool==='agent_join'){s.member(actor,a.role);return {actor,role:a.role};}
 member(actor);
 if(tool==='queue_stats'){
  const result={};
  for(const field of ['queue_ms','execution_ms','recovery_ms']){
   const values=s.db.prepare('SELECT '+field+' AS value FROM job_times WHERE '+field+' IS NOT NULL ORDER BY '+field).all();
   result[field]={count:values.length,p50:values[Math.ceil(values.length*.5)-1]?.value??null,p95:values[Math.ceil(values.length*.95)-1]?.value??null};
  }
  return result;
 }
 if(tool==='job_get'){const j=s.db.prepare('SELECT j.id,j.status,j.kind,j.asset,j.result,j.error,t.started,t.finished,t.queue_ms,t.execution_ms,t.recovery_ms FROM jobs j LEFT JOIN job_times t ON t.id=j.id WHERE j.id=?').get(a.id);if(!j)throw Error('Unknown job');return {...j,result:j.result?JSON.parse(j.result):null};}
 if(tool==='asset_preview'){
  const d=asset(a.asset);if(!d.blender_build&&!d.unreal_inspect)throw Error('No recorded Blender or UE preview for this asset');
  return readPreview(s,actor,a.asset,inbox.activeTurn(s,actor,turnId)?.id??null);
 }
 if(tool==='asset_inspect'){const data=asset(a.asset);if(!Object.keys(data).length)throw Error('No editor evidence yet');return {id:a.asset,...data};}
 if(tool==='unreal_review')return require('./unreal.cjs').review(s,actor,a,inbox.activeTurn(s,actor,turnId)?.id??null);
 if(tool==='asset_review')return reviewAsset(s,actor,a,inbox.activeTurn(s,actor,turnId)?.id??null);
 let startJob,dispatch=false,prepareTrae=false;
 function wake(agent,detail,origin){
  if(agent==='TRAE')prepareTrae=true;
  return s.wake(agent,detail,origin);
 }
 const result=s.tx(()=>{
  const turn=inbox.activeTurn(s,actor,turnId),origin=turn?.id??null;
   function releaseDependents(id){
    for(const other of s.db.prepare("SELECT * FROM tasks WHERE status IN ('open','blocked')").all()){
     const deps=JSON.parse(other.deps);
     if(deps.includes(id)&&deps.every(d=>task(d).status==='done'))dispatch=wake(other.owner,'依赖已就绪：'+other.id+' '+other.title,origin)||dispatch;
    }
   }
  if(tool==='agent_message'){
   member(a.to);
   const title=a.request?'提问 / 请求':'消息';
   if(turn){
    const existing=s.db.prepare("SELECT seq FROM events WHERE turn_id=? AND target=? AND kind='message' AND title=? AND body=?").get(origin,a.to,title,a.text);
    if(existing)return {to:a.to,sent:true,seq:existing.seq,duplicate:true};
    const changed=inbox.stale(s,actor,turn);
    if(changed)return changed;
   }
   const seq=s.event(actor,'message',title,a.text,a.to,origin);
   if(a.request){
    if(origin)s.db.prepare("UPDATE wake SET origin_turn=NULL WHERE agent=? AND state='queued' AND origin_turn=?").run(a.to,origin);
    dispatch=wake(a.to,actor+'：'+a.text);
   }
   return {to:a.to,sent:true,seq};
  }
  if(tool==='task_assign'){
   const id=key(a.id),deps=[...new Set(a.depends||[])],owner=a.owner||'Unassigned';if(owner!=='Unassigned')member(owner);
   const profile={roles:[...new Set(a.roles||[])].sort(),software:[...new Set(a.software||[])].sort()};
   const old=task(id);if(old){const stored=s.db.prepare('SELECT roles,software FROM task_handbooks WHERE task=?').get(id);
    const same=(!a.roles||JSON.stringify(profile.roles)===(stored?.roles??'[]'))&&(!a.software||JSON.stringify(profile.software)===(stored?.software??'[]'));
    const gate=s.db.prepare('SELECT requires_review FROM task_tracking WHERE task=?').get(id);
    if(same&&!!gate?.requires_review===!!a.requires_review&&old.owner===owner&&old.title===a.title&&old.deps===JSON.stringify(deps)&&old.detail===(a.detail||''))return old;throw Error('Task ID already exists with different parameters');}
   for(const d of deps)if(!task(d))throw Error('Unknown dependency: '+d);
   s.db.prepare('INSERT INTO tasks VALUES(?,?,?,?,?,?)').run(id,a.title,owner,'open',JSON.stringify(deps),a.detail||'');
   s.db.prepare('INSERT INTO task_tracking(task,requires_review,updated_at) VALUES(?,?,?)').run(id,a.requires_review?1:0,now());
   s.db.prepare('INSERT INTO task_handbooks(task,roles,software) VALUES(?,?,?)').run(id,JSON.stringify(profile.roles),JSON.stringify(profile.software));
   s.event(actor,'task','分派 · '+a.title,a.detail||id,owner,origin,id);
   if(owner!=='Unassigned'&&deps.every(d=>task(d).status==='done')){dispatch=wake(owner,'新任务 '+id+'：'+a.title+' '+(a.detail||''),origin)||dispatch;}return task(id);
  }
  if(tool==='task_review'){
   if(actor!=='Desktop')throw Error('仅工作台可以验收交付');
   const t=task(a.id),k=s.db.prepare('SELECT * FROM task_tracking WHERE task=?').get(a.id);
   if(!t||!k?.requires_review||k.submission!==a.submission)throw Error('交付版本已变化，请刷新后重试');
   if(k.decision===a.decision)return t;
   if(t.status!=='review'||k.decision)throw Error('这次交付已经处理');
   if(a.decision==='return'&&!a.note?.trim())throw Error('请填写退回原因');
   const accept=a.decision==='accept';
   s.db.prepare('UPDATE tasks SET status=? WHERE id=?').run(accept?'done':'open',a.id);
   s.db.prepare('UPDATE task_tracking SET decision=?,feedback=?,progress=NULL,progress_note=NULL,completed_units=?,total_units=?,unit=?,updated_at=? WHERE task=?').run(a.decision,a.note||'',accept?k.completed_units:null,accept?k.total_units:null,accept?k.unit:null,now(),a.id);
   s.event(actor,'task',accept?'验收通过 · '+t.title:'退回修改 · '+t.title,a.id+' · '+(a.note||k.delivery),t.owner,origin,a.id);
   if(accept)releaseDependents(a.id);
   else dispatch=wake(t.owner,'退回任务 '+t.id+'：'+a.note,origin)||dispatch;
   return task(a.id);
  }
  if(tool==='task_update'){
   const t=task(a.id);if(!t)throw Error('Unknown task');const owner=a.owner||t.owner;member(owner);
   if(actor!==t.owner&&actor!=='Desktop'&&!(t.status==='open'&&t.owner==='Unassigned'&&owner===actor))throw Error('Only owner, backlog claimant or desktop can update');
   if(t.status==='done'&&a.status!=='done')throw Error('Task is complete; create a follow-up task');
   if(['active','done'].includes(a.status)&&JSON.parse(t.deps).some(d=>task(d).status!=='done'))throw Error('Dependencies not complete');
   const k=s.db.prepare('SELECT * FROM task_tracking WHERE task=?').get(a.id);
   const finalCount=a.status==='done'&&a.work&&a.work.completed===a.work.total;
   if((a.progress!==undefined||a.work)&&a.status!=='active'&&!finalCount)throw Error('执行中可报告进度，交付时可附全部完成的计数');
   if(a.work&&a.work.completed>a.work.total)throw Error('完成数量不能超过总量');
   if(a.work&&a.progress!==undefined)throw Error('请使用数量或百分比中的一种回报进度');
   if(t.status==='review'){
    if(a.status==='done'&&a.note===k?.delivery&&owner===t.owner)return t;
    throw Error('交付正在等待验收');
   }
   if(t.status==='done')return t;
   const delivering=!!k?.requires_review&&a.status==='done';
   if(delivering&&k.decision==='return'&&t.status!=='active')throw Error('退回后请先重新开始执行，再提交修订后的交付');
   if(delivering&&!a.note?.trim())throw Error('请在 note 中说明交付物及验收依据');
   const keep=owner===t.owner&&a.status!=='open';
   const retainCount=keep&&a.progress===undefined;
   const completed=a.work?.completed??(retainCount?k?.completed_units:null)??null;
   const total=a.work?.total??(retainCount?k?.total_units:null)??null;
   const unit=a.work?.unit.trim()??(retainCount?k?.unit:null)??null;
   const progress=a.work?Math.floor(100*completed/total):a.progress??(keep?k?.progress:null)??null;
   const note=a.note??(keep&&t.status===a.status?k?.progress_note:null)??null;
   if(t.status===a.status&&owner===t.owner&&progress===(k?.progress??null)&&completed===(k?.completed_units??null)&&total===(k?.total_units??null)&&unit===(k?.unit??null)&&note===(k?.progress_note??null))return t;
   const status=delivering?'review':a.status;
   s.db.prepare('UPDATE tasks SET status=?,owner=? WHERE id=?').run(status,owner,a.id);
   const measured=a.work?completed+' / '+total+' '+unit:a.progress!==undefined?a.progress+'%':'';
   const state={open:'排队中',active:'执行中',blocked:'阻塞',review:'已提交验收',done:'已完成'}[status];
   const seq=s.event(actor,'task',t.title,[state,measured,a.note].filter(Boolean).join(' · '),owner,origin,t.id);
   s.db.prepare(`INSERT INTO task_tracking(task,progress,progress_note,completed_units,total_units,unit,updated_at) VALUES(?,?,?,?,?,?,?)
    ON CONFLICT(task) DO UPDATE SET progress=excluded.progress,progress_note=excluded.progress_note,completed_units=excluded.completed_units,total_units=excluded.total_units,unit=excluded.unit,updated_at=excluded.updated_at`)
    .run(a.id,delivering?null:progress,delivering?null:note,completed,total,unit,now());
   if(delivering)s.db.prepare('UPDATE task_tracking SET delivery=?,submission=?,decision=NULL,feedback=NULL WHERE task=?').run(a.note,seq,a.id);
   if(owner!==t.owner){dispatch=wake(owner,'接手任务 '+t.id+' '+t.title,origin)||dispatch;}
   if(status==='done')releaseDependents(t.id);
   return task(a.id);
  }
  const id=key(a.asset);key(a.request_id);
  const existing=s.db.prepare('SELECT * FROM jobs WHERE request=?').get(a.request_id);
  if(existing){const old=JSON.parse(existing.args);if(existing.kind!==tool||existing.agent!==actor||Object.keys(a).some(k=>JSON.stringify(old[k])!==JSON.stringify(a[k])))throw Error('Request ID conflict');return {job_id:existing.id,status:existing.status};}
  const data=asset(id);
  if(tool==='unreal_inspect'&&!data.unreal_import)throw Error('请先导入 UE');
  if(tool==='unity_inspect'&&!data.unity_import)throw Error('Import this asset first.');
  if(['unity_import','blender_inspect'].includes(tool)&&!data.blender_build)throw Error('Build the Blender asset first.');
  startJob=uid();s.db.prepare("INSERT INTO jobs VALUES(?,?,?,?,?,?,'queued',0,NULL,NULL,?)").run(startJob,actor,tool,id,JSON.stringify(a),a.request_id,now());
  s.event(actor,'call',tool,id+' · '+channel+' · '+startJob,tool.split('_')[0],origin);return {job_id:startJob,status:'queued'};
 });
 if((startJob||dispatch)&&!fs.existsSync(path.join(s.dir,'pause'))){
  runDriver(s);
  if(prepareTrae){
   const host=require('./trae-host.cjs');
   try{host.ensure(s,'assignment or request');}catch(e){host.trace(s,{event:'prepare_error',message:e.message});}
  }
 }
 return result;
}
async function readPreview(s,actor,id,turn){
 const ue=JSON.parse(s.db.prepare('SELECT data FROM assets WHERE id=?').get(id)?.data||'{}').unreal_inspect;
 const relativePath='Art/'+key(id)+'/'+(ue?'unreal-preview.png':'preview.png');
 const bytes=await fs.promises.readFile(safe(s.info.Project,relativePath));
 if(bytes.length<24||bytes.length>8*1024*1024||!bytes.subarray(0,8).equals(Buffer.from('89504e470d0a1a0a','hex')))throw Error('Invalid workspace preview PNG');
 const metadata={asset:id,relativePath,sha256:require('node:crypto').createHash('sha256').update(bytes).digest('hex'),width:bytes.readUInt32BE(16),height:bytes.readUInt32BE(20)};
 if(ue&&metadata.sha256!==ue.previewHash)throw Error('UE 预览已变化，请重新读回。');
 s.event(actor,'preview','读取资产预览',relativePath+' · SHA-256 '+metadata.sha256,'',turn);
 return {content:[{type:'image',mimeType:'image/png',data:bytes.toString('base64')},{type:'text',text:JSON.stringify(metadata)}],structuredContent:metadata};
}
async function reviewAsset(s,actor,a,turnId){
 const get=()=>s.db.prepare("SELECT data,(SELECT revision FROM ui_changes WHERE entity='assets' AND item=?) AS version FROM assets WHERE id=?").get(a.asset,a.asset);
 const pending=()=>s.db.prepare("SELECT 1 FROM jobs WHERE asset=? AND status IN ('queued','running')").get(a.asset);
 const before=get(),d=JSON.parse(before?.data||'{}'),r=d.unity_inspect,b=d.blender_build,imp=d.unity_import,tol=a.tolerance_m??.01;
 if(!r||!b||!imp)throw Error('Requires Blender build, Unity import and separate Unity readback.');
 if(pending())throw Error('Editor jobs still pending');
 const {hashFile,unchanged}=require('./hash.cjs');
 const model=await hashFile(safe(s.info.Project,'Art/'+a.asset+'/'+a.asset+'.fbx'));
 const files=[model];const checksum=model.hash;
 let fresh=true;
 for(const item of ['prefab','scene']){
  if(!r[item+'Hash'])continue;
  const file=await hashFile(safe(s.info.Project,'Unity/'+r[item]));
  files.push(file);fresh=fresh&&file.hash===r[item+'Hash'];
 }
 return s.tx(()=>{
  if(get()?.version!==before.version||pending()||!files.every(unchanged))throw Error('验收期间资产已变化，请重新验收');
   const close=(x,y)=>Math.abs(x-y)<=tol;
   const shape=r.sizeX===undefined||(close(r.sizeX,b.bounds[0])&&close(r.sizeZ,b.bounds[1])&&close(r.colliderSize?.y,r.height)&&close(r.colliderSize?.x,r.sizeX)&&close(r.colliderSize?.z,r.sizeZ));
   const passed=fresh&&shape&&close(r.height,a.height_m)&&close(b.bounds[2],a.height_m)&&Math.abs(r.bottom)<=tol&&r.collider&&r.guid&&r.guid===imp.guid&&r.meshes>0&&r.materialSlots>0&&r.sourceHash===checksum&&b.sourceHash===checksum;
   const review={passed:!!passed,actor,note:a.note,height:r.height,target:a.height_m,tolerance:tol,at:now(),sourceHash:checksum};
   d.review=review;s.db.prepare('UPDATE assets SET data=? WHERE id=?').run(JSON.stringify(d),a.asset);
   s.event(actor,'review',passed?'验收通过':'验收退回',a.note+' · '+r.height.toFixed(3)+' m · '+r.triangles+' tris',a.asset,turnId);return review;
 });
}
module.exports={snapshot,call,runDriver,schedulerPath};
function readInbox(s,actor,after,wait){
 const read=()=>s.db.prepare('SELECT * FROM events WHERE target=? AND seq>? ORDER BY seq LIMIT 128').all(actor,after);
 const pack=events=>({events,cursor:events.at(-1)?.seq??after});
 const initial=read();if(initial.length||!wait)return pack(initial);
 return new Promise((resolve,reject)=>{
  let timer,watcher;
  function finish(){try{const rows=read();if(rows.length){clearTimeout(timer);watcher.close();resolve(pack(rows));}}catch(e){watcher?.close();clearTimeout(timer);reject(e);}}
  watcher=fs.watch(s.dir,()=>finish());timer=setTimeout(()=>{watcher.close();resolve(pack(read()));},wait);
  watcher.once('error',e=>{clearTimeout(timer);watcher.close();reject(e);});finish();
 });
}

