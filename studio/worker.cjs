'use strict';
const path=require('node:path');
const {atomic}=require('./store.cjs');

// A worker may outlive its supervisor. Only the supervisor commits the durable receipt.
async function perform(s,id){
 let grant='';
 for await(const part of process.stdin)grant+=part;
 if(grant.trim()!==id)return;
 const attempt=s.db.prepare('SELECT * FROM attempts WHERE id=? AND worker_pid=?').get(id,process.pid);
 if(!attempt)return;
 let receipt;
 try{
  const data=attempt.kind==='job'?await require('./editor.cjs').editorAttempt(s,attempt):await require('./driver.cjs').agentTurn(s,attempt);
  receipt={ok:true,data};
 }catch(e){receipt={ok:false,error:e.message};}
 atomic(path.join(s.dir,'records','attempt-'+id+'.json'),{...receipt,id,finished:Date.now()});
 require('./tools.cjs').runDriver(s);
}
module.exports={perform};
