'use strict';
const fs=require('node:fs'),path=require('node:path');
const {open,create,list,key,atomic}=require('./store.cjs');const {call,snapshot,runDriver,schedulerPath}=require('./tools.cjs');
const {serve}=require('./protocol.cjs');
const {hasGameTools}=require('./workspace-mode.cjs');
function config(s,who){return {mcpServers:{agentdesk:{command:process.execPath,args:[__filename,'mcp',s.info.Id,key(who)]}}};}
const {prepare}=require('./trae-config.cjs');
const goal='制作一个可用于科幻关卡的导航信标 Relay-01，资产 ID relay-01，目标高度 1.00 米，原点贴地。需要有辨识度的底座、主体、发光色灯带或灯芯、护栏或顶盖，至少两种材质。Codex 请提出美术及技术约束，把建模任务派给 TRAE；为自己建立后续 Unity 导入与验收任务，依赖建模完成。TRAE 先向 Codex 询问一个有实际影响的美术或关卡选择，获得答复后用 blender_build 交付模型与预览。Codex 答复后，待建模完成使用 unity_import、unity_inspect 和 asset_review 读取实际尺寸、碰撞体和 GUID，验收后完成任务。各阶段通过共享空间通信。';
const ueGoal='为地下车库关卡集成停车挡，资产 dock-stop，已交付的源 FBX 在 Inputs/dock-stop.fbx，来源是上次验收的 Blender 资产。Codex 规划：给 TRAE 分派两个有依赖的独立任务。第一项是准备导入简报，TRAE 须先提问是可穿过的装饰还是阻挡车辆的实体，Codex 选择实体并回答；随后 TRAE 将决定、源路径和约束交回。第二项才由 TRAE 调用 unreal_import 并交付原生 UE StaticMesh 和测试地图。最后由 Codex 在独立进程用 unreal_inspect 重开地图，并用 asset_preview 看真实 UE 渲染、unreal_review 验收。停车挡长 0.90、深 0.32、高 0.24 米；考虑 FBX 轴转换按 UE 实际水平轴顺序对照，允许 0.005 米误差，底面贴地，至少两种材质槽、至少一个简单碰撞、最多 100 个三角面。请按阶段在工作台提问、回执并完成任务。';
async function main(){
 const [mode,id,who,more,turnId]=process.argv.slice(2);
 if(mode==='ue-showcase'){
  const dir=path.join(__dirname,'..','UE实测'),data=JSON.parse(fs.readFileSync(path.join(dir,'workspace.json'),'utf8'));
  const engine=require('./unreal.cjs').binary();if(!engine)throw Error('找不到 UE 编辑器');
  const exe=path.join(path.dirname(engine),'UnrealEditor.exe');
  const child=require('node:child_process').spawn(exe,[path.join(dir,'Unreal','AgentDesk.uproject'),data.assets[0].unreal_inspect.level],{detached:true,stdio:'ignore'});child.unref();return;
 }
 if(mode==='legacy-route'){
  if(!/^\d{8}-\d{6}-[a-f0-9]{8}$/.test(id)||!/^[a-f0-9]{32}$/.test(who))throw Error('无效的历史任务');
  const dir=path.join(require('./store.cjs').root,id),info=JSON.parse(fs.readFileSync(path.join(dir,'run.json'),'utf8')),s={dir,info};
  const prefix=path.join(dir,'records',who),req=JSON.parse(fs.readFileSync(prefix+'.request.json','utf8'));
  const h=require('./trae-host.cjs');
  const prompt='本任务的实际工程目录为 '+info.Project+'。读取项目输入和写入交付物请使用此目录。\n'+req.prompt.replace('.agentdesk/'+id+'/'+who+'.json','共享窗口当前目录 receipts/'+id+'/'+who+'.json');
  if(!fs.existsSync(prefix+'.sent'))h.enqueue(s,who,'legacy',prompt,true);
  h.ensure(s,'legacy task');return;
 }
 if(mode==='handbook'){await require('./handbook-ui.cjs').command(id,who,more);return;}
 if(mode==='list'){console.log(JSON.stringify(list()));return;}
 if(mode==='new'||mode==='game'||mode==='ue-game'){
  const s=open(create(id||(mode==='game'?'中继站 · 导航信标':'新空间'),mode==='new'?who:null,mode==='new'?more:'studio').Id);
  if(hasGameTools(s.info))prepare(s);
  if(mode==='ue-game'){
   const candidates=[path.join(__dirname,'../手册实测/GameAsset/Art/dock-stop/dock-stop.fbx'),path.join(__dirname,'../examples/handbook-showcase/GameAsset/Art/dock-stop/dock-stop.fbx')];
   const src=candidates.find(f=>fs.existsSync(f));if(!src)throw Error('缺少样例源 FBX');
   const dest=path.join(s.info.Project,'Inputs');fs.mkdirSync(dest,{recursive:true});fs.copyFileSync(src,path.join(dest,'dock-stop.fbx'));
   call(s,'Desktop','agent_message',{to:'Codex',text:ueGoal,request:true},'Desktop');
  }
  if(mode==='game')call(s,'Desktop','agent_message',{to:'Codex',text:goal,request:true},'Desktop');
  console.log(JSON.stringify(s.info));s.db.close();return;
 }
 const s=open(id);
 try{switch(mode){
  case 'manage':console.log(JSON.stringify(require('./space-management.cjs').manageSpace(s,who,more)));break;
  case 'ensure':break;
  case 'drive':{
   const proc=require('node:child_process').spawn(schedulerPath(),['--studio-scheduler',id,who==='linger'?'linger':'once'],{stdio:'inherit',windowsHide:true});
   await new Promise((resolve,reject)=>{proc.once('error',reject);proc.once('exit',code=>code===0?resolve():reject(Error('调度器退出 '+code)));});break;
  }
  case 'job':{
   if(!hasGameTools(s.info))throw Error('此操作需要 Studio 游戏空间');
   const get=()=>s.db.prepare('SELECT status FROM jobs WHERE id=?').get(who);
   if(!get())break;
   runDriver(s);
   while(['queued','running'].includes(get()?.status)){
    if(get()?.status==='queued'&&fs.existsSync(path.join(s.dir,'pause')))throw Error('调度已暂停');
    await new Promise(resolve=>setTimeout(resolve,200));
   }
   break;
  }
  case 'adapter':await require('./worker.cjs').perform(s,key(who));break;
  case 'mcp':await serve(s,key(who||'External'),more||'MCP',turnId);break;
  case 'config':console.log(JSON.stringify(config(s,who||'External')));break;
  case 'game-start':if(!hasGameTools(s.info))throw Error('此操作需要 Studio 游戏空间');prepare(s);console.log(JSON.stringify(call(s,'Desktop','agent_message',{to:'Codex',text:goal,request:true},'Desktop')));break;
  case 'inspect':console.log(JSON.stringify(snapshot(s)));break;
  case 'open':if(!hasGameTools(s.info))throw Error('此操作需要 Studio 游戏空间');if(!['unity','blender','unreal'].includes(who))throw Error('Unknown editor');await require('./editor.cjs').openEditor(s,who,more?key(more):null);break;
  case 'pause':fs.writeFileSync(path.join(s.dir,'pause'),'user');s.signal();break;
  case 'resume':fs.rmSync(path.join(s.dir,'pause'),{force:true});s.db.prepare("UPDATE wake SET state='queued' WHERE state='failed'").run();
   s.signal();
   runDriver(s);break;
  case 'call':{const input=JSON.parse(fs.readFileSync(0,'utf8').replace(/^\uFEFF/,''));s.member(who,'');console.log(JSON.stringify(await call(s,who,input.tool,input.args||{},'CLI')));break;}
  default:throw Error('Unknown mode');
 }}finally{s.db.close();}
}
main().catch(e=>{console.error(e.stack||e.message);process.exitCode=1;});
