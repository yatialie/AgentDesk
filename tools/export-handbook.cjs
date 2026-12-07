'use strict';
// Export the parking-stop acceptance example, with paired evidence from each actual client.
const fs=require('node:fs'),path=require('node:path'),cp=require('node:child_process'),assert=require('node:assert/strict');
const {open}=require('../studio/store.cjs'),h=require('../studio/handbook.cjs');
const [space,output]=process.argv.slice(2),s=open(space),base=path.resolve(output);
const ev=s.db.prepare('SELECT * FROM events ORDER BY seq').all();
const records=path.join(s.dir,'records');
const labels=[
 {stage:'制作派单',actor:'Codex',role:'planner',client:'codex',tag:'关卡交付基线',match:e=>e.kind==='task'&&e.target==='TRAE'&&e.title.startsWith('分派'),tool:'task_assign'},
 {stage:'Blender 交接回执',actor:'TRAE',role:'executor',client:'trae',tag:'引擎接手单',match:e=>e.kind==='task'&&e.body.startsWith('done'),tool:'task_update'},
 {stage:'Unity 验收意见',actor:'Codex',role:'reviewer',client:'codex',tag:'场景复尺',match:e=>e.kind==='review'&&e.title==='验收通过'&&ev.some(p=>p.kind==='preview'&&p.turn_id===e.turn_id&&p.seq<e.seq),tool:'asset_review'}
];
const goal=ev.find(e=>e.actor==='Desktop'&&e.kind==='message');
const read=f=>JSON.parse(fs.readFileSync(path.join(records,f),'utf8'));
const pairs=labels.map(row=>{
 const e=ev.find(e=>e.actor===row.actor&&row.match(e)&&e.body.includes(row.tag));
 assert.ok(e?.turn_id,'missing output '+row.tag);assert.ok(!goal.body.includes(row.tag));
 const name=row.actor+'-'+e.turn_id;
 const {manifest}=h.historical(s,row.actor,e.turn_id);
 const applied=h.currentTurnBook(s,row.actor,e.turn_id);
 assert.ok(applied.text.includes(row.tag));assert.ok(manifest.modules.some(m=>m.id===row.role&&m.source==='空间'));assert.ok(manifest.modules.some(m=>m.id===row.client));
 const expectedSoftware=row.role==='executor'?'blender':'unity';assert.ok(manifest.software.includes(expectedSoftware));
 let source,action,previewEvidence;
 if(row.actor==='Codex'){
  const log=fs.readFileSync(path.join(records,name+'.jsonl'),'utf8').trim().split('\n').map(JSON.parse);
  const item=log.find(x=>x.type==='item.completed'&&x.item?.type==='mcp_tool_call'&&x.item.server==='agentdesk'&&x.item.tool===row.tool&&JSON.stringify(x.item.arguments).includes(row.tag)&&x.item.status==='completed')?.item;
  if(row.role==='reviewer'){
   const picture=log.find(x=>x.type==='item.completed'&&x.item?.server==='agentdesk'&&x.item.tool==='asset_preview'&&x.item.status==='completed')?.item;
   const png=fs.readFileSync(path.join(s.info.Project,'Art','dock-stop','preview.png'));
   const hash=h.digest(png),event=ev.find(x=>x.turn_id===e.turn_id&&x.kind==='preview'&&x.body.includes(hash));
   const image=picture?.result?.content?.find(block=>block.type==='image'&&(block.mimeType??block.mime_type)==='image/png');
   assert.ok(image&&event&&e.body.toLowerCase().includes(hash),'Missing visual readback evidence');
   assert.ok(Buffer.from(image.data,'base64').equals(png),'Codex received a different image');
   previewEvidence={event:event.seq,sha256:hash,width:png.readUInt32BE(16),height:png.readUInt32BE(20)};
  }
  assert.ok(item,'No real Codex MCP call for '+row.tag);action={tool:item.tool,args:item.arguments};source='Codex CLI 原生 MCP 调用';
 }else{
  assert.equal(h.digest(read(e.turn_id+'.request.json').prompt),manifest.promptSha256);
  assert.ok(fs.existsSync(path.join(records,e.turn_id+'.sent')));
  const reply=read(name+'.json');
  action=reply.actions.find(a=>a.tool===row.tool&&JSON.stringify(a.args).includes(row.tag));
  assert.ok(action,'No TRAE receipt action for '+row.tag);source='TRAE 专用窗口的模型回执，经 MCP 转发';
 }
 return {stage:row.stage,tag:row.tag,event:e.seq,actor:e.actor,turn:e.turn_id,version:manifest.version,modules:manifest.modules.map(m=>m.label),source,action,previewEvidence,output:e.body,file:name+'.prompt.txt'};
});
const data=JSON.parse(s.db.prepare("SELECT data FROM assets WHERE id='dock-stop'").get().data);
assert.ok(data.review.passed);const u=data.unity_inspect,b=data.blender_build;
for(const [num,expected] of [[u.sizeX,.9],[u.sizeZ,.32],[u.height,.24],[u.bottom,0]])assert.ok(Math.abs(num-expected)<=.005);
assert.ok(u.collider&&u.guid&&u.triangles>0&&u.triangles<900&&u.sourceHash===b.sourceHash);
const dispatch=pairs[0].output,delivery=pairs[1].output,decision=pairs[2].output;
assert.match(dispatch,/899|900/);assert.match(dispatch,/单向/);assert.match(dispatch,/FBX/i);
assert.ok(delivery.includes(String(b.triangles))&&/\.fbx/i.test(delivery)&&/Unity/i.test(delivery));
assert.ok(decision.includes('0.24')&&/0\.005|5\s*(mm|毫米)/i.test(decision));
assert.ok(ev.some(e=>e.actor==='TRAE'&&e.kind==='message'&&e.body.includes('引擎接手单')));
cp.execFileSync(process.execPath,[path.join(__dirname,'export-studio.cjs'),space,base],{stdio:'inherit'});
const folder=path.join(base,'prompts');fs.mkdirSync(folder,{recursive:true});
for(const name of fs.readdirSync(records).filter(n=>n.endsWith('.handbook.json'))){
 const manifest=read(name);
 const source=manifest.actor+'-'+manifest.turn;
 h.historical(s,manifest.actor,manifest.turn);
 for(const ext of ['.handbook.json','.prompt.txt','.json'])fs.copyFileSync(path.join(records,source+ext),path.join(folder,source+ext));
}
const proof={space:s.info.Id,goal:goal.body,pairs,dimensions:{x:u.sizeX,y:u.height,z:u.sizeZ},triangles:u.triangles,collider:u.collider,hash:u.sourceHash,guid:u.guid};
fs.writeFileSync(path.join(base,'prompt-proof.json'),JSON.stringify(proof,null,2));
const esc=x=>String(x).replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const cards=pairs.map(p=>'<section><h2>'+esc(p.stage)+'</h2><p>'+esc(p.actor)+' · '+esc(p.modules.join(' / '))+'</p><p>空间手册要求的小标题「'+p.tag+'」出现在第 '+p.event+' 条记录。'+esc(p.source)+'。</p><pre>'+esc(p.output)+'</pre><p><a href="prompts/'+p.file+'">完整提示词</a>　<a href="prompts/'+p.file.replace('.prompt.txt','.handbook.json')+'">模块与 SHA-256</a>　<a href="prompts/'+p.file.replace('.prompt.txt','.json')+'">Agent 最终回复</a></p></section>').join('');
fs.writeFileSync(path.join(base,'提示词验证.html'),'<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>停车挡 · 提示词验证</title><style>*{box-sizing:border-box}body{margin:0 auto;background:#162021;color:#e8efed;font:16px/1.65 system-ui;max-width:1000px;padding:24px}a{color:#a7e6be}section{padding:18px;background:#222e31;border:1px solid #41524c;border-radius:8px;margin:12px 0}h1,h2{margin:0 0 8px}pre{white-space:pre-wrap;overflow-wrap:anywhere;font:inherit;color:#d7e5df}img{max-width:300px;float:right;margin:0 0 12px 20px}section{clear:both}</style><main><img src="preview.png" alt="Blender 渲染的停车挡"><h1>停车挡 · 提示词验证</h1><p>同一资产经过 Codex 派单、TRAE 建模交接与 Codex 引擎验收。三个小标题分别写入本空间对应岗位手册。可逐项对照任务原文、实际提示词和 Agent 的工具调用。首次验收的“打开预览”缺少成功的图像调用记录；下列最终验收意见来自保留原记录后的目视复验，可在时间线中对照。</p><p><a href="协作验收.html">编辑器回执与完整时间线</a>　<a href="prompt-proof.json">原始需求与调用参数 JSON</a></p>'+cards+'</main></html>');
s.db.close();console.log('Verified three independent handbook-to-action pairs.');
