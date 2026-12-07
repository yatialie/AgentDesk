'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const fs=require('node:fs'),os=require('node:os'),path=require('node:path');
process.env.LOCALAPPDATA=fs.mkdtempSync(path.join(os.tmpdir(),'studio-editors-'));
const {create,open}=require('../studio/store.cjs');
const {call}=require('../studio/tools.cjs');
const {binaries}=require('../studio/editor.cjs');

test('C# scheduler completes real Blender and Unity batch work in an isolated project',
 {skip:process.env.STUDIO_TEST_EDITORS!=='1',timeout:720000},async()=>{
 const installed=binaries();assert.ok(installed.blender && installed.unity);
 const s=open(create('Editor integration').Id);
 s.member('QA','tester');
 console.log('Isolated integration directory',s.dir);
 const run=async(tool,args)=>{
  const {job_id}=call(s,'QA',tool,args);
  const end=Date.now()+620000;
  while(Date.now()<end){
   const j=call(s,'QA','job_get',{id:job_id});
   if(j.status==='failed')assert.fail(tool+' '+j.error);
   if(j.status==='done'){
    assert.ok(j.execution_ms>0 && j.queue_ms>=0);
    console.log(tool,JSON.stringify({queue_ms:j.queue_ms,execution_ms:j.execution_ms,mode:j.result.mode}));
    return j;
   }
   await new Promise(r=>setTimeout(r,120));
  }
  assert.fail('Timed out waiting for '+tool);
 };
 try{
  const asset='meter-test';
  await run('blender_build',{asset,request_id:'make',parts:[{name:'base',shape:'box',size:[0.35,0.35,1],center:[0,0,0.5],color:[0.4,0.6,0.2]}]});
  await run('unity_import',{asset,request_id:'load'});
  const inspected=await run('unity_inspect',{asset,request_id:'measure'});
  const accepted=await call(s,'QA','asset_review',{asset,height_m:1,note:'integration'});
  assert.equal(accepted.passed,true);assert.equal(inspected.result.collider,true);
  console.log('Unity measured height',accepted.height,'m, asset accepted');
 }finally{s.db.close();}
});
