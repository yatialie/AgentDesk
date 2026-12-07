'use strict';
const fs=require('node:fs'),path=require('node:path'),net=require('node:net'),cp=require('node:child_process'),crypto=require('node:crypto');
const {safe,atomic}=require('./store.cjs');
const blenderScript=path.join(__dirname,'editors','blender.py');
async function liveUnity(projectDir,request){
 const e=path.join(projectDir,'Library','AgentDeskLive.json');if(!fs.existsSync(e))return null;
 const ep=JSON.parse(fs.readFileSync(e,'utf8'));
 return live({host:'127.0.0.1',port:ep.port},{...request,token:ep.token});
}
async function selection(s,editor){
 let answer;
 if(editor==='blender'){
  const f=path.join(s.dir,'blender-live.json');if(fs.existsSync(f)){const b=JSON.parse(fs.readFileSync(f));answer=await live({host:'127.0.0.1',port:b.port},{kind:'selection',token:b.token});}
 }else{
  answer=await liveUnity(path.join(s.info.Project,'Unity'),{kind:'selection'});
 }
 if(!answer)throw Error('该空间的编辑器窗口未连接，请在工作台中打开对应软件。');
 if(!answer.ok)throw Error(answer.error);return answer.data||answer;
}
function binaries(){
 const base=path.join(process.env.ProgramFiles,'Unity','Hub','Editor');
 const versions=fs.existsSync(base)?fs.readdirSync(base).sort((a,b)=>b.localeCompare(a,undefined,{numeric:true})):[];
 const unity=[process.env.AGENTDESK_UNITY,...['6000.3.28f1',...versions].map(v=>path.join(base,v,'Editor','Unity.exe'))].find(x=>x&&fs.existsSync(x));
 const foundations=path.join(process.env.ProgramFiles,'Blender Foundation');
 const blender=[process.env.AGENTDESK_BLENDER,path.join(process.env['ProgramFiles(x86)'],'Steam','steamapps','common','Blender','blender.exe'),...(fs.existsSync(foundations)?fs.readdirSync(foundations).reverse().map(d=>path.join(foundations,d,'blender.exe')):[])].find(x=>x&&fs.existsSync(x));
 return {unity,blender,unreal:require('./unreal.cjs').binary()};
}
function project(s){
 const p=safe(s.info.Project,'Unity');const owner=path.join(p,'ProjectSettings','AgentDeskPipe.txt');
 if(fs.existsSync(p)&&!fs.existsSync(owner)&&fs.readdirSync(p).length)throw Error('Workspace already contains an unmanaged Unity directory. Choose a separate workspace.');
 const pipe='agentdesk-'+crypto.createHash('sha256').update(p.toLowerCase()).digest('hex').slice(0,24);
 for(const d of ['Assets/Editor','Packages','ProjectSettings'])fs.mkdirSync(safe(s.info.Project,'Unity/'+d),{recursive:true});
 if(!fs.existsSync(owner)){
  fs.writeFileSync(owner,pipe);
  const unity=binaries().unity;if(!unity)throw Error('Unity Editor missing');
  fs.writeFileSync(path.join(p,'ProjectSettings','ProjectVersion.txt'),'m_EditorVersion: '+path.basename(path.dirname(path.dirname(unity)))+'\n');
  atomic(path.join(p,'Packages','manifest.json'),{dependencies:{'com.unity.modules.physics':'1.0.0','com.unity.modules.jsonserialize':'1.0.0','com.unity.modules.imgui':'1.0.0'}});
 }
 const adapter=safe(s.info.Project,'Unity/Assets/Editor/DeskUnity.cs'),source=fs.readFileSync(path.join(__dirname,'editors','DeskUnity.cs'));
 if(!fs.existsSync(adapter)||!source.equals(fs.readFileSync(adapter)))fs.writeFileSync(adapter,source);
 return {p,pipe};
}
function spawnRun(exe,args,env,log,timeout){
 return new Promise((resolve,reject)=>{
  const fd=fs.openSync(log,'a'),started=Date.now();let child,timedOut=false;
  try{child=cp.spawn(exe,args,{env:{...process.env,...env},windowsHide:true,stdio:['ignore',fd,fd]});}finally{fs.closeSync(fd);}
  if(child.pid)atomic(log.slice(0,-4)+'.process.json',{pid:child.pid,started,executable:exe});
  const t=setTimeout(()=>{timedOut=true;child.kill();},timeout);t.unref();
  child.once('error',e=>{clearTimeout(t);reject(e);});child.once('exit',code=>{clearTimeout(t);if(timedOut)reject(Error('Editor timed out: '+log));else if(code===0)resolve();else reject(Error('Editor exit '+code+' · '+log));});
 });
}
function live(endpoint,request){
 return new Promise((resolve,reject)=>{
  const sock=net.connect(endpoint);let sent=false,buffer='';
  sock.on('connect',()=>{sent=true;sock.write(JSON.stringify(request)+'\n');});
  sock.setEncoding('utf8');sock.setTimeout(600000,()=>sock.destroy(Error('Editor unresponsive')));
  sock.on('data',str=>{buffer+=str;if(buffer.includes('\n')){try{resolve(JSON.parse(buffer.split('\n')[0]));}catch(e){reject(e);}sock.destroy();}});
  sock.on('error',e=>{if(!sent&&['ENOENT','ECONNREFUSED'].includes(e.code))resolve(null);else reject(e);});
  sock.on('close',()=>{if(sent&&!buffer.includes('\n'))reject(Error('Editor disconnected during execution'));});
 });
}
async function openEditor(s,which,asset){
 const exe=binaries()[which];if(!exe)throw Error('Editor not installed: '+which);
 let args;
 if(which==='unreal'){
  const ue=require('./unreal.cjs'),file=ue.project(s);
  const data=asset&&JSON.parse(s.db.prepare('SELECT data FROM assets WHERE id=?').get(asset)?.data||'{}');
  const args=[file];if(data?.unreal_import?.level)args.push(data.unreal_import.level);
  const gui=path.join(path.dirname(exe),'UnrealEditor.exe');
  const child=cp.spawn(gui,args,{detached:true,stdio:'ignore'});child.unref();return;
 }
 if(which==='unity'){
  const {p,pipe}=project(s);
  const scene=asset&&path.join(p,'Assets','AgentDesk',asset,asset+'.unity');
  if(scene&&fs.existsSync(scene)){
   const receipt=await liveUnity(p,{kind:'focus',asset});
   if(receipt){if(!receipt.ok)throw Error(receipt.error);return;}
  }
  args=['-projectPath',p];if(scene&&fs.existsSync(scene))args.push('-agentDeskAsset',asset);
 }
 else{
  args=[];const blend=asset&&safe(s.info.Project,'Art/'+asset+'/'+asset+'.blend');
  const livePath=path.join(s.dir,'blender-live.json');
  if(blend&&fs.existsSync(blend)&&fs.existsSync(livePath)){
   const cfg=JSON.parse(fs.readFileSync(livePath,'utf8'));
   const res=cfg.protocol===2&&await live({host:'127.0.0.1',port:cfg.port},{kind:'focus',file:blend,token:cfg.token});
   if(res){if(!res.ok)throw Error(res.error);return;}
  }
  if(blend&&fs.existsSync(blend))args.push(blend);else args.push('--factory-startup');
  args.push('--python',blenderScript,'--','live',path.join(s.dir,'blender-live.json'));
 }
 const child=cp.spawn(exe,args,{detached:true,stdio:'ignore'});child.unref();
}
async function execute(s,job){
 const a=JSON.parse(job.args),asset=job.asset;
 const art=safe(s.info.Project,'Art/'+asset);fs.mkdirSync(art,{recursive:true});
 if(['blender_build','blender_export_scene'].includes(job.kind)){
  const mark=path.join(art,'.agentdesk-owner');
  if(fs.existsSync(mark)&&fs.readFileSync(mark,'utf8')!==s.info.Id)throw Error('Asset is managed by a different workspace');
  if(!fs.existsSync(mark)){
   if(fs.readdirSync(art).length&&!s.db.prepare('SELECT 1 FROM assets WHERE id=?').get(asset))throw Error('Asset folder already contains unmanaged files; choose a new asset ID');
   fs.writeFileSync(mark,s.info.Id);
  }
 }
 for(const n of [asset+'.blend',asset+'.fbx','preview.png'])safe(s.info.Project,'Art/'+asset+'/'+n);
 const req={...a,kind:job.kind,art,fbx:path.join(art,asset+'.fbx')};
 if(job.kind==='blender_export_scene'){
  req.source=safe(s.info.Project,a.source);
  if(!req.source.toLowerCase().endsWith('.blend')||!fs.existsSync(req.source)||req.source.toLowerCase()===path.join(art,asset+'.blend').toLowerCase())throw Error('Choose an existing source .blend distinct from the managed copy');
 }
 const records=path.join(s.dir,'records');const input=path.join(records,job.id+'.in.json'),out=path.join(records,job.id+'.out.json'),log=path.join(records,job.id+'.log');atomic(input,req);
 const {blender,unity}=binaries();let result,mode='batch';
 if(job.kind.startsWith('blender')){
  if(!blender)throw Error('Blender missing');
  const id=path.join(s.dir,'blender-live.json');
  if(fs.existsSync(id)&&job.kind!=='blender_export_scene'){const config=JSON.parse(fs.readFileSync(id));result=await live({host:'127.0.0.1',port:config.port},{...req,token:config.token});}
  if(!result)await spawnRun(blender,['--background','--factory-startup','--disable-autoexec','-t','4','--python-exit-code','1','--python',blenderScript,'--','batch',input,out],{},log,360000);else mode='live';
 }else{
  if(!unity)throw Error('Unity missing');
  const {p,pipe}=project(s);
  result=await liveUnity(p,req);
  if(!result)await spawnRun(unity,['-batchmode','-nographics','-quit','-projectPath',p,'-executeMethod','AgentDeskStudio.DeskUnity.Batch','-logFile',log],{AGENTDESK_INPUT:input,AGENTDESK_OUTPUT:out},log,600000);else mode='live';
 }
 if(result)atomic(out,result);else if(fs.existsSync(out))result=JSON.parse(fs.readFileSync(out,'utf8').replace(/^\uFEFF/,''));
 if(!result?.ok)throw Error(result?.error||'No editor receipt; see '+log);
 return {mode,...(result.data||result)};
}
async function editorAttempt(s,attempt){
 const job=s.db.prepare('SELECT * FROM jobs WHERE id=?').get(attempt.subject);
 if(!job||job.status!=='running')throw Error('作业不在执行中');
 if(job.kind.startsWith('unreal_'))return require('./unreal.cjs').attempt(s,job,JSON.parse(attempt.payload).reconciling,spawnRun);
 let result;
 if(JSON.parse(attempt.payload).reconciling){
  const file=path.join(s.dir,'records',job.id+'.out.json');
  if(!fs.existsSync(file))throw Error('待核对：编辑器中断且没有完整回执，请核对产物后重新提交');
  const receipt=JSON.parse(fs.readFileSync(file,'utf8').replace(/^\uFEFF/,''));
  if(!receipt.ok)throw Error(receipt.error||'编辑器回执无效');
  result={mode:'recovered',...(receipt.data||receipt)};
  if(job.kind==='blender_build'||job.kind==='blender_export_scene'){
   for(const name of [job.asset+'.blend','preview.png']){
    const file=safe(s.info.Project,'Art/'+job.asset+'/'+name);
    if(!fs.statSync(file,{throwIfNoEntry:false})?.size)throw Error('待核对：回执对应的产物缺失 '+name);
   }
  }
  if(job.kind.startsWith('unity')&&(!result.guid||!result.prefab||!result.scene))throw Error('待核对：Unity 回执缺少资产标识或场景');
 }else result=await execute(s,job);
 const {hashFile}=require('./hash.cjs');
 const model=job.kind.startsWith('unity')?'Unity/Assets/AgentDesk/'+job.asset+'/'+job.asset+'.fbx':'Art/'+job.asset+'/'+job.asset+'.fbx';
 result.sourceHash=(await hashFile(safe(s.info.Project,model))).hash;
 if(job.kind.startsWith('unity')){
  for(const item of ['prefab','scene']){
   result[item+'Hash']=(await hashFile(safe(s.info.Project,'Unity/'+result[item]))).hash;
  }
 }
 return result;
}
module.exports={binaries,project,openEditor,editorAttempt,selection};
