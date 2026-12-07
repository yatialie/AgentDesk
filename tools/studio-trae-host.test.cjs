'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),os=require('node:os'),vm=require('node:vm');
const {EventEmitter}=require('node:events'),cp=require('node:child_process');
process.env.LOCALAPPDATA=fs.mkdtempSync(path.join(os.tmpdir(),'desk-hub-'));
const {open,create,atomic}=require('../studio/store.cjs'),hub=require('../studio/trae-host.cjs');
test('two spaces and repeated launch requests share one window; tasks have distinct native sessions and receipts',async()=>{
 const a=open(create('space A').Id),b=open(create('space B').Id);
 const layout=hub.layout(),exe=path.join(process.env.LOCALAPPDATA,'Programs','Trae CN','Trae CN.exe');
 fs.mkdirSync(path.dirname(exe),{recursive:true});fs.writeFileSync(exe,'fixture');
 const launches=[],original=cp.spawn;
 cp.spawn=(_exe,args)=>{launches.push(args);const emitter=new EventEmitter();emitter.unref=()=>{};return emitter;};
 try{hub.ensure(a,'assignment');hub.ensure(b,'assignment');hub.ensure(a,'retry');}
 finally{cp.spawn=original;}
 assert.equal(launches.length,1);assert.equal(launches[0].at(-1),layout.workspace);assert.ok(!launches[0].includes('--new-window'));
 const sent=[],ctx={subscriptions:[]};let session=0;
 const vscode={workspace:{workspaceFile:{fsPath:layout.workspace}},commands:{
  getCommands:async()=>['workbench.action.chat.icube.open','icube.chat.getCurrentSessionId'],
  executeCommand:async(cmd,args)=>{if(cmd==='icube.chat.getCurrentSessionId')return session?'native-'+session:null;
    if(args.newChat)session++;sent.push({query:args.query,session});}}};
 const code=fs.readFileSync(path.join(__dirname,'../bridge/extension.js'),'utf8'),mod={exports:{}};
 const activate=vm.runInNewContext('(function(require,module){'+code+';return module.exports.activate})',{process,console,setInterval,clearInterval,setTimeout})(m=>m==='vscode'?vscode:require(m),mod);
 async function turn(s,n,task){
  const id=String(n).padStart(32,'0'),file=hub.enqueue(s,id,task,'request '+n);
  const end=Date.now()+5000;while(!fs.existsSync(path.join(s.dir,'records',id+'.session.json'))&&Date.now()<end)await new Promise(r=>setTimeout(r,25));
  const delivery=JSON.parse(fs.readFileSync(path.join(s.dir,'records',id+'.session.json')));
  atomic(file,{summary:'ok',actions:[]});return delivery;
 }
 try{
  await activate(ctx);
  const t=await turn(a,1,'import'),next=await turn(a,2,'import'),other=await turn(b,3,'import');
  assert.equal(t.session,next.session);assert.equal(next.reuse,true);assert.notEqual(t.session,other.session);assert.equal(t.hostPid,other.hostPid);
  assert.equal(sent.length,3);
 }finally{ctx.subscriptions.forEach(x=>x.dispose());a.db.close();b.db.close();}
});
