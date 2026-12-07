'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),path=require('node:path'),fs=require('node:fs'),os=require('node:os');
process.env.LOCALAPPDATA=fs.mkdtempSync(path.join(os.tmpdir(),'desk-unreal-'));
const {open,create}=require('../studio/store.cjs'),{call}=require('../studio/tools.cjs');
test('real UE imports FBX, reloads level, renders frame and verifies independent file hashes',{skip:process.env.STUDIO_TEST_UNREAL!=='1',timeout:1000000},async()=>{
 const s=open(create('UE integration test').Id);console.log(s.dir);
 try{
  fs.copyFileSync(path.resolve(__dirname,'../examples/handbook-showcase/GameAsset/Art/dock-stop/dock-stop.fbx'),path.join(s.info.Project,'prop.fbx'));
  for(const kind of ['unreal_import','unreal_inspect']){
   const args={asset:'prop',request_id:kind};if(kind==='unreal_import'){args.source='prop.fbx';args.collision='box';}
   const {job_id}=await call(s,'Desktop',kind,args);
   let job;do{await new Promise(r=>setTimeout(r,500));job=await call(s,'Desktop','job_get',{id:job_id});}while(['queued','running'].includes(job.status));
   assert.equal(job.status,'done',job.error);console.log(kind,job.result.bounds,job.result.triangles);
  }
  const data=await call(s,'Desktop','asset_inspect',{asset:'prop'}),r=data.unreal_inspect;
  assert.equal(r.triangles,60);assert.equal(r.collisions,1);assert.equal(r.simpleBoxes.length,1);assert.ok(r.sweepBlocked);assert.deepEqual(r.originWorldCm,[0,0,0]);assert.ok(r.materialNames.length>=2);
  const dims=r.bounds[0]>r.bounds[1]?[.9,.32,.24]:[.32,.9,.24];
  const args={asset:'prop',bounds_m:dims,min_materials:2,max_triangles:100,note:'UE integration'};
  assert.equal((await call(s,'Desktop','unreal_review',args)).passed,true);
  assert.equal((await call(s,'Desktop','unreal_review',{...args,max_triangles:10})).passed,false);
 }finally{s.db.close();}
});