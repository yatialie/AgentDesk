'use strict';
const readline=require('node:readline'),cp=require('node:child_process'),path=require('node:path');
const {toolsFor}=require('./schema.cjs');const {call,snapshot}=require('./tools.cjs');
const {hasGameTools}=require('./workspace-mode.cjs');
const versions=['2025-11-25','2025-06-18','2025-03-26','2024-11-05'];
async function serve(s,actor,channel='MCP',turnId){
 const send=m=>process.stdout.write(JSON.stringify(m)+'\n');let initialized=false;
 const uri='agentdesk://spaces/'+s.info.Id;
 async function handle(line){
  let q;try{q=JSON.parse(line);}catch{send({jsonrpc:'2.0',id:null,error:{code:-32700,message:'Parse error'}});return;}
  if(!q||q.jsonrpc!=='2.0'||typeof q.method!=='string'){send({jsonrpc:'2.0',id:q?.id??null,error:{code:-32600,message:'Invalid request'}});return;}
  if(q.id==null)return;
  try{
   let result;
   if(q.method==='initialize'){
    initialized=true;s.member(actor,'');
    if(actor==='Desktop')require('./tools.cjs').runDriver(s,true);
    result={protocolVersion:versions.includes(q.params?.protocolVersion)?q.params.protocolVersion:versions[0],capabilities:{tools:{},resources:{}},serverInfo:{name:hasGameTools(s.info)?'AgentDesk Studio':'AgentDesk',version:'0.5.3'},instructions:'Use handbook_read and workspace_inspect first. Agent names come from members. Tool writes are bound to the identity of this MCP connection.'+(hasGameTools(s.info)?' Locations and sizes use metres.':'')};
   }else if(q.method==='ping')result={};
   else if(!initialized)throw Object.assign(Error('Initialize first'),{code:-32002});
   else if(q.method==='tools/list')result={tools:toolsFor(s.info)};
   else if(q.method==='tools/call'){
    try{const data=await call(s,actor,q.params?.name,q.params?.arguments||{},channel,turnId);result=q.params.name==='asset_preview'?data:{content:[{type:'text',text:JSON.stringify(data)}],structuredContent:data};}
    catch(e){result={isError:true,content:[{type:'text',text:e.message}]};}
   }else if(q.method==='resources/list')result={resources:[{uri,name:'Workspace state',mimeType:'application/json'}]};
   else if(q.method==='resources/read'&&q.params?.uri===uri)result={contents:[{uri,mimeType:'application/json',text:JSON.stringify(snapshot(s))}]};
   else throw Object.assign(Error('Method or resource not found'),{code:-32601});
   send({jsonrpc:'2.0',id:q.id,result});
  }catch(e){send({jsonrpc:'2.0',id:q.id,error:{code:Number.isInteger(e.code)?e.code:-32603,message:e.message}});}
 }
 const pending=new Set();
 for await(const line of readline.createInterface({input:process.stdin,crlfDelay:Infinity})){
  const request=handle(line);
  pending.add(request);request.finally(()=>pending.delete(request));
  if(pending.size>=128)await Promise.race(pending);
 }
 await Promise.all(pending);
}
async function clientActions(space,actor,actions,turnId){
 if(!actions.length)return [];
 const proc=cp.spawn(process.execPath,[path.join(__dirname,'studio.cjs'),'mcp',space,actor,'Agent bridge / MCP',...(turnId?[turnId]:[])],{stdio:['pipe','pipe','ignore'],windowsHide:true});
 const lines=readline.createInterface({input:proc.stdout})[Symbol.asyncIterator]();
 async function rpc(id,method,params){proc.stdin.write(JSON.stringify({jsonrpc:'2.0',id,method,params})+'\n');const reply=await lines.next();if(reply.done)throw Error('MCP connection closed');const m=JSON.parse(reply.value);if(m.error)throw Error(m.error.message);return m.result;}
 try{
  await rpc(1,'initialize',{protocolVersion:versions[0],capabilities:{},clientInfo:{name:'AgentDesk bridge',version:'0.2'}});
  proc.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
  const result=[];
  for(const [i,a] of actions.entries()){
   // A forwarded read cannot deliver new context to a model which already returned.
   if(a.tool==='turn_sync')continue;
   const answer=await rpc(i+2,'tools/call',{name:a.tool,arguments:a.args||{}});if(answer.isError)throw Error(a.tool+': '+answer.content[0].text);result.push(answer.structuredContent);
   if(answer.structuredContent?.status==='refresh_required')break;
  }
  return result;
 }finally{proc.stdin.end();}
}
module.exports={serve,clientActions};

