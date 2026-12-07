'use strict';
const fs=require('node:fs');
const {open}=require('./store.cjs');
const h=require('./handbook.cjs');
async function command(operation,space,requestedMode){
 const s=space&&space!=='global'?open(space):null;
 try{
  const mode=require('./workspace-mode.cjs').workspaceMode(s?s.info.Mode:requestedMode);
  const a=JSON.parse(fs.readFileSync(0,'utf8').replace(/^\uFEFF/,'')||'{}');
  let result;
  if(operation==='catalog')result=h.catalog(s?.info.Id,mode);
  else if(operation==='save')result=h.save(s?.info.Id,a.scope,a.changes,mode);
  else if(operation==='history')result=h.historical(s,a.actor,a.turn);
  else if(operation==='preview'){
   const state=s?require('./tools.cjs').snapshot(s,undefined,false):{members:[],tasks:[],...(mode==='studio'?{jobs:[],assets:[]}:{}),events:[]};
   const actor=a.actor||'Codex';
   const events=state.events.filter(e=>e.target===actor).slice(-8);
   const inbox={snapshot:state,events,cursor:events.at(-1)?.seq||0,more:false,work:['设置预览（当前快照，实际回合将替换为届时的任务与消息）']};
   const book=h.compose(s,actor,a,a.overrides||{},mode);
   result={text:h.render(s||{info:{Id:'SPACE',Mode:mode}},actor,inbox,'PREVIEW',book),version:book.version,modules:book.modules.map(m=>m.label)};
  }else throw Error('未知的手册操作');
  console.log(JSON.stringify(result));
 }finally{s?.db.close();}
}
module.exports={command};
