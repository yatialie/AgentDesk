'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const fs=require('node:fs'),os=require('node:os'),path=require('node:path');
const { promisify }=require('node:util'),execFile=promisify(require('node:child_process').execFile);
process.env.LOCALAPPDATA=fs.mkdtempSync(path.join(os.tmpdir(),'desk-library-'));
const {create,open,list}=require('../studio/store.cjs');
const script=path.resolve(__dirname,'../studio/studio.cjs');
test('workspace management persists independent changes, archive and recoverable deletion without modifying projects',async()=>{
  const project=fs.mkdtempSync(path.join(os.tmpdir(),'desk-project-'));
  fs.writeFileSync(path.join(project,'报告.md'),'original');
  const old=create('旧空间',project,'desk'),id=old.Id;
  const backend=open(id);
  backend.event('Desktop','note','迁移前的历史');
  backend.db.close();
  const manage=async(action,...args)=>JSON.parse((await execFile(process.execPath,[script,'manage',id,action,...args])).stdout);
  await Promise.all([manage('pin'),manage('category','文档'),manage('rename','新名称')]);
  let row=list().find(r=>r.Id===id);
  assert.equal(row.Pinned,true);assert.equal(row.Title,'新名称');assert.equal(row.Category,'文档');
  await manage('archive');await manage('delete');
  assert.equal(create('重新选择',project,'studio').Id,id);
  await assert.rejects(manage('rename','无效'));
  row=await manage('restore');assert.equal(row.Archived,true);assert.equal(row.Deleted,false);
  await manage('unarchive');await manage('unpin');await manage('category','');
  const reopened=open(id);
  try{
    assert.equal(reopened.info.Title,'新名称');
    assert.equal(reopened.info.Pinned,false);assert.equal(reopened.info.Category,'');
    assert.equal(reopened.info.Archived,false);assert.equal(reopened.info.Mode,'desk');
    assert.ok(reopened.db.prepare("SELECT seq FROM events WHERE title=?").get('迁移前的历史'));
    assert.equal(fs.readFileSync(path.join(project,'报告.md'),'utf8'),'original');
  }finally{reopened.db.close();}
});
