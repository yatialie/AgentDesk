'use strict';
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process');
const {atomic}=require('./store.cjs');const {snapshot}=require('./tools.cjs');const {clientActions}=require('./protocol.cjs');
const {captureCodexOutput,traeProgressReader}=require('./agent-activity.cjs');
const sleep=ms=>new Promise(r=>setTimeout(r,ms));
function codexPath(){
 const found=(process.env.PATH||'').split(path.delimiter).map(p=>path.join(p.replaceAll('"',''),'codex.exe')).find(p=>fs.existsSync(p));if(found)return found;
 const location=cp.execFileSync('powershell.exe',['-NoProfile','-Command','(Get-AppxPackage OpenAI.Codex | Select-Object -First 1).InstallLocation'],{encoding:'utf8',windowsHide:true}).trim();
 const exe=path.join(location,'app','resources','codex.exe');if(!fs.existsSync(exe))throw Error('Codex CLI not found');return exe;
}
async function codex(s,text,log,id){
 const mcp=path.join(__dirname,'studio.cjs');const toml=v=>JSON.stringify(v);
 const config=['mcp_servers.agentdesk.command='+toml(process.execPath),'mcp_servers.agentdesk.args='+toml([mcp,'mcp',s.info.Id,'Codex','MCP',id]),'mcp_servers.agentdesk.default_tools_approval_mode="approve"'];
 const sandbox=require('./workspace-mode.cjs').hasGameTools(s.info)?'read-only':'workspace-write';
 const args=['-a','never','exec','--skip-git-repo-check','-s',sandbox,'--json','-C',s.info.Project,'-o',log+'.json'];
 for(const c of config)args.push('-c',c);args.push('-');
 const err=fs.openSync(log+'.stderr','a');let child;
 try{child=cp.spawn(codexPath(),args,{stdio:['pipe','pipe',err],windowsHide:true,cwd:s.info.Project});}finally{fs.closeSync(err);}
 const capture=captureCodexOutput(s,id,child.stdout,log+'.jsonl');
 child.stdin.on('error',()=>{});child.stdin.end(text);
 try{
  await Promise.all([capture,new Promise((resolve,reject)=>{const timer=setTimeout(()=>{child.kill();reject(Error('Codex 超时'));},480000);child.on('exit',code=>{clearTimeout(timer);code===0?resolve():reject(Error('Codex 退出 '+code+'，详情 '+log+'.stderr'));});child.on('error',e=>{clearTimeout(timer);reject(e);});})]);
 }catch(error){child.kill();throw error;}
 const result=fs.readFileSync(log+'.json','utf8');return JSON.parse(result.slice(result.indexOf('{'),result.lastIndexOf('}')+1));
}
async function trae(s,text,id,task){
 const dir=path.join(s.dir,'records'),host=require('./trae-host.cjs');
 const reply=host.enqueue(s,id,task,text);
 s.event('TRAE','activity','等待共享窗口接收任务',task,'',id);
 await require('./trae-host.cjs').waitForDelivery(s,id,reply);
 if(fs.existsSync(path.join(dir,id+'.sent')))s.event('TRAE','activity','已投递到共享窗口','等待本轮执行回执','',id);
 const readProgress=traeProgressReader(s,id,reply);
 const start=Date.now();
 while(Date.now()-start<480000){
  readProgress();
  if(fs.existsSync(reply)){try{return JSON.parse(fs.readFileSync(reply,'utf8').replace(/^\uFEFF/,''));}catch(e){if(Date.now()-fs.statSync(reply).mtimeMs>2500)throw e;}}
  if(fs.existsSync(path.join(dir,id+'.error')))throw Error(fs.readFileSync(path.join(dir,id+'.error'),'utf8'));
  await sleep(600);
 }
 throw Error('TRAE 回执超时。请查看 AgentDesk 共享 TRAE 窗口，再重试。');
}
// Executes exactly one claimed Agent turn. Queue ownership and checkpoints live in C#.
async function agentTurn(s,attempt){
 const actor=attempt.subject,id=attempt.id,log=path.join(s.dir,'records',actor+'-'+id);
 const inbox=require('./turn-inbox.cjs').sync(s,actor,id,true,()=>snapshot(s,undefined,false));
 const manuals=require('./handbook.cjs');
 const handbook=manuals.compose(s,actor,inbox),text=manuals.render(s,actor,inbox,id,handbook);
 manuals.archive(s,id,handbook,text);
 const route=actor==='TRAE'?require('./trae-host.cjs').route(s,inbox):null;
 let result;
 try{result=actor==='Codex'?await codex(s,text,log,id):await trae(s,text,id,route);}
 catch(e){
  if(actor!=='TRAE'||!(e instanceof SyntaxError)||inbox.work.some(w=>w.startsWith('修复 JSON 回执')))throw e;
  s.wake(actor,'修复 JSON 回执 '+id+'：'+e.message+'。此前 actions 均未转发，结合看板重写有效 JSON，正文使用中文引号。');
  return {summary:'原始回执 JSON 无效，已请求 TRAE 重写。'};
 }
 if(actor==='TRAE'){
  atomic(log+'.json',result);
  s.event(actor,'activity','收到执行回执',route,'',id);
 }
 if(typeof result.summary!=='string'||!Array.isArray(result.actions)||result.actions.length>24)throw Error('无效的 Agent 回执');
 const forwarded=await clientActions(s.info.Id,actor,result.actions,id);
 if(forwarded.some(item=>item?.status==='refresh_required'))return {summary:'收到了新消息，旧回合的消息未发送。',refreshRequired:true};
 return {summary:result.summary};
}
module.exports={agentTurn};
