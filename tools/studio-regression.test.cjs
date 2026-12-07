'use strict';
const fs=require('node:fs'),os=require('node:os'),path=require('node:path'),cp=require('node:child_process'),crypto=require('node:crypto');
const {once}=require('node:events');
const target=path.resolve(__dirname,'../studio');
const original=path.resolve(__dirname,'../dist/AgentDesk-Studio-0.2.0/studio');
const percentile=(values,p)=>[...values].sort((a,b)=>a-b)[Math.ceil(p*values.length)-1];
const delay=ms=>new Promise(r=>setTimeout(r,ms));

async function hashWorker(){
 const [directory,id,model]=process.argv.slice(3);
 const s=require(path.join(directory,'store.cjs')).open(id);
 const {call}=require(path.join(directory,'tools.cjs'));
 const tx=s.tx;let lockMs=0;
 s.tx=fn=>tx(()=>{const start=performance.now();try{return fn();}finally{lockMs+=performance.now()-start;}});
 // Notify the writing process when actual file I/O begins in the review process.
 let notified=false;
 function notify(file){if(!notified&&file===model){notified=true;process.send('reading');}}
 const sync=fs.readFileSync,asyncOpen=fs.promises.open;
 fs.readFileSync=function(file,...args){notify(file);return sync.call(this,file,...args);};
 fs.promises.open=async function(file,...args){const handle=await asyncOpen.call(this,file,...args);notify(file);return handle;};
 process.send('ready');await once(process,'message');
 try{
  const start=performance.now();
  const review=await call(s,'Desktop','asset_review',{asset:'block',height_m:1,note:'timing test'});
  process.send({passed:review.passed,lockMs,reviewMs:performance.now()-start});
 }finally{s.db.close();process.disconnect();}
}
if(process.argv[2]==='hash-worker'){hashWorker().catch(e=>{console.error(e);process.exitCode=1;if(process.connected)process.disconnect();});}
else{
 const test=require('node:test'),assert=require('node:assert/strict'),{connect}=require('./studio-wire.cjs');
 process.env.LOCALAPPDATA=fs.mkdtempSync(path.join(os.tmpdir(),'studio-regression-'));
 const versions=fs.existsSync(path.join(original,'studio.cjs'))?[['0.2.0',original],['new',target]]:[['new',target]];
 test('1000-task delta, missed events and nonblocking RPC on the same connection',async()=>{
  for(const [version,directory] of versions){
   const {create,open}=require(path.join(directory,'store.cjs'));const s=open(create('Wire comparison').Id);
   s.tx(()=>{const q=s.db.prepare('INSERT INTO tasks VALUES(?,?,?,?,?,?)');for(let i=0;i<1000;i++)q.run('task-'+i,'Task '+i,'QA','open','[]','x'.repeat(96));});
   const client=await connect(directory,s.info.Id,'QA');
   try{
    const slow=client.call('inbox_read',{after:9999999,wait_ms:650});
    await delay(15);const start=performance.now();await client.rpc('ping',{});const ping=performance.now()-start;await slow;
    const incremental=version==='new',tool=incremental?'workspace_delta':'workspace_inspect';
    const initial=await client.call(tool,{});assert.equal(initial.tasks.length,1000);
    let revision=initial.revision;const after=initial.events.at(-1).seq;
    const times=[],sizes=[];
    for(let i=0;i<60;i++){
     s.db.prepare('UPDATE tasks SET detail=? WHERE id=?').run('changed '+i,'task-20');
     const now=performance.now();
     const res=await client.rpc('tools/call',{name:tool,arguments:incremental?{revision,after}:{after}});
     times.push(performance.now()-now);sizes.push(res.bytes);
     const data=res.value.structuredContent;assert.equal(data.tasks.length,incremental?1:1000);revision=data.revision;
    }
    if(incremental){
     assert.ok(ping<500,'ping blocked by inbox');
     const quiet=await client.call(tool,{revision,after});assert.equal(quiet.tasks.length,0);
     s.tx(()=>{for(let i=0;i<402;i++)s.event('QA','message','page '+i);});
     const page=await client.call(tool,{revision,after});assert.equal(page.moreEvents,true);assert.equal(page.events.length,200);
     const next=await client.call(tool,{revision:page.revision,after:page.events.at(-1).seq});assert.equal(next.events[0].seq,page.events.at(-1).seq+1);
    }
    console.log(version,JSON.stringify({pingDuring650msWait_ms:+ping.toFixed(1),oneRowReplyBytes:percentile(sizes,.95),oneRowRpcP95_ms:+percentile(times,.95).toFixed(2)}));
   }finally{await client.close();s.db.close();}
  }
 });
 test('large-file review, concurrent writes and stale-evidence rejection',async()=>{
  for(const [version,directory] of versions){
   const {create,open}=require(path.join(directory,'store.cjs'));const s=open(create('Review benchmark').Id);
   const art=path.join(s.info.Project,'Art','block');fs.mkdirSync(art,{recursive:true});const model=path.join(art,'block.fbx');
   const fd=fs.openSync(model,'w');fs.ftruncateSync(fd,128*1024*1024);fs.closeSync(fd);
   const hasher=crypto.createHash('sha256');const zero=Buffer.alloc(1024*1024);for(let i=0;i<128;i++)hasher.update(zero);const hash=hasher.digest('hex');
   const asset={blender_build:{bounds:[1,1,1],sourceHash:hash},unity_import:{guid:'a'},unity_inspect:{height:1,bottom:0,collider:true,guid:'a',meshes:1,materialSlots:1,sourceHash:hash,triangles:12}};
   s.db.prepare('INSERT INTO assets VALUES(?,?)').run('block',JSON.stringify(asset));
   const child=cp.fork(__filename,['hash-worker',directory,s.info.Id,model],{stdio:['ignore','inherit','inherit','ipc'],windowsHide:true});
   const exit=once(child,'exit');
   try{
    await once(child,'message');const reading=once(child,'message');child.send('go');await reading;
    const measured=once(child,'message');const start=performance.now();s.tx(()=>s.event('Desktop','message','writer during hash'));const writer=performance.now()-start;
    const [data]=await measured;assert.equal(data.passed,true);await exit;
    console.log(version,'128MiB',JSON.stringify({writer_ms:+writer.toFixed(2),insideWriteTransaction_ms:+data.lockMs.toFixed(2),totalReview_ms:+data.reviewMs.toFixed(1)}));
    if(version==='new'){
     const {call}=require(path.join(directory,'tools.cjs'));
     const review=call(s,'Desktop','asset_review',{asset:'block',height_m:1,note:'must reject race'});
     s.db.prepare('UPDATE assets SET data=? WHERE id=?').run(JSON.stringify(asset),'block');
     await assert.rejects(review,/变化/);
     const another=call(s,'Desktop','asset_review',{asset:'block',height_m:1,note:'file changed'});
     await delay(5);fs.appendFileSync(model,'changed');
     try{const result=await another;assert.equal(result.passed,false);}catch(e){assert.match(e.message,/变化/);}
    }
   }finally{if(child.exitCode===null && child.connected)child.kill();s.db.close();}
  }
 });
}
