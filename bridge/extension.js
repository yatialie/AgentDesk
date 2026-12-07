'use strict';
const vscode=require('vscode'),fs=require('node:fs'),path=require('node:path'),net=require('node:net');
const delay=ms=>new Promise(r=>setTimeout(r,ms));
const read=file=>JSON.parse(fs.readFileSync(file,'utf8'));
function write(file,value){const tmp=file+'.'+process.pid+'.tmp';fs.writeFileSync(tmp,JSON.stringify(value));fs.renameSync(tmp,file);}
async function activate(context){
 const home=path.join(process.env.LOCALAPPDATA,'AgentDesk','trae-workbench');
 const workspace=vscode.workspace.workspaceFile?.fsPath;
 if(!workspace||path.resolve(workspace).toLowerCase()!==path.join(home,'AgentDesk Studio.code-workspace').toLowerCase())return;
 const queue=path.join(home,'queue'),desk=path.join(home,'desk'),runs=path.join(home,'..','runs');
 const pipe='\\\\.\\pipe\\agentdesk-trae-hub-'+require('node:crypto').createHash('sha256').update(home.toLowerCase()).digest('hex').slice(0,16);
 const lock=net.createServer(sock=>sock.end());
 if(!await new Promise(resolve=>{lock.once('error',()=>resolve(false));lock.listen(pipe,()=>resolve(true));}))return;
 const bindingsFile=path.join(home,'sessions.json'),busyFile=path.join(home,'active.json');
 const bindings=fs.existsSync(bindingsFile)?read(bindingsFile):{};
 const open='workbench.action.chat.icube.open',getId='icube.chat.getCurrentSessionId';
 const current=async()=>{const id=await vscode.commands.executeCommand(getId);return typeof id==='string'&&id?id:null;};
 let busy=false,heartbeat=0,ready=false,closed=false;
 function state(){heartbeat=Date.now();write(path.join(home,'host.json'),{ready,protocol:4,pid:process.pid,at:heartbeat,workspace});}
 function enqueueList(){
  return fs.readdirSync(queue).filter(n=>/^[a-f0-9]{32}\.json$/.test(n)).map(n=>read(path.join(queue,n))).sort((a,b)=>a.created-b.created);
 }
 async function poll(){
  if(busy||closed)return;busy=true;
  try{
   if(!ready){const commands=await vscode.commands.getCommands(true);ready=commands.includes(open)&&commands.includes(getId);}
   if(Date.now()-heartbeat>4000)state();
   if(!ready)return;
   if(fs.existsSync(busyFile)){
    const last=read(busyFile),records=path.join(runs,last.space,'records');
    if(!fs.existsSync(path.join(desk,'receipts',last.space,last.id+'.json'))&&!fs.existsSync(path.join(records,'attempt-'+last.id+'.json'))&&Date.now()-last.at<540000)return;
    fs.unlinkSync(busyFile);
   }
   for(const row of enqueueList()){
    if(!/^(studio-[a-f0-9]{12}|\d{8}-\d{6}-[a-f0-9]{8})$/.test(row.space)||!/^[a-f0-9]{32}$/.test(row.id))continue;
    const records=path.join(runs,row.space,'records'),prefix=path.join(records,row.id),ticket=path.join(queue,row.id+'.json');
    if(fs.existsSync(prefix+'.sent')||fs.existsSync(prefix+'.error')||fs.existsSync(path.join(records,'attempt-'+row.id+'.json'))){fs.unlinkSync(ticket);continue;}
    const request=read(prefix+(row.space.startsWith('studio-')?'.request.json':'.hub.json'));if(request.space!==row.space||request.id!==row.id||request.task!==row.task)throw Error('请求与任务不一致');
    const route=row.space+'/'+row.task;
    const prev=bindings[route],prior=await current();
    const reuse=!!prev&&prior===prev;
    write(busyFile,{space:row.space,id:row.id,at:Date.now()});
    try{
     // Mark the uncertain delivery before dispatch, so a restarted host never sends it twice.
     fs.writeFileSync(prefix+'.sent',new Date().toISOString(),{flag:'wx'});
     await vscode.commands.executeCommand(open,{query:request.prompt,keepOpen:true,newChat:!reuse});
     let session=await current();
     for(let n=0;n<20&&(!session||!reuse&&session===prior);n++){await delay(250);session=await current();}
     if(!session||!reuse&&session===prior)throw Error('TRAE 未确认新会话的标识');
     bindings[route]=session;write(bindingsFile,bindings);
     const trace={at:new Date().toISOString(),event:'delivery',space:row.space,task:row.task,turn:row.id,session,previous:prev||null,reuse,hostPid:process.pid};
     fs.appendFileSync(path.join(records,'trae-connection.jsonl'),JSON.stringify(trace)+'\n');
     write(prefix+'.session.json',trace);
    }catch(e){fs.writeFileSync(prefix+'.error',String(e));}
    fs.unlinkSync(ticket);break;
   }
  }catch(err){console.error('AgentDesk shared host',err.message);}finally{busy=false;}
 }
 const timer=setInterval(poll,650);context.subscriptions.push({dispose(){closed=true;clearInterval(timer);lock.close();}});
 await poll();
}
module.exports={activate};
