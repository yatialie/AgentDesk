'use strict';
const cp=require('node:child_process'),readline=require('node:readline'),path=require('node:path');
async function connect(directory,space,actor){
 const proc=cp.spawn(process.execPath,[path.join(directory,'studio.cjs'),'mcp',space,actor],{stdio:['pipe','pipe','inherit'],windowsHide:true});
 const closed=new Promise(resolve=>proc.once('exit',resolve));
 const pending=new Map();let next=0;
 readline.createInterface({input:proc.stdout}).on('line',line=>{
  const msg=JSON.parse(line),request=pending.get(msg.id);
  if(!request)return;pending.delete(msg.id);
  if(msg.error||msg.result?.isError)request.reject(Error(JSON.stringify(msg.error||msg.result.content)));
  else request.resolve({value:msg.result,bytes:Buffer.byteLength(line)+1});
 });
 proc.once('exit',()=>{for(const r of pending.values())r.reject(Error('Early MCP exit'));});
 function rpc(method,params){
  const id=++next;
  const response=new Promise((resolve,reject)=>pending.set(id,{resolve,reject}));
  proc.stdin.write(JSON.stringify({jsonrpc:'2.0',id,method,params})+'\n');
  return response;
 }
 await rpc('initialize',{protocolVersion:'2025-11-25',capabilities:{},clientInfo:{name:'test',version:'1'}});
 return {rpc,call:async(name,args)=>(await rpc('tools/call',{name,arguments:args})).value.structuredContent,
  close:async()=>{proc.stdin.end();await closed;}};
}
module.exports={connect};
