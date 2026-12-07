'use strict';
const fs=require('node:fs'),crypto=require('node:crypto');
function same(a,b){
 return a.dev===b.dev && a.ino===b.ino && a.size===b.size && a.mtimeNs===b.mtimeNs && a.ctimeNs===b.ctimeNs;
}
async function hashFile(file){
 const handle=await fs.promises.open(file,'r');
 try{
  const stamp=await handle.stat({bigint:true}),hash=crypto.createHash('sha256');
  for await(const chunk of handle.createReadStream({autoClose:false,highWaterMark:256*1024}))hash.update(chunk);
  const result={file,stamp,hash:hash.digest('hex')};
  if(!unchanged(result))throw Error('计算哈希时文件发生变化 '+file);
  return result;
 }finally{await handle.close();}
}
function unchanged({file,stamp}){
 const current=fs.statSync(file,{bigint:true,throwIfNoEntry:false});
 return !!current&&same(stamp,current);
}
module.exports={hashFile,unchanged};
