'use strict';
const fs=require('node:fs'),path=require('node:path');
const {safe,atomic}=require('./store.cjs');
const {hashFile,unchanged}=require('./hash.cjs');
function binary(){
 const configured=process.env.AGENTDESK_UNREAL;
 const home=path.join(process.env.ProgramFiles,'Epic Games');
 const options=[configured,...(fs.existsSync(home)?fs.readdirSync(home).filter(n=>/^UE_5/.test(n)).sort((a,b)=>b.localeCompare(a,undefined,{numeric:true})).map(n=>path.join(home,n,'Engine/Binaries/Win64/UnrealEditor-Cmd.exe')):[])];
 return options.find(p=>p&&fs.existsSync(p));
}
function project(s){
 const root=safe(s.info.Project,'Unreal'),file=safe(root,'AgentDesk.uproject'),owner=safe(root,'.agentdesk-owner');
 fs.mkdirSync(root,{recursive:true});
 if(!fs.existsSync(owner)){
  if(fs.readdirSync(root).length)throw Error('Unreal 目录已有其他工程，请选择独立工作空间。');
  fs.writeFileSync(owner,s.info.Id,{flag:'wx'});
 }
 if(fs.readFileSync(owner,'utf8')!==s.info.Id)throw Error('Unreal 工程属于其他工作空间。');
 if(!fs.existsSync(file)){
  atomic(file,{FileVersion:3,Plugins:['PythonScriptPlugin','EditorScriptingUtilities'].map(Name=>({Name,Enabled:true}))});
  fs.mkdirSync(safe(root,'Config'),{recursive:true});
  fs.writeFileSync(safe(root,'Config/DefaultEngine.ini'),'[ConsoleVariables]\nInterchange.FeatureFlags.Import.FBX=0\n[/Script/Engine.RendererSettings]\nr.DefaultFeature.AutoExposure=False\nr.DynamicGlobalIlluminationMethod=0\nr.ReflectionMethod=0\nr.Shadow.Virtual.Enable=0\n');
 }
 return file;
}
function packageFile(s,value,ext){
 if(typeof value!=='string'||!/^\/Game\/AgentDesk\/[A-Za-z0-9_]+\/[A-Za-z0-9_]+$/.test(value))throw Error('Invalid Unreal content path');
 return safe(s.info.Project,'Unreal/Content/'+value.slice(6)+ext);
}
async function attempt(s,job,recover,spawnRun){
 const a=JSON.parse(job.args),prior=JSON.parse(s.db.prepare('SELECT data FROM assets WHERE id=?').get(job.asset)?.data||'{}');
 const inspecting=job.kind==='unreal_inspect';
 const source=inspecting?prior.unreal_import?.source:a.source;
 if(!source||path.isAbsolute(source)||path.extname(source).toLowerCase()!=='.fbx')throw Error('请选择空间内的相对 FBX 路径');
 const sourceFile=safe(s.info.Project,source),original=await hashFile(sourceFile);
 if(inspecting&&original.hash!==prior.unreal_import.sourceHash)throw Error('源 FBX 已变化，请重新导入。');
 const records=path.join(s.dir,'records',job.id),out=records+'.out.json';
 if(!recover){
  const exe=binary();if(!exe)throw Error('找不到 UnrealEditor-Cmd.exe，可设置 AGENTDESK_UNREAL。');
  const art=safe(s.info.Project,'Art/'+job.asset);fs.mkdirSync(art,{recursive:true});
  const input=records+'.in.json';
  const marked={...a,kind:job.kind,source,sourceFile,preview:records+'.render.png',sourceHash:original.hash};
  atomic(input,marked);
  const file=project(s);
  const script=path.join(__dirname,'editors','unreal_asset.py');
  await spawnRun(exe,[file,'-ExecutePythonScript='+script,'-unattended','-nop4','-nosplash','-nosound','-RenderOffscreen','-AllowCommandletRendering','-d3d11','-abslog='+records+'.ue.log'],{AGENTDESK_INPUT:input,AGENTDESK_OUTPUT:out},records+'.log',900000).catch(e=>{if(!fs.existsSync(out))throw e;const r=JSON.parse(fs.readFileSync(out));throw Error(r.error||e.message);});
 }
 const receipt=JSON.parse(fs.readFileSync(out,'utf8'));
 if(!receipt.ok)throw Error(receipt.error||'Unreal Editor 未返回有效回执');
 const input=JSON.parse(fs.readFileSync(records+'.in.json','utf8')),r=receipt.data;
 if(!unchanged(original)||original.hash!==input.sourceHash||r.asset!==job.asset||r.source!==source)throw Error('作业期间源资产发生变化');
 r.sourceHash=original.hash;r.meshHash=(await hashFile(packageFile(s,r.mesh,'.uasset'))).hash;
 r.levelHash=(await hashFile(packageFile(s,r.level,'.umap'))).hash;
 if(inspecting){
  const png=fs.readFileSync(records+'.render.png');
  if(!png.subarray(0,8).equals(Buffer.from('89504e470d0a1a0a','hex')))throw Error('缺少 UE 渲染图');
  const dest=safe(s.info.Project,'Art/'+job.asset+'/unreal-preview.png');
  fs.writeFileSync(dest+'.'+job.id,png);fs.renameSync(dest+'.'+job.id,dest);r.previewHash=(await hashFile(dest)).hash;
 }
 return {...r,mode:recover?'recovered':'batch'};
}
async function review(s,actor,a,turn){
 const get=()=>s.db.prepare('SELECT data FROM assets WHERE id=?').get(a.asset)?.data;
 const before=get(),data=JSON.parse(before||'{}'),r=data.unreal_inspect,i=data.unreal_import;
 if(!i||!r)throw Error('先完成 UE 导入，再单独读回场景。');
 const files=await Promise.all([hashFile(safe(s.info.Project,r.source)),hashFile(packageFile(s,r.mesh,'.uasset')),hashFile(packageFile(s,r.level,'.umap')),hashFile(safe(s.info.Project,r.preview))]);
 return s.tx(()=>{
  if(get()!==before||s.db.prepare("SELECT 1 FROM jobs WHERE asset=? AND status IN ('running','queued')").get(a.asset)||!files.every(unchanged))throw Error('资产正在变化，请稍后重新验收。');
  const tol=a.tolerance_m??.005;
  const passed=[r.sourceHash,r.meshHash,r.levelHash,r.previewHash].every((hash,n)=>hash===files[n].hash)&&r.sourceHash===i.sourceHash&&r.meshHash===i.meshHash&&r.levelHash===i.levelHash&&r.instances===1&&r.triangles>0&&r.triangles<=a.max_triangles&&r.materialNames.length>=a.min_materials&&r.collisions>0&&r.sweepBlocked===true&&Math.abs(r.bottom)<=tol&&r.bounds.every((v,n)=>Math.abs(v-a.bounds_m[n])<=tol);
  const verdict={passed,actor,note:a.note,at:new Date().toISOString(),sourceHash:r.sourceHash,bounds:r.bounds,expected:a.bounds_m,tolerance:tol,readbackJob:r.job};
  data.unreal_review=verdict;s.db.prepare('UPDATE assets SET data=? WHERE id=?').run(JSON.stringify(data),a.asset);
  s.event(actor,'review',passed?'UE 验收通过':'UE 验收退回',a.note+' · '+r.bounds.join(' × ')+' m · '+r.triangles+' tris',a.asset,turn);return verdict;
 });
}
module.exports={binary,project,attempt,review};
