'use strict';
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');
const {DatabaseSync}=require('node:sqlite');
const {workspaceMode}=require('./workspace-mode.cjs');
const root=path.join(process.env.LOCALAPPDATA,'AgentDesk','runs');
const now=()=>new Date().toISOString();
const uid=()=>crypto.randomUUID().replaceAll('-','');
function key(value){if(typeof value!=='string'||!/^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$/.test(value)||/^(con|prn|aux|nul|com[0-9]|lpt[0-9])$/i.test(value))throw Error('Use a 1–64 character ASCII identifier');return value;}
function atomic(file,obj,retryMs=0){
  const tmp=file+'.'+uid()+'.tmp',deadline=Date.now()+retryMs;
  try{
    fs.writeFileSync(tmp,JSON.stringify(obj,null,2),{flag:'wx'});
    for(let delay=15;;delay=Math.min(150,delay*2)){
      try{fs.renameSync(tmp,file);return;}
      catch(error){
        // Short-lived Windows readers sometimes open the manifest without delete sharing.
        if(!['EPERM','EACCES','EBUSY'].includes(error.code)||Date.now()>=deadline)throw error;
        Atomics.wait(new Int32Array(new SharedArrayBuffer(4)),0,0,delay);
      }
    }
  }catch(error){fs.rmSync(tmp,{force:true});throw error;}
}
function safe(root,rel){
  const base=path.resolve(root),dest=path.resolve(base,rel);
  if(!dest.startsWith(base+path.sep))throw Error('Path outside workspace');
  let p=base;
  for(const part of path.relative(base,dest).split(path.sep)){p=path.join(p,part);if(fs.existsSync(p)&&fs.lstatSync(p).isSymbolicLink())throw Error('Linked output path: '+p);}
  return dest;
}
function create(title,project,mode='studio'){
  workspaceMode(mode);
  // The shared TRAE host routes both profiles by this existing workspace ID format.
  const id='studio-'+uid().slice(0,12),dir=path.join(root,id);
  const work=project?fs.realpathSync(project):path.join(dir,'project');
  if(project&&!fs.statSync(work).isDirectory())throw Error('请选择目录');
 if(project){const existing=list().find(r=>path.resolve(r.Project).toLowerCase()===work.toLowerCase());if(existing)return existing;}
  fs.mkdirSync(path.join(dir,'records'),{recursive:true});fs.mkdirSync(work,{recursive:true});
  const info={Id:id,Title:title,Project:work,Created:now(),Mode:mode,...(mode==='studio'?{Studio:true}:{})};
  atomic(path.join(dir,'run.json'),info);atomic(path.join(dir,'AgentDesk.code-workspace'),{folders:[{path:work}]});
  const s=open(id);s.member('Desktop','工作台');s.member('Codex','通用 Agent');s.member('TRAE','通用 Agent');
  s.event('Desktop','space','创建空间',title);s.db.close();return info;
}
function open(id){
  const dir=path.join(root,key(id));const info=JSON.parse(fs.readFileSync(path.join(dir,'run.json'),'utf8'));
  if(!info.Mode&&!info.Studio)throw Error('请选择共享工作空间');
  workspaceMode(info.Mode);
  const db=new DatabaseSync(path.join(dir,'studio.sqlite'));db.exec('PRAGMA busy_timeout=6000; PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;');
  db.exec('CREATE TABLE IF NOT EXISTS members(name TEXT PRIMARY KEY,role TEXT,seen TEXT);'+
    'CREATE TABLE IF NOT EXISTS events(seq INTEGER PRIMARY KEY,at TEXT,actor TEXT,kind TEXT,title TEXT,body TEXT,target TEXT);'+
    'CREATE TABLE IF NOT EXISTS tasks(id TEXT PRIMARY KEY,title TEXT,owner TEXT,status TEXT,deps TEXT,detail TEXT);'+
    'CREATE TABLE IF NOT EXISTS jobs(id TEXT PRIMARY KEY,agent TEXT,kind TEXT,asset TEXT,args TEXT,request TEXT UNIQUE,status TEXT,pid INTEGER,result TEXT,error TEXT,created TEXT);'+
    'CREATE TABLE IF NOT EXISTS assets(id TEXT PRIMARY KEY,data TEXT);'+
    'CREATE TABLE IF NOT EXISTS wake(id INTEGER PRIMARY KEY,agent TEXT,detail TEXT,state TEXT);');
  db.exec(`CREATE TABLE IF NOT EXISTS task_tracking(
   task TEXT PRIMARY KEY REFERENCES tasks(id) ON DELETE CASCADE,
   requires_review INTEGER NOT NULL DEFAULT 0, progress INTEGER,
   progress_note TEXT, delivery TEXT, submission INTEGER, decision TEXT, feedback TEXT)`);
  installStudioSchema(db);
  db.exec('CREATE TABLE IF NOT EXISTS task_handbooks(task TEXT PRIMARY KEY REFERENCES tasks(id),roles TEXT NOT NULL,software TEXT NOT NULL)');
  let scheduled=false;
  function signal(){if(!scheduled){scheduled=true;setImmediate(()=>{scheduled=false;fs.writeFile(path.join(dir,'space.signal'),uid(),()=>{});});}}
  function event(actor,kind,title,body='',target='',turnId=null,taskId=null){
   const row=db.prepare('INSERT INTO events(at,actor,kind,title,body,target,turn_id,task_id) VALUES(?,?,?,?,?,?,?,?)').run(now(),actor,kind,title,body,target,turnId,taskId);
   signal();return Number(row.lastInsertRowid);
  }
  function member(name,role){db.prepare('INSERT INTO members VALUES(?,?,?) ON CONFLICT(name) DO UPDATE SET seen=excluded.seen,role=COALESCE(NULLIF(excluded.role,\'\'),members.role)').run(key(name),role||'',now());signal();}
  function tx(fn){db.exec('BEGIN IMMEDIATE');try{const x=fn();db.exec('COMMIT');return x;}catch(e){db.exec('ROLLBACK');throw e;}}
  function wake(agent,detail,origin=null){if(!['Codex','TRAE'].includes(agent))return false;db.prepare("INSERT INTO wake(agent,detail,state,origin_turn) VALUES(?,?,'queued',?)").run(agent,detail,origin);return true;}
  return {dir,info,db,event,member,tx,wake,signal};
}
// Shared by legacy 0.2 spaces and new spaces. Install all triggers atomically.
function installStudioSchema(db){
 if(db.prepare('PRAGMA user_version').get().user_version>=4)return;
 db.exec('BEGIN IMMEDIATE');
 try{
  if(db.prepare('PRAGMA user_version').get().user_version===0){
   db.exec(`CREATE TABLE ui_clock(revision INTEGER NOT NULL);
    INSERT INTO ui_clock VALUES(0);
    CREATE TABLE ui_changes(entity TEXT, item TEXT, revision INTEGER, PRIMARY KEY(entity,item));
    CREATE INDEX ui_revision ON ui_changes(revision);
    CREATE TABLE attempts(id TEXT PRIMARY KEY,kind TEXT NOT NULL,subject TEXT NOT NULL,payload TEXT NOT NULL,
      started INTEGER NOT NULL,worker_pid INTEGER,worker_start TEXT,recovery_started INTEGER);
    CREATE TABLE job_times(id TEXT PRIMARY KEY,started INTEGER,finished INTEGER,queue_ms INTEGER,execution_ms INTEGER,recovery_ms INTEGER);
    CREATE INDEX jobs_status ON jobs(status);
    CREATE INDEX wake_state_agent ON wake(state,agent);
    CREATE INDEX inbox_target_seq ON events(target,seq);`);
   for(const [entity,key] of Object.entries({members:'name',tasks:'id',jobs:'id',assets:'id',wake:'agent'})){
    for(const action of ['INSERT','UPDATE','DELETE']){
     const row=action==='DELETE'?'OLD':'NEW';
     db.exec(`CREATE TRIGGER ui_${entity}_${action} AFTER ${action} ON ${entity} BEGIN
       UPDATE ui_clock SET revision=revision+1;
       DELETE FROM ui_changes WHERE entity='${entity}' AND item=${row}.${key};
       INSERT INTO ui_changes SELECT '${entity}',${row}.${key},revision FROM ui_clock;
      END;`);
    }
   }
   db.exec('PRAGMA user_version=1');
  }
  if(db.prepare('PRAGMA user_version').get().user_version===1){
   db.exec(`ALTER TABLE wake ADD COLUMN origin_turn TEXT;
    ALTER TABLE attempts ADD COLUMN seen_seq INTEGER;
    ALTER TABLE attempts ADD COLUMN refresh_needed INTEGER NOT NULL DEFAULT 0;
    ALTER TABLE events ADD COLUMN turn_id TEXT;
    CREATE INDEX events_turn ON events(turn_id) WHERE turn_id IS NOT NULL;
    CREATE TABLE inbox_checkpoints(agent TEXT PRIMARY KEY,seq INTEGER NOT NULL);
    PRAGMA user_version=2;`);
  }
  if(db.prepare('PRAGMA user_version').get().user_version===2){
   db.exec('CREATE TABLE trae_launch(id INTEGER PRIMARY KEY,started INTEGER NOT NULL); PRAGMA user_version=3');
  }
  if(db.prepare('PRAGMA user_version').get().user_version===3){
   db.exec(`ALTER TABLE task_tracking ADD COLUMN completed_units INTEGER;
    ALTER TABLE task_tracking ADD COLUMN total_units INTEGER;
    ALTER TABLE task_tracking ADD COLUMN unit TEXT;
    ALTER TABLE task_tracking ADD COLUMN updated_at TEXT;
    ALTER TABLE events ADD COLUMN task_id TEXT;
    PRAGMA user_version=4`);
  }
  db.exec('COMMIT');
 }catch(e){db.exec('ROLLBACK');throw e;}
}
function list(){if(!fs.existsSync(root))return [];return fs.readdirSync(root).filter(x=>x.startsWith('studio-')).flatMap(x=>{try{return [JSON.parse(fs.readFileSync(path.join(root,x,'run.json'),'utf8'))];}catch{return [];}}).sort((a,b)=>b.Created.localeCompare(a.Created));}
module.exports={open,create,list,safe,key,uid,atomic,now,root};

