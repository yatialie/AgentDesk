'use strict';
const fs=require('node:fs'), path=require('node:path'), crypto=require('node:crypto');
const {DatabaseSync}=require('node:sqlite');
const defaults=require('./handbook-defaults.json');
const deskDefaults=require('./desk-handbook.json');
const {workspaceMode,hasGameTools}=require('./workspace-mode.cjs');
const {root,key}=require('./store.cjs');
const digest=text=>crypto.createHash('sha256').update(text).digest('hex');
const roles=defaults.filter(m=>m.group==='岗位').map(m=>m.id);
const software=defaults.filter(m=>m.group==='专业软件').map(m=>m.id);
function database(){
 const home=path.dirname(root);
 fs.mkdirSync(home,{recursive:true});
 const db=new DatabaseSync(path.join(home,'handbooks.sqlite'));
 db.exec('PRAGMA busy_timeout=6000; CREATE TABLE IF NOT EXISTS edits(scope TEXT,id TEXT,body TEXT,rev INTEGER DEFAULT 0,PRIMARY KEY(scope,id))');
 return db;
}
function library(mode){return workspaceMode(mode)==='desk'?deskDefaults:defaults;}
function globalScope(mode){return mode==='desk'?'global:desk':'global';}
function catalog(space,mode='studio'){
 const db=database();
 try{
  const scope=globalScope(mode);
  const rows=db.prepare('SELECT * FROM edits WHERE scope IN (?,?)').all(scope,space||scope);
  const find=(scope,id)=>rows.find(r=>r.scope===scope&&r.id===id);
  return library(mode).map(m=>{
   const global=find(scope,m.id),local=space&&find(space,m.id);
   return {...m,global:global?.body??m.text,globalRev:global?.rev??0,globalEdited:global?.body!=null,
    effective:local?.body??global?.body??m.text,localRev:local?.rev??0,localEdited:local?.body!=null};
  });
 }finally{db.close();}
}
function save(space,scope,changes,mode='studio'){
 if(!['global','space'].includes(scope)||scope==='space'&&!space)throw Error('请选择可以保存的范围');
 const modules=library(mode);
 if(!Array.isArray(changes)||!changes.length||changes.length>modules.length)throw Error('请选择要保存的手册');
 const db=database(),target=scope==='global'?globalScope(mode):space;
 try{
  db.exec('BEGIN IMMEDIATE');
  for(const {id,body,rev} of changes){
   if(!modules.some(m=>m.id===id)||body!==null&&(typeof body!=='string'||!body.trim()||body.length>12000))throw Error('正文须为 1 至 12000 字符');
   const old=db.prepare('SELECT rev FROM edits WHERE scope=? AND id=?').get(target,id);
   if((old?.rev??0)!==rev)throw Error('另一个窗口已更新此手册，请重新打开并核对后保存');
   db.prepare('INSERT INTO edits(scope,id,body,rev) VALUES(?,?,?,1) ON CONFLICT(scope,id) DO UPDATE SET body=excluded.body,rev=edits.rev+1').run(target,id,body);
  }
  db.exec('COMMIT');
 }catch(e){db.exec('ROLLBACK');throw e;}finally{db.close();}
 return catalog(space,mode);
}
function unique(items,allowed){
 if(!Array.isArray(items)||items.some(x=>!allowed.includes(x)))throw Error('未知的手册选择');
 return allowed.filter(x=>items.includes(x));
}
function detect(text){
 const find=map=>Object.entries(map).filter(([,pattern])=>pattern.test(text)).map(([k])=>k);
 return {roles:find({planner:/规划|派单|策划|planner/i,executor:/建模|制作|执行|modeling|executor/i,integrator:/导入|集成|import|integrator/i,reviewer:/验收|reviewer|acceptance/i,coordinator:/监视|协调|coordinator/i}),
  software:find({blender:/blender|\.blend\b|建模/i,unity:/unity|prefab/i,unreal:/unreal|虚幻|\bUE[45]?\b/i,maya:/maya/i})};
}
function profile(s,actor,context={},mode=workspaceMode(s?.info.Mode)){
 const own=s?s.db.prepare("SELECT t.*,p.roles,p.software FROM tasks t LEFT JOIN task_handbooks p ON p.task=t.id WHERE t.owner=? AND t.status NOT IN ('done','review') ORDER BY t.rowid").all(actor):[];
 const all=s?s.db.prepare('SELECT id,status FROM tasks').all():[];
 const ready=own.filter(t=>JSON.parse(t.deps).every(id=>all.find(d=>d.id===id)?.status==='done'));
 const use=ready.length?ready:own;
 const r=[],sw=[];
 for(const t of use){
  const inferred=detect(t.title+' '+t.detail),savedR=JSON.parse(t.roles||'[]'),savedS=JSON.parse(t.software||'[]');
  r.push(...(savedR.length?savedR:inferred.roles.length?inferred.roles:['executor']));
  sw.push(...(savedS.length?savedS:inferred.software));
 }
 if(!use.length){
  const member=s?.db.prepare('SELECT role FROM members WHERE name=?').get(actor);
  const memberRole=detect(member?.role||'').roles;
  const incoming=detect((context.work||[]).join(' '));
  r.push(...(memberRole.length?memberRole:incoming.roles.includes('planner')?['planner']:incoming.roles.length?incoming.roles:['planner']));
  sw.push(...incoming.software);
 }else if(!ready.length&&context.events?.some(e=>e.kind==='message'))r.push('planner');
 return {roles:unique(context.roles??r,roles),software:mode==='studio'?unique(context.software??sw,software):[]};
}
function compose(s,actor,context={},overrides={},mode=workspaceMode(s?.info.Mode)){
 key(actor);
 const selection=profile(s,actor,context,mode);
 const provider=['codex','trae'].includes(actor.toLowerCase())?actor.toLowerCase():'external';
 const ids=['common',...selection.roles,...selection.software,provider];
 const entries=catalog(s?.info.Id,mode);
 const modules=ids.map(id=>{
  const m=entries.find(x=>x.id===id),body=Object.hasOwn(overrides,id)?overrides[id]:m.effective;
  if(typeof body!=='string'||!body.trim()||body.length>12000)throw Error('预览正文须为 1 至 12000 字符');
  return {id,label:m.label,body,source:m.localEdited?'空间':m.globalEdited?'全局':'内置',sha256:digest(body)};
 });
 const text=modules.map(m=>'【'+m.label+'】\n'+m.body).join('\n\n');
 return {actor,...selection,modules,text,version:digest(text)};
}
function render(s,actor,inbox,id,handbook){
 const state=inbox.snapshot,views={members:state.members.map(m=>m.name),tasks:state.tasks,jobs:state.jobs,assets:state.assets,history:state.events.filter(e=>e.kind!=='handbook'&&e.kind!=='activity').slice(-20)};
 let text='你是共享空间的成员 '+actor+'。\n\n'+handbook.text+'\n\n【本轮工作】\n'+inbox.work.join('\n')+
  '\n定向收件箱 '+JSON.stringify({turn_id:id,cursor:inbox.cursor,more:inbox.more,events:inbox.events})+'\n空间快照 '+JSON.stringify(views);
 if(!hasGameTools(s.info))text+='\n项目目录：'+(s.info.Project||'预览空间')+'。在此目录读写任务交付物，协作状态通过 MCP 更新。';
 text+='\n任务开始或完成一个可核查的步骤时，用 task_update 的 note 写明当前步骤与结果。有实际总量时用 work 回报 completed、total 和 unit；只有实测百分比时用 progress。暂时无法量化时仅更新文字。阻塞时说明等待事项。';
 text+='\n【调用契约】使用稳定的 ASCII 标识。优先使用注册的 agentdesk MCP。工具签名 '+JSON.stringify(require('./schema.cjs').toolsFor(s.info));
 if(!['Codex','TRAE'].includes(actor))return text+'\n外部客户端通过 MCP 交接，按 cursor 读取 inbox_read。';
 text+='\n自动回合结束时仅输出 JSON 对象 {"summary":"实际工作汇报","actions":[]}。待转发调用写为 {"tool":"工具名","args":{...}}；原生已调用的动作不重复。request:true 请求对方处理；正常依赖自动唤醒。';
 if(actor==='TRAE'){
  const prefix='receipts/'+s.info.Id+'/'+id;
  text+='\n回执须是可解析的 UTF-8 JSON；字符串内引用用中文引号，写完核对格式。当前是 AgentDesk 的 TRAE 共享窗口，空间 '+s.info.Id+'，工程 '+(s.info.Project||'预览空间')+'。本窗口所有工作空间操作通过本轮回执转发到指定空间；不要调用其他空间的原生 MCP。';
  text+='\n执行中取得阶段结果时，立即在共享窗口目录的 '+prefix+'.progress.jsonl 追加一行 JSON，字段为 note、可选 task_id 和可选 work 或 progress。填写正在执行且归你负责的实际任务 ID；尚无任务时只写 note。工作台会在回合结束前读取，已回报的步骤无需再列入 actions。';
  text+='\n用文件编辑工具在当前 TRAE 工作目录写 '+prefix+'.json 后结束本轮。';
 }
 return text;
}
function archive(s,id,handbook,text){
 const file=path.join(s.dir,'records',handbook.actor+'-'+key(id));
 fs.writeFileSync(file+'.prompt.txt',text,{flag:'wx'});
 const manifest={turn:id,actor:handbook.actor,roles:handbook.roles,software:handbook.software,version:handbook.version,handbookLength:handbook.text.length,modules:handbook.modules.map(({body,...m})=>m),promptSha256:digest(text)};
 fs.writeFileSync(file+'.handbook.json',JSON.stringify(manifest,null,2),{flag:'wx'});
 s.event(handbook.actor,'handbook','本轮协作手册',handbook.modules.map(m=>m.label).join(' · ')+'\n版本 '+manifest.version.slice(0,12),'',id);
}
function historical(s,actor,id){
 const file=path.join(s.dir,'records',key(actor)+'-'+key(id));
 const manifest=JSON.parse(fs.readFileSync(file+'.handbook.json','utf8')),text=fs.readFileSync(file+'.prompt.txt','utf8');
 if(digest(text)!==manifest.promptSha256)throw Error('回合原文校验失败');
 return {manifest,text};
}
function currentTurnBook(s,actor,turn){
 if(!turn)return null;
 const file=path.join(s.dir,'records',key(actor)+'-'+key(turn)+'.handbook.json');
 if(!fs.existsSync(file))return null;
 const {manifest,text}=historical(s,actor,turn);
 const start=('你是共享空间的成员 '+actor+'。\n\n').length;
 const end=manifest.handbookLength!==undefined?start+manifest.handbookLength:text.indexOf('\n\n【本轮工作】',start);
 const body=text.slice(start,end);
 if(digest(body)!==manifest.version)throw Error('手册正文与回合版本不符');
 return {actor,roles:manifest.roles,software:manifest.software,version:manifest.version,text:body};
}
module.exports={roles,software,catalog,save,profile,compose,render,archive,historical,currentTurnBook,digest};
