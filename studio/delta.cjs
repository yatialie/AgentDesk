'use strict';
const {hasGameTools}=require('./workspace-mode.cjs');

// The event cursor and the row revision travel together in one SQLite read snapshot.
function delta(s,{revision,after=0}){
 const db=s.db;
 db.exec('BEGIN');
 try{
  const current=db.prepare('SELECT revision FROM ui_clock').get().revision;
  const reset=revision===undefined||revision>current;
  const game=hasGameTools(s.info);
  const result={revision:current,reset,members:[],tasks:[],...(game?{jobs:[],assets:[]}:{}),removed:{}};
  const from=reset?0:revision;
  const changes=reset?[]:db.prepare('SELECT entity,item FROM ui_changes WHERE revision>? ORDER BY revision').all(from);
  const changed=new Set(changes.map(row=>row.entity));
  const selections={
   members:'SELECT name,role FROM members',
   tasks:'SELECT tasks.*,tasks.rowid AS position,k.requires_review,k.progress,k.progress_note,k.completed_units,k.total_units,k.unit,k.updated_at,k.delivery,k.submission,k.decision,k.feedback FROM tasks LEFT JOIN task_tracking k ON k.task=tasks.id',
   jobs:'SELECT j.rowid AS position,j.id,j.kind,j.asset,j.status,j.agent,j.created,j.error,t.queue_ms,t.execution_ms,t.recovery_ms FROM jobs j LEFT JOIN job_times t ON t.id=j.id',
   assets:'SELECT id FROM assets'
  };
  for(const [entity,query] of Object.entries(selections)){
   if(!game&&(entity==='jobs'||entity==='assets'))continue;
   if(!reset&&!changed.has(entity))continue;
   const key=entity==='members'?'name':entity==='jobs'?'j.id':'id';
   let rows;
   if(reset){
    const order=entity==='jobs'?' ORDER BY j.rowid DESC LIMIT 50':' ORDER BY '+key;
    rows=db.prepare(query+order).all();
   }else{
    rows=db.prepare(query+' WHERE '+key+' IN (SELECT item FROM ui_changes WHERE revision>? AND entity=?)').all(from,entity);
    const present=new Set(rows.map(r=>r.id??r.name));
    result.removed[entity]=changes.filter(c=>c.entity===entity&&!present.has(c.item)).map(c=>c.item);
   }
   result[entity]=entity==='tasks'?rows.map(r=>({...r,depends:JSON.parse(r.deps)})):rows;
  }
  if(reset){result.space=s.info;if(game)result.editors=require('./editor.cjs').binaries();}
  if(reset||changed.has('wake'))result.drivers=db.prepare("SELECT agent,state,count(*) AS count FROM wake WHERE state!='done' GROUP BY agent,state").all();
  if(reset)result.events=db.prepare('SELECT * FROM (SELECT * FROM events ORDER BY seq DESC LIMIT 600) ORDER BY seq').all();
  else{
   const events=db.prepare('SELECT * FROM events WHERE seq>? ORDER BY seq LIMIT 201').all(after);
   result.moreEvents=events.length>200;
   result.events=events.slice(0,200);
  }
  db.exec('COMMIT');
  return result;
 }catch(e){db.exec('ROLLBACK');throw e;}
}
module.exports={delta};
