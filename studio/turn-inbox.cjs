'use strict';

// A managed turn can acknowledge only deliveries from its own space and actor.
function activeTurn(s,actor,id){
 if(!id && !['Codex','TRAE'].includes(actor))return null;
 const row=id?s.db.prepare("SELECT * FROM attempts WHERE id=? AND kind='turn' AND subject=?").get(id,actor):
  s.db.prepare("SELECT * FROM attempts WHERE kind='turn' AND subject=?").get(actor);
 if(id&&!row)throw Error('该回合已结束；请使用当前回合。');
 return row;
}
function readAfter(s,actor,after){
 return s.db.prepare('SELECT seq,at,actor,kind,title,body FROM events WHERE target=? AND actor<>? AND seq>? ORDER BY seq LIMIT 65').all(actor,actor,after);
}
function sync(s,actor,id,initial=false,inspect){
 return s.tx(()=>{
  const turn=activeTurn(s,actor,id);
  if(!turn)throw Error('turn_sync 只用于进行中的自动回合；其他成员使用 inbox_read。');
  const from=turn.seen_seq??s.db.prepare('SELECT seq FROM inbox_checkpoints WHERE agent=?').get(actor)?.seq??0;
  const page=readAfter(s,actor,from);
  const events=page.slice(0,64),cursor=events.at(-1)?.seq??from;
  const original=JSON.parse(turn.payload);
  const additional=s.db.prepare(`SELECT id,detail FROM wake w WHERE agent=? AND state='queued'
    AND NOT EXISTS (SELECT 1 FROM attempts p WHERE p.id=w.origin_turn) ORDER BY id LIMIT 64`).all(actor);
  const mark=s.db.prepare("UPDATE wake SET state='running' WHERE id=? AND state='queued'");
  for(const row of additional)mark.run(row.id);
  s.db.prepare('UPDATE attempts SET seen_seq=?,refresh_needed=?,payload=? WHERE id=?')
    .run(cursor,page.length>64?1:0,JSON.stringify([...original,...additional]),turn.id);
  const work=(initial?[...original,...additional]:additional).map(r=>r.detail);
  const result={turn_id:turn.id,cursor,more:page.length>64,events,work:[...new Set(work)]};
  if(inspect)result.snapshot=inspect();
  return result;
 });
}
// Call inside the same write transaction as inserting the outgoing message.
function stale(s,actor,turn){
 if(!turn)return null;
 // Editor receipts and task transitions are still delivered by sync. Only an unread
 // member message invalidates the basis of an outgoing question or reply.
 const messages=s.db.prepare("SELECT seq,at,actor,kind,title,body FROM events WHERE target=? AND actor<>? AND kind='message' AND seq>? ORDER BY seq LIMIT 65")
  .all(actor,actor,turn.seen_seq??0);
 if(turn.seen_seq!==null&&!messages.length)return null;
 s.db.prepare('UPDATE attempts SET refresh_needed=1 WHERE id=?').run(turn.id);
 return {status:'refresh_required',sent:false,events:messages.slice(0,64),
  instruction:'消息尚未发送。调用 turn_sync 读取最新收件箱，已有答复就按答复执行。如仍有未解决的问题，再提问。'};
}
module.exports={activeTurn,sync,stale};
