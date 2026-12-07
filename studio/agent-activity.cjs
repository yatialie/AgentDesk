'use strict';
const path=require('node:path');
const fs=require('node:fs');
const {createInterface}=require('node:readline'),{pipeline}=require('node:stream/promises');

// Only surface observable operations. Arguments, raw output and model text stay in the turn log.
function codexActivity(line,project){
 if(line.length>2*1024*1024)return;
 let event;
 try{event=JSON.parse(line);}catch{return;}
 const item=event?.item;
 if(!item||!['item.started','item.completed'].includes(event.type))return;
 const starting=event.type==='item.started';
 const failed=item.status==='failed'||item.status==='error'||(Number.isInteger(item.exit_code)&&item.exit_code!==0);
 const state=starting?'开始':failed?'失败':'完成';
 if(item.type==='mcp_tool_call')return {title:'工具调用'+state,body:[item.server,item.tool].filter(Boolean).join(' / ').slice(0,160)};
 if(item.type==='command_execution'){
  const command=typeof item.command==='string'&&item.command.match(/(?:^|[\\/"'\s])((?:Get|Set|Test|Copy|New)-[A-Za-z]+|rg|git|dotnet|npm|node|python|pytest|cmake|cargo|go)(?=[.\s"']|$)/i)?.[1];
  const code=!starting&&Number.isInteger(item.exit_code)?'退出码 '+item.exit_code:'';
  return {title:'命令执行'+state,body:[command||'终端命令',code].filter(Boolean).join(' · ')};
 }
 if(item.type==='file_change'){
  const files=(Array.isArray(item.changes)?item.changes:[]).slice(0,5).filter(f=>typeof f?.path==='string').map(f=>{
   const rel=path.relative(project,path.resolve(project,f.path));
   return rel.startsWith('..')||path.isAbsolute(rel)?path.basename(f.path):rel;
  });
  return {title:'文件变更'+state,body:files.join('、').slice(0,400)};
 }
}
async function captureCodexOutput(s,turn,stream,logFile){
 const lines=createInterface({input:stream,crlfDelay:Infinity});
 async function observe(){
  for await(const line of lines){
   const action=codexActivity(line,s.info.Project);
   if(action)s.event('Codex','activity',action.title,action.body,'',turn);
  }
 }
 try{await Promise.all([observe(),pipeline(stream,fs.createWriteStream(logFile,{flags:'a'}))]);}
 finally{lines.close();}
}
// Each shared-window turn has its own append-only file beside its final receipt.
// An incomplete last line stays pending while the editor is writing it.
function traeProgressReader(s,turn,reply){
 const file=reply.replace(/\.json$/,'.progress.jsonl');
 let consumed=0,lastSize=-1;
 return function read(){
  let source;
  try{
   const stat=fs.statSync(file,{throwIfNoEntry:false});
   if(!stat||stat.size===lastSize)return;
   source=fs.readFileSync(file,'utf8');
   lastSize=stat.size;
  }catch(e){if(['ENOENT','EACCES','EBUSY','EPERM'].includes(e.code))return;throw e;}
  const lines=source.replace(/^\uFEFF/,'').split(/\r?\n/);
  for(;consumed<lines.length;consumed++){
   const line=lines[consumed].trim();
   if(!line){if(consumed===lines.length-1)break;continue;}
   let entry;
   try{entry=JSON.parse(line);}catch{if(consumed===lines.length-1)break;continue;}
   if(typeof entry?.note!=='string'||!entry.note.trim()||entry.note.length>6000)continue;
   if(!entry.task_id){s.event('TRAE','activity','执行进展',entry.note,'',turn);continue;}
   const args={id:entry.task_id,status:'active',note:entry.note};
   if(entry.work!==undefined)args.work=entry.work;
   if(entry.progress!==undefined)args.progress=entry.progress;
   try{require('./tools.cjs').call(s,'TRAE','task_update',args,'TRAE progress',turn);}
   catch(e){s.event('TRAE','activity','进度回报未写入任务',e.message,'',turn);}
  }
 };
}
module.exports={captureCodexOutput,traeProgressReader};
