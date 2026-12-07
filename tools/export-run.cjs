const fs=require('node:fs');
const path=require('node:path');
const {DatabaseSync}=require('node:sqlite');
const [runDir,out]=process.argv.slice(2);
if(!runDir||!out)throw Error('node tools/export-run.cjs <run folder> <output folder>');
const read=file=>JSON.parse(fs.readFileSync(file,'utf8'));
const escape=v=>String(v).replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const info=read(path.join(runDir,'run.json'));
const db=new DatabaseSync(path.join(runDir,'timeline.sqlite'),{readOnly:true});
const stage=JSON.parse(db.prepare('SELECT body FROM checkpoint WHERE id=1').get().body);
if(!info.Demo||stage.Phase!=='done')throw Error('需要已经验收的销售示例');
const events=db.prepare('SELECT body FROM events ORDER BY id').all().map(r=>JSON.parse(r.body));
db.close();
fs.mkdirSync(out,{recursive:true});
const csv=fs.readFileSync(path.join(info.Project,'sales.csv'));
const hash=require('node:crypto').createHash('sha256').update(csv).digest('hex');
if(!events.some(e=>e.Kind==='文件校验'&&e.Text.toLowerCase().includes(hash)))throw Error('产物与验收哈希不匹配');
fs.writeFileSync(path.join(out,'sales.csv'),csv);
fs.writeFileSync(path.join(out,'timeline.json'),JSON.stringify(events,null,2));
const copy=(from,to)=>fs.copyFileSync(from,path.join(out,to));
copy(path.join(info.Project,'orders.json'),'orders.json');
const records=path.join(runDir,'records');
for(const [step,token] of [['plan','计划'],['answer','答复'],['review','验收']]){
    const f=fs.readdirSync(records).filter(f=>f.endsWith('-'+step+'.txt')).sort().at(-1);
    if(f)copy(path.join(records,f),'Codex-'+token+'.txt');
}
for(const f of fs.readdirSync(path.join(info.Project,'.agentdesk', info.Id))){
    if(!f.endsWith('.json'))continue;
    const full=path.join(info.Project,'.agentdesk',info.Id,f);
    const receipt=read(full);
    copy(full,'TRAE-'+receipt.kind+'-'+f);
}
const date=t=>new Intl.DateTimeFormat('zh-CN',{timeZone:'Asia/Shanghai',hour:'2-digit',minute:'2-digit',second:'2-digit',hour12:false}).format(new Date(t));
const trail=events.map((e,i)=>`<article id="e${i}" class="${e.Who==='TRAE'?'trae':e.Who==='Codex'?'codex':'other'}"><header><b>${escape(e.Who)} · ${escape(e.Kind)}</b><time>${date(e.At)}</time></header><p>${escape(e.Text)}</p></article>`).join('\n');
const links=fs.readdirSync(out).filter(x=>x.startsWith('Codex-')||x.startsWith('TRAE-')).map(f=>`<a href="${encodeURIComponent(f)}">${escape(f.replace(/-[a-f0-9]{32}/,''))}</a>`).join(' · ');
fs.writeFileSync(path.join(out,'协作记录.html'),`<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>地区销售额汇总 · 实测记录</title>
<style>body{background:#f3f6f8;color:#1e3142;font:16px/1.65 "Segoe UI","Microsoft YaHei UI",sans-serif;margin:0}main{max-width:850px;margin:36px auto;padding:0 22px}h1{font-size:32px;line-height:1.3;margin:4px 0 6px}h2{font-size:19px;margin:26px 0 12px}.meta,time{color:#536a79;font-size:14px}article{background:white;border-left:4px solid #728795;padding:14px 20px;margin:10px 0;border-radius:4px}.trae{border-color:#168166}.codex{border-color:#3a70aa}header{display:flex;align-items:center;justify-content:space-between}p{white-space:pre-wrap;overflow-wrap:anywhere;margin:8px 0 1px}a{color:#075f83}nav{margin:14px 0;display:flex;flex-wrap:wrap;gap:14px}.source{overflow-wrap:anywhere}</style>
<main><div class="meta">AgentDesk  /  已验收的本机运行</div><h1>${escape(info.Title)}</h1><div class="meta">${escape(info.Id)} · 北京时间 · ${events.length} 条记录</div><nav><a href="sales.csv">销售汇总 CSV</a><a href="orders.json">输入订单</a><a href="timeline.json">完整时间线 JSON</a><a href="#e${events.length-1}">跳到验收</a></nav>${trail}<h2>Agent 原始回执</h2><div class="source">${links}</div></main></html>`);

