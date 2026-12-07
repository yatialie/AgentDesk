'use strict';
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');
const {open,safe}=require('../studio/store.cjs'),{snapshot}=require('../studio/tools.cjs');
const [id,out]=process.argv.slice(2);if(!id||!out)throw Error('node tools/export-studio.cjs SPACE OUTPUT');
const s=open(id);const data=snapshot(s);const asset=data.assets.find(a=>a.review?.passed);
if(!asset||data.tasks.some(t=>t.status!=='done'))throw Error('The space still has unfinished tasks or no accepted artifact');
data.events=s.db.prepare('SELECT * FROM events ORDER BY seq').all();
data.jobs=s.db.prepare('SELECT id,kind,asset,status,agent,created,error,result FROM jobs ORDER BY rowid DESC').all().map(j=>({...j,result:j.result?JSON.parse(j.result):null}));
const base=path.resolve(out);fs.mkdirSync(base,{recursive:true});const product=path.join(base,'GameAsset');fs.mkdirSync(product,{recursive:true});
const copy=(a,b)=>{fs.mkdirSync(path.dirname(b),{recursive:true});fs.copyFileSync(a,b);};
const a=asset.id,art=path.join(s.info.Project,'Art',a),up=path.join(s.info.Project,'Unity');
for(const ext of ['blend','fbx'])copy(path.join(art,a+'.'+ext),path.join(product,'Art',a,a+'.'+ext));
copy(path.join(art,'preview.png'),path.join(base,'preview.png'));
const unityFiles=['Assets/AgentDesk.meta','Assets/AgentDesk/'+a+'.meta',...fs.readdirSync(path.join(up,'Assets','AgentDesk',a)).map(n=>'Assets/AgentDesk/'+a+'/'+n)];
for(const f of unityFiles){const src=safe(up,f);if(fs.existsSync(src))copy(src,path.join(product,'Unity',f));}
const fbx=fs.readFileSync(path.join(art,a+'.fbx'));
const hash=crypto.createHash('sha256').update(fbx).digest('hex');if(hash!==asset.review.sourceHash||hash!==asset.unity_inspect.sourceHash)throw Error('FBX hash changed since acceptance');
for(const job of data.jobs){const rec=path.join(s.dir,'records',job.id+'.out.json');if(fs.existsSync(rec))copy(rec,path.join(base,'receipts',job.kind+'-'+job.id+'.json'));}
data.space={...data.space,Project:'GameAsset'};data.editors={blender:asset.blender_build.version,unity:asset.unity_inspect.version};
const json=JSON.stringify(data,null,2).split(s.info.Project.split('\\').join('\\\\')).join('[项目]').split(s.dir.split('\\').join('\\\\')).join('[空间记录]');
fs.writeFileSync(path.join(base,'workspace.json'),json);
const escape=x=>String(x??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const trail=data.events.map(e=>'<details><summary><time>'+escape(new Date(e.at).toLocaleTimeString('zh-CN',{timeZone:'Asia/Shanghai',hour12:false}))+'</time><b>'+escape(e.actor)+'</b> '+escape(e.title)+(e.target?' → '+escape(e.target):'')+'</summary><pre>'+escape(e.body.replaceAll(s.dir,'[空间记录]'))+'</pre></details>').join('\n');
const read=asset.unity_inspect;
const receipts=fs.readdirSync(path.join(base,'receipts')).map(f=>'<li><a href="receipts/'+encodeURIComponent(f)+'">'+escape(f)+'</a></li>').join('');
fs.writeFileSync(path.join(base,'协作验收.html'),'<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>'+escape(s.info.Title)+' · 游戏资产实测</title><style>*{box-sizing:border-box}body{margin:0;background:#161c1e;color:#e2ebe7;font:16px/1.6 "Segoe UI","Microsoft YaHei UI",sans-serif}main{max-width:980px;margin:36px auto;padding:0 22px}h1{font-size:34px;margin:3px 0}h2{font-size:20px;margin:25px 0 8px}a{color:#aadfbd}header,.card,details{background:#242e31;border:1px solid #394649;border-radius:6px;padding:13px 17px;margin:7px 0}header{display:grid;grid-template-columns:44% 1fr;gap:18px;align-items:center}img{width:100%;border-radius:4px}.dim,time{color:#a3b7b2}time{font:12px monospace;margin-right:12px}b{color:#b7dfc3;margin-right:8px}pre{white-space:pre-wrap;overflow-wrap:anywhere;font:inherit}summary{cursor:pointer}li{overflow-wrap:anywhere}@media(max-width:640px){header{grid-template-columns:1fr}}</style><main><div class="dim">AgentDesk Studio · 本机运行记录</div><h1>'+escape(s.info.Title)+'</h1><header><img src="preview.png" alt="Blender 资产预览"><div><b>验收通过</b><p>Blender '+escape(asset.blender_build.version)+' → Unity '+escape(read.version)+'</p><p>高度 '+read.height+' m　底面 '+read.bottom+' m<br>'+read.meshes+' 个网格　'+read.triangles+' 个三角面<br>碰撞体 '+(read.collider?'已验证':'缺失')+'</p><a href="GameAsset/Art/'+a+'/'+a+'.blend">Blender 源文件</a> · <a href="GameAsset/Art/'+a+'/'+a+'.fbx">FBX</a></div></header><h2>验收意见</h2><div class="card">'+escape(asset.review.note)+'</div><h2>分工与交接</h2>'+trail+'<h2>编辑器回执</h2><ul>'+receipts+'</ul><a href="workspace.json">完整空间记录 JSON</a></main></html>');
s.db.close();console.log('Exported '+data.events.length+' events, '+data.jobs.length+' editor jobs, '+data.tasks.length+' completed tasks.');

