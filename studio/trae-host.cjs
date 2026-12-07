'use strict';
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const {DatabaseSync}=require('node:sqlite');
const {uid,atomic,key}=require('./store.cjs');
const sleep=ms=>new Promise(r=>setTimeout(r,ms));
const home=()=>path.join(process.env.LOCALAPPDATA,'AgentDesk','trae-workbench');
function layout(){
 const root=home(),folder=path.join(root,'desk'),queue=path.join(root,'queue'),workspace=path.join(root,'AgentDesk Studio.code-workspace');
 for(const p of [folder,queue])fs.mkdirSync(p,{recursive:true});
 if(!fs.existsSync(workspace))atomic(workspace,{folders:[{name:'AgentDesk',path:'desk'}]});
 return {root,folder,queue,workspace};
}
function stage(){
 const dir=path.join(home(),'extension');fs.mkdirSync(dir,{recursive:true});
 for(const name of ['package.json','extension.js']){
  const dest=path.join(dir,name),bytes=fs.readFileSync(path.resolve(__dirname,'../bridge',name));
  if(!fs.existsSync(dest)||!bytes.equals(fs.readFileSync(dest))){const tmp=dest+'.'+uid();fs.writeFileSync(tmp,bytes);fs.renameSync(tmp,dest);}
 }
 return dir;
}
function ready(){
 try{const h=JSON.parse(fs.readFileSync(path.join(home(),'host.json')));if(h.protocol!==4||!h.ready||Date.now()-h.at>20000)return false;process.kill(h.pid,0);return true;}catch{return false;}
}
function trace(s,entry){fs.appendFileSync(path.join(s.dir,'records','trae-connection.jsonl'),JSON.stringify({at:new Date().toISOString(),...entry})+'\n');}
function ensure(s,reason){
 if(ready())return;
 const h=layout();
 const exe=[path.join(process.env.LOCALAPPDATA,'Programs'),process.env.ProgramFiles,process.env['ProgramFiles(x86)']]
  .filter(Boolean).map(root=>path.join(root,'Trae CN','Trae CN.exe')).find(p=>fs.existsSync(p));
 if(!exe)throw Error('找不到 TRAE CN');
 const db=new DatabaseSync(path.join(h.root,'launcher.sqlite'));let claimed;
 try{db.exec('PRAGMA busy_timeout=5000; CREATE TABLE IF NOT EXISTS launches(id INTEGER PRIMARY KEY,at INTEGER)');
 const at=Date.now();claimed=db.prepare('INSERT INTO launches VALUES(1,?) ON CONFLICT(id) DO UPDATE SET at=excluded.at WHERE at<?').run(at,at-45000).changes;}finally{db.close();}
 if(!claimed)return;
 const ext=stage();trace(s,{event:'open_shared_workspace',reason,workspace:h.workspace});
 const child=cp.spawn(exe,[path.join(path.dirname(exe),'resources/app/out/cli.js'),'--extensionDevelopmentPath='+ext,h.workspace],{env:{...process.env,ELECTRON_RUN_AS_NODE:'1'},windowsHide:true,stdio:'ignore',detached:true});
 child.on('error',e=>trace(s,{event:'launch_error',message:e.message}));child.unref();
}
function route(s,inbox){
 const available=inbox.snapshot.tasks.filter(t=>t.owner==='TRAE'&&t.status!=='done'&&t.depends.every(d=>inbox.snapshot.tasks.find(x=>x.id===d)?.status==='done'));
 const work=inbox.work.join(' ');
 const task=available.find(t=>work.includes(t.id))||available.find(t=>t.status==='active')||available[0];
 return task?.id||'inbox';
}
function enqueue(s,id,task,prompt,legacy=false){
 const h=layout(),rel=path.join('receipts',key(s.info.Id),key(id)+'.json'),reply=path.join(h.folder,rel);
 fs.mkdirSync(path.dirname(reply),{recursive:true});
 const request={id,space:s.info.Id,task:key(task),prompt,created:Date.now(),reply:rel};
 atomic(path.join(s.dir,'records',id+(legacy?'.hub.json':'.request.json')),request);
 atomic(path.join(h.queue,id+'.json'),{space:s.info.Id,task,id,created:request.created});
 return reply;
}
async function waitForDelivery(s,id,reply){
 const dir=path.join(s.dir,'records'),start=Date.now();
 while(!fs.existsSync(reply)&&!fs.existsSync(path.join(dir,id+'.sent'))){
  if(fs.existsSync(path.join(dir,id+'.error')))throw Error(fs.readFileSync(path.join(dir,id+'.error'),'utf8'));
  ensure(s,'queued turn');
  if(Date.now()-start>600000)throw Error('TRAE 共享窗口投递超时，请查看本轮连接记录');
  await sleep(500);
 }
}
module.exports={layout,route,enqueue,ensure,ready,stage,trace,waitForDelivery};
