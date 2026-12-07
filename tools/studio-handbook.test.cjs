'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),os=require('node:os');
process.env.LOCALAPPDATA=fs.mkdtempSync(path.join(os.tmpdir(),'studio-handbook-'));
const {open,create}=require('../studio/store.cjs');
const {call,snapshot}=require('../studio/tools.cjs');
const h=require('../studio/handbook.cjs');
test('edits layer across scopes; resets, concurrent edits and immutable turn snapshots',()=>{
 const a=open(create('A').Id),b=open(create('B').Id);
 try{
  const save=(s,scope,id,body,rev)=>h.save(s.info.Id,scope,[{id,body,rev}]);
  save(a,'global','executor','Global v1',0);
  save(a,'space','executor','A override',0);
  const select={roles:['executor'],software:['blender']};
  let book=h.compose(a,'TRAE',select);
  assert.match(book.text,/A override/);
  assert.match(h.compose(b,'TRAE',select).text,/Global v1/);
  const input={snapshot:snapshot(a),events:[],cursor:0,more:false,work:['go']};
  const text=h.render(a,'TRAE',input,'abc',book);
  h.archive(a,'abc',book,text);
  save(a,'global','executor','Global v2',1);
  save(a,'space','executor',null,1);
  assert.match(h.compose(a,'TRAE',select).text,/Global v2/);
  assert.throws(()=>h.save(a.info.Id,'space',[{id:'common',body:'partial',rev:0},{id:'executor',body:'conflict',rev:0}]),/另一个窗口/);
  assert.equal(h.catalog(a.info.Id).find(m=>m.id==='common').localEdited,false);
  assert.equal(h.historical(a,'TRAE','abc').text,text);
  assert.equal(h.currentTurnBook(a,'TRAE','abc').text,book.text);
  assert.match(text,/A override/);assert.ok(!text.includes('Global v2'));
  const file=path.join(a.dir,'records','TRAE-abc.prompt.txt');fs.appendFileSync(file,'changed');
  assert.throws(()=>h.historical(a,'TRAE','abc'),/校验/);
 }finally{a.db.close();b.db.close();}
});
test('MCP preview delivers the recorded PNG and logs its digest',async()=>{
 const s=open(create('Preview').Id);
 const wire=await require('./studio-wire.cjs').connect(path.join(__dirname,'../studio'),s.info.Id,'QA');
 try{
  await assert.rejects(wire.call('asset_preview',{asset:'prop'}),/No recorded Blender/);
  const dir=path.join(s.info.Project,'Art','prop');fs.mkdirSync(dir,{recursive:true});
  const image=Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+lmioAAAAASUVORK5CYII=','base64');
  fs.writeFileSync(path.join(dir,'preview.png'),image);
  s.db.prepare('INSERT INTO assets VALUES(?,?)').run('prop','{"blender_build":{}}');
  const {value}=await wire.rpc('tools/call',{name:'asset_preview',arguments:{asset:'prop'}});
  assert.equal(value.content[0].type,'image');
  assert.equal(value.content[0].data,image.toString('base64'));
  assert.equal(value.structuredContent.sha256,h.digest(image));
  assert.ok(s.db.prepare("SELECT body FROM events WHERE kind='preview'").get().body.includes(h.digest(image)));
 }finally{await wire.close();s.db.close();}
});
test('MCP assignment explicitly chooses roles and software, survives reassignment, supports legacy and external clients',()=>{
 const s=open(create('C').Id);
 try{
  fs.writeFileSync(path.join(s.dir,'pause'),'test');
  s.member('Art','');s.member('QA','');
  const spec={id:'mesh',owner:'Art',title:'Prop',roles:['executor'],software:['blender']};
  call(s,'Desktop','task_assign',spec);
  assert.doesNotThrow(()=>call(s,'Desktop','task_assign',spec));
  assert.throws(()=>call(s,'Desktop','task_assign',{...spec,roles:['reviewer']}),/different/);
  const art=call(s,'Art','handbook_read',{});assert.deepEqual(art.roles,['executor']);assert.deepEqual(art.software,['blender']);assert.match(art.text,/外部 MCP 客户端/);
  call(s,'Art','task_update',{id:'mesh',owner:'QA',status:'active'});
  assert.deepEqual(call(s,'QA','handbook_read',{}).roles,['executor']);
  call(s,'QA','task_update',{id:'mesh',status:'done'});
  call(s,'Desktop','task_assign',{id:'old',owner:'QA',title:'Unity 导入并验收'});
  assert.deepEqual(call(s,'QA','handbook_read',{}).roles,['integrator','reviewer']);
  assert.deepEqual(call(s,'QA','handbook_read',{}).software,['unity']);
  const picked=call(s,'QA','handbook_read',{roles:['planner'],software:['maya']});
  assert.deepEqual(picked.roles,['planner']);assert.ok(!picked.text.includes('【Unity】'));
 }finally{s.db.close();}
});
